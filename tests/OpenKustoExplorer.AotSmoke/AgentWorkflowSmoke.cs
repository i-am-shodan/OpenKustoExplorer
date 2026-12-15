using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Graph;
using OpenKustoExplorer.Portable.Graphs;

namespace OpenKustoExplorer.AotSmoke;

/// <summary>Exercises the actual SDK Agent workflow and durable public receipts in the published executable.</summary>
internal static class AgentWorkflowSmoke
{
    /// <summary>Completes a synthetic dashboard goal and independently reads its actual retained evidence.</summary>
    /// <returns>A task that completes after query, artifact, skills and journal assertions.</returns>
    internal static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "OKE-NativeAgent-" + Guid.NewGuid().ToString("N"));
        try
        {
            using KustoAgentRunJournal journal = new(root);
            KustoDataSourceTarget target = KustoDataSourceTarget.CreateAdx(new UriBuilder(Uri.UriSchemeHttps, "synthetic.kusto.windows.net").Uri, "Telemetry");
            KustoDatabaseSchema schema = new("synthetic.kusto.windows.net", "Telemetry", [new KustoTableSchema("Activity", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime)])]);
            KustoAgentRunGrant grant = new([target], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1), autonomousQueries: true, shareResults: true, tableScopes: [new(target, "Activity", "Timestamp")]);
            KustoAgentRunRequest request = new("Build an observed activity dashboard.", grant, KustoAIProviderKind.OpenAI, "synthetic-native", clientCapabilities: ["conversation.ask"], keepHistory: true);
            int queries = 0;
            int reviews = 0;
            int questions = 0;
            KustoAgentService service = new(
                (_, role, instructions, scope, tools, _) =>
                {
                    if (role == "Reviewer")
                    {
                        reviews++;
                        if (tools.Any(tool => tool.Name is "stage_dashboard" or "stage_graph"))
                        {
                            throw new InvalidOperationException("The native reviewer acquired artifact staging authority.");
                        }
                    }

                    return Task.FromResult<AIAgent>(KustoAgentFactory.CreateChatAgent(new ScenarioClient(role), role, instructions, scope, tools));
                },
                (_, _) => Task.FromResult(schema),
                (_, query, _) =>
                {
                    queries++;
                    if (!query.Contains("['Timestamp'] < _endTime", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("The native Agent query lost its approved UTC predicate.");
                    }

                    return Task.FromResult(new KustoQueryResult([new KustoResultTable("Observed", [new("Count", "long")], [new KustoResultRow(["3"])])], TimeSpan.Zero));
                },
                skills: KustoAgentBuiltInSkills.Packages,
                journal: journal);
            KustoAgentRunResult result = await service.RunAsync(request, (_, _) => Task.FromResult(true), clientTools: (action, parameters, _) =>
            {
                KustoAgentQuestion question = KustoAgentQuestion.Read(parameters);
                if (action != "conversation.ask" || question.Options.Count != 2)
                {
                    throw new InvalidOperationException("The Agent question lost its suggested answers.");
                }

                questions++;
                return Task.FromResult(question.Options[0]);
            }).ConfigureAwait(false);
            KustoAgentRunCheckpoint? checkpoint = await journal.LoadAsync(request.RunId).ConfigureAwait(false);
            if (!IsCompletedDashboardRun(result, checkpoint, queries, reviews, questions))
            {
                throw new InvalidOperationException("The native Agent workflow did not preserve goal completion, observed evidence, review and durable receipts.");
            }

            await CheckGraphAsync(request.RunId, target).ConfigureAwait(false);
            Console.WriteLine("Native Agent goal completion, query, skills, dashboard, graph publication and journal smoke passed.");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private static bool IsCompletedDashboardRun(KustoAgentRunResult result, KustoAgentRunCheckpoint? checkpoint, int queries, int reviews, int questions)
        => queries == 1 && reviews == 1 && questions == 1 && !result.IsPartial && result.Evidence.Count == 1 && result.Dashboards.Count == 1
            && checkpoint?.QueryReservations == 1 && result.Report.Contains("Independent native review", StringComparison.Ordinal);

    private static async Task CheckGraphAsync(Guid runId, KustoDataSourceTarget target)
    {
        using JsonGraphStore live = await JsonGraphStore.CreateAsync(new SnapshotStore()).ConfigureAwait(false);
        GraphStateSummary original = await live.GetStateAsync().ConfigureAwait(false);
        KustoQueryResult rows = new([new KustoResultTable("Observed", [new("Source", "string"), new("Target", "string"), new("Action", "string")], [new KustoResultRow(["alice@example.com", "host-1", "AuthenticatedTo"])])], TimeSpan.Zero);
        KustoAgentQueryEvidence evidence = new(Guid.NewGuid(), target, "let _startTime=datetime(1970-01-01); let _endTime=datetime(1970-01-02); (Activity | where Timestamp >= _startTime and Timestamp < _endTime) | take 1", DateTimeOffset.UnixEpoch, rows, null);
        const string Mapping = """{"sourceColumn":"Source","targetColumn":"Target","relationshipColumn":"Action","sourceType":"User","targetType":"Host"}""";
        GraphImportBatch draft = KustoAgentGraphDraft.Create(runId, evidence, Mapping);
        KustoAgentGraphProposal proposal = new(draft.Ingestion.Id, evidence.Id, Mapping, original.GraphId, original.GenerationId, original.IngestionCount);
        using IKustoAgentGraphWorkspace workspace = await KustoAgentGraphWorkspace.CreateAsync(live, runId).ConfigureAwait(false);
        await workspace.RestoreDraftAsync(proposal, evidence).ConfigureAwait(false);
        if ((await live.GetStateAsync().ConfigureAwait(false)).IngestionCount != 0)
        {
            throw new InvalidOperationException("Native graph staging mutated live observations.");
        }

        await workspace.PublishAsync(proposal.Id).ConfigureAwait(false);
        await workspace.PublishAsync(proposal.Id).ConfigureAwait(false);
        GraphStateSummary published = await live.GetStateAsync().ConfigureAwait(false);
        if (published.IngestionCount != 1 || published.RelationshipCount != 1 || published.GraphId != original.GraphId)
        {
            throw new InvalidOperationException("Native graph publication lost its source pin or replayed a write.");
        }
    }

    private sealed class SnapshotStore : IGraphSnapshotStore
    {
        private string? json;

        public Task<string?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(json);

        public Task SaveAsync(string snapshotJson, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            json = snapshotJson;
            return Task.CompletedTask;
        }
    }

    private sealed class ScenarioClient(string role) : IChatClient
    {
        private static readonly string[] QuestionOptions = ["Preview an activity count", "Inspect graph observations"];
        private int calls;

        public void Dispose()
        {
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int call = Interlocked.Increment(ref calls);
            ChatResponse response = role switch
            {
                "Assistant" when call == 1 => Tool("set_plan", new() { ["definition"] = """[{"id":"dashboard","description":"Build the observed activity dashboard","kind":"Dashboard"}]""" }),
                "Assistant" when call == 2 => Tool("ask_user", new() { ["question"] = "Which activity should I inspect?", ["options"] = QuestionOptions }),
                "Assistant" when call == 3 => Tool("execute_query", new() { ["targetIndex"] = 0, ["query"] = "Activity | count" }),
                "Assistant" when call == 4 => Tool("stage_dashboard", new() { ["definition"] = """{"title":"Native activity","widgets":[{"title":"Observed count","targetIndex":0,"query":"Activity | count","visualization":"Table"}]}""" }),
                "Assistant" when call == 5 => CompleteDashboard(messages),
                "Assistant" => Reply("The retained count is three; the existing dashboard definition is staged, not published."),
                "Reviewer" when call == 1 => ReadEvidence(messages),
                "Reviewer" when call == 2 => Tool("submit_review", new() { ["accept"] = true, ["assessment"] = "Independent native review checked retained query evidence. Publication still requires explicit user review." }),
                "Reviewer" => Reply("Independent native review checked retained query evidence. Publication still requires explicit user review."),
                _ => throw new InvalidOperationException("Unexpected native Agent role."),
            };
            return Task.FromResult(response);
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            foreach (ChatResponseUpdate update in response.ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

        private static ChatResponse Reply(string text) => new(new ChatMessage(ChatRole.Assistant, text));

        private static ChatResponse Tool(string name, Dictionary<string, object?> arguments)
            => new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(name + "-native", name, arguments)]));

        private static ChatResponse CompleteDashboard(IEnumerable<ChatMessage> messages)
        {
            FunctionResultContent result = messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Last();
            string text = result.Result is JsonElement { ValueKind: JsonValueKind.String } json ? json.GetString()! : result.Result?.ToString() ?? string.Empty;
            const string Marker = "Dashboard proposal ";
            int start = text.IndexOf(Marker, StringComparison.Ordinal) + Marker.Length;
            return Tool("complete_task", new() { ["taskId"] = "dashboard", ["artifactId"] = Guid.Parse(text.AsSpan(start, 36)).ToString("D") });
        }

        private static ChatResponse ReadEvidence(IEnumerable<ChatMessage> messages)
        {
            const string Marker = "Available query evidence IDs: ";
            string prompt = messages.Last(message => message.Role == ChatRole.User).Text;
            int start = prompt.IndexOf(Marker, StringComparison.Ordinal) + Marker.Length;
            Guid id = Guid.Parse(prompt.AsSpan(start, 36));
            return Tool("read_evidence", new() { ["evidenceId"] = id.ToString("D") });
        }
    }
}
