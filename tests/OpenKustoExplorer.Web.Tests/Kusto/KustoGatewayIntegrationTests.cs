using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AGUI.Abstractions;
using AGUI.Client;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenKustoExplorer.Application.Agents;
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
using OpenKustoExplorer.Portable.Assistance;
using OpenKustoExplorer.Portable.Sessions;
using OpenKustoExplorer.Web.Assistance;
using OpenKustoExplorer.Web.Hosting.Agents;
using static OpenKustoExplorer.Kusto.Gateway.V1.KustoGatewayContracts;

namespace OpenKustoExplorer.Web.Tests.Kusto;

/// <summary>
/// Verifies the authenticated same-origin Kusto gateway.
/// </summary>
public sealed class KustoGatewayIntegrationTests
{
    /// <summary>Verifies optional chart-only proposals survive the trimming-safe browser wire contract.</summary>
    [Fact]
    public void CopilotChartProposalRoundTripsThroughGatewayJson()
    {
        KustoCopilotReply reply = new(
            "Slice events by service.",
            null,
            null,
            new KustoVisualization(KustoVisualizationKind.TimePivot, xColumn: "StartTime", seriesColumns: ["Service"], title: "Events"));
        KustoGatewayCopilotResponse wire = KustoGatewayMapper.ToGatewayCopilotResponse(reply);

        string json = JsonSerializer.Serialize(wire, KustoGatewayJsonContext.Default.KustoGatewayCopilotResponse);
        KustoGatewayCopilotResponse restored = Assert.IsType<KustoGatewayCopilotResponse>(JsonSerializer.Deserialize(json, KustoGatewayJsonContext.Default.KustoGatewayCopilotResponse));
        KustoCopilotReply mapped = KustoGatewayMapper.ToDomainCopilotReply(restored);

        Assert.Null(mapped.ProposedQuery);
        Assert.Null(mapped.ProposedCypher);
        Assert.NotNull(mapped.ProposedVisualization);
        Assert.Equal(KustoVisualizationKind.TimePivot, mapped.ProposedVisualization.Kind);
        Assert.Equal("StartTime", mapped.ProposedVisualization.XColumn);
        Assert.Equal(["Service"], mapped.ProposedVisualization.SeriesColumns);
        Assert.Equal("Events", mapped.ProposedVisualization.Title);
        KustoCopilotReply legacy = KustoGatewayMapper.ToDomainCopilotReply(new KustoGatewayCopilotResponse { Version = KustoGatewayRoutes.Version, Message = "Legacy reply" });
        Assert.Null(legacy.ProposedVisualization);
    }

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
                        [
                            new KustoResultTable(
                            "PrimaryResult",
                            [new KustoResultColumn("Value", "long")],
                            [new KustoResultRow(["42"])]),
                        ],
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
                            [
                                new KustoResultTable(
                                "PrimaryResult",
                                [new KustoResultColumn("Value", "long")],
                                [new KustoResultRow(["42"])]),
                            ],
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

    /// <summary>
    /// Verifies Agent requests retain the gateway's independent antiforgery requirement.
    /// </summary>
    /// <returns>A task that completes after the unapproved request is rejected.</returns>
    [Fact]
    public async Task AgentRunRequiresAntiforgeryBeforeProviderAccess()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        StubAgentProvider provider = new();
        using TestWebApplicationFactory factory = new(adxClient, provider);
        using HttpClient browser = factory.CreateClient();
        using ByteArrayContent content = new(KustoAgentRunJson.WriteRequest(CreateAgentRequest()));

