using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Application.Sessions;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Graph;
using OpenKustoExplorer.Kusto.Execution;
using OpenKustoExplorer.Kusto.Gateway.V1;
using OpenKustoExplorer.Kusto.Language;
using OpenKustoExplorer.Portable.Sessions;
using OpenKustoExplorer.Web.Assistance;
using static OpenKustoExplorer.Kusto.Gateway.V1.KustoGatewayContracts;

namespace OpenKustoExplorer.Web.Tests.Kusto;

/// <summary>
/// Verifies the authenticated same-origin Kusto gateway.
/// </summary>
public sealed class KustoGatewayIntegrationTests
{
    /// <summary>
    /// Verifies the deployed host initializes with a managed-identity federated credential and no secret.
    /// </summary>
    /// <returns>A task that completes after the health endpoint responds.</returns>
    [Fact]
    public async Task FederatedHostInitializesWithoutClientSecret()
    {
        using FederatedWebApplicationFactory factory = new();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        using HttpResponseMessage response = await client.GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// Verifies browser-local storage is partitioned by a stable opaque account value.
    /// </summary>
    /// <returns>A task that completes after two independent sessions are inspected.</returns>
    [Fact]
    public async Task SessionReturnsStableOpaqueStoragePartition()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient firstClient = new(browserClient);
        using KustoGatewayClient secondClient = new(browserClient);

        KustoGatewayContracts.KustoGatewaySessionResponse first = await firstClient.GetSessionAsync();
        KustoGatewayContracts.KustoGatewaySessionResponse second = await secondClient.GetSessionAsync();

        Assert.Equal(first.StoragePartition, second.StoragePartition);
        Assert.Matches("^[0-9a-f]{64}$", first.StoragePartition);
        Assert.DoesNotContain(first.AccountId, first.StoragePartition, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies authenticated Browser clients can import, query, and rediscover durable Localhost data.
    /// </summary>
    /// <returns>A task that completes after the imported table is queried.</returns>
    [Fact]
    public async Task LocalhostImportAndQueryUseOwnerWorkspace()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);
        const string Csv = "Region,Duration\nwest,7\neast,11\nwest,5\n";
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(Csv));

