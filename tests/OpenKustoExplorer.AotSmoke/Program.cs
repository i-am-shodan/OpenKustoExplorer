using System.ClientModel;
using System.ClientModel.Primitives;
using System.ComponentModel;
using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using GitHub.Copilot;
using KustoLoco.Core.Console;
using KustoLoco.Core.Evaluation;
using KustoLoco.Core.Settings;
using KustoLoco.FileFormats;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Dashboards;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Graphs;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Application.Sessions;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Graph;
using OpenKustoExplorer.Graph.Query;
using OpenKustoExplorer.Infrastructure.Assistance;
using OpenKustoExplorer.Infrastructure.Dashboards;
using OpenKustoExplorer.Infrastructure.Graph;
using OpenKustoExplorer.Kusto.Language;
using OpenKustoExplorer.Local;
using OpenKustoExplorer.Portable.Graphs;
using OpenKustoExplorer.Portable.Sessions;
using SkiaSharp;
using LocoQueryResult = KustoLoco.Core.KustoQueryResult;
using LocoTableBuilder = KustoLoco.Core.TableBuilder;
using LocoTableSource = KustoLoco.Core.IMaterializedTableSource;

namespace OpenKustoExplorer.AotSmoke;

/// <summary>
/// Provides the entry point for published Native AOT smoke validation.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args is ["--agent-mcp-fixture", string receiptPath])
        {
            AgentMcpSmokeServer.RunAsync(receiptPath).GetAwaiter().GetResult();
            return 0;
        }

        if (args is ["--azure-chat-smoke"])
        {
            RunAzureOpenAISmokeTest();
            return 0;
        }

        if (args is ["--agent-workflow-smoke"])
        {
            AgentWorkflowSmoke.RunAsync().GetAwaiter().GetResult();
            return 0;
        }

        RunAzureOpenAISmokeTest();
        AgentWorkflowSmoke.RunAsync().GetAwaiter().GetResult();
        RunKustoLanguageSmokeTest();
        RunLocalKustoSmokeTest();
        RunDashboardStoreSmokeTest();
        RunSqliteSmokeTest();
        RunGraphStoreSmokeTest();
        RunGraphIngestionSmokeTest();
        RunRecordedSessionSmokeTest();
        RunMsaglSmokeTest();
        RunSkiaSmokeTest();
        RunCopilotToolSmokeTest();
        Console.WriteLine("Open Kusto Explorer Native AOT smoke tests passed.");

        int exitCode = 0;
        return exitCode;
    }

    private static void RunAzureOpenAISmokeTest()
    {
        using HttpClient http = new(new AzureChatSmokeHandler());
        OpenAI.Chat.ChatClient typed = KustoAzureOpenAIClientFactory.Create(
            new UriBuilder(Uri.UriSchemeHttps, "synthetic.openai.azure.example").Uri,
            "synthetic-deployment",
            new ApiKeyCredential("synthetic-smoke-only"),
            new HttpClientPipelineTransport(http));
        using IChatClient chat = typed.AsIChatClient();
        ChatResponse response = chat.GetResponseAsync([new ChatMessage(ChatRole.User, "Inspect synthetic evidence.")], new ChatOptions { MaxOutputTokens = 32 }).GetAwaiter().GetResult();
        if (response.Text != "Synthetic Azure response.")
        {
            throw new InvalidOperationException("The real Azure chat SDK did not complete the bounded synthetic request.");
        }

        ClientResult<OpenAI.Chat.ChatCompletion> completion = typed.CompleteChatAsync(
            [new OpenAI.Chat.UserChatMessage("Inspect synthetic evidence.")],
            new OpenAI.Chat.ChatCompletionOptions { MaxOutputTokenCount = 32 }).GetAwaiter().GetResult();
        if (completion.Value.Content[0].Text != "Synthetic Azure response.")
        {
            throw new InvalidOperationException("The typed Azure SDK completion did not preserve its synthetic response.");
        }

        OpenAI.Chat.ChatClient entra = KustoAzureOpenAIClientFactory.Create(
            new UriBuilder(Uri.UriSchemeHttps, "synthetic.openai.azure.example").Uri,
            "synthetic-deployment",
            new AzureSmokeCredential(),
            new HttpClientPipelineTransport(http));
        CheckAzureStreamingAsync(entra).GetAwaiter().GetResult();
        Console.WriteLine("Azure OpenAI synthetic transport smoke passed.");
    }

    private static async Task CheckAzureStreamingAsync(OpenAI.Chat.ChatClient client)
    {
        StringBuilder text = new();
        await foreach (OpenAI.Chat.StreamingChatCompletionUpdate update in client.CompleteChatStreamingAsync([new OpenAI.Chat.UserChatMessage("Inspect synthetic evidence.")], new OpenAI.Chat.ChatCompletionOptions(), CancellationToken.None))
        {
            foreach (OpenAI.Chat.ChatMessageContentPart part in update.ContentUpdate)
            {
                text.Append(part.Text);
            }
        }

        if (text.ToString() != "Synthetic Azure response.")
        {
            throw new InvalidOperationException("The Entra-authenticated streaming Azure SDK path failed its synthetic response.");
        }
    }

    private static void RunCopilotToolSmokeTest()
    {
        AIFunction tool = CopilotTool.DefineTool(
            ([Description("Graph node identifier")] string nodeId) => nodeId,
            factoryOptions: new AIFunctionFactoryOptions
            {
                Name = "lookup_graph_node",
                Description = "Looks up one graph node without changing the graph.",
            });

        if (!string.Equals(tool.Name, "lookup_graph_node", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("GitHub Copilot custom-tool construction failed.");
        }
    }

    private static void RunDashboardStoreSmokeTest()
    {
        string directoryPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-AotDashboard-{Guid.NewGuid():N}");
        string filePath = Path.Combine(directoryPath, "dashboards.json");

        try
        {
            FileKustoDashboardStore store = new(filePath);
            KustoDashboardWidget widget = new(
                Guid.NewGuid(),
                "Native AOT table",
                new UriBuilder(Uri.UriSchemeHttps, "cluster.example.com").Uri,
                "Telemetry",
                "Events | take 10",
                TimeSpan.FromMinutes(5),
                KustoDashboardWidgetDisplayMode.Table,
                KustoVisualizationKind.Table,
                new KustoDashboardWidgetLayout(0, 0, 16, 11),
                "#FFFFFF",
                "#1F2933",
                "#167D8D");
            KustoDashboard dashboard = new(
                Guid.NewGuid(),
                "Native AOT dashboard",
                "#EEF2F3",
                [widget]);
            store.SaveAsync(new KustoDashboardCatalog([dashboard])).GetAwaiter().GetResult();
            KustoDashboard restored = store.Load().Dashboards[0];
            using MemoryStream stream = new();
            store.Export(stream, restored);
            stream.Position = 0;
            KustoDashboard imported = store.Import(stream);

            if (imported.Id != dashboard.Id
                || imported.Widgets.Count != 1
                || imported.Widgets[0].Layout.ColumnSpan != 16)
            {
                throw new InvalidOperationException("Dashboard persistence failed in the published executable.");
            }
        }
        finally
        {
            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, true);
            }
        }
    }

    private static void RunKustoLanguageSmokeTest()
    {
        const string query = "StormEvents | project State";
        const string graphQuery = "datatable(source:string, target:string)[\"a\", \"b\"] | make-graph source --> target";
        KustoColumnSchema stateColumn = new("State", KustoScalarType.Text);
        KustoTableSchema stormEventsTable = new("StormEvents", [stateColumn]);
        KustoDatabaseSchema databaseSchema = new(
            "help.kusto.windows.net",
            "Samples",
            [stormEventsTable]);
        KustoLanguageService languageService = new();

        KustoLanguageAnalysis analysis = languageService.Analyze(query, query.Length, databaseSchema);
        KustoGraphQueryPlan? graphPlan = languageService.GetGraphQueryPlanAtPosition(
            graphQuery,
            graphQuery.Length);
        bool hasKnownTableClassification = analysis.Classifications.Any(
            classification => IsKnownTableClassification(query, classification));

        if (!hasKnownTableClassification
            || analysis.Diagnostics.Count > 0
            || graphPlan is null
            || !graphPlan.ExportQueryText.Contains("graph-to-table", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Kusto language analysis or graph planning failed in the published executable.");
        }
    }

    private static void RunLocalKustoSmokeTest()
    {
        const string Csv = "Region,Duration\nwest,7\neast,11\nwest,5\n";
        string directoryPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-AotLocal-{Guid.NewGuid():N}");
        try
        {
            using (FileKustoLocalDatabaseStore store = new(directoryPath))
            using (KustoLocoLocalQueryService queryService = new(store))
            {
                KustoLocalWorkspaceService workspace = new(store, queryService, new KustoLocoLocalDataImporter());
                ImportTextFixture(workspace, "Events", Csv, KustoLocalDataFormat.Csv);
                ImportTextFixture(workspace, "TsvRows", "Name\tCount\na\t1\nb\t2\n", KustoLocalDataFormat.Tsv);
                ImportTextFixture(workspace, "JsonRows", "[{\"name\":\"a\",\"count\":1}]", KustoLocalDataFormat.Json);
                ImportTextFixture(workspace, "JsonLineRows", "{\"name\":\"a\",\"count\":1}\n", KustoLocalDataFormat.JsonLines);
                ImportTextFixture(workspace, "TextRows", "first\nsecond\n", KustoLocalDataFormat.Text);
                ImportBinaryFixture(workspace, KustoLocalDataFormat.Parquet);
                ImportBinaryFixture(workspace, KustoLocalDataFormat.Excel);
                workspace.ReplaceTableAsync(new KustoLocalTable(
                    "Scratch",
                    "cves_for_edge",
                    [
                        new KustoLocalColumn(
                        "Line",
                        typeof(string),
                        ["Edge reports CVE-2024-12345 and CVE-2024-99999"]),
                    ]))
                    .GetAwaiter()
                    .GetResult();
            }

            using FileKustoLocalDatabaseStore reopenedStore = new(directoryPath);
            using KustoLocoLocalQueryService reopenedQueryService = new(reopenedStore);
            KustoLocalWorkspaceService reopenedWorkspace = new(
                reopenedStore,
                reopenedQueryService,
                new KustoLocoLocalDataImporter());
            KustoQueryResult result = reopenedQueryService.ExecuteAsync(new KustoLocalQueryRequest(
                "Scratch",
                "Events | where Region == 'west' | summarize Total=sum(Duration) by Region"))
                .GetAwaiter()
                .GetResult();
            KustoResultTable table = result.Tables[0];
            bool rejectedUnsafeFunction = false;
            try
            {
                reopenedQueryService.ExecuteAsync(new KustoLocalQueryRequest(
                    "Scratch",
                    "print Parts=split('alpha,beta', ',')")).GetAwaiter().GetResult();
            }
            catch (KustoLocalQueryException exception)
            {
                rejectedUnsafeFunction = exception.Message.Contains("split()", StringComparison.Ordinal);
            }

            const string FederatedCveQuery = """
                let CVEs = cluster("https://remote.kusto.windows.net").database("Telemetry").Cves
                    | project CVE;
                cves_for_edge
                | extend CVEs = extract_all(@"CVE-\d{4}-\d{4,}", Line)
                | mv-expand CVE = CVEs to typeof(string)
                | project CVE
                | where CVE in (CVEs)
                """;
            KustoFederatedQueryService federatedService = new(
                new KustoFederatedQueryPlanner(),
                new AotRemoteCveQueryService(),
                reopenedWorkspace);
            KustoQueryResult federatedResult = federatedService.ExecuteAsync(
                FederatedCveQuery,
                "Scratch").GetAwaiter().GetResult();

            IReadOnlyList<KustoLocalDatabaseInfo> databases = reopenedStore.GetDatabasesAsync().GetAwaiter().GetResult();
            if (table.Rows.Count != 1
                || table.Columns.Count != 2
                || !string.Equals(table.Columns[1].TypeName, "long", StringComparison.Ordinal)
                || !string.Equals(table.Rows[0].Values[0], "west", StringComparison.Ordinal)
                || !string.Equals(table.Rows[0].Values[1], "12", StringComparison.Ordinal)
                || AssertSingleLocalTableCount(databases) != 8
                || !string.Equals(
                    federatedResult.Tables[0].Rows[0].Values[0],
                    "CVE-2024-12345",
                    StringComparison.Ordinal)
                || !rejectedUnsafeFunction)
            {
                throw new InvalidOperationException("Durable local Kusto execution failed in the published executable.");
            }
        }
        finally
        {
            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, true);
            }
        }
    }

    private static int AssertSingleLocalTableCount(IReadOnlyList<KustoLocalDatabaseInfo> databases)
    {
        return databases.Count == 1 && string.Equals(databases[0].Name, "Scratch", StringComparison.Ordinal)
            ? databases[0].Tables.Count
            : -1;
    }

    private static LocoQueryResult CreateLocalFormatFixture()
    {
        LocoTableSource table = LocoTableBuilder
            .CreateEmpty("Rows", 2)
            .WithColumn("Name", typeof(string), ["alpha", "beta"])
            .WithColumn("Count", typeof(long), [2L, 3L])
            .ToTableSource();
        return new LocoQueryResult(string.Empty, table, VisualizationState.Empty, TimeSpan.Zero, string.Empty);
    }

    private static void ImportBinaryFixture(
        KustoLocalWorkspaceService workspace,
        KustoLocalDataFormat format)
    {
        using MemoryStream stream = new();
        if (format == KustoLocalDataFormat.Parquet)
        {
            new ParquetSerializer(new KustoSettingsProvider(), new NullConsole())
                .SaveTable(stream, CreateLocalFormatFixture())
                .GetAwaiter()
                .GetResult();
        }
        else
        {
            new ExcelSerializer(new KustoSettingsProvider(), new NullConsole())
                .SaveTable(stream, CreateLocalFormatFixture())
                .GetAwaiter()
                .GetResult();
        }

        stream.Position = 0;
        string tableName = format == KustoLocalDataFormat.Parquet ? "ParquetRows" : "ExcelRows";
        workspace.ImportAsync(
            stream,
            new KustoLocalImportRequest("Scratch", tableName, format)).GetAwaiter().GetResult();
    }

    private static void ImportTextFixture(
        KustoLocalWorkspaceService workspace,
        string tableName,
        string text,
        KustoLocalDataFormat format)
    {
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(text));
        workspace.ImportAsync(
            stream,
            new KustoLocalImportRequest("Scratch", tableName, format)).GetAwaiter().GetResult();
    }

    private static void RunGraphStoreSmokeTest()
    {
        string directoryPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-AotSmoke-{Guid.NewGuid():N}");
        string filePath = Path.Combine(directoryPath, "graph.db");
        DateTimeOffset completedAtUtc = DateTimeOffset.UtcNow;

        try
        {
            using SqliteGraphStore store = new(filePath);
            GraphEvidence evidence = new(
                "native-aot-occurrence",
                "native-aot-content-hash",
                "GraphNodes",
                0,
                "{\"columns\":[\"id\"]}",
                "{\"id\":\"native-aot-user\"}");
            GraphEntityObservation observation = new(
                Guid.NewGuid(),
                new GraphEntityKey(GraphEntityKind.User, "User", "native-aot-user"),
                "Native AOT User",
                ["User"],
                new Dictionary<string, string>(StringComparer.Ordinal),
                new GraphTemporalInterval(completedAtUtc),
                [evidence.OccurrenceId]);
            Uri clusterUri = new UriBuilder(Uri.UriSchemeHttps, "cluster.example.com").Uri;
            GraphIngestion ingestion = new(
                Guid.NewGuid(),
                GraphIngestionSourceKind.ManualQuery,
                Guid.NewGuid(),
                "Native AOT graph smoke",
                clusterUri,
                "Security",
                "GraphNodes | make-graph source --> target",
                completedAtUtc.AddSeconds(-1),
                completedAtUtc);
            GraphImportBatch batch = new(ingestion, [evidence], [observation], []);

            store.ImportAsync(batch, GraphImportMode.Add).GetAwaiter().GetResult();
            GraphStateSummary importedState = store.GetStateAsync().GetAwaiter().GetResult();
            IReadOnlyList<GraphEntitySummary> matches = store
                .SearchEntitiesAsync("native", 10)
                .GetAwaiter()
                .GetResult();
            GraphQueryResult cypherResult = store.ExecuteOpenCypherAsync(new GraphQueryRequest(
                importedState.Snapshot,
                "MATCH (n:User) RETURN n.canonicalId AS id"))
                .GetAwaiter()
                .GetResult();
            IReadOnlyList<AIFunction> graphTools = CopilotGraphTools.Create(
                store,
                store,
                importedState.Snapshot);
            GraphStateSummary secondGraph = store.CreateGraphAsync(
                "Native AOT second graph",
                "Catalog isolation probe")
                .GetAwaiter()
                .GetResult();
            GraphCatalog catalog = store.GetCatalogAsync().GetAwaiter().GetResult();
            store.ActivateGraphAsync(importedState.GraphId).GetAwaiter().GetResult();
            GraphStateSummary clearedState = store.ClearAsync(new GraphWriteTarget(importedState.Snapshot))
                .GetAwaiter()
                .GetResult();

            if (matches.Count != 1
                || !string.Equals(matches[0].DisplayLabel, "Native AOT User", StringComparison.Ordinal)
                || !cypherResult.Succeeded
                || !string.Equals(cypherResult.Rows[0].Values[0].DisplayText, "native-aot-user", StringComparison.Ordinal)
                || graphTools.Count != 4
                || graphTools.All(tool => !string.Equals(
                    tool.Name,
                    CopilotGraphTools.QueryToolName,
                    StringComparison.Ordinal))
                || graphTools.All(tool => !string.Equals(
                    tool.Name,
                    CopilotGraphTools.RouteToolName,
                    StringComparison.Ordinal))
                || catalog.Graphs.Count != 2
                || catalog.ActiveGraphId != secondGraph.GraphId
                || clearedState.GraphId != importedState.GraphId
                || !clearedState.IsEmpty)
            {
                throw new InvalidOperationException("Durable graph store operations failed in the published executable.");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();

            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, true);
            }
        }
    }

    private static void RunGraphIngestionSmokeTest()
    {
        const string Query = "graph(\"SecurityGraph\")";
        string directoryPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-AotIngestion-{Guid.NewGuid():N}");
        string filePath = Path.Combine(directoryPath, "graph.db");

        try
        {
            using SqliteGraphStore store = new(filePath);
            KustoGraphQueryPlan plan = new(
                new KustoQuerySelection(Query, 0, Query.Length),
                KustoGraphSourceKind.GraphFunction,
                "export query",
                "nodes_export",
                "edges_export",
                "node_hash",
                "source_hash",
                "target_hash",
                null,
                null);
            Uri clusterUri = new UriBuilder(Uri.UriSchemeHttps, "cluster.example.com").Uri;
            KustoGraphIngestionRequest request = new(
                new KustoQueryRequest(clusterUri, "Security", Query),
                plan,
                GraphImportMode.Add,
                GraphIngestionSourceKind.ManualQuery,
                Guid.NewGuid(),
                "Native AOT staged ingestion");
            KustoGraphIngestionService service = new(new NativeGraphQueryService(), store);

            KustoGraphIngestionResult result = service.ExecuteAsync(request).GetAwaiter().GetResult();
            GraphStateSummary state = store.GetStateAsync().GetAwaiter().GetResult();

            if (result.Import.EvidenceCount != 3
                || state.EntityCount != 2
                || state.RelationshipCount != 1)
            {
                throw new InvalidOperationException("Staged graph ingestion failed in the published executable.");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();

            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, true);
            }
        }
    }

    private static void RunRecordedSessionSmokeTest()
    {
        const string Hostname = "SYNTHETIC-HOST";
        string directoryPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-AotRecording-{Guid.NewGuid():N}");
        Uri clusterUri = new UriBuilder(Uri.UriSchemeHttps, "mock.kusto.example").Uri;
        string url = new UriBuilder(Uri.UriSchemeHttps, "malware.example.test") { Path = "c2" }.Uri.AbsoluteUri;
        string ipAddress = string.Join('.', 192, 0, 2, 56);
        KustoDatabaseSchema schema = new(
            clusterUri.Host,
            "SyntheticSecurity",
            [
                new KustoTableSchema(
                    "OutboundBrowsing",
                    [
                        new KustoColumnSchema("url", KustoScalarType.Text),
                        new KustoColumnSchema("src_ip", KustoScalarType.Text),
                    ]),
                new KustoTableSchema(
                    "Employees",
                    [
                        new KustoColumnSchema("email_addr", KustoScalarType.Text),
                        new KustoColumnSchema("ip_addr", KustoScalarType.Text),
                        new KustoColumnSchema("hostname", KustoScalarType.Text),
                    ]),
            ]);

        try
        {
            using FileKustoLocalDatabaseStore databaseStore = new(directoryPath);
            using KustoLocoLocalQueryService queryService = new(databaseStore);
            KustoLocalWorkspaceService workspace = new(
                databaseStore,
                queryService,
                new KustoLocoLocalDataImporter());
            using LocalhostKustoRecordedSessionStore store = LocalhostKustoRecordedSessionStore
                .CreateAsync(workspace)
                .GetAwaiter()
                .GetResult();
            KustoPredicateInterestExtractor interestExtractor = new();
            KustoRecordedRelationExtractor relationExtractor = new();
            DateTimeOffset startedAtUtc = DateTimeOffset.UtcNow;
            KustoRecordingPeriod period = store.CreateSessionAsync("AOT recording", startedAtUtc)
                .GetAwaiter()
                .GetResult();
            string firstQuery = $"OutboundBrowsing | where url == \"{url}\"";
            Guid firstExecution = RecordSmokeQuery(
                store,
                period,
                schema,
                interestExtractor,
                relationExtractor,
                clusterUri,
                firstQuery,
                new KustoResultTable(
                    "PrimaryResult",
                    [new KustoResultColumn("url", "string"), new KustoResultColumn("src_ip", "string")],
                    [new KustoResultRow([CreateTextValue(url), CreateTextValue(ipAddress)])]),
                startedAtUtc);
            store.AddMarkAsync(
                period.SessionId,
                KustoRecordedMarkKind.Cell,
                new KustoRecordedValueCoordinate(firstExecution, 0, 0, 1),
                startedAtUtc.AddSeconds(2)).GetAwaiter().GetResult();
            string secondQuery = "Employees | where email_addr == \"analyst@example.test\"";
            Guid secondExecution = RecordSmokeQuery(
                store,
                period,
                schema,
                interestExtractor,
                relationExtractor,
                clusterUri,
                secondQuery,
                new KustoResultTable(
                    "PrimaryResult",
                    [
                        new KustoResultColumn("email_addr", "string"),
                        new KustoResultColumn("ip_addr", "string"),
                        new KustoResultColumn("hostname", "string"),
                    ],
                    [
                        new KustoResultRow([
                            CreateTextValue("analyst@example.test"),
                            CreateTextValue(ipAddress),
                            CreateTextValue(Hostname),
                        ]),
                    ]),
                startedAtUtc.AddMinutes(1));
            KustoRecordedValueCoordinate start = new(firstExecution, 0, 0, 0);
            KustoRecordedValueCoordinate destination = new(secondExecution, 0, 0, 2);
            store.AddMarkAsync(
                period.SessionId,
                KustoRecordedMarkKind.Cell,
                destination,
                startedAtUtc.AddMinutes(1).AddSeconds(2)).GetAwaiter().GetResult();
            store.StopRecordingAsync(period.Id, startedAtUtc.AddMinutes(2)).GetAwaiter().GetResult();

            KustoRecordedSession session = store.GetSessionAsync(period.SessionId).GetAwaiter().GetResult()
                ?? throw new InvalidOperationException("The Native AOT recording could not be reloaded.");
            KustoRecordedChainSearcher searcher = new(store);
            KustoQueryChain chain = searcher.FindAsync(period.SessionId, start, destination).GetAwaiter().GetResult()
                ?? throw new InvalidOperationException("The Native AOT pivot chain could not be found.");
            KustoRelationalChainPlan plan = new KustoRecordedRelationPlanner().CreatePlan(session, chain)
                ?? throw new InvalidOperationException("The Native AOT relation plan could not be created.");
            KustoGeneratedChainQuery generated = new KustoRecordedChainQueryGenerator().Generate(plan, schema);

            if (!generated.Succeeded
                || !generated.QueryText.Contains("join kind=inner", StringComparison.Ordinal)
                || chain.Pivots.Count != 2)
            {
                throw new InvalidOperationException("Recorded-session planning failed in the published executable.");
            }

            store.DeleteSessionAsync(period.SessionId).GetAwaiter().GetResult();
            if (store.GetSessionsAsync().GetAwaiter().GetResult().Count != 0)
            {
                throw new InvalidOperationException("Recorded-session deletion failed in the published executable.");
            }
        }
        finally
        {
            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, true);
            }
        }
    }

    private static Guid RecordSmokeQuery(
        LocalhostKustoRecordedSessionStore store,
        KustoRecordingPeriod period,
        KustoDatabaseSchema schema,
        KustoPredicateInterestExtractor interestExtractor,
        KustoRecordedRelationExtractor relationExtractor,
        Uri clusterUri,
        string queryText,
        KustoResultTable table,
        DateTimeOffset startedAtUtc)
    {
        Guid executionId = store.BeginExecutionAsync(new KustoRecordedExecutionStart(
            period.Id,
            Guid.NewGuid(),
            "Native AOT recording",
            new KustoQueryRequest(clusterUri, "SyntheticSecurity", queryText),
            startedAtUtc,
            interestExtractor.Extract(queryText, schema),
            relationExtractor.Extract(queryText, schema))).GetAwaiter().GetResult();
        store.CompleteExecutionAsync(
            executionId,
            new KustoRecordedExecutionCompletion(
                KustoRecordedExecutionStatus.Succeeded,
                startedAtUtc.AddSeconds(1),
                new KustoQueryResult([table], TimeSpan.FromSeconds(1)),
                null)).GetAwaiter().GetResult();
        return executionId;
    }

    private static KustoResultValue CreateTextValue(string value)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStringValue(value);
        }

        return new KustoResultValue(value, Encoding.UTF8.GetString(stream.ToArray()), false);
    }

    private static bool IsKnownTableClassification(
        string query,
        KustoClassification classification)
    {
        string classifiedText = query.Substring(classification.Start, classification.Length);
        bool isKnownTable = classifiedText.Equals("StormEvents", StringComparison.Ordinal)
            && classification.Kind.Equals("Table", StringComparison.Ordinal);

        return isKnownTable;
    }

    private static void RunMsaglSmokeTest()
    {
        const int NodeCount = 12;
        DateTimeOffset discoveredAt = new(2026, 7, 23, 12, 0, 0, TimeSpan.Zero);
        List<GraphEntitySummary> entities = [];
        List<GraphRelationshipKey> relationships = [];

        for (int index = 0; index < NodeCount; index++)
        {
            GraphEntityKey entity = new(GraphEntityKind.Host, "Host", $"native-aot-host-{index:N0}");
            entities.Add(new GraphEntitySummary(
                entity,
                $"Native AOT Host {index:N0}",
                discoveredAt,
                discoveredAt,
                index is 0 or NodeCount - 1 ? 1 : 2));

            if (index > 0)
            {
                relationships.Add(new GraphRelationshipKey(
                    entities[index - 1].Entity,
                    entity,
                    "ConnectedTo"));
            }
        }

        GraphViewport viewport = new(entities[0].Entity, entities, relationships, false);
        MsaglGraphLayoutService service = new();
        GraphLayout layout = service.LayoutAsync(viewport).GetAwaiter().GetResult();

        if (layout.Nodes.Count != NodeCount
            || layout.Edges.Count != NodeCount - 1
            || layout.Width <= 0
            || layout.Height <= 0
            || layout.Edges.Any(edge => edge.Route.Count < 2))
        {
            throw new InvalidOperationException("The production MSAGL pipeline did not produce usable graph geometry.");
        }
    }

    private static void RunSkiaSmokeTest()
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(32, 32))
            ?? throw new InvalidOperationException("Skia could not create a drawing surface.");
        using SKPaint paint = new()
        {
            Color = SKColors.CornflowerBlue,
            IsAntialias = true,
        };
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawCircle(16, 16, 8, paint);
        using SKImage image = surface.Snapshot();
        using SKData encoded = image.Encode(SKEncodedImageFormat.Png, 100);

        if (encoded.Size == 0)
        {
            throw new InvalidOperationException("Skia did not encode the rendered graph probe.");
        }
    }

    private static void RunSqliteSmokeTest()
    {
        using SqliteConnection connection = new("Data Source=:memory:");
        connection.Open();
        using SqliteTransaction transaction = connection.BeginTransaction();
        using SqliteCommand setup = connection.CreateCommand();
        setup.Transaction = transaction;
        setup.CommandText = """
            CREATE TABLE graph_nodes (id TEXT PRIMARY KEY, label TEXT NOT NULL);
            CREATE VIRTUAL TABLE graph_nodes_search USING fts5(id, label);
            INSERT INTO graph_nodes VALUES ('node-1', 'Crown jewel database');
            INSERT INTO graph_nodes_search VALUES ('node-1', 'Crown jewel database');
            """;
        setup.ExecuteNonQuery();
        transaction.Commit();

        using SqliteCommand search = connection.CreateCommand();
        search.CommandText = "SELECT id FROM graph_nodes_search WHERE graph_nodes_search MATCH 'crown';";
        string? nodeId = search.ExecuteScalar() as string;

        if (!string.Equals(nodeId, "node-1", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("SQLite graph full-text search failed.");
        }
    }

    private sealed class AotRemoteCveQueryService : IKustoQueryService
    {
        public Task<KustoQueryResult> ExecuteAsync(
            KustoQueryRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            KustoResultTable table = new(
                "PrimaryResult",
                [new KustoResultColumn("CVE", "string")],
                [new KustoResultRow(["CVE-2024-12345"])]);
            return Task.FromResult(new KustoQueryResult([table], TimeSpan.Zero));
        }
    }

    private sealed class NativeGraphQueryService : IKustoGraphQueryService
    {
        async Task<KustoGraphExportSummary> IKustoGraphQueryService.ExecuteGraphAsync(
            KustoQueryRequest request,
            KustoGraphQueryPlan plan,
            IKustoGraphExportSink sink,
            CancellationToken cancellationToken)
        {
            _ = request;
            cancellationToken.ThrowIfCancellationRequested();
            KustoResultColumn[] nodeColumns =
            [
                new("node_hash", "long"),
                new("id", "string"),
                new("name", "string"),
                new("type", "string"),
            ];
            await sink.WriteBatchAsync(
                new KustoGraphExportBatch(
                    KustoGraphExportTableKind.Nodes,
                    [
                        ["1", "native-user", "Native User", "User"],
                        ["2", "native-host", "Native Host", "Host"],
                    ],
                    true,
                    true,
                    plan.NodeTableName,
                    nodeColumns),
                cancellationToken);
            KustoResultColumn[] edgeColumns =
            [
                new("source_hash", "long"),
                new("target_hash", "long"),
                new("edge_type", "string"),
            ];
            await sink.WriteBatchAsync(
                new KustoGraphExportBatch(
                    KustoGraphExportTableKind.Edges,
                    [["1", "2", "ConnectedTo"]],
                    true,
                    true,
                    plan.EdgeTableName,
                    edgeColumns),
                cancellationToken);

            return new KustoGraphExportSummary(2, 1, TimeSpan.FromMilliseconds(1));
        }
    }

    private sealed class AzureChatSmokeHandler : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.RequestUri?.Host != "synthetic.openai.azure.example" || request.Method != HttpMethod.Post
                || request.RequestUri.AbsolutePath != string.Join('/', string.Empty, "openai", "v1", "chat", "completions"))
            {
                throw new InvalidOperationException("The Azure smoke attempted an unexpected endpoint or method.");
            }

            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            bool streaming = body.RootElement.TryGetProperty("stream", out JsonElement stream) && stream.GetBoolean();
            string expectedToken = streaming ? "synthetic-entra-only" : "synthetic-smoke-only";
            if (request.Headers.Authorization?.Parameter != expectedToken || body.RootElement.GetProperty("model").GetString() != "synthetic-deployment")
            {
                throw new InvalidOperationException("The Azure smoke lost its dedicated credential or pinned deployment.");
            }

            string result = streaming
                ? "data: {\"id\":\"synthetic-chat\",\"object\":\"chat.completion.chunk\",\"created\":0,\"model\":\"synthetic-deployment\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"Synthetic Azure response.\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n"
                : """{"id":"synthetic-chat","object":"chat.completion","created":0,"model":"synthetic-deployment","choices":[{"index":0,"message":{"role":"assistant","content":"Synthetic Azure response."},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}""";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(result, Encoding.UTF8, streaming ? "text/event-stream" : "application/json"),
            };
        }
    }

    private sealed class AzureSmokeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!requestContext.Scopes.SequenceEqual(["https://cognitiveservices.azure.com/.default"]))
            {
                throw new InvalidOperationException("The Azure Entra credential received an unexpected token scope.");
            }

            return new AccessToken("synthetic-entra-only", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}