        using HttpResponseMessage response = await browser.PostAsync("/api/v1/agent/run", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, provider.ClientRequests);
    }

    /// <summary>Verifies malformed authenticated Agent bodies are rejected before provider access without exposing framework errors.</summary>
    /// <param name="action">The fixed gateway action.</param>
    /// <param name="body">The malformed or unsupported request data.</param>
    /// <returns>A task that completes after the bounded bad-request response.</returns>
    [Theory]
    [InlineData("run", "{}")]
    [InlineData("run", "[]")]
    [InlineData("approval", "{}")]
    [InlineData("approval", "{\"approved\":\"yes\"}")]
    [InlineData("context", "{}")]
    [InlineData("context", "{\"result\":{}}")]
    [InlineData("extensions/import", "{}")]
    [InlineData("extensions/unknown", "{\"id\":\"missing\",\"hash\":\"\"}")]
    [InlineData("extensions/catalog", "{\"owner\":\"forged\"}")]
    [InlineData("history/load", "{}")]
    [InlineData("history/load", "{\"runId\":\"not-a-guid\"}")]
    [InlineData("history/catalog", "{\"owner\":\"forged\"}")]
    [InlineData("history/unknown", "{\"runId\":\"00000000-0000-0000-0000-000000000001\"}")]
    public async Task MalformedAgentActionsReturnBoundedBadRequests(string action, string body)
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        StubAgentProvider provider = new();
        using TestWebApplicationFactory factory = new(adxClient, provider);
        using HttpClient browser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using KustoGatewayClient gateway = new(browser);
        KustoGatewaySessionResponse session = await gateway.GetSessionAsync();
        browser.DefaultRequestHeaders.Add(KustoGatewayRoutes.AntiforgeryHeaderName, session.AntiforgeryToken);
        string path = action is "approval" or "context" ? $"/api/v1/agent/{Guid.NewGuid()}/{action}/{Guid.NewGuid()}" : "/api/v1/agent/" + action;
        using StringContent content = new(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await browser.PostAsync(path, content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string error = await response.Content.ReadAsStringAsync();
        Assert.NotEmpty(error);
        Assert.DoesNotContain("Exception", error, StringComparison.Ordinal);
        Assert.Equal(0, provider.ClientRequests);
    }

    /// <summary>Verifies a browser cannot choose a provider that is not owned by the Web host.</summary>
    /// <returns>A task that completes after provider substitution is rejected.</returns>
    [Fact]
    public async Task AgentProviderIsPinnedByTheWebHost()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        StubAgentProvider provider = new();
        using TestWebApplicationFactory factory = new(adxClient, provider);
        using HttpClient browser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using KustoGatewayClient gateway = new(browser);
        KustoAgentRunRequest original = CreateAgentRequest();
        KustoAgentRunRequest changed = new(original.Goal, original.Grant, KustoAIProviderKind.OpenAI, original.Model);

        await Assert.ThrowsAsync<HttpRequestException>(() => gateway.StartAgentRunAsync(KustoAgentRunJson.WriteRequest(changed)));

        Assert.Equal(0, provider.ClientRequests);
    }

    /// <summary>
    /// Verifies authenticated Agent results use standard protocol events without browser credentials.
    /// </summary>
    /// <returns>A task that completes after the run result is decoded.</returns>
    [Fact]
    public async Task AgentRunStreamsAReviewedOwnerScopedResult()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        StubAgentProvider provider = new();
        using TestWebApplicationFactory factory = new(adxClient, provider);
        using HttpClient browser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using KustoGatewayClient gateway = new(browser);
        KustoGatewaySessionResponse session = await gateway.GetSessionAsync();
        browser.DefaultRequestHeaders.Add(KustoGatewayRoutes.AntiforgeryHeaderName, session.AntiforgeryToken);
        KustoAgentRunRequest request = CreateAgentRequest();
        using ByteArrayContent content = new(KustoAgentRunJson.WriteRequest(request));
        using HttpResponseMessage response = await browser.PostAsync("/api/v1/agent/run", content);
        response.EnsureSuccessStatusCode();
        KustoAgentRunResult? result = null;

        await foreach (BaseEvent item in response.ReadAGUIEventStreamAsync())
        {
            if (item is CustomEvent { Name: "oke.result", Value: JsonElement completed })
            {
                result = KustoAgentRunJson.ReadResult(Encoding.UTF8.GetBytes(completed.GetRawText()));
            }
        }

        Assert.NotNull(result);
        Assert.Equal(request.RunId, result.RunId);
        Assert.True(result.IsPartial);
        Assert.Contains("Reviewed synthetic", result.Report, StringComparison.Ordinal);
        Assert.True(provider.ClientRequests >= 2);
    }

    /// <summary>Verifies Browser authoring returns a first-class completed query without time, result-sharing or execution approval.</summary>
    /// <returns>A task that completes after the authenticated stream returns the exact draft.</returns>
    [Fact]
    public async Task AgentAuthoringStreamsACompletedDraftWithoutExecutionOrTimeApproval()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        StubAgentProvider provider = new() { QueryAuthoring = true };
        using TestWebApplicationFactory factory = new(adxClient, provider);
        using HttpClient browser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using KustoGatewayClient gateway = new(browser);
        await gateway.CreateLocalDatabaseAsync("AgentAuthoring");
        KustoAgentRunGrant grant = new([KustoDataSourceTarget.CreateLocalhost("AgentAuthoring")], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), timeWindowApproved: false);
        KustoAgentRunRequest request = new("Write a query, without executing it.", grant, KustoAIProviderKind.AzureOpenAI, "synthetic-deployment");
        using HttpResponseMessage response = await gateway.StartAgentRunAsync(KustoAgentRunJson.WriteRequest(request));
        KustoAgentRunResult? result = null;
        await foreach (BaseEvent item in response.ReadAGUIEventStreamAsync())
        {
            if (item is CustomEvent { Name: "oke.result", Value: JsonElement completed })
            {
                result = KustoAgentRunJson.ReadResult(Encoding.UTF8.GetBytes(completed.GetRawText()));
            }

            if (item is CustomEvent { Name: "oke.activity", Value: JsonElement activity })
            {
                Assert.False(activity.GetProperty("phase").GetString() is "Query" or "Approval" or "Review" or "Context");
            }
        }

        Assert.NotNull(result);
        Assert.False(result.IsPartial, result.Report);
        Assert.Empty(result.Evidence);
        Assert.Equal("print Answer=42", Assert.Single(result.Queries).QueryText);
        Assert.Equal(grant.Targets[0], result.Queries[0].Target);
        Assert.NotNull(Assert.Single(result.Tasks).ArtifactId);
    }

    /// <summary>
    /// Verifies random or stale action identifiers cannot authorize a run.
    /// </summary>
    /// <returns>A task that completes after a forged approval is rejected.</returns>
    [Fact]
    public async Task AgentApprovalMustMatchAnOutstandingOwnerAction()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using KustoGatewayClient gateway = new(browser);
        KustoGatewaySessionResponse session = await gateway.GetSessionAsync();
        browser.DefaultRequestHeaders.Add(KustoGatewayRoutes.AntiforgeryHeaderName, session.AntiforgeryToken);
        using StringContent content = new("{\"approved\":true}", Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await browser.PostAsync($"/api/v1/agent/{Guid.NewGuid()}/approval/{Guid.NewGuid()}", content);

        Assert.True(response.StatusCode == HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Verifies standard frontend events resume only after one matching owner's bounded reply.</summary>
    /// <returns>A task that completes after forged and duplicate replies are rejected.</returns>
    [Fact]
    public async Task AgentContextRequiresTheExactOwnerRunAndOneUseAction()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        StubAgentProvider provider = new() { RequestContext = true };
        using TestWebApplicationFactory factory = new(adxClient, provider);
        using HttpClient browser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using KustoGatewayClient gateway = new(browser);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        KustoAgentRunRequest original = CreateAgentRequest();
        KustoAgentRunRequest request = new(original.Goal, original.Grant, original.ProviderKind, original.Model, clientCapabilities: ["workspace.search"]);
        using HttpResponseMessage response = await gateway.StartAgentRunAsync(KustoAgentRunJson.WriteRequest(request), timeout.Token);
        Guid actionId = Guid.Empty;
        bool resultReceived = false;
        await foreach (BaseEvent item in response.ReadAGUIEventStreamAsync(timeout.Token))
        {
            if (item is ToolCallArgsEvent arguments)
            {
                using JsonDocument values = JsonDocument.Parse(arguments.Delta);
                Assert.Equal("workspace.search", values.RootElement.GetProperty("action").GetString());
                Assert.Equal(request.RunId, values.RootElement.GetProperty("runId").GetGuid());
                actionId = values.RootElement.GetProperty("actionId").GetGuid();
            }

            if (item is ToolCallEndEvent)
            {
                Assert.NotEqual(Guid.Empty, actionId);
                await Assert.ThrowsAsync<HttpRequestException>(() => gateway.RespondAgentContextAsync(Guid.NewGuid(), actionId, "forged", timeout.Token));
                using HttpClient otherBrowser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
                otherBrowser.DefaultRequestHeaders.Add("X-OKE-Test-Owner", "33333333-3333-3333-3333-333333333333");
                using KustoGatewayClient otherOwner = new(otherBrowser);
                await Assert.ThrowsAsync<HttpRequestException>(() => otherOwner.RespondAgentContextAsync(request.RunId, actionId, "cross-owner", timeout.Token));
                await gateway.RespondAgentContextAsync(request.RunId, actionId, "[{\"tabId\":\"captured\"}]", timeout.Token);
                await Assert.ThrowsAsync<HttpRequestException>(() => gateway.RespondAgentContextAsync(request.RunId, actionId, "replay", timeout.Token));
            }

            resultReceived |= item is CustomEvent { Name: "oke.result" };
        }

        Assert.True(resultReceived);
        Assert.Contains("captured", provider.ContextResult, StringComparison.Ordinal);
    }

    /// <summary>Verifies owner-scoped extension management and reviewed selection are isolated from other accounts.</summary>
    /// <returns>A task that completes after import/review/enablement and cross-owner denial.</returns>
    [Fact]
    public async Task AgentExtensionsRemainOwnerScopedAndRequireSeparateReview()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        StubAgentProvider provider = new();
        using TestWebApplicationFactory factory = new(adxClient, provider);
        using HttpClient browser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using KustoGatewayClient gateway = new(browser);
        KustoAgentSkillPackage package = new("inspect-payload", new Dictionary<string, string>
        {
            ["SKILL.md"] = "---\nname: inspect-payload\ndescription: Inspect retained JSON cells.\n---\nRead only approved full retained cells.\n",
        });
        string definition = KustoAgentExtensionJson.WriteSkill(package);

        await gateway.ManageAgentExtensionsAsync("import", ExtensionArguments(kind: "skill", definition: definition));
        KustoAgentExtensionInfo entry = Assert.Single(KustoAgentExtensionJson.ReadCatalog(await gateway.ManageAgentExtensionsAsync("catalog", "{}"u8.ToArray())));
        Assert.False(entry.IsEnabled);
        await Assert.ThrowsAsync<HttpRequestException>(() => gateway.ManageAgentExtensionsAsync("enable", ExtensionArguments(entry.Id, entry.ContentHash, true)));
        await gateway.ManageAgentExtensionsAsync("trust", ExtensionArguments(entry.Id, entry.ContentHash));
        await gateway.ManageAgentExtensionsAsync("inspect", ExtensionArguments(entry.Id, entry.ContentHash));
        await gateway.ManageAgentExtensionsAsync("enable", ExtensionArguments(entry.Id, entry.ContentHash, true));

        using HttpClient otherBrowser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        otherBrowser.DefaultRequestHeaders.Add("X-OKE-Test-Owner", "33333333-3333-3333-3333-333333333333");
        using KustoGatewayClient other = new(otherBrowser);
        Assert.Empty(KustoAgentExtensionJson.ReadCatalog(await other.ManageAgentExtensionsAsync("catalog", "{}"u8.ToArray())));
        await Assert.ThrowsAsync<HttpRequestException>(() => other.ManageAgentExtensionsAsync("enable", ExtensionArguments(entry.Id, entry.ContentHash, true)));
        await Assert.ThrowsAsync<HttpRequestException>(() => gateway.ManageAgentExtensionsAsync("trust", ExtensionArguments(entry.Id, new string('0', 64))));
        await Assert.ThrowsAsync<HttpRequestException>(() => gateway.ManageAgentExtensionsAsync("import", ExtensionArguments(kind: "mcp", definition: """{"id":"local","name":"Local","transport":"stdio","command":"server.exe"}""")));

        KustoAgentRunRequest original = CreateAgentRequest();
        KustoAgentRunRequest request = new(original.Goal, original.Grant, original.ProviderKind, original.Model, extensions: [new(entry.Id, entry.ContentHash)]);
        using HttpResponseMessage response = await gateway.StartAgentRunAsync(KustoAgentRunJson.WriteRequest(request));
        bool completed = false;
        await foreach (BaseEvent item in response.ReadAGUIEventStreamAsync())
        {
            completed |= item is CustomEvent { Name: "oke.result" };
        }

        Assert.True(completed);
        Assert.Equal(definition, await gateway.ManageAgentExtensionsAsync("export", ExtensionArguments(entry.Id)));
    }

    /// <summary>Verifies a trusted remote definition still requires exact operator owner, endpoint, secret and capability policy.</summary>
    /// <param name="mismatch">The independently mismatched operator permission.</param>
    /// <param name="expected">The expected bounded policy or configuration rejection.</param>
    /// <returns>A task that completes without connector network access.</returns>
    [Theory]
    [InlineData("owner", HttpStatusCode.Forbidden)]
    [InlineData("endpoint", HttpStatusCode.Forbidden)]
    [InlineData("missing-endpoint", HttpStatusCode.Forbidden)]
    [InlineData("credential", HttpStatusCode.Forbidden)]
    [InlineData("tools", HttpStatusCode.Forbidden)]
    [InlineData("resources", HttpStatusCode.Forbidden)]
    [InlineData("missing-secret", HttpStatusCode.BadRequest)]
    [InlineData("private-address", HttpStatusCode.BadRequest)]
    public async Task AgentRemoteConnectorRequiresExactOperatorPolicy(string mismatch, HttpStatusCode expected)
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using KustoGatewayClient gateway = new(browser);
        KustoGatewaySessionResponse session = await gateway.GetSessionAsync();
        string reference = "OKE_MCP_TEST_ABSENT_" + Guid.NewGuid().ToString("N");
        Assert.Null(Environment.GetEnvironmentVariable(reference));
        IConfiguration policy = factory.Services.GetRequiredService<IConfiguration>();
        const string Prefix = "Agent:Connectors:intel:";
        policy[Prefix + "Owners:0"] = mismatch == "owner" ? "another-server-resolved-owner" : session.AccountId;
        policy[Prefix + "Endpoint"] = mismatch switch
        {
            "endpoint" => "https://different.example/mcp",
            "missing-endpoint" => null,
            _ => "https://intel.example/mcp",
        };
        policy[Prefix + "BearerTokenReference"] = mismatch == "credential" ? "OKE_MCP_OTHER_REFERENCE" : reference;
        policy[Prefix + "ReadOnlyTools:0"] = mismatch == "tools" ? "another-tool" : "lookup";
        policy[Prefix + "Resources:0"] = mismatch == "resources" ? "intel://other" : "intel://reference";
        if (mismatch == "private-address")
        {
            policy[Prefix + "PrivateAddresses:0"] = "not-an-address";
        }

        string definition = new JsonObject
        {
            ["id"] = "intel",
            ["name"] = "Intel",
            ["transport"] = "http",
            ["endpoint"] = "https://intel.example/mcp",
            ["bearerTokenReference"] = reference,
            ["tools"] = new JsonArray("lookup"),
            ["resources"] = new JsonArray("intel://reference"),
        }.ToJsonString();
        await gateway.ManageAgentExtensionsAsync("import", ExtensionArguments(kind: "mcp", definition: definition));
        KustoAgentExtensionInfo entry = Assert.Single(KustoAgentExtensionJson.ReadCatalog(await gateway.ManageAgentExtensionsAsync("catalog", "{}"u8.ToArray())));
        await gateway.ManageAgentExtensionsAsync("trust", ExtensionArguments(entry.Id, entry.ContentHash));

        using HttpRequestMessage inspect = new(HttpMethod.Post, "/api/v1/agent/extensions/inspect")
        {
            Content = new ByteArrayContent(ExtensionArguments(entry.Id, entry.ContentHash)),
        };
        inspect.Headers.Add(KustoGatewayRoutes.AntiforgeryHeaderName, session.AntiforgeryToken);
        using HttpResponseMessage response = await browser.SendAsync(inspect);

        Assert.Equal(expected, response.StatusCode);
        Assert.DoesNotContain(reference, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        KustoAgentExtensionInfo after = Assert.Single(KustoAgentExtensionJson.ReadCatalog(await gateway.ManageAgentExtensionsAsync("catalog", "{}"u8.ToArray())));
        Assert.False(after.IsReviewed);
        Assert.False(after.IsEnabled);
        await gateway.ManageAgentExtensionsAsync("remove", ExtensionArguments(after.Id, after.ContentHash));
        Assert.Empty(KustoAgentExtensionJson.ReadCatalog(await gateway.ManageAgentExtensionsAsync("catalog", "{}"u8.ToArray())));
    }

    /// <summary>Verifies management retains antiforgery and cannot select owner or storage through input.</summary>
    /// <returns>A task that completes after forged management requests are rejected.</returns>
    [Fact]
    public async Task AgentExtensionManagementRejectsMissingAntiforgeryAndOwnerFields()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        using TestWebApplicationFactory factory = new(adxClient);
        using HttpClient browser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using StringContent content = new("{}", Encoding.UTF8, "application/json");
        using HttpResponseMessage missing = await browser.PostAsync("/api/v1/agent/extensions/catalog", content);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using KustoGatewayClient gateway = new(browser);
        await Assert.ThrowsAsync<HttpRequestException>(() => gateway.ManageAgentExtensionsAsync("catalog", "{\"owner\":\"forged\",\"root\":\"../escape\"}"u8.ToArray()));
    }

    /// <summary>Verifies opt-in checkpoints remain owner-isolated and same-ID resume requires a fresh action decision.</summary>
    /// <returns>A task that completes after retained history is resumed and explicitly deleted.</returns>
    [Fact]
    public async Task AgentHistoryIsOwnerScopedAndResumeRequiresIndependentApproval()
    {
        using HttpClient adxClient = new(new CapturingAdxHandler());
        using TestWebApplicationFactory factory = new(adxClient, new StubAgentProvider());
        using HttpClient browser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        using KustoGatewayClient gateway = new(browser);
        KustoAgentRunRequest original = CreateAgentRequest();
        KustoAgentRunRequest retained = new(original.Goal, original.Grant, original.ProviderKind, original.Model, keepHistory: true);
        using (HttpResponseMessage first = await gateway.StartAgentRunAsync(KustoAgentRunJson.WriteRequest(retained)))
        {
            await foreach (BaseEvent item in first.ReadAGUIEventStreamAsync())
            {
                Assert.NotNull(item);
            }
        }

        KustoAgentRunSummary summary = Assert.Single(KustoAgentHistoryJson.Read(await gateway.ManageAgentHistoryAsync("catalog", "{}"u8.ToArray())));
        byte[] identifier = Encoding.UTF8.GetBytes($"{{\"runId\":\"{retained.RunId:D}\"}}");
        KustoAgentRunCheckpoint checkpoint = KustoAgentCheckpointJson.Read(Encoding.UTF8.GetBytes(await gateway.ManageAgentHistoryAsync("load", identifier)));
        Assert.Equal(retained.RunId, summary.RunId);
        Assert.Equal(retained.Goal, checkpoint.Request.Goal);
        using HttpClient otherBrowser = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        otherBrowser.DefaultRequestHeaders.Add("X-OKE-Test-Owner", "33333333-3333-3333-3333-333333333333");
        using KustoGatewayClient other = new(otherBrowser);
        Assert.Empty(KustoAgentHistoryJson.Read(await other.ManageAgentHistoryAsync("catalog", "{}"u8.ToArray())));
        await Assert.ThrowsAsync<HttpRequestException>(() => other.ManageAgentHistoryAsync("load", identifier));
        KustoAgentRunRequest resumed = new(retained.Goal, retained.Grant, retained.ProviderKind, retained.Model, retained.RunId, keepHistory: true, resume: true);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        using HttpResponseMessage response = await gateway.StartAgentRunAsync(KustoAgentRunJson.WriteRequest(resumed), timeout.Token);
        int decisions = 0;
        bool result = false;
        await foreach (BaseEvent item in response.ReadAGUIEventStreamAsync(timeout.Token))
        {
            if (item is CustomEvent { Name: "oke.activity", Value: JsonElement activity } && activity.GetProperty("phase").GetString() == "Approval")
            {
                string details = activity.GetProperty("message").GetString()!;
                int separator = details.IndexOf('\n');
                Assert.Contains("fresh isolated provider sessions", details, StringComparison.Ordinal);
                Guid actionId = Guid.Parse(details[..separator]);
                await Assert.ThrowsAsync<HttpRequestException>(() => other.RespondAgentApprovalAsync(retained.RunId, actionId, true, timeout.Token));
                await Assert.ThrowsAsync<HttpRequestException>(() => gateway.RespondAgentApprovalAsync(Guid.NewGuid(), actionId, true, timeout.Token));
                await gateway.RespondAgentApprovalAsync(retained.RunId, actionId, true, timeout.Token);
                await Assert.ThrowsAsync<HttpRequestException>(() => gateway.RespondAgentApprovalAsync(retained.RunId, actionId, true, timeout.Token));
                decisions++;
            }

            result |= item is CustomEvent { Name: "oke.result" };
        }

        Assert.Equal(1, decisions);
        Assert.True(result);
        await gateway.ManageAgentHistoryAsync("delete", identifier);
        Assert.Empty(KustoAgentHistoryJson.Read(await gateway.ManageAgentHistoryAsync("catalog", "{}"u8.ToArray())));
    }

    private static byte[] ExtensionArguments(string? id = null, string? hash = null, bool enabled = false, string? kind = null, string? definition = null)
    {
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            writer.WriteString("id", id);
            writer.WriteString("hash", hash);
            writer.WriteBoolean("enabled", enabled);
            writer.WriteString("kind", kind);
            writer.WriteString("definition", definition);
            writer.WriteEndObject();
        }

        return bytes.ToArray();
    }

    private static KustoAgentRunRequest CreateAgentRequest()
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateLocalhost("Scratch");
        KustoAgentRunGrant grant = new([target], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1));
        return new KustoAgentRunRequest("Inspect available evidence.", grant, KustoAIProviderKind.AzureOpenAI, "synthetic-deployment");
    }

    private static KustoRecordedExecutionCompletion CreateRecordedCompletion(string value)
    {
        return new KustoRecordedExecutionCompletion(
            KustoRecordedExecutionStatus.Succeeded,
            DateTimeOffset.UtcNow,
            new KustoQueryResult(
                [
                    new KustoResultTable(
                    "PrimaryResult",
                    [new KustoResultColumn("Value", "long")],
                    [new KustoResultRow([value])]),
                ],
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

    private sealed class StubAgentProvider : IWebCopilotService, IWebAgentClientFactory, IChatClient
    {
        internal int ClientRequests { get; private set; }

        internal bool RequestContext { get; init; }

        internal bool QueryAuthoring { get; init; }

        internal string ContextResult { get; private set; } = string.Empty;

        public IChatClient GetAgentClient(string model)
        {
            Assert.Equal("synthetic-deployment", model);
            return this;
        }

        public KustoCopilotModel GetModel() => new("synthetic-deployment", "Synthetic deployment");

        public Task<KustoCopilotReply> SendAsync(KustoCopilotContext context, string request, string modelId, IReadOnlyList<KustoGatewayCopilotTurn> history, CancellationToken cancellationToken = default)
            => Task.FromResult(new KustoCopilotReply("Synthetic Ask reply.", null));

        public void Dispose()
        {
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClientRequests++;
            ChatMessage[] history = messages.ToArray();
            if (QueryAuthoring)
            {
                FunctionResultContent[] results = history.SelectMany(message => message.Contents).OfType<FunctionResultContent>().ToArray();
                return Task.FromResult(results.Length switch
                {
                    0 => AuthoringTool("set_plan", new() { ["definition"] = """[{"id":"query","description":"Write the requested KQL","kind":"Query"}]""" }),
                    1 => AuthoringTool("propose_query", new() { ["targetIndex"] = 0, ["title"] = "Answer", ["query"] = "print Answer=42" }),
                    2 => CompleteAuthoring(results[^1]),
                    _ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "Schema-validated KQL ready; not executed.")),
                });
            }

            FunctionResultContent? context = history.SelectMany(message => message.Contents).OfType<FunctionResultContent>().FirstOrDefault();
            if (RequestContext && options?.Tools?.Any(tool => tool.Name == "use_context") == true && context is null)
            {
                return Task.FromResult(new ChatResponse(new ChatMessage(
                    ChatRole.Assistant,
                    [
                        new FunctionCallContent("context-call", "use_context", new Dictionary<string, object?>
                    {
                        ["action"] = "workspace.search",
                        ["parameters"] = "{\"query\":\"captured\"}",
                    }),
                    ])));
            }

            if (context is not null)
            {
                ContextResult = context.Result?.ToString() ?? string.Empty;
            }

            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Reviewed synthetic run; no primary evidence is available.")));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (ChatResponseUpdate update in response.ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

        private static ChatResponse AuthoringTool(string name, Dictionary<string, object?> arguments) => new(new ChatMessage(
            ChatRole.Assistant, [new FunctionCallContent(name + "-authoring", name, arguments)]));

        private static ChatResponse CompleteAuthoring(FunctionResultContent result)
        {
            string text = result.Result is JsonElement { ValueKind: JsonValueKind.String } json ? json.GetString()! : result.Result?.ToString() ?? string.Empty;
            const string Marker = "Query proposal ";
            int start = text.IndexOf(Marker, StringComparison.Ordinal) + Marker.Length;
            return AuthoringTool("complete_task", new() { ["taskId"] = "query", ["artifactId"] = Guid.Parse(text.AsSpan(start, 36)).ToString("D") });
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
            string? requestOwner = Request.Headers["X-OKE-Test-Owner"].Count > 0 ? Request.Headers["X-OKE-Test-Owner"][0] : null;
            Claim[] claims =
            [
                new Claim("oid", requestOwner ?? Options.ClaimsIssuer ?? "11111111-1111-1111-1111-111111111111"),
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