        IReadOnlyList<KustoLocalDatabaseInfo> initialCatalog = await gatewayClient.GetLocalDatabasesAsync();
        KustoLocalTableInfo imported = await gatewayClient.ImportLocalAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "Events", KustoLocalDataFormat.Csv));
        KustoQueryResult result = await gatewayClient.ExecuteLocalAsync(new KustoLocalQueryRequest(
            "Scratch",
            "Events | where Region == 'west' | summarize Total=sum(Duration)"));
        IReadOnlyList<KustoLocalDatabaseInfo> refreshedCatalog = await gatewayClient.GetLocalDatabasesAsync();

        Assert.Equal("Scratch", Assert.Single(initialCatalog).Name);
        Assert.Equal(3, imported.RowCount);
        Assert.Equal("12", Assert.Single(Assert.Single(result.Tables).Rows).Values[0]);
        Assert.Equal("Events", Assert.Single(Assert.Single(refreshedCatalog).Tables).Name);
    }

    /// <summary>
    /// Verifies the Browser gateway joins owner-scoped Localhost data with an ADX leg and removes internal staging.
    /// </summary>
    /// <returns>A task that completes after federated query execution.</returns>
    [Fact]
    public async Task FederatedQueryUsesOwnerWorkspaceAndCleansStaging()
    {
        const string AdxResponse = """
            {
                "Tables": [{
                    "TableName": "PrimaryResult",
                    "Columns": [
                        { "ColumnName": "Key", "ColumnType": "long" },
                        { "ColumnName": "RemoteValue", "ColumnType": "string" }
                    ],
                    "Rows": [[2, "remote-two"]]
                }]
            }
            """;
        using CapturingAdxHandler adxHandler = new(AdxResponse);
        using HttpClient adxClient = new(adxHandler);
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(
            "Key,LocalValue\n1,local-one\n2,local-two\n"));
        await gatewayClient.ImportLocalAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "LocalRows", KustoLocalDataFormat.Csv));
        const string Query = """
            let Remote = cluster("https://remote.kusto.windows.net").database("Telemetry").Events
                | project Key, RemoteValue;
            cluster("localhost").database("Scratch").LocalRows
            | join kind=inner (Remote) on Key
            | project Key, LocalValue, RemoteValue
            """;

        Assert.True(gatewayClient.IsFederatedQuery(Query, "Scratch"));
        KustoQueryResult result = await gatewayClient.ExecuteAsync(Query, "Scratch");
        IReadOnlyList<KustoLocalDatabaseInfo> catalog = await gatewayClient.GetLocalDatabasesAsync();

        Assert.Equal(["2", "local-two", "remote-two"], Assert.Single(Assert.Single(result.Tables).Rows).Values);
        Assert.Equal("LocalRows", Assert.Single(Assert.Single(catalog).Tables).Name);
        Assert.Equal(1, adxHandler.RequestCount);
    }

    /// <summary>
    /// Verifies Browser federation can compare locally extracted CVE strings with a remote projected string set.
    /// </summary>
    /// <returns>A task that completes after owner-scoped membership evaluation.</returns>
    [Fact]
    public async Task FederatedStringMembershipSupportsLocalExtractAll()
    {
        const string AdxResponse = """
            {
                "Tables": [{
                    "TableName": "PrimaryResult",
                    "Columns": [{ "ColumnName": "CVE", "ColumnType": "string" }],
                    "Rows": [["CVE-2024-12345"]]
                }]
            }
            """;
        const string Query = """
            let CVEs = cluster("https://remote.kusto.windows.net").database("Telemetry").Cves
                | project CVE;
            cves_for_edge
            | extend CVEs = extract_all(@"CVE-\d{4}-\d{4,}", Line)
            | mv-expand CVE = CVEs to typeof(string)
            | project CVE
            | where CVE in (CVEs)
            """;
        using CapturingAdxHandler adxHandler = new(AdxResponse);
        using HttpClient adxClient = new(adxHandler);
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(
            "Line\nEdge reports CVE-2024-12345 and CVE-2024-99999\n"));
        await gatewayClient.ImportLocalAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "cves_for_edge", KustoLocalDataFormat.Csv));

        KustoQueryResult result = await gatewayClient.ExecuteAsync(Query, "Scratch");
        IReadOnlyList<KustoLocalDatabaseInfo> catalog = await gatewayClient.GetLocalDatabasesAsync();

        Assert.Equal("CVE-2024-12345", Assert.Single(Assert.Single(result.Tables).Rows).Values[0]);
        Assert.Equal("cves_for_edge", Assert.Single(Assert.Single(catalog).Tables).Name);
        Assert.Equal(1, adxHandler.RequestCount);
    }

    /// <summary>
    /// Verifies the Browser gateway expands typed shards in deterministic order and persists the combined table.
    /// </summary>
    /// <returns>A task that completes after the durable combined result is discovered.</returns>
    [Fact]
    public async Task ShardedQueryCombinesAndPersistsInOwnerWorkspace()
    {
        const string WestResponse = """
            {
                "Tables": [{
                    "TableName": "PrimaryResult",
                    "Columns": [
                        { "ColumnName": "Region", "ColumnType": "string" },
                        { "ColumnName": "Value", "ColumnType": "long" }
                    ],
                    "Rows": [["west", 7]]
                }]
            }
            """;
        const string EastResponse = """
            {
                "Tables": [{
                    "TableName": "PrimaryResult",
                    "Columns": [
                        { "ColumnName": "Region", "ColumnType": "string" },
                        { "ColumnName": "Value", "ColumnType": "long" }
                    ],
                    "Rows": [["east", 11]]
                }]
            }
            """;
        using CapturingAdxHandler adxHandler = new(WestResponse, EastResponse);
        using HttpClient adxClient = new(adxHandler);
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);
        KustoShardedQueryRequest request = new(
            new KustoQueryRequest(
                new Uri("https://remote.kusto.windows.net"),
                "Telemetry",
                "declare query_parameters(region:string); Events | where Region == region"),
            timeDimension: null,
            [new KustoShardDimension("region", "string", ["'west'", "'east'"])],
            maximumConcurrency: 1,
            maximumRetryCount: 0,
            destinationDatabaseName: "Scratch",
            destinationTableName: "ShardRows");

        KustoShardedQueryResult result = await gatewayClient.ExecuteAsync(request);
        IReadOnlyList<KustoLocalDatabaseInfo> catalog = await gatewayClient.GetLocalDatabasesAsync();

        Assert.Equal(2, result.ShardCount);
        Assert.Equal(["west", "east"], result.Result.Tables[0].Rows.Select(row => row.Values[0]));
        Assert.Equal("ShardRows", Assert.Single(Assert.Single(catalog).Tables).Name);
        Assert.Equal(2, adxHandler.RequestCount);
    }

    /// <summary>
    /// Verifies two authenticated identities sharing one durable root cannot observe each other's Localhost tables.
    /// </summary>
    /// <returns>A task that completes after both owner catalogs are inspected.</returns>
    [Fact]
    public async Task LocalhostCatalogIsIsolatedByAuthenticatedOwner()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-WebOwners-{Guid.NewGuid():N}");
        using HttpClient adxClient = new(new CapturingAdxHandler());
        try
        {
            using TestWebApplicationFactory firstFactory = new(
                adxClient,
                localRootPath: rootPath,
                ownerObjectId: "11111111-1111-1111-1111-111111111111");
            using TestWebApplicationFactory secondFactory = new(
                adxClient,
                localRootPath: rootPath,
                ownerObjectId: "33333333-3333-3333-3333-333333333333");
            using HttpClient firstHttp = firstFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true,
            });
            using HttpClient secondHttp = secondFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true,
            });
            using KustoGatewayClient first = new(firstHttp);
            using KustoGatewayClient second = new(secondHttp);
            await using MemoryStream stream = new(Encoding.UTF8.GetBytes("Value\n1\n"));

            await first.ImportLocalAsync(
                stream,
                new KustoLocalImportRequest("Scratch", "PrivateRows", KustoLocalDataFormat.Csv));
            IReadOnlyList<KustoLocalDatabaseInfo> firstCatalog = await first.GetLocalDatabasesAsync();
            IReadOnlyList<KustoLocalDatabaseInfo> secondCatalog = await second.GetLocalDatabasesAsync();

            Assert.Equal("PrivateRows", Assert.Single(Assert.Single(firstCatalog).Tables).Name);
            Assert.Empty(Assert.Single(secondCatalog).Tables);
            await Assert.ThrowsAsync<HttpRequestException>(() => second.ExecuteLocalAsync(
                new KustoLocalQueryRequest("Scratch", "PrivateRows | count")));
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
    /// Verifies recorded investigations persist as owner-scoped Localhost databases and query tables.
    /// </summary>
    /// <returns>A task that completes after two owner stores and catalogs are inspected.</returns>
    [Fact]
    public async Task RecordedInvestigationOperationsAreOwnerScopedAndQueryable()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-WebRecordings-{Guid.NewGuid():N}");
        using HttpClient adxClient = new(new CapturingAdxHandler());
        try
        {
            using TestWebApplicationFactory firstFactory = new(
                adxClient,
                localRootPath: rootPath,
                ownerObjectId: "11111111-1111-1111-1111-111111111111");
            using TestWebApplicationFactory secondFactory = new(
                adxClient,
                localRootPath: rootPath,
                ownerObjectId: "33333333-3333-3333-3333-333333333333");
            using HttpClient firstHttp = firstFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true,
            });
            using HttpClient secondHttp = secondFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true,
            });
            using KustoGatewayClient first = new(firstHttp);
            using KustoGatewayClient second = new(secondHttp);
            KustoRecordingPeriod period = await first.CreateRecordedSessionAsync(
                "Web Investigation",
                DateTimeOffset.UtcNow);
            Guid executionId = await first.BeginRecordedExecutionAsync(new KustoRecordedExecutionStart(
                period.Id,
                Guid.NewGuid(),
                "Local query",
                KustoDataSourceTarget.CreateLocalhost("Scratch"),
                "print Value=42",
                DateTimeOffset.UtcNow,
                [],
                null));
            await first.CompleteRecordedExecutionAsync(
                executionId,
                new KustoRecordedExecutionCompletion(
                    KustoRecordedExecutionStatus.Succeeded,
                    DateTimeOffset.UtcNow,
                    new KustoQueryResult(
                        [new KustoResultTable(
                            "PrimaryResult",
                            [new KustoResultColumn("Value", "long")],
                            [new KustoResultRow(["42"])])],
                        TimeSpan.Zero),
                    null));
            await first.StopRecordedSessionAsync(period.Id, DateTimeOffset.UtcNow);

            IReadOnlyList<KustoLocalDatabaseInfo> firstCatalog = await first.GetLocalDatabasesAsync();
            IReadOnlyList<KustoLocalDatabaseInfo> secondCatalog = await second.GetLocalDatabasesAsync();
            IReadOnlyList<KustoRecordedSessionSummary> firstSessions = await first.GetRecordedSessionsAsync();
            IReadOnlyList<KustoRecordedSessionSummary> secondSessions = await second.GetRecordedSessionsAsync();
            string firstSessionJson = Assert.IsType<string>(
                await first.GetRecordedSessionJsonAsync(period.SessionId));
            KustoRecordedSession firstSession = KustoRecordedSessionPayloadJson.Deserialize(firstSessionJson);

            KustoLocalDatabaseInfo investigation = firstCatalog.Single(database =>
                database.Name == "Web Investigation");
            Assert.Equal("Query_000001", Assert.Single(investigation.Tables).Name);
            Assert.Equal("Web Investigation", Assert.Single(firstSessions).Name);
            Assert.Empty(secondSessions);
            Assert.Equal(Assert.Single(firstSessions).StoredBytes, firstSession.Summary.StoredBytes);
            KustoRecordedExecution recordedExecution = Assert.Single(firstSession.Executions);
            KustoResultRow recordedRow = Assert.Single(Assert.Single(recordedExecution.Result!.Tables).Rows);
            Assert.Equal("42", recordedRow.Values[0]);
            Assert.DoesNotContain(secondCatalog, database => database.Name == "Web Investigation");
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
    /// Verifies Explorer deletion updates recording ownership or rejects an active recording.
    /// </summary>
    /// <param name="deleteDatabase">Whether the investigation database or its captured table is deleted.</param>
    /// <param name="stopRecording">Whether the recording is stopped before deletion.</param>
    /// <returns>A task that completes after owner metadata and restart recovery are checked.</returns>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task ExplorerDeletionPreservesRecordingConsistency(bool deleteDatabase, bool stopRecording)
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-WebRecordingDelete-{Guid.NewGuid():N}");
        DateTimeOffset startedAtUtc = new(2026, 10, 15, 0, 0, 0, TimeSpan.Zero);
        using HttpClient adxClient = new(new CapturingAdxHandler());
        Guid sessionId;
        try
        {
            using (TestWebApplicationFactory factory = new(adxClient, localRootPath: rootPath))
            using (HttpClient httpClient = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true,
            }))
            using (KustoGatewayClient client = new(httpClient))
            {
                KustoRecordingPeriod period = await client.CreateRecordedSessionAsync("Managed investigation", startedAtUtc);
                sessionId = period.SessionId;
                Guid executionId = await client.BeginRecordedExecutionAsync(new KustoRecordedExecutionStart(
                    period.Id,
                    Guid.NewGuid(),
                    "Managed result",
                    KustoDataSourceTarget.CreateLocalhost("Scratch"),
                    "print Value=42",
                    startedAtUtc.AddSeconds(1),
                    [],
                    null));
                await client.CompleteRecordedExecutionAsync(
                    executionId,
                    new KustoRecordedExecutionCompletion(
                        KustoRecordedExecutionStatus.Succeeded,
                        startedAtUtc.AddSeconds(2),
                        new KustoQueryResult(
                            [new KustoResultTable(
                                "PrimaryResult",
                                [new KustoResultColumn("Value", "long")],
                                [new KustoResultRow(["42"])])],
                            TimeSpan.FromSeconds(1)),
                        null));
                if (stopRecording)
                {
                    await client.StopRecordedSessionAsync(period.Id, startedAtUtc.AddSeconds(3));
                }

                Func<Task<IReadOnlyList<KustoLocalDatabaseInfo>>> deleteAsync = deleteDatabase
                    ? () => client.DeleteLocalDatabaseAsync("Managed investigation")
                    : () => client.DeleteLocalTableAsync("Managed investigation", "Query_000001");
                if (!stopRecording)
                {
                    HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(deleteAsync);
                    Assert.Contains("Stop recording", exception.Message, StringComparison.Ordinal);
                    KustoRecordedSession retained = KustoRecordedSessionPayloadJson.Deserialize(
                        Assert.IsType<string>(await client.GetRecordedSessionJsonAsync(sessionId)));
                    Assert.Single(retained.Executions);
                    return;
                }

                await deleteAsync();
                if (deleteDatabase)
                {
                    Assert.Empty(await client.GetRecordedSessionsAsync());
                }
                else
                {
                    KustoRecordedSession remaining = KustoRecordedSessionPayloadJson.Deserialize(
                        Assert.IsType<string>(await client.GetRecordedSessionJsonAsync(sessionId)));
                    Assert.Empty(remaining.Executions);
                }
            }

            using TestWebApplicationFactory reopenedFactory = new(adxClient, localRootPath: rootPath);
            using HttpClient reopenedHttp = reopenedFactory.CreateClient();
            using KustoGatewayClient reopened = new(reopenedHttp);
            if (deleteDatabase)
            {
                Assert.Empty(await reopened.GetRecordedSessionsAsync());
            }
            else
            {
                KustoRecordedSession remaining = KustoRecordedSessionPayloadJson.Deserialize(
                    Assert.IsType<string>(await reopened.GetRecordedSessionJsonAsync(sessionId)));
                Assert.Empty(remaining.Executions);
            }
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
    /// Verifies owner-scoped investigations and visible result tables survive a Web host restart.
    /// </summary>
    /// <returns>A task that completes after the reopened owner workspace is inspected.</returns>
    [Fact]
    public async Task RecordedInvestigationOperationsSurviveWebHostRestart()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-WebRecordingRestart-{Guid.NewGuid():N}");
        using HttpClient adxClient = new(new CapturingAdxHandler());
        Guid sessionId;
        try
        {
            using (TestWebApplicationFactory firstFactory = new(adxClient, localRootPath: rootPath))
            using (HttpClient firstHttp = firstFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true,
            }))
            using (KustoGatewayClient first = new(firstHttp))
            {
                KustoRecordingPeriod period = await first.CreateRecordedSessionAsync(
                    "Restart investigation",
                    DateTimeOffset.UtcNow);
                sessionId = period.SessionId;
                Guid executionId = await first.BeginRecordedExecutionAsync(new KustoRecordedExecutionStart(
                    period.Id,
                    Guid.NewGuid(),
                    "Restart query",
                    KustoDataSourceTarget.CreateLocalhost("Scratch"),
                    "print Value=42",
                    DateTimeOffset.UtcNow,
                    [],
                    null));
                await first.CompleteRecordedExecutionAsync(executionId, CreateRecordedCompletion("42"));
                await first.StopRecordedSessionAsync(period.Id, DateTimeOffset.UtcNow);
            }

            using TestWebApplicationFactory reopenedFactory = new(adxClient, localRootPath: rootPath);
            using HttpClient reopenedHttp = reopenedFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true,
            });
            using KustoGatewayClient reopened = new(reopenedHttp);

            KustoRecordedSession session = KustoRecordedSessionPayloadJson.Deserialize(
                Assert.IsType<string>(await reopened.GetRecordedSessionJsonAsync(sessionId)));
            KustoLocalDatabaseInfo database = (await reopened.GetLocalDatabasesAsync()).Single(
                candidate => candidate.Name == "Restart investigation");

            KustoRecordedExecution execution = Assert.Single(session.Executions);
            KustoResultRow row = Assert.Single(Assert.Single(execution.Result!.Tables).Rows);
            Assert.Equal("42", row.Values[0]);
            Assert.Equal("Query_000001", Assert.Single(database.Tables).Name);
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
    /// Verifies every direct recording mutation preserves annotations, cleanup, and archive-copy behavior.
    /// </summary>
    /// <returns>A task that completes after the imported copy and source are deleted.</returns>
    [Fact]
    public async Task RecordedInvestigationMutationRoutesPreserveFeatures()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-WebRecordingRoutes-{Guid.NewGuid():N}");
        using HttpClient adxClient = new(new CapturingAdxHandler());
        try
        {
            using TestWebApplicationFactory factory = new(adxClient, localRootPath: rootPath);
            using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true,
            });
            using KustoGatewayClient client = new(browserClient);
            KustoRecordingPeriod firstPeriod = await client.CreateRecordedSessionAsync(
                "Recording routes",
                DateTimeOffset.UtcNow);
            Guid firstExecutionId = await client.BeginRecordedExecutionAsync(new KustoRecordedExecutionStart(
                firstPeriod.Id,
                Guid.NewGuid(),
                "Initial query",
                KustoDataSourceTarget.CreateLocalhost("Scratch"),
                "print Value=42",
                DateTimeOffset.UtcNow,
                [],
                null));
            await client.CompleteRecordedExecutionAsync(
                firstExecutionId,
                CreateRecordedCompletion("42"));
            await client.StopRecordedSessionAsync(firstPeriod.Id, DateTimeOffset.UtcNow);

            KustoRecordedValueCoordinate coordinate = new(firstExecutionId, 0, 0, 0);
            KustoRecordedMark mark = await client.AddRecordedMarkAsync(
                firstPeriod.SessionId,
                KustoRecordedMarkKind.Cell,
                coordinate,
                DateTimeOffset.UtcNow);
            IReadOnlyList<KustoRecordedMark> marks = await client.AddRecordedMarksAsync(
                firstPeriod.SessionId,
                KustoRecordedMarkKind.Cell,
                [coordinate],
                DateTimeOffset.UtcNow);
            await client.SetRecordedEndpointAsync(
                firstPeriod.SessionId,
                KustoChainEndpointRole.Start,
                coordinate);
            await client.RenameRecordedExecutionAsync(firstExecutionId, "Renamed query");

            Assert.Equal(mark.Id, Assert.Single(marks).Id);
            Assert.NotEmpty(await client.GetRecordedInterestsAsync(firstPeriod.SessionId));
            KustoRecordedSession annotated = KustoRecordedSessionPayloadJson.Deserialize(
                Assert.IsType<string>(await client.GetRecordedSessionJsonAsync(firstPeriod.SessionId)));
            Assert.Equal("Renamed query", Assert.Single(annotated.Executions).DisplayName);
            Assert.Single(annotated.Marks);
            Assert.Single(annotated.Endpoints);

            KustoRecordingPeriod pausedPeriod = await client.AppendRecordedSessionAsync(
                firstPeriod.SessionId,
                DateTimeOffset.UtcNow);
            Guid discardedExecutionId = await client.BeginRecordedExecutionAsync(new KustoRecordedExecutionStart(
                pausedPeriod.Id,
                Guid.NewGuid(),
                "Discarded query",
                KustoDataSourceTarget.CreateLocalhost("Scratch"),
                "print Value=0",
                DateTimeOffset.UtcNow,
                [],
                null));
            await client.PauseRecordedSessionAsync(
                pausedPeriod.Id,
                DateTimeOffset.UtcNow,
                [discardedExecutionId]);

            KustoRecordingPeriod finalPeriod = await client.AppendRecordedSessionAsync(
                firstPeriod.SessionId,
                DateTimeOffset.UtcNow);
            Guid deletedExecutionId = await client.BeginRecordedExecutionAsync(new KustoRecordedExecutionStart(
                finalPeriod.Id,
                Guid.NewGuid(),
                "Deleted query",
                KustoDataSourceTarget.CreateLocalhost("Scratch"),
                "print Value=84",
                DateTimeOffset.UtcNow,
                [],
                null));
            await client.CompleteRecordedExecutionAsync(
                deletedExecutionId,
                CreateRecordedCompletion("84"));
            await client.StopRecordedSessionAsync(finalPeriod.Id, DateTimeOffset.UtcNow);
            await client.DeleteRecordedExecutionAsync(deletedExecutionId);
            await client.ClearRecordedEndpointAsync(firstPeriod.SessionId, KustoChainEndpointRole.Start);
            await client.RemoveRecordedMarkAsync(mark.Id);

            string sourceJson = Assert.IsType<string>(
                await client.GetRecordedSessionJsonAsync(firstPeriod.SessionId));
            KustoRecordedSession source = KustoRecordedSessionPayloadJson.Deserialize(sourceJson);
            Assert.Equal(firstExecutionId, Assert.Single(source.Executions).Id);
            Assert.Empty(source.Marks);
            Assert.Empty(source.Endpoints);
            KustoRecordedSessionSummary imported = await client.ImportRecordedSessionCopyAsync(sourceJson);

            IReadOnlyList<KustoLocalDatabaseInfo> catalog = await client.GetLocalDatabasesAsync();
            Assert.Equal(2, catalog.Count(database => database.Name.StartsWith("Recording routes", StringComparison.Ordinal)));
            Assert.All(
                catalog.Where(database => database.Name.StartsWith("Recording routes", StringComparison.Ordinal)),
                database => Assert.Equal("Query_000001", Assert.Single(database.Tables).Name));

            await client.DeleteRecordedSessionAsync(imported.Id);
            await client.DeleteRecordedSessionAsync(firstPeriod.SessionId);
            Assert.Empty(await client.GetRecordedSessionsAsync());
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
    /// Verifies authenticated Browser clients can delete Localhost tables and databases from their own workspace.
    /// </summary>
    /// <returns>A task that completes after both durable deletions are observed.</returns>
    [Fact]
    public async Task LocalhostTableAndDatabaseDeletionUpdateOwnerCatalog()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes("Value\n1\n"));
        await gatewayClient.ImportLocalAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "TemporaryRows", KustoLocalDataFormat.Csv));
        await gatewayClient.CreateLocalDatabaseAsync("TemporaryDatabase");

        IReadOnlyList<KustoLocalDatabaseInfo> afterTableDelete = await gatewayClient.DeleteLocalTableAsync(
            "Scratch",
            "TemporaryRows");
        IReadOnlyList<KustoLocalDatabaseInfo> afterDatabaseDelete = await gatewayClient.DeleteLocalDatabaseAsync(
            "TemporaryDatabase");

        Assert.Empty(afterTableDelete.Single(database => database.Name == "Scratch").Tables);
        Assert.DoesNotContain(afterDatabaseDelete, database => database.Name == "TemporaryDatabase");
    }

    /// <summary>
    /// Verifies the portable client and gateway remain aligned beneath a host path prefix.
    /// </summary>
    /// <returns>A task that completes after prefixed and root routes are inspected.</returns>
    [Fact]
    public async Task SessionUsesConfiguredGatewayPrefix()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        using TestWebApplicationFactory factory = new(adxClient, routePrefix: "/oke");
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        browserClient.BaseAddress = new Uri(browserClient.BaseAddress!, "oke/");
        using KustoGatewayClient gatewayClient = new(browserClient);

        KustoGatewaySessionResponse session = await gatewayClient.GetSessionAsync();
        using HttpResponseMessage prefixedResponse = await browserClient.GetAsync(
            KustoGatewayRoutes.Session);
        using HttpResponseMessage rootResponse = await browserClient.GetAsync(
            new Uri("/api/v1/kusto/session", UriKind.Relative));

        Assert.Equal("test@example.com", session.AccountName);
        Assert.Equal(
            "same-origin",
            Assert.Single(prefixedResponse.Headers.GetValues("Cross-Origin-Opener-Policy")));
        Assert.False(rootResponse.Headers.Contains("Cross-Origin-Opener-Policy"));
        Assert.Equal(HttpStatusCode.NotFound, rootResponse.StatusCode);
    }

    /// <summary>
    /// Verifies database and schema discovery traverse the shared management-query gateway.
    /// </summary>
    /// <returns>A task that completes after catalog and schema results are inspected.</returns>
    [Fact]
    public async Task CatalogAndSchemaUseSharedGateway()
    {
        const string CatalogResponse = """
                        {
                            "Tables": [{
                                "TableName": "PrimaryResult",
                                "Columns": [
                                    { "ColumnName": "DatabaseName", "ColumnType": "string" },
                                    { "ColumnName": "PrettyName", "ColumnType": "string" }
                                ],
                                "Rows": [["Telemetry", "Telemetry data"]]
                            }]
                        }
                        """;
        const string SchemaJson = """
                        {
                            "Databases": {
                                "Telemetry": {
                                    "Name": "Telemetry",
                                    "Tables": {
                                        "Events": {
                                            "Name": "Events",
                                            "OrderedColumns": [
                                                { "Name": "Timestamp", "Type": "System.DateTime" }
                                            ]
                                        }
                                    }
                                }
                            }
                        }
                        """;
        string schemaResponse = JsonSerializer.Serialize(new
        {
            Tables = new[]
            {
                new
                {
                    TableName = "PrimaryResult",
                    Columns = new[] { new { ColumnName = "Schema", ColumnType = "string" } },
                    Rows = new[] { new[] { SchemaJson } },
                },
            },
        });
        const string FunctionsResponse = """
                        {
                            "Tables": [{
                                "TableName": "PrimaryResult",
                                "Columns": [
                                    { "ColumnName": "Name", "ColumnType": "string" },
                                    { "ColumnName": "Parameters", "ColumnType": "string" },
                                    { "ColumnName": "Body", "ColumnType": "string" },
                                    { "ColumnName": "Folder", "ColumnType": "string" },
                                    { "ColumnName": "DocString", "ColumnType": "string" }
                                ],
                                "Rows": [["RecentEvents", "()", "{ Events }", "Samples", "Recent events"]]
                            }]
                        }
                        """;
        using CapturingAdxHandler adxHandler = new(
            CatalogResponse,
            schemaResponse,
            FunctionsResponse);
        using HttpClient adxClient = new(adxHandler);
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);
        Uri clusterUri = new("https://help.kusto.windows.net");

        IReadOnlyList<KustoDatabaseInfo> databases = await gatewayClient.GetDatabasesAsync(clusterUri);
        KustoDatabaseSchema schema = await gatewayClient.GetDatabaseSchemaAsync(clusterUri, "Telemetry");

        Assert.Equal("Telemetry data", Assert.Single(databases).DisplayName);
        KustoTableSchema table = Assert.Single(schema.Tables);
        Assert.Equal("Events", table.Name);
        Assert.Equal(KustoScalarType.DateTime, Assert.Single(table.Columns).Type);
        Assert.Equal("RecentEvents()", Assert.Single(schema.Functions).Signature);
        Assert.Equal(3, adxHandler.RequestCount);
    }

    /// <summary>
    /// Verifies the portable client reaches the shared Kusto engine through the protected Web gateway.
    /// </summary>
    /// <returns>A task that completes after the returned query result is inspected.</returns>
    [Fact]
    public async Task ExecuteAsyncUsesAuthenticatedAntiforgeryProtectedGateway()
    {
        const string AdxResponse = """
            {
              "Tables": [{
                "TableName": "PrimaryResult",
                "Columns": [{ "ColumnName": "Value", "ColumnType": "long" }],
                "Rows": [[42]]
              }]
            }
            """;
        using CapturingAdxHandler adxHandler = new(AdxResponse);
        using HttpClient adxClient = new(adxHandler);
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);

        KustoQueryResult result = await gatewayClient.ExecuteAsync(new KustoQueryRequest(
            new Uri("https://help.kusto.windows.net"),
            "Samples",
            "print Value=42"));

        Assert.Equal("42", Assert.Single(Assert.Single(result.Tables).Rows).Values[0]);
        Assert.Equal(new Uri("https://help.kusto.windows.net/v1/rest/query"), adxHandler.RequestUri);
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "server-only-token"), adxHandler.Authorization);
        Assert.DoesNotContain(
            "server-only-token",
            JsonSerializer.Serialize(
                KustoGatewayMapper.ToGatewayQueryResponse(result),
                KustoGatewayJsonContext.Default.KustoGatewayQueryResponse),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies non-finite ADX visualization bounds do not break the gateway JSON response.
    /// </summary>
    /// <returns>A task that completes after the chart result is returned.</returns>
    [Fact]
    public async Task ExecuteAsyncOmitsNonFiniteVisualizationBounds()
    {
        const string AdxResponse = """
                        {
                            "Tables": [
                                {
                                    "TableName": "PrimaryResult",
                                    "Columns": [
                                        { "ColumnName": "State", "ColumnType": "string" },
                                        { "ColumnName": "Events", "ColumnType": "long" }
                                    ],
                                    "Rows": [["TEXAS", 42]]
                                },
                                {
                                    "TableName": "@ExtendedProperties",
                                    "Columns": [
                                        { "ColumnName": "TableId", "ColumnType": "int" },
                                        { "ColumnName": "Key", "ColumnType": "string" },
                                        { "ColumnName": "Value", "ColumnType": "string" }
                                    ],
                                    "Rows": [[0, "Visualization", "{\"Visualization\":\"columnchart\",\"Title\":\"Top states\",\"YMin\":\"NaN\",\"YMax\":\"Infinity\"}"]]
                                }
                            ]
                        }
                        """;
        const string Query = """
                        StormEvents
                        | where StartTime > ago(7d)
                        | summarize Events = count() by State
                        | top 10 by Events
                        | render columnchart with (title = "Top states")
                        """;
        using CapturingAdxHandler adxHandler = new(AdxResponse);
        using HttpClient adxClient = new(adxHandler);
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);
        KustoQueryRequest request = new(
                new Uri("https://help.kusto.windows.net"),
                "Samples",
                Query);

        KustoQueryResult result = await gatewayClient.ExecuteAsync(request);

        Assert.Equal("42", Assert.Single(Assert.Single(result.Tables).Rows).Values[1]);
        Assert.NotNull(result.Visualization);
        Assert.Equal(KustoVisualizationKind.ColumnChart, result.Visualization.Kind);
        Assert.Equal("Top states", result.Visualization.Title);
        Assert.Null(result.Visualization.YMinimum);
        Assert.Null(result.Visualization.YMaximum);
    }

    /// <summary>
    /// Verifies Browser management commands reach the shared management endpoint through the protected gateway.
    /// </summary>
    /// <returns>A task that completes after the returned command result is inspected.</returns>
    [Fact]
    public async Task ExecuteAsyncRoutesManagementCommandThroughProtectedGateway()
    {
        const string AdxResponse = """
            {
              "Tables": [{
                "TableName": "PrimaryResult",
                "Columns": [{ "ColumnName": "TableName", "ColumnType": "string" }],
                "Rows": [["SyntheticEvents"]]
              }]
            }
            """;
        using CapturingAdxHandler adxHandler = new(AdxResponse);
        using HttpClient adxClient = new(adxHandler);
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);

        KustoQueryResult result = await gatewayClient.ExecuteAsync(new KustoQueryRequest(
            new Uri("https://help.kusto.windows.net"),
            "Samples",
            ".show tables"));

        Assert.Equal("SyntheticEvents", Assert.Single(Assert.Single(result.Tables).Rows).Values[0]);
        Assert.Equal(new Uri("https://help.kusto.windows.net/v1/rest/mgmt"), adxHandler.RequestUri);
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "server-only-token"), adxHandler.Authorization);
    }

    /// <summary>
    /// Verifies graph rows stream through the protected gateway in bounded batches.
    /// </summary>
    /// <returns>A task that completes after graph tables and their summary are inspected.</returns>
    [Fact]
    public async Task ExecuteGraphAsyncStreamsAuthenticatedGraphBatches()
    {
        const string AdxResponse = """
            {
              "Tables": [
                {
                  "TableName": "__oke_graph_export_nodes",
                  "Columns": [
                    { "ColumnName": "__oke_graph_export_node_hash", "ColumnType": "long" },
                    { "ColumnName": "id", "ColumnType": "string" }
                  ],
                  "Rows": [[1, "alice"], [2, "server-1"]]
                },
                {
                  "TableName": "__oke_graph_export_edges",
                  "Columns": [
                    { "ColumnName": "__oke_graph_export_source_hash", "ColumnType": "long" },
                    { "ColumnName": "__oke_graph_export_target_hash", "ColumnType": "long" },
                    { "ColumnName": "relationship", "ColumnType": "string" }
                  ],
                  "Rows": [[1, 2, "AuthenticatedTo"]]
                }
              ]
            }
            """;
        using CapturingAdxHandler adxHandler = new(AdxResponse);
        using HttpClient adxClient = new(adxHandler);
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);
        const string QueryText = "graph(\"SecurityGraph\")";
        KustoGraphQueryPlan plan = new KustoLanguageService()
            .GetGraphQueryPlanAtPosition(QueryText, QueryText.Length)!;
        CollectingGraphSink sink = new();

        KustoGraphExportSummary summary = await gatewayClient.ExecuteGraphAsync(
            new KustoQueryRequest(
                new Uri("https://help.kusto.windows.net"),
                "Samples",
                QueryText),
            plan,
            sink);

        Assert.Equal(2, summary.NodeCount);
        Assert.Equal(1, summary.EdgeCount);
        Assert.Equal(["alice", "server-1"], sink.NodeRows.Select(row => row[1]));
        Assert.Equal("AuthenticatedTo", Assert.Single(sink.EdgeRows)[2]);
        Assert.True(sink.NodesCompleted);
        Assert.True(sink.EdgesCompleted);
        Assert.Equal(new Uri("https://help.kusto.windows.net/v1/rest/query"), adxHandler.RequestUri);
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "server-only-token"), adxHandler.Authorization);
    }

    /// <summary>
    /// Verifies Copilot model discovery and bounded turns traverse the authenticated gateway.
    /// </summary>
    /// <returns>A task that completes after the provider receives the mapped request.</returns>
    [Fact]
    public async Task CopilotUsesAuthenticatedAntiforgeryProtectedGateway()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        StubWebCopilotService copilotService = new();
        using TestWebApplicationFactory factory = new(adxClient, copilotService);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);
        KustoGatewayCopilotModelsResponse models = await gatewayClient.GetCopilotModelsAsync();
        GraphSnapshot localSnapshot = new(Guid.NewGuid(), Guid.NewGuid());
        KustoCopilotContext context = new(
            Guid.NewGuid(),
            KustoCopilotScopeKind.Graph,
            "Investigation",
            "MATCH (n) RETURN n",
            "2 nodes",
            "User, Host",
            string.Empty,
            localSnapshot);
        KustoGatewayCopilotTurn history = new()
        {
            UserPrompt = "Earlier bounded prompt",
            AssistantResponse = "{\"message\":\"Earlier answer\",\"query\":null,\"cypher\":null}",
        };

        KustoCopilotReply reply = await gatewayClient.SendCopilotAsync(
            context,
            "Find a route",
            "synthetic-deployment",
            "Consented graph snapshot",
            [history]);

        Assert.Equal(KustoAIProviderKind.AzureOpenAI, (KustoAIProviderKind)models.ProviderKind);
        Assert.Equal("synthetic-deployment", Assert.Single(models.Models).Id);
        Assert.Equal("Synthetic answer", reply.Message);
        Assert.Equal("MATCH (n) RETURN n", reply.ProposedCypher);
        Assert.Equal("Consented graph snapshot", copilotService.Context!.SharedDataText);
        Assert.Null(copilotService.Context.GraphSnapshot);
        Assert.Equal("Earlier bounded prompt", Assert.Single(copilotService.History!).UserPrompt);
    }

    /// <summary>
    /// Verifies an unconfigured Web host reports Copilot as unavailable without contacting Azure.
    /// </summary>
    /// <returns>A task that completes after model discovery is rejected.</returns>
    [Fact]
    public async Task CopilotModelsReportSafeConfigurationError()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        using KustoGatewayClient gatewayClient = new(browserClient);

        HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => gatewayClient.GetCopilotModelsAsync());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, exception.StatusCode);
        Assert.Contains("Copilot:AzureOpenAIEndpoint", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("DefaultAzureCredential", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies Copilot POSTs without the session antiforgery token never reach the provider.
    /// </summary>
    /// <returns>A task that completes after the gateway rejects the request.</returns>
    [Fact]
    public async Task CopilotWithoutAntiforgeryTokenIsRejected()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        StubWebCopilotService copilotService = new();
        using TestWebApplicationFactory factory = new(adxClient, copilotService);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        KustoGatewayCopilotRequest request = new()
        {
            DocumentTitle = "Query 1",
            ModelId = "synthetic-deployment",
            OperationId = Guid.NewGuid(),
            QueryText = "print Value=42",
            Request = "Explain this query",
            ScopeKind = (int)KustoCopilotScopeKind.Query,
            Version = KustoGatewayRoutes.Version,
        };
        using JsonContent content = JsonContent.Create(
            request,
            KustoGatewayJsonContext.Default.KustoGatewayCopilotRequest);

        using HttpResponseMessage response = await browserClient.PostAsync(
            KustoGatewayRoutes.Copilot,
            content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(copilotService.Context);
    }

    /// <summary>
    /// Verifies the gateway mapper rejects browser-local history beyond its explicit turn bound.
    /// </summary>
    [Fact]
    public void CopilotRejectsUnboundedHistory()
    {
        KustoGatewayCopilotTurn[] history = Enumerable
            .Range(0, KustoGatewayRoutes.MaximumCopilotHistoryTurnCount + 1)
            .Select(index => new KustoGatewayCopilotTurn
            {
                AssistantResponse = $"Answer {index}",
                UserPrompt = $"Prompt {index}",
            })
            .ToArray();
        KustoGatewayCopilotRequest request = new()
        {
            DocumentTitle = "Query 1",
            History = history,
            ModelId = "synthetic-deployment",
            OperationId = Guid.NewGuid(),
            QueryText = "print Value=42",
            Request = "Explain this query",
            ScopeKind = (int)KustoCopilotScopeKind.Query,
            Version = KustoGatewayRoutes.Version,
        };

        InvalidDataException exception = Assert.Throws<InvalidDataException>(
            () => KustoGatewayMapper.ToDomainCopilotContext(request));

        Assert.Contains("history exceeds", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies query POSTs without the session antiforgery token are rejected.
    /// </summary>
    /// <returns>A task that completes after the gateway response is inspected.</returns>
    [Fact]
    public async Task QueryWithoutAntiforgeryTokenIsRejected()
    {
        using CapturingAdxHandler adxHandler = new("{}");
        using HttpClient adxClient = new(adxHandler);
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        KustoGatewayContracts.KustoGatewayQueryRequest request = KustoGatewayMapper.ToGatewayRequest(
            Guid.NewGuid(),
            new KustoQueryRequest(
                new Uri("https://help.kusto.windows.net"),
                "Samples",
                "print Value=42"));
        using JsonContent content = JsonContent.Create(
            request,
            KustoGatewayJsonContext.Default.KustoGatewayQueryRequest);

        using HttpResponseMessage response = await browserClient.PostAsync(
            KustoGatewayRoutes.Query,
            content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(adxHandler.RequestUri);
    }

    /// <summary>
    /// Verifies recording requests without the session antiforgery token are rejected before store access.
    /// </summary>
    /// <returns>A task that completes after the gateway response is inspected.</returns>
    [Fact]
    public async Task RecordingWithoutAntiforgeryTokenIsRejected()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browserClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
        KustoGatewayRecordingRequest request = new()
        {
            OperationId = Guid.NewGuid(),
            OperationKind = KustoGatewayRecordingOperationKind.GetSessions,
            Version = KustoGatewayRoutes.Version,
        };
        using JsonContent content = JsonContent.Create(
            request,
            KustoGatewayJsonContext.Default.KustoGatewayRecordingRequest);

        using HttpResponseMessage response = await browserClient.PostAsync(
            KustoGatewayRoutes.RecordingCatalog,
            content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static KustoRecordedExecutionCompletion CreateRecordedCompletion(string value)
    {
        return new KustoRecordedExecutionCompletion(
            KustoRecordedExecutionStatus.Succeeded,
            DateTimeOffset.UtcNow,
            new KustoQueryResult(
                [new KustoResultTable(
                    "PrimaryResult",
                    [new KustoResultColumn("Value", "long")],
                    [new KustoResultRow([value])])],
                TimeSpan.Zero),
            null);
    }

    private sealed class CapturingAdxHandler : HttpMessageHandler
    {
        private readonly Queue<string> responses;

        internal CapturingAdxHandler(params string[] responses)
        {
            this.responses = new Queue<string>(responses);
        }

        internal AuthenticationHeaderValue? Authorization { get; private set; }

        internal Uri? RequestUri { get; private set; }

        internal int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Authorization = request.Headers.Authorization;
            RequestUri = request.RequestUri;
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responses.Dequeue(), Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class CollectingGraphSink : IKustoGraphExportSink
    {
        internal List<IReadOnlyList<string>> EdgeRows { get; } = [];

        internal bool EdgesCompleted { get; private set; }

        internal List<IReadOnlyList<string>> NodeRows { get; } = [];

        internal bool NodesCompleted { get; private set; }

        public ValueTask WriteBatchAsync(
            KustoGraphExportBatch batch,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<IReadOnlyList<string>> rows = batch.Kind == KustoGraphExportTableKind.Nodes
                ? NodeRows
                : EdgeRows;
            rows.AddRange(batch.Rows);

            if (batch.EndsTable && batch.Kind == KustoGraphExportTableKind.Nodes)
            {
                NodesCompleted = true;
            }
            else if (batch.EndsTable)
            {
                EdgesCompleted = true;
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class StaticTokenProvider : IKustoAccessTokenProvider
    {
        public Task<string> GetAccessTokenAsync(
            Uri clusterUri,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult("server-only-token");
        }
    }

    private sealed class StubWebCopilotService : IWebCopilotService
    {
        internal KustoCopilotContext? Context { get; private set; }

        internal IReadOnlyList<KustoGatewayCopilotTurn>? History { get; private set; }

        public KustoCopilotModel GetModel()
        {
            return new KustoCopilotModel("synthetic-deployment", "Synthetic deployment");
        }

        public Task<KustoCopilotReply> SendAsync(
            KustoCopilotContext context,
            string request,
            string modelId,
            IReadOnlyList<KustoGatewayCopilotTurn> history,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal("Find a route", request);
            Assert.Equal("synthetic-deployment", modelId);
            Context = context;
            History = history;
            return Task.FromResult(new KustoCopilotReply(
                "Synthetic answer",
                null,
                "MATCH (n) RETURN n"));
        }
    }

    private sealed class TestAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        internal const string SchemeName = "Test";

        public TestAuthenticationHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            Claim[] claims =
            [
                new Claim("oid", Options.ClaimsIssuer ?? "11111111-1111-1111-1111-111111111111"),
                new Claim("tid", "22222222-2222-2222-2222-222222222222"),
                new Claim("name", "Test User"),
                new Claim("preferred_username", "test@example.com"),
            ];
            ClaimsIdentity identity = new(claims, SchemeName);
            ClaimsPrincipal principal = new(identity);
            AuthenticationTicket ticket = new(principal, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private sealed class TestWebApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly HttpClient adxClient;
        private readonly IWebCopilotService? copilotService;
        private readonly string localRootPath;
        private readonly string ownerObjectId;
        private readonly bool ownsLocalRoot;
        private readonly string routePrefix;

        internal TestWebApplicationFactory(
            HttpClient adxClient,
            IWebCopilotService? copilotService = null,
            string routePrefix = "/",
            string? localRootPath = null,
            string ownerObjectId = "11111111-1111-1111-1111-111111111111")
        {
            this.adxClient = adxClient;
            this.copilotService = copilotService;
            this.routePrefix = routePrefix;
            this.localRootPath = localRootPath ?? Path.Combine(
                Path.GetTempPath(),
                $"OpenKustoExplorer-WebLocal-{Guid.NewGuid():N}");
            ownsLocalRoot = localRootPath is null;
            this.ownerObjectId = ownerObjectId;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Web:BasePath", routePrefix);
            builder.UseSetting("OpenKustoExplorer:LocalRoot", localRootPath);
            builder.UseSetting("TestAuthentication:ObjectId", ownerObjectId);
            builder.ConfigureTestServices(services =>
            {
                services
                    .AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = TestAuthenticationHandler.SchemeName;
                        options.DefaultChallengeScheme = TestAuthenticationHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                        TestAuthenticationHandler.SchemeName,
                        options => options.ClaimsIssuer = ownerObjectId);
                services.RemoveAll<KustoExecutionService>();
                services.AddScoped(_ => new KustoExecutionService(
                    adxClient,
                    new StaticTokenProvider(),
                    new HttpsKustoEndpointPolicy()));
                if (copilotService is not null)
                {
                    services.RemoveAll<IWebCopilotService>();
                    services.AddSingleton(copilotService);
                }
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && ownsLocalRoot && Directory.Exists(localRootPath))
            {
                Directory.Delete(localRootPath, true);
            }
        }
    }

    private sealed class FederatedWebApplicationFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("WebAuthentication:Mode", "FederatedManagedIdentity");
            builder.UseSetting("AzureAd:TenantId", "22222222-2222-2222-2222-222222222222");
            builder.UseSetting("AzureAd:ClientId", "33333333-3333-3333-3333-333333333333");
            builder.UseSetting(
                "AzureAd:ClientCredentials:0:SourceType",
                "SignedAssertionFromManagedIdentity");
            builder.UseSetting(
                "AzureAd:ClientCredentials:0:ManagedIdentityClientId",
                "44444444-4444-4444-4444-444444444444");
            builder.UseSetting(
                "AzureAd:ClientCredentials:0:TokenExchangeUrl",
                "api://AzureADTokenExchange/.default");
        }
    }
}
