using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Kusto.Language;
using OpenKustoExplorer.Portable.Assistance;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>
/// Verifies run tools preserve exact approved execution, independent sharing, and bounded evidence.
/// </summary>
public sealed class KustoAgentRunToolsTests
{
    private static readonly KustoDataSourceTarget Target = KustoDataSourceTarget.CreateAdx(new Uri("https://cluster.kusto.windows.net"), "Events");
    private static readonly KustoDatabaseSchema Schema = new(
        "cluster.kusto.windows.net",
        "Events",
        [new KustoTableSchema("Activity", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime), new KustoColumnSchema("Value", KustoScalarType.Text)])]);

    /// <summary>Verifies query authoring cannot silently turn into execution even with autonomous query permission.</summary>
    /// <returns>A task that completes after no execution receipt or reservation is created.</returns>
    [Fact]
    public async Task AuthoringPlanDeniesExecutionAndCannotClaimAnUnexecutedPreview()
    {
        int executions = 0;
        using KustoAgentRunTools tools = new(
            CreateRequest(),
            (_, _) => Task.FromResult(Schema),
            (_, _, _) =>
            {
                executions++;
                return Task.FromResult(CreateResult(1));
            });
        await InvokeAsync(tools, "set_plan", new() { ["definition"] = """[{"id":"query","description":"Write KQL","kind":"Query"}]""" });

        await Assert.ThrowsAsync<InvalidOperationException>(() => ExecuteAsync(tools));
        await InvokeAsync(tools, "propose_query", new() { ["targetIndex"] = 0, ["title"] = "Activity", ["query"] = "Activity | count" });
        KustoAgentQueryProposal proposal = Assert.Single(tools.Queries);
        await InvokeAsync(tools, "set_plan", new() { ["definition"] = """[{"id":"query","description":"Test KQL","kind":"Query","requiresExecution":true}]""" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeAsync(tools, "complete_task", new() { ["taskId"] = "query", ["artifactId"] = proposal.Id.ToString("D") }));

        Assert.Equal(0, executions);
        Assert.Equal(0, tools.QueryReservations);
        Assert.Empty(tools.Evidence);
        Assert.Null(Assert.Single(tools.Tasks).ArtifactId);
    }

    /// <summary>Verifies a missing time window is selected at actual execution and invalid answers cannot reach the backend.</summary>
    /// <param name="validWindow">Whether the frontend returns a permitted execution period.</param>
    /// <returns>A task that completes after exact UTC bounds or explicit rejection are verified.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecutionSelectsItsWindowLazilyWithoutResettingPermissions(bool validWindow)
    {
        KustoAgentRunGrant grant = new([Target], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), autonomousQueries: true, shareResults: true, tableScopes: [new(Target, "Activity", "Timestamp")], timeWindowApproved: false);
        KustoAgentRunRequest request = new("Inspect activity.", grant, KustoAIProviderKind.OpenAI, "synthetic", clientCapabilities: ["conversation.time"]);
        int questions = 0;
        int executions = 0;
        using KustoAgentRunTools tools = new(
            request,
            (_, _) => Task.FromResult(Schema),
            (_, query, _) =>
            {
                executions++;
                Assert.Contains("1970-01-03", query, StringComparison.Ordinal);
                Assert.Contains("1970-01-10", query, StringComparison.Ordinal);
                return Task.FromResult(CreateResult(1));
            },
            clientTools: (action, _, _) =>
            {
                Assert.Equal("conversation.time", action);
                questions++;
                return Task.FromResult(validWindow
                    ? """{"startUtc":"1970-01-03T00:00:00Z","endUtc":"1970-01-10T00:00:00Z"}"""
                    : """{"startUtc":"1970-01-03T00:00:00Z","endUtc":"1971-01-10T00:00:00Z"}""");
            });
        Assert.Equal(0, questions);
        if (validWindow)
        {
            await ExecuteAsync(tools);
            Assert.True(tools.EffectiveGrant.TimeWindowApproved);
            Assert.True(tools.EffectiveGrant.AutonomousQueries);
            Assert.True(tools.EffectiveGrant.ShareResults);
            Assert.Equal(1, executions);
            Assert.Equal(1, tools.QueryReservations);
        }
        else
        {
            await Assert.ThrowsAsync<ArgumentException>(() => ExecuteAsync(tools));
            Assert.False(tools.EffectiveGrant.TimeWindowApproved);
            Assert.Equal(0, executions);
            Assert.Equal(0, tools.QueryReservations);
        }

        Assert.Equal(1, questions);
    }

    /// <summary>Verifies a proposal can claim execution only from an exact confirmed preview, never an uncertain receipt.</summary>
    /// <param name="outcome">The retained preview outcome.</param>
    /// <param name="sameQuery">Whether the proposed KQL matches the exact executed expression.</param>
    /// <returns>A task that completes after a verified preview link or explicit rejection.</returns>
    [Theory]
    [InlineData(KustoAgentQueryOutcome.Completed, true)]
    [InlineData(KustoAgentQueryOutcome.Completed, false)]
    [InlineData(KustoAgentQueryOutcome.Unknown, true)]
    public async Task QueryProposalRequiresAnExactConfirmedExecutionReceipt(KustoAgentQueryOutcome outcome, bool sameQuery)
    {
        KustoAgentRunRequest request = CreateRequest();
        const string Query = "Activity | take 10";
        KustoAgentQueryEvidence evidence = new(Guid.NewGuid(), Target, KustoAgentQueryPolicy.Prepare(Query, Target, Schema, request.Grant), DateTimeOffset.UnixEpoch, CreateResult(1), null, outcome);
        KustoAgentRunCheckpoint restored = new(request, new KustoAgentRunResult(request.RunId, "Retained preview.", [evidence]), "Paused", DateTimeOffset.UnixEpoch, TimeSpan.FromMinutes(5), 1, 0, 0);
        using KustoAgentRunTools tools = new(request, (_, _) => Task.FromResult(Schema), (_, _, _) => throw new InvalidOperationException("Reading a prior preview must not replay it."), restored: restored);
        await InvokeAsync(tools, "set_plan", new() { ["definition"] = """[{"id":"query","description":"Produce tested KQL","kind":"Query","requiresExecution":true}]""" });
        AIFunctionArguments arguments = new() { ["targetIndex"] = 0, ["title"] = "Activity", ["query"] = sameQuery ? Query : "Activity | take 5", ["evidenceId"] = evidence.Id.ToString("D") };
        if (outcome == KustoAgentQueryOutcome.Completed && sameQuery)
        {
            await InvokeAsync(tools, "propose_query", arguments);
            KustoAgentQueryProposal proposal = Assert.Single(tools.Queries);
            Assert.Equal(evidence.Id, proposal.EvidenceId);
            await InvokeAsync(tools, "complete_task", new() { ["taskId"] = "query", ["artifactId"] = proposal.Id.ToString("D") });
            Assert.Equal(proposal.Id.ToString("D"), Assert.Single(tools.Tasks).ArtifactId);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeAsync(tools, "propose_query", arguments));
            Assert.Empty(tools.Queries);
            Assert.Null(Assert.Single(tools.Tasks).ArtifactId);
        }

        Assert.Equal(1, tools.QueryReservations);
    }

    /// <summary>
    /// Verifies the backend receives the exact time-bounded query retained in evidence.
    /// </summary>
    /// <returns>A task that completes after a successful scoped request.</returns>
    [Fact]
    public async Task SuccessfulQueryRetainsItsExactBoundedRequest()
    {
        string executed = string.Empty;
        using KustoAgentRunTools tools = new(
            CreateRequest(),
            (_, _) => Task.FromResult(Schema),
            (_, query, _) =>
            {
                executed = query;
                return Task.FromResult(CreateResult(1));
            });

        JsonElement result = Assert.IsType<JsonElement>(await ExecuteAsync(tools));

        KustoAgentQueryEvidence retained = Assert.Single(tools.Evidence);
        Assert.Equal(executed, retained.QueryText);
        Assert.Contains("['Timestamp'] >= _startTime", executed, StringComparison.Ordinal);
        Assert.Contains(retained.Id.ToString(), result.GetString(), StringComparison.Ordinal);
        Assert.Null(retained.Error);
    }

    /// <summary>Verifies an independently approved longer window reaches actual query preparation without resetting reservations.</summary>
    /// <returns>A task that completes after the backend receives the expanded exact UTC bounds.</returns>
    [Fact]
    public async Task ApprovedLongerWindowIsUsedByTheNextQuery()
    {
        DateTimeOffset end = DateTimeOffset.UnixEpoch.AddDays(7);
        KustoAgentRunGrant grant = new([Target], end.AddDays(-1), end, autonomousQueries: true, shareResults: true, maximumQueries: 3, tableScopes: [new(Target, "Activity", "Timestamp")]);
        KustoAgentRunRequest request = new("Investigate the last seven days.", grant, KustoAIProviderKind.OpenAI, "synthetic-model");
        string executed = string.Empty;
        using KustoAgentRunTools tools = new(
            request,
            (_, _) => Task.FromResult(Schema),
            (_, query, _) =>
            {
                executed = query;
                return Task.FromResult(CreateResult(1));
            },
            (_, _) => Task.FromResult(true));
        AIFunction extend = tools.CreateTools().Single(tool => tool.Name == "request_time_window");

        await extend.InvokeAsync(new AIFunctionArguments { ["lookbackHours"] = 168d });
        Assert.Equal(0, tools.QueryReservations);
        await ExecuteAsync(tools);

        Assert.Contains("1970-01-01", executed, StringComparison.Ordinal);
        Assert.Contains("1970-01-08", executed, StringComparison.Ordinal);
        Assert.Equal(DateTimeOffset.UnixEpoch, tools.EffectiveGrant.StartUtc);
        Assert.Equal(end, tools.EffectiveGrant.EndUtc);
        Assert.Equal(1, tools.QueryReservations);
        Assert.Equal(3, tools.EffectiveGrant.MaximumQueries);
    }

    /// <summary>
    /// Verifies result-sharing denial prevents execution instead of merely hiding the final answer.
    /// </summary>
    /// <returns>A task that completes after the backend remains untouched.</returns>
    [Fact]
    public async Task MissingResultConsentPreventsDataAccess()
    {
        int calls = 0;
        using KustoAgentRunTools tools = new(
            CreateRequest(shareResults: false),
            (_, _) => Task.FromResult(Schema),
            (_, _, _) =>
            {
                calls++;
                return Task.FromResult(CreateResult(1));
            });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ExecuteAsync(tools));

        Assert.Equal(0, calls);
        Assert.Empty(tools.Evidence);
    }

    /// <summary>
    /// Verifies supervised execution defaults to denial without an explicit approval response.
    /// </summary>
    /// <returns>A task that completes after the proposed action is denied.</returns>
    [Fact]
    public async Task SupervisedQueryRequiresExactActionApproval()
    {
        int calls = 0;
        string reviewed = string.Empty;
        using KustoAgentRunTools tools = new(
            CreateRequest(autonomous: false),
            (_, _) => Task.FromResult(Schema),
            (_, _, _) =>
            {
                calls++;
                return Task.FromResult(CreateResult(1));
            },
            (detail, _) =>
            {
                reviewed = detail;
                return Task.FromResult(false);
            });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ExecuteAsync(tools));

        Assert.Contains("['Timestamp'] < _endTime", reviewed, StringComparison.Ordinal);
        Assert.Equal(0, calls);
        Assert.Empty(tools.Evidence);
    }

    /// <summary>
    /// Verifies the query-request budget is independent of model tool-call counts.
    /// </summary>
    /// <returns>A task that completes after the second request is denied.</returns>
    [Fact]
    public async Task QueryBudgetIsEnforcedBeforeASecondBackendCall()
    {
        int calls = 0;
        using KustoAgentRunTools tools = new(
            CreateRequest(maximumQueries: 1),
            (_, _) => Task.FromResult(Schema),
            (_, _, _) =>
            {
                calls++;
                return Task.FromResult(CreateResult(1));
            });
        await ExecuteAsync(tools);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ExecuteAsync(tools));

        Assert.Equal(1, calls);
        Assert.Single(tools.Evidence);
    }

    /// <summary>
    /// Verifies failures are retained without reflecting provider secrets into model output.
    /// </summary>
    /// <returns>A task that completes after a sanitized failure is retained.</returns>
    [Fact]
    public async Task BackendFailureRetainsSanitizedEvidence()
    {
        using KustoAgentRunTools tools = new(
            CreateRequest(),
            (_, _) => Task.FromResult(Schema),
            (_, _, _) => throw new InvalidOperationException("secret-token-in-provider-error"));

        JsonElement response = Assert.IsType<JsonElement>(await ExecuteAsync(tools));

        KustoAgentQueryEvidence retained = Assert.Single(tools.Evidence);
        Assert.Null(retained.Result);
        Assert.DoesNotContain("secret-token", retained.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", response.GetString()!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies retention limits are explicit and original full cell values remain available locally.
    /// </summary>
    /// <returns>A task that completes after capture limits are checked.</returns>
    [Fact]
    public async Task RetainedRowsAreBoundedAndLabeledLimited()
    {
        using KustoAgentRunTools tools = new(
            CreateRequest(),
            (_, _) => Task.FromResult(Schema),
            (_, _, _) => Task.FromResult(CreateResult(501)));

        await ExecuteAsync(tools);

        KustoQueryResult retained = Assert.Single(tools.Evidence).Result!;
        Assert.Equal(500, retained.Tables[0].Rows.Count);
        Assert.Equal(KustoQueryResultCompleteness.RecordLimitReached, retained.Completeness);
    }

    /// <summary>
    /// Verifies staging cannot publish or introduce unexecuted widget queries.
    /// </summary>
    /// <returns>A task that completes after an evidence-backed definition is staged.</returns>
    [Fact]
    public async Task DashboardStagingRequiresAnExactSuccessfulPreview()
    {
        using KustoAgentRunTools tools = new(
            CreateRequest(),
            (_, _) => Task.FromResult(Schema),
            (_, _, _) => Task.FromResult(CreateResult(1)));
        AIFunction stage = tools.CreateTools().Single(tool => tool.Name == "stage_dashboard");
        const string definition = """{"title":"Activity dashboard","widgets":[{"title":"Recent activity","targetIndex":0,"query":"Activity | take 10","visualization":"Table"}]}""";
        AIFunctionArguments arguments = new() { ["definition"] = definition };
        await Assert.ThrowsAsync<InvalidOperationException>(() => stage.InvokeAsync(arguments).AsTask());
        await ExecuteAsync(tools);

        await stage.InvokeAsync(arguments);

        OpenKustoExplorer.Application.Dashboards.KustoDashboard dashboard = Assert.Single(tools.Dashboards);
        Assert.Contains("['Timestamp'] >= _startTime", dashboard.Widgets[0].QueryText, StringComparison.Ordinal);
        Assert.DoesNotContain("let _startTime", dashboard.Widgets[0].QueryText, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromMinutes(5), dashboard.Widgets[0].RefreshInterval);
    }

    /// <summary>
    /// Verifies canceled backend requests remain metadata-only evidence rather than disappearing.
    /// </summary>
    /// <returns>A task that completes after canceled provenance is checked.</returns>
    [Fact]
    public async Task CanceledBackendRequestRetainsItsExactHistory()
    {
        int calls = 0;
        using KustoAgentRunTools tools = new(
            CreateRequest(),
            (_, _) => Task.FromResult(Schema),
            (_, _, token) =>
            {
                calls++;
                return Task.FromCanceled<KustoQueryResult>(new CancellationToken(true));
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExecuteAsync(tools));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ExecuteAsync(tools));

        KustoAgentQueryEvidence retained = Assert.Single(tools.Evidence);
        Assert.Null(retained.Result);
        Assert.Contains("canceled or timed out", retained.Error, StringComparison.Ordinal);
        Assert.Equal(1, calls);
    }

    /// <summary>Verifies the uncertain dispatch receipt is checkpointed before any backend call.</summary>
    /// <returns>A task that completes after pending and completed receipts are observed in order.</returns>
    [Fact]
    public async Task QueryDispatchRequiresAStoredPendingReceiptBeforeBackendAccess()
    {
        KustoAgentRunTools? current = null;
        List<KustoAgentQueryOutcome> stored = [];
        using KustoAgentRunTools tools = new(
            CreateRequest(),
            (_, _) => Task.FromResult(Schema),
            (_, _, _) =>
            {
                Assert.Equal([KustoAgentQueryOutcome.Pending], stored);
                return Task.FromResult(CreateResult(1));
            },
            checkpoint: _ =>
            {
                if (current!.Evidence.Count > 0)
                {
                    stored.Add(Assert.Single(current.Evidence).Outcome);
                }

                return Task.CompletedTask;
            });
        current = tools;

        await ExecuteAsync(tools);

        Assert.Equal([KustoAgentQueryOutcome.Pending, KustoAgentQueryOutcome.Completed], stored);
        Assert.Equal(1, tools.QueryReservations);
    }

    /// <summary>Verifies approved schema and real stored-function metadata need no row access.</summary>
    /// <returns>A task that completes after metadata and invalid-target checks.</returns>
    [Fact]
    public async Task SchemaInspectionReturnsActualMetadataWithoutExecutingQueries()
    {
        KustoDatabaseSchema schema = new(Schema.ClusterName, Schema.DatabaseName, Schema.Tables, [new KustoFunctionSchema("Recent", "(limit:int)", "Activity | take limit", "Investigations", "Actual stored definition.")]);
        using KustoAgentRunTools tools = new(CreateRequest(shareResults: false), (_, _) => Task.FromResult(schema), (_, _, _) => throw new InvalidOperationException("Metadata must not execute a query."));

        string result = Text(await InvokeAsync(tools, "get_schema", new() { ["targetIndex"] = 0 }));

        Assert.Contains("Activity", result, StringComparison.Ordinal);
        Assert.Contains("Timestamp", result, StringComparison.Ordinal);
        Assert.Contains("Recent(limit:int)", result, StringComparison.Ordinal);
        Assert.Contains("Activity | take limit", result, StringComparison.Ordinal);
        Assert.Equal(0, tools.QueryReservations);
        Assert.Empty(tools.Evidence);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => InvokeAsync(tools, "get_schema", new() { ["targetIndex"] = -1 }));
    }

    /// <summary>Verifies fixed operations use full typed retained cells rather than model preview text.</summary>
    /// <returns>A task that completes after full-value, JSON, null and lineage checks.</returns>
    [Fact]
    public async Task EvidenceCellProcessingUsesTheFullRetainedSource()
    {
        string full = new('a', 800);
        full += "source-tail";
        const string json = """{"nested":{"value":9007199254740993}}""";
        KustoQueryResult result = new(
            [
                new KustoResultTable(
                "Primary",
                [new("Value", "string"), new("Payload", "dynamic"), new("Missing", "string")],
                [new KustoResultRow([new KustoResultValue(full, null, false), new KustoResultValue(json, json, false), new KustoResultValue(string.Empty, "null", true)])]),
            ],
            TimeSpan.Zero);
        using KustoAgentRunTools tools = new(CreateRequest(), (_, _) => Task.FromResult(Schema), (_, _, _) => Task.FromResult(result));
        await ExecuteAsync(tools);
        Guid id = Assert.Single(tools.Evidence).Id;
        string preview = Text(await InvokeAsync(tools, "read_evidence", new() { ["evidenceId"] = id.ToString() }));
        Assert.DoesNotContain("source-tail", preview, StringComparison.Ordinal);

        string upper = Text(await InvokeAsync(tools, "process_evidence_cell", new() { ["evidenceId"] = id.ToString(), ["row"] = 0, ["column"] = 0, ["operation"] = "upper" }));
        string number = Text(await InvokeAsync(tools, "process_evidence_cell", new() { ["evidenceId"] = id.ToString(), ["row"] = 0, ["column"] = 1, ["operation"] = "json", ["path"] = "[\"nested\",\"value\"]" }));
        string missing = Text(await InvokeAsync(tools, "process_evidence_cell", new() { ["evidenceId"] = id.ToString(), ["row"] = 0, ["column"] = 2, ["operation"] = "upper" }));

        Assert.Contains("SOURCE-TAIL", upper, StringComparison.Ordinal);
        Assert.Contains(id.ToString(), upper, StringComparison.Ordinal);
        Assert.Contains("9007199254740993", number, StringComparison.Ordinal);
        Assert.Contains("null, not empty or missing", missing, StringComparison.Ordinal);
        Assert.Equal(full, Assert.Single(tools.Evidence).Result!.Tables[0].Rows[0].ResultValues[0].DisplayText);
        await Assert.ThrowsAsync<ArgumentException>(() => InvokeAsync(tools, "process_evidence_cell", new() { ["evidenceId"] = id.ToString(), ["row"] = 1, ["column"] = 0, ["operation"] = "upper" }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => InvokeAsync(tools, "read_evidence", new() { ["evidenceId"] = "not-an-id" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeAsync(tools, "read_evidence", new() { ["evidenceId"] = Guid.NewGuid().ToString() }));
    }

    /// <summary>Verifies exact capability names, bounded JSON and replies cannot bypass the local-context boundary.</summary>
    /// <returns>A task that completes after context admission and negative paths.</returns>
    [Fact]
    public async Task LocalContextRequiresAnExactCapabilityAndBoundedJson()
    {
        int calls = 0;
        string reply = "Approved untrusted tab snapshot.";
        using KustoAgentRunTools tools = new(
            CreateRequest(capabilities: ["workspace.read", "graph.stage"]),
            (_, _) => Task.FromResult(Schema),
            (_, _, _) => throw new InvalidOperationException("No query was requested."),
            clientTools: (action, parameters, _) =>
            {
                Assert.Equal("workspace.read", action);
                Assert.Equal("{}", parameters);
                calls++;
                return Task.FromResult(reply);
            });
        Assert.Equal(reply, Text(await InvokeAsync(tools, "use_context", new() { ["action"] = "workspace.read", ["parameters"] = "{}" })));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => InvokeAsync(tools, "use_context", new() { ["action"] = "workspace.result", ["parameters"] = "{}" }));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => InvokeAsync(tools, "use_context", new() { ["action"] = "graph.stage", ["parameters"] = "{}" }));
        await Assert.ThrowsAnyAsync<JsonException>(() => InvokeAsync(tools, "use_context", new() { ["action"] = "workspace.read", ["parameters"] = "not-json" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeAsync(tools, "use_context", new() { ["action"] = "workspace.read", ["parameters"] = new string(' ', 16_385) }));
        reply = new string('x', 16_385);
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeAsync(tools, "use_context", new() { ["action"] = "workspace.read", ["parameters"] = "{}" }));
        Assert.Equal(2, calls);
    }

    /// <summary>Verifies graph staging forwards only retained observed rows and verifies the local draft receipt.</summary>
    /// <returns>A task that completes after staging, deduplication and forged-receipt rejection.</returns>
    [Fact]
    public async Task GraphStagingPinsActualEvidenceAndRejectsSubstitutedReceipts()
    {
        const string mapping = """{"sourceColumn":"Source","targetColumn":"Target","relationshipColumn":"Relationship","sourceType":"Device","targetType":"Process"}""";
        KustoAgentRunRequest request = CreateRequest(capabilities: ["graph.stage"]);
        Guid graph = Guid.NewGuid();
        Guid generation = Guid.NewGuid();
        bool incorrect = false;
        KustoAgentRunTools? current = null;
        KustoQueryResult result = new([new KustoResultTable("Primary", [new("Source", "string"), new("Target", "string"), new("Relationship", "string")], [new KustoResultRow(["device-a", "process-b", "started"])])], TimeSpan.Zero);
        using KustoAgentRunTools tools = new(
            request,
            (_, _) => Task.FromResult(Schema),
            (_, _, _) => Task.FromResult(result),
            clientTools: (action, parameters, _) =>
            {
                Assert.Equal("graph.stage", action);
                using JsonDocument payload = JsonDocument.Parse(parameters);
                Assert.Equal(mapping, payload.RootElement.GetProperty("mapping").GetString());
                KustoAgentQueryEvidence supplied = Assert.Single(KustoAgentRunJson.ReadResult(Encoding.UTF8.GetBytes(payload.RootElement.GetProperty("evidence").GetRawText())).Evidence);
                Assert.Equal(Assert.Single(current!.Evidence).QueryText, supplied.QueryText);
                Guid draft = KustoAgentGraphDraft.Create(request.RunId, supplied, mapping).Ingestion.Id;
                return Task.FromResult(new JsonObject
                {
                    ["draftId"] = incorrect ? Guid.NewGuid() : draft,
                    ["sourceGraphId"] = graph,
                    ["sourceGenerationId"] = generation,
                    ["sourceIngestionRevision"] = 3,
                }.ToJsonString());
            });
        current = tools;
        await ExecuteAsync(tools);
        KustoAgentQueryEvidence evidence = Assert.Single(tools.Evidence);
        AIFunctionArguments arguments = new() { ["evidenceId"] = evidence.Id, ["mapping"] = mapping };

        await InvokeAsync(tools, "stage_graph", arguments);
        await InvokeAsync(tools, "stage_graph", arguments);

        KustoAgentGraphProposal proposal = Assert.Single(tools.GraphProposals);
        Assert.Equal(graph, proposal.GraphId);
        Assert.Equal(generation, proposal.GenerationId);
        Assert.Equal(3, proposal.IngestionRevision);
        incorrect = true;
        await Assert.ThrowsAsync<InvalidDataException>(() => InvokeAsync(tools, "stage_graph", arguments));
        Assert.Single(tools.GraphProposals);
    }

    /// <summary>Verifies the aggregate evidence payload cap stays explicit after eight retained results.</summary>
    /// <returns>A task that completes after the ninth query retains metadata but no additional rows.</returns>
    [Fact]
    public async Task AggregateEvidenceLimitKeepsReceiptsWithoutMoreRowPayloads()
    {
        using KustoAgentRunTools tools = new(CreateRequest(), (_, _) => Task.FromResult(Schema), (_, _, _) => Task.FromResult(CreateResult(1)));
        for (int index = 0; index < 9; index++)
        {
            await ExecuteAsync(tools);
        }

        Assert.Equal(9, tools.QueryReservations);
        Assert.Equal(9, tools.Evidence.Count);
        Assert.Equal(8, tools.Evidence.Count(item => item.Result!.Tables[0].Rows.Count == 1));
        Assert.Empty(tools.Evidence[^1].Result!.Tables[0].Rows);
        Assert.Equal(KustoQueryResultCompleteness.RecordLimitReached, tools.Evidence[^1].Result!.Completeness);
    }

    private static string Text(object? result) => Assert.IsType<JsonElement>(result).GetString()!;

    private static async Task<object?> InvokeAsync(KustoAgentRunTools tools, string name, AIFunctionArguments arguments)
        => await tools.CreateTools().Single(tool => tool.Name == name).InvokeAsync(arguments);

    private static async Task<object?> ExecuteAsync(KustoAgentRunTools tools)
    {
        if (tools.Tasks.Count == 0)
        {
            await InvokeAsync(tools, "set_plan", new() { ["definition"] = """[{"id":"findings","description":"Inspect activity","kind":"Findings"}]""" });
        }

        AIFunction execute = tools.CreateTools().Single(tool => tool.Name == "execute_query");
        return await execute.InvokeAsync(new AIFunctionArguments { ["targetIndex"] = 0, ["query"] = "Activity | take 10" });
    }

    private static KustoAgentRunRequest CreateRequest(bool autonomous = true, bool shareResults = true, int maximumQueries = 10, IReadOnlyList<string>? capabilities = null)
    {
        KustoAgentRunGrant grant = new(
            [Target],
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddHours(1),
            autonomousQueries: autonomous,
            shareResults: shareResults,
            maximumQueries: maximumQueries,
            tableScopes: [new KustoAgentTableScope(Target, "Activity", "Timestamp")]);
        return new KustoAgentRunRequest("Inspect synthetic activity.", grant, KustoAIProviderKind.OpenAI, "synthetic-model", clientCapabilities: capabilities);
    }

    private static KustoQueryResult CreateResult(int count)
    {
        return new KustoQueryResult(
            [new KustoResultTable("Result", [new KustoResultColumn("Value", "string")], Enumerable.Range(0, count).Select(value => new KustoResultRow([value.ToString(System.Globalization.CultureInfo.InvariantCulture)])))],
            TimeSpan.FromMilliseconds(1));
    }
}
