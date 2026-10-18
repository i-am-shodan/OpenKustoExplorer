using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Kusto.Language;
using OpenKustoExplorer.Local;

namespace OpenKustoExplorer.Local.Tests;

/// <summary>
/// Verifies remote staging, local relational execution, and cleanup for federated KQL.
/// </summary>
public sealed class KustoFederatedQueryServiceTests
{
    /// <summary>
    /// Verifies a remote string projection can filter matching string values in a Localhost table.
    /// </summary>
    /// <returns>A task that completes after string membership is evaluated locally.</returns>
    [Fact]
    public async Task ExecuteAsyncSupportsRemoteStringMembership()
    {
        const string Query = """
            let CVEs = cluster("https://remote.kusto.windows.net").database("Telemetry").Cves
                | project CVE;
            cves_for_edge
            | extend CVEs = extract_all(@"CVE-\d{4}-\d{4,}", Line)
            | mv-expand CVE = CVEs to typeof(string)
            | project CVE
            | where CVE in (CVEs)
            """;
        const string ExpandedQuery = """
            cves_for_edge
            | extend CVEs = extract_all(@"CVE-\d{4}-\d{4,}", Line)
            | mv-expand CVE = CVEs to typeof(string)
            | project CVE
            """;
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-FederatedString-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore store = new(rootPath);
            using KustoLocoLocalQueryService localQuery = new(store);
            KustoLocalWorkspaceService workspace = new(store, localQuery, new KustoLocoLocalDataImporter());
            await workspace.ReplaceTableAsync(new KustoLocalTable(
                "Scratch",
                "cves_for_edge",
                [new KustoLocalColumn(
                    "Line",
                    typeof(string),
                    ["Edge reports CVE-2024-12345 and CVE-2024-99999"])]));
            KustoFederatedQueryService service = new(
                new KustoFederatedQueryPlanner(),
                new StringRemoteQueryService(),
                workspace);
            KustoQueryResult extraction = await workspace.ExecuteAsync(new KustoLocalQueryRequest(
                "Scratch",
                "cves_for_edge | extend CVEs = extract_all(@\"CVE-\\d{4}-\\d{4,}\", Line) | project CVEs"));
            Assert.NotEmpty(Assert.Single(extraction.Tables).Rows);
            KustoQueryResult expanded = await workspace.ExecuteAsync(new KustoLocalQueryRequest(
                "Scratch",
                ExpandedQuery));
            Assert.Equal(2, Assert.Single(expanded.Tables).Rows.Count);

            KustoQueryResult result = await service.ExecuteAsync(Query, "Scratch");

            Assert.Equal("CVE-2024-12345", Assert.Single(Assert.Single(result.Tables).Rows).Values[0]);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies qualified Localhost data can join and filter against remote let results, with staging removed afterward.
    /// </summary>
    /// <returns>A task that completes after the final local join.</returns>
    [Fact]
    public async Task ExecuteAsyncSupportsJoinAndInThenCleansRemoteLeg()
    {
        const string Query = """
            let Remote = cluster("https://remote.kusto.windows.net").database("Telemetry").Events
                | project Key, RemoteValue;
            cluster("localhost").database("Scratch").LocalRows
            | join kind=inner (Remote) on Key
            | project Key, LocalValue, RemoteValue
            """;
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-Federated-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore store = new(rootPath);
            using KustoLocoLocalQueryService localQuery = new(store);
            KustoLocalWorkspaceService workspace = new(store, localQuery, new KustoLocoLocalDataImporter());
            await workspace.ReplaceTableAsync(new KustoLocalTable(
                "Scratch",
                "LocalRows",
                [
                    new KustoLocalColumn("Key", typeof(long), [1L, 2L]),
                    new KustoLocalColumn("LocalValue", typeof(string), ["local-one", "local-two"]),
                ]));
            KustoFederatedQueryService service = new(
                new KustoFederatedQueryPlanner(),
                new StubRemoteQueryService(),
                workspace);

            KustoQueryResult result = await service.ExecuteAsync(Query, "Scratch");
            KustoResultRow row = Assert.Single(Assert.Single(result.Tables).Rows);
            Assert.Equal(["2", "local-two", "remote-two"], row.Values);

            const string MembershipQuery = """
                let RemoteKeys = cluster("https://remote.kusto.windows.net").database("Telemetry").Events
                    | project Key;
                cluster("localhost").database("Scratch").LocalRows
                | where Key in (RemoteKeys)
                | project Key, LocalValue
                """;
            KustoQueryResult membershipResult = await service.ExecuteAsync(MembershipQuery, "Scratch");

            KustoResultRow membershipRow = Assert.Single(Assert.Single(membershipResult.Tables).Rows);
            Assert.Equal(["2", "local-two"], membershipRow.Values);

            const string QualifiedLocalQuery = """
                cluster("localhost").database("Scratch").LocalRows
                | where Key == 1
                | project LocalValue
                """;
            KustoQueryResult qualifiedResult = await service.ExecuteAsync(QualifiedLocalQuery, "Scratch");

            Assert.Equal("local-one", Assert.Single(Assert.Single(qualifiedResult.Tables).Rows).Values[0]);
            KustoFederatedQueryService collidingService = new(
                new CollidingPlanner(),
                new StubRemoteQueryService(),
                workspace);
            await Assert.ThrowsAsync<InvalidOperationException>(() => collidingService.ExecuteAsync(
                "ignored",
                "Scratch"));
            KustoLocalDatabaseInfo database = Assert.Single(await workspace.GetDatabasesAsync());
            Assert.Equal(["LocalRows"], database.Tables.Select(table => table.Name));
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    private sealed class StubRemoteQueryService : IKustoQueryService
    {
        public Task<KustoQueryResult> ExecuteAsync(
            KustoQueryRequest request,
            CancellationToken cancellationToken = default)
        {
            Assert.Equal("Telemetry", request.DatabaseName);
            KustoResultTable table = new(
                "PrimaryResult",
                [
                    new KustoResultColumn("Key", "long"),
                    new KustoResultColumn("RemoteValue", "string"),
                ],
                [new KustoResultRow(["2", "remote-two"])]);
            return Task.FromResult(new KustoQueryResult([table], TimeSpan.FromMilliseconds(1)));
        }
    }

    private sealed class StringRemoteQueryService : IKustoQueryService
    {
        public Task<KustoQueryResult> ExecuteAsync(
            KustoQueryRequest request,
            CancellationToken cancellationToken = default)
        {
            KustoResultTable table = new(
                "PrimaryResult",
                [new KustoResultColumn("CVE", "string")],
                [new KustoResultRow(["CVE-2024-12345"])]);
            return Task.FromResult(new KustoQueryResult([table], TimeSpan.FromMilliseconds(1)));
        }
    }

    private sealed class CollidingPlanner : IKustoFederatedQueryPlanner
    {
        public KustoFederatedQueryPlan Plan(string queryText, string localDatabaseName)
        {
            return new KustoFederatedQueryPlan(
                localDatabaseName,
                "['LocalRows']",
                [new KustoFederatedRemoteLeg(
                    "LocalRows",
                    new KustoQueryRequest(
                        new Uri("https://remote.kusto.windows.net"),
                        "Telemetry",
                        "Events"))]);
        }

        public bool TryPlan(
            string queryText,
            string localDatabaseName,
            out KustoFederatedQueryPlan? plan)
        {
            plan = Plan(queryText, localDatabaseName);
            return true;
        }
    }
}
