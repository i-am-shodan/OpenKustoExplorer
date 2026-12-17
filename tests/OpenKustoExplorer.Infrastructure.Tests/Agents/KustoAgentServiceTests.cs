using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Domain.Schema;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>
/// Verifies requested deliverables, guarded work and independent evidence review.
/// </summary>
public sealed class KustoAgentServiceTests
{
    /// <summary>
    /// Verifies a dashboard goal executes a bounded query, stages its definition and cannot omit review.
    /// </summary>
    /// <param name="useSkills">Whether the real bundled standard packages are prepared for the investigator.</param>
    /// <returns>A task that completes after the reviewed proposal is returned.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DashboardGoalPreviewsStagesCompletesAndIndependentlyReviews(bool useSkills)
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateAdx(new Uri("https://cluster.kusto.windows.net"), "Events");
        KustoDatabaseSchema schema = new(
            "cluster.kusto.windows.net",
            "Events",
            [new KustoTableSchema("Activity", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime)])]);
        KustoAgentRunGrant grant = new(
            [target],
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddHours(1),
            autonomousQueries: true,
            shareResults: true,
            tableScopes: [new KustoAgentTableScope(target, "Activity", "Timestamp")]);
        KustoAgentRunRequest request = new("Build an activity dashboard.", grant, KustoAIProviderKind.OpenAI, "synthetic-model");
        List<string> roles = [];
        List<string> roleInstructions = [];
        List<KustoAgentFrameworkTests.ScriptedChatClient> clients = [];
        int backendCalls = 0;
        int cleanupCalls = 0;
        KustoAgentService service = new(
            (_, role, instructions, scope, tools, _) =>
            {
                roles.Add(role);
                roleInstructions.Add(instructions);
                Assert.DoesNotContain(tools, tool => tool.Name == "run_skill_script");
                if (tools.Any(tool => tool.Name == "load_skill"))
                {
                    Assert.Contains("build-operational-dashboard", instructions, StringComparison.Ordinal);
                }

                KustoAgentFrameworkTests.ScriptedChatClient client = new((messages, options, call) => role switch
                {
                    "Assistant" when call == 1 => Plan("Dashboard"),
                    "Assistant" when call == 2 => Tool("execute_query", new() { ["targetIndex"] = 0, ["query"] = "Activity | count" }),
                    "Assistant" when call == 3 => Tool("stage_dashboard", new()
                    {
                        ["definition"] = """{"title":"Activity","widgets":[{"title":"Activity count","targetIndex":0,"query":"Activity | count","visualization":"Table"}]}""",
                    }),
                    "Assistant" when call == 4 => CompleteArtifact(messages, "Dashboard proposal "),
                    "Assistant" => Reply("The count query completed and its widget is staged."),
                    "Reviewer" => Review(messages, options!, call),
                    _ => throw new InvalidOperationException("Unexpected role."),
                });
                clients.Add(client);
                return Task.FromResult<AIAgent>(KustoAgentFactory.CreateChatAgent(client, role, instructions, scope, tools));
            },
            (_, _) => Task.FromResult(schema),
            (_, query, _) =>
            {
                backendCalls++;
                Assert.Contains("['Timestamp'] < _endTime", query, StringComparison.Ordinal);
                return Task.FromResult(new KustoQueryResult(
                    [new KustoResultTable("Result", [new KustoResultColumn("Count", "long")], [new KustoResultRow(["3"])])],
                    TimeSpan.FromMilliseconds(1)));
            },
            _ =>
            {
                cleanupCalls++;
                foreach (KustoAgentFrameworkTests.ScriptedChatClient client in clients)
                {
                    client.Dispose();
                }

                return ValueTask.CompletedTask;
            },
            skills: useSkills ? KustoAgentBuiltInSkills.Packages : null);

        KustoAgentRunResult result = await service.RunAsync(request);

        Assert.Equal(useSkills ? ["Assistant", "Assistant", "Reviewer"] : ["Assistant", "Reviewer"], roles);
        Assert.Equal(1, backendCalls);
        Assert.Equal(1, cleanupCalls);
        Assert.Contains(roleInstructions, instructions => instructions.Contains("timepivot:", StringComparison.Ordinal));
        Assert.Contains(roleInstructions, instructions => instructions.Contains("numeric measures are not required", StringComparison.Ordinal));
        Assert.Contains(roleInstructions, instructions => instructions.Contains("remote-only let expression", StringComparison.Ordinal));
        Assert.Contains(roleInstructions, instructions => instructions.Contains("Agent-run query admission is a separate stricter policy", StringComparison.Ordinal));
        Assert.Single(result.Evidence);
        Assert.Single(result.Dashboards);
        Assert.NotNull(Assert.Single(result.Tasks).ArtifactId);
        Assert.False(result.IsPartial);
        Assert.Contains("explicit publication", result.Report, StringComparison.Ordinal);
    }

    /// <summary>Verifies writing even multi-statement KQL finishes without execution, a time window or investigative roles.</summary>
    /// <param name="repairInvalidDraft">Whether a schema-invalid first draft requires bounded repair.</param>
    /// <returns>A task that completes after a real locally validated proposal is returned.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueryAuthoringCompletesWithAValidatedArtifactWithoutInvestigation(bool repairInvalidDraft)
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateLocalhost("Scratch");
        KustoDatabaseSchema schema = new("localhost", "Scratch", [new KustoTableSchema("Activity", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime)])]);
        KustoAgentRunGrant grant = new([target], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), timeWindowApproved: false);
        const string Query = "let recent = Activity | where Timestamp > ago(7d);\nrecent | summarize Events=count() by bin(Timestamp, 1d)";
        List<string> roles = [];
        int executions = 0;
        int approvals = 0;
        KustoAgentService service = new(
            (_, role, instructions, scope, tools, _) =>
            {
                roles.Add(role);
                KustoAgentFrameworkTests.ScriptedChatClient client = new((messages, _, call) => AuthorQuery(messages, call, repairInvalidDraft, Query));
                return Task.FromResult<AIAgent>(KustoAgentFactory.CreateChatAgent(client, role, instructions, scope, tools));
            },
            (_, _) => Task.FromResult(schema),
            (_, _, _) =>
            {
                executions++;
                throw new InvalidOperationException("Authoring must not execute a query.");
            });

        KustoAgentRunResult result = await service.RunAsync(new("Write daily event-count KQL.", grant, KustoAIProviderKind.OpenAI, "synthetic"), (_, _) =>
        {
            approvals++;
            return Task.FromResult(true);
        });

        Assert.False(result.IsPartial);
        Assert.Equal(["Assistant"], roles);
        Assert.Equal(0, executions);
        Assert.Equal(0, approvals);
        Assert.Empty(result.Evidence);
        KustoAgentQueryProposal proposal = Assert.Single(result.Queries);
        Assert.Equal(Query, proposal.QueryText);
        Assert.Equal(target, proposal.Target);
        Assert.Null(proposal.EvidenceId);
        Assert.Equal(proposal.Id.ToString("D"), Assert.Single(result.Tasks).ArtifactId);
    }

    /// <summary>Verifies actual query evidence and a report cannot substitute for a separately requested query artifact.</summary>
    /// <returns>A task that completes after bounded attempts leave the missing deliverable explicitly partial.</returns>
    [Fact]
    public async Task MultiOutputGoalCannotCompleteWithOnlyFindings()
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateLocalhost("Scratch");
        KustoDatabaseSchema schema = new("localhost", "Scratch", [new KustoTableSchema("Activity", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime)])]);
        KustoAgentRunGrant grant = new([target], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), autonomousQueries: true, shareResults: true, tableScopes: [new(target, "Activity", "Timestamp")]);
        int executions = 0;
        KustoAgentService service = new(
            (_, role, instructions, scope, tools, _) =>
            {
                Assert.Equal("Assistant", role);
                KustoAgentFrameworkTests.ScriptedChatClient client = new((messages, _, call) => call switch
                {
                    1 => Tool("set_plan", new() { ["definition"] = """[{"id":"deliver","description":"Investigate activity","kind":"Findings"},{"id":"query","description":"Write the reusable detection query","kind":"Query"}]""" }),
                    2 => Tool("execute_query", new() { ["targetIndex"] = 0, ["query"] = "Activity | count" }),
                    3 => CompleteEvidence(messages),
                    _ => Reply("Here are the findings, but I have not created the requested reusable query."),
                });
                return Task.FromResult<AIAgent>(KustoAgentFactory.CreateChatAgent(client, role, instructions, scope, tools));
            },
            (_, _) => Task.FromResult(schema),
            (_, _, _) =>
            {
                executions++;
                return Task.FromResult(new KustoQueryResult([], TimeSpan.Zero));
            });

        KustoAgentRunResult result = await service.RunAsync(new("Investigate activity and write a reusable detection query.", grant, KustoAIProviderKind.OpenAI, "synthetic"));

        Assert.True(result.IsPartial);
        Assert.Equal(1, executions);
        Assert.Empty(result.Queries);
        Assert.Null(result.Tasks.Single(task => task.Id == "query").ArtifactId);
        Assert.Contains("Goal incomplete", result.Report, StringComparison.Ordinal);
    }

    /// <summary>Verifies review defects return to the same worker and a recovered exploratory failure does not force partial completion.</summary>
    /// <returns>A task that completes after corrected findings pass independent review without replay.</returns>
    [Fact]
    public async Task ReviewRequestsBoundedRepairAndCompletionUsesRequiredSuccessfulEvidence()
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateLocalhost("Scratch");
        KustoDatabaseSchema schema = new("localhost", "Scratch", [new KustoTableSchema("Activity", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime)])]);
        KustoAgentRunGrant grant = new([target], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), autonomousQueries: true, shareResults: true, tableScopes: [new(target, "Activity", "Timestamp")]);
        int executions = 0;
        int reviews = 0;
        KustoAgentService service = new(
            (_, role, instructions, scope, tools, _) =>
            {
                int review = role == "Reviewer" ? ++reviews : 0;
                KustoAgentFrameworkTests.ScriptedChatClient client = new((messages, _, call) => role == "Reviewer"
                    ? ReviewCorrection(review, call)
                    : ProduceFindings(messages, call));
                return Task.FromResult<AIAgent>(KustoAgentFactory.CreateChatAgent(client, role, instructions, scope, tools));
            },
            (_, _) => Task.FromResult(schema),
            (_, _, _) => ++executions == 1
                ? Task.FromException<KustoQueryResult>(new InvalidOperationException("Synthetic failure"))
                : Task.FromResult(new KustoQueryResult([], TimeSpan.Zero)));

        KustoAgentRunResult result = await service.RunAsync(new("Investigate activity.", grant, KustoAIProviderKind.OpenAI, "synthetic"));

        Assert.False(result.IsPartial);
        Assert.Equal(2, reviews);
        Assert.Equal(2, executions);
        Assert.NotNull(result.Evidence[0].Error);
        Assert.Equal(result.Evidence[1].Id.ToString("D"), Assert.Single(result.Tasks).ArtifactId);
    }

    /// <summary>Verifies explicit owner resume uses fresh roles, retained budgets and unknown-receipt replay denial.</summary>
    /// <returns>A task that completes after no backend request is repeated.</returns>
    [Fact]
    public async Task FreshSessionResumeDoesNotReplayAnUnknownQueryOrResetReservations()
    {
        string root = Path.Combine(Path.GetTempPath(), "OKE-AgentResume-" + Guid.NewGuid().ToString("N"));
        try
        {
            using KustoAgentRunJournal journal = new(root);
            KustoDataSourceTarget target = KustoDataSourceTarget.CreateAdx(new Uri("https://cluster.kusto.windows.net"), "Events");
            KustoAgentRunGrant grant = new(
                [target],
                DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch.AddHours(1),
                autonomousQueries: true,
                shareResults: true,
                tableScopes: [new KustoAgentTableScope(target, "Activity", "Timestamp")]);
            KustoAgentRunRequest original = new("Inspect activity.", grant, KustoAIProviderKind.OpenAI, "synthetic", keepHistory: true);
            KustoAgentQueryEvidence pending = new(Guid.NewGuid(), target, "Prior unknown dispatch", DateTimeOffset.UnixEpoch, null, "Pending receipt.", KustoAgentQueryOutcome.Pending);
            await journal.SaveAsync(new KustoAgentRunCheckpoint(original, new KustoAgentRunResult(original.RunId, "Interrupted investigation.", [pending], isPartial: true), "Query", DateTimeOffset.UnixEpoch, TimeSpan.FromMinutes(7), 1, 0, 0));
            KustoDatabaseSchema schema = new("cluster.kusto.windows.net", "Events", [new KustoTableSchema("Activity", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime)])]);
            int queries = 0;
            List<KustoAgentFrameworkTests.ScriptedChatClient> clients = [];
            KustoAgentService service = new(
                (_, role, instructions, scope, tools, _) =>
                {
                    Assert.Contains("retained", instructions, StringComparison.OrdinalIgnoreCase);
                    KustoAgentFrameworkTests.ScriptedChatClient client = new((_, options, call) => role switch
                    {
                        "Assistant" when call == 1 => Plan("Findings"),
                        "Assistant" when call == 2 => Tool("execute_query", new() { ["targetIndex"] = 0, ["query"] = "Activity | count" }),
                        _ => Reply("The prior dispatch remains unknown; inspect retained evidence instead of retrying."),
                    });
                    clients.Add(client);
                    return Task.FromResult<AIAgent>(KustoAgentFactory.CreateChatAgent(client, role, instructions, scope, tools));
                },
                (_, _) => Task.FromResult(schema),
                (_, _, _) =>
                {
                    queries++;
                    throw new InvalidOperationException("A prior uncertain target must not execute again.");
                },
                _ =>
                {
                    foreach (KustoAgentFrameworkTests.ScriptedChatClient client in clients)
                    {
                        client.Dispose();
                    }

                    return ValueTask.CompletedTask;
                },
                journal: journal);
            KustoAgentRunRequest resumed = new(original.Goal, grant, original.ProviderKind, original.Model, original.RunId, keepHistory: true, resume: true);

            KustoAgentRunResult result = await service.RunAsync(resumed, (_, _) => Task.FromResult(true));

            Assert.Equal(0, queries);
            Assert.Equal(KustoAgentQueryOutcome.Unknown, Assert.Single(result.Evidence).Outcome);
            Assert.True(result.IsPartial);
            KustoAgentRunCheckpoint checkpoint = Assert.IsType<KustoAgentRunCheckpoint>(await journal.LoadAsync(original.RunId));
            Assert.Equal(1, checkpoint.QueryReservations);
            Assert.True(checkpoint.RemainingActiveTime <= TimeSpan.FromMinutes(7));
            Assert.True(checkpoint.ToolReservations > 0);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    /// <summary>Verifies actual delegated tools expose public progress, questions and non-replayed user steering.</summary>
    /// <returns>A task that completes after the real SDK consumes the user's correction and answer.</returns>
    [Fact]
    public async Task ConversationToolsExposeProgressQuestionsAndSteeringAtActionBoundaries()
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateAdx(new Uri("https://cluster.kusto.windows.net"), "Events");
        KustoDatabaseSchema schema = new("cluster.kusto.windows.net", "Events", [new KustoTableSchema("Activity", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime)])]);
        KustoAgentRunGrant grant = new([target], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1), autonomousQueries: true, shareResults: true, tableScopes: [new(target, "Activity", "Timestamp")]);
        KustoAgentRunRequest request = new("Inspect activity.", grant, KustoAIProviderKind.OpenAI, "synthetic", clientCapabilities: ["conversation.ask", "conversation.steer"]);
        int steeringReads = 0;
        int schemaReads = 0;
        int questions = 0;
        int executions = 0;
        string[] suggestedAnswers = ["Failed events", "All events"];
        List<KustoAgentActivity> activities = [];
        KustoAgentService service = new(
            (_, role, instructions, scope, tools, _) =>
            {
                KustoAgentFrameworkTests.ScriptedChatClient client = new((messages, options, call) => role switch
                {
                    "Assistant" when call == 1 => Tool("get_schema", new() { ["targetIndex"] = 0 }),
                    "Assistant" when call == 2 => SteeringObserved(messages),
                    "Assistant" when call == 3 => Tool("ask_user", new() { ["question"] = "Which events should I investigate?", ["options"] = suggestedAnswers }),
                    "Assistant" when call == 4 => Plan("Findings"),
                    "Assistant" when call == 5 => Tool("execute_query", new() { ["targetIndex"] = 0, ["query"] = "Activity | count" }),
                    "Assistant" when call == 6 => CompleteEvidence(messages),
                    "Reviewer" => Review(messages, options!, call),
                    _ => Reply("Reviewed actual query evidence."),
                });
                return Task.FromResult<AIAgent>(KustoAgentFactory.CreateChatAgent(client, role, instructions, scope, tools));
            },
            (_, _) =>
            {
                schemaReads++;
                return Task.FromResult(schema);
            },
            (_, _, _) =>
            {
                executions++;
                return Task.FromResult(new KustoQueryResult([new KustoResultTable("Count", [new("Count", "long")], [new KustoResultRow(["3"])])], TimeSpan.Zero));
            });

        KustoAgentRunResult result = await service.RunAsync(request, progress: new ActivityProgress(activities.Add), clientTools: (action, question, _) =>
        {
            if (action == "conversation.steer")
            {
                return Task.FromResult(++steeringReads == 1 ? "Focus only on failed events." : string.Empty);
            }

            Assert.Equal("conversation.ask", action);
            KustoAgentQuestion clarification = KustoAgentQuestion.Read(question);
            Assert.Contains("Which events", clarification.Question, StringComparison.Ordinal);
            Assert.Equal(["Failed events", "All events"], clarification.Options);
            questions++;
            return Task.FromResult("Only failed events.");
        });

        Assert.Equal(1, schemaReads);
        Assert.Equal(1, executions);
        Assert.Equal(1, questions);
        Assert.Single(result.Evidence);
        Assert.Contains(activities, activity => activity.Phase == "Assistant" && activity.Message.Contains("failed events", StringComparison.Ordinal));
        Assert.Contains(activities, activity => activity.Phase == "Assistant.delta");
        Assert.False(result.IsPartial);
    }

    /// <summary>Verifies steering received during final narration becomes another real SDK turn, not a lost queue entry.</summary>
    /// <returns>A task that completes after the same coordinator session processes the correction.</returns>
    [Fact]
    public async Task SteeringDuringFinalNarrationContinuesTheSameSdkSession()
    {
        KustoAgentRunRequest request = new("Inspect activity.", new KustoAgentRunGrant([], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)), KustoAIProviderKind.OpenAI, "synthetic", clientCapabilities: ["conversation.steer"]);
        bool correctionPending = false;
        int workerCalls = 0;
        KustoAgentService service = new(
            (_, role, instructions, scope, tools, _) =>
            {
                KustoAgentFrameworkTests.ScriptedChatClient client = new((messages, options, call) =>
                {
                    Assert.Equal("Assistant", role);
                    workerCalls++;
                    if (call == 1)
                    {
                        return Plan("Answer");
                    }

                    if (call == 2)
                    {
                        return Tool("complete_task", new() { ["taskId"] = "deliver", ["artifactId"] = "answer" });
                    }

                    if (call == 3)
                    {
                        correctionPending = true;
                        return Reply("Initial investigation summary.");
                    }

                    Assert.Contains(messages, message => message.Role == ChatRole.User && message.Text.Contains("Focus only on failed events.", StringComparison.Ordinal));
                    return Reply("Corrected investigation: focus only on failed events.");
                });
                return Task.FromResult<AIAgent>(KustoAgentFactory.CreateChatAgent(client, role, instructions, scope, tools));
            },
            (_, _) => throw new InvalidOperationException("No schema request is needed."),
            (_, _, _) => throw new InvalidOperationException("No query was approved."));

        KustoAgentRunResult result = await service.RunAsync(request, clientTools: (_, _, _) =>
        {
            string message = correctionPending ? "Focus only on failed events." : string.Empty;
            correctionPending = false;
            return Task.FromResult(message);
        });

        Assert.Equal(4, workerCalls);
        Assert.False(correctionPending);
        Assert.Empty(result.Evidence);
        Assert.False(result.IsPartial);
        Assert.Contains("Corrected investigation", result.Report, StringComparison.Ordinal);
    }

    /// <summary>Verifies the real SDK waits for a question answer before another action in the same response.</summary>
    /// <returns>A task that completes after the answer releases the subsequent tool call.</returns>
    [Fact]
    public async Task AgentQuestionWaitsBeforeLaterToolCallsInTheSameTurn()
    {
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<string> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        AIFunction question = AIFunctionFactory.Create(
            async (CancellationToken token) =>
            {
                shown.TrySetResult();
                return await answer.Task.WaitAsync(token);
            },
            name: "ask_user");
        AIFunction action = AIFunctionFactory.Create(
            () =>
            {
                Interlocked.Increment(ref calls);
                return "Completed after the answer.";
            },
            name: "inspect_data");
        using KustoAgentToolScope scope = new(["ask_user", "inspect_data"]);
        using KustoAgentFrameworkTests.ScriptedChatClient client = new((_, _, call) => call == 1
            ? new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("question", "ask_user"), new FunctionCallContent("action", "inspect_data")]))
            : Reply("The answer was received and the next action completed."));
        AIAgent agent = KustoAgentFactory.CreateChatAgent(client, "Investigator", "Ask and wait for an answer before the next action.", scope, [question, action]);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        Task<AgentResponse> run = agent.RunAsync("Investigate.", cancellationToken: timeout.Token);
        await shown.Task.WaitAsync(timeout.Token);

        Assert.Equal(0, calls);
        answer.SetResult("Use the approved data.");
        await run;

        Assert.Equal(1, calls);
    }

    private static ChatResponse SteeringObserved(IReadOnlyList<ChatMessage> messages)
    {
        Assert.Contains(messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>(), content => content.Result?.ToString()?.Contains("was not performed", StringComparison.Ordinal) == true);
        return Tool("report_progress", new() { ["update"] = "I will focus on failed events and inspect their count." });
    }

    private static ChatResponse AuthorQuery(IReadOnlyList<ChatMessage> messages, int call, bool repairInvalidDraft, string query)
    {
        if (call == 1)
        {
            return Plan("Query");
        }

        if (repairInvalidDraft && call == 2)
        {
            return Tool("propose_query", new() { ["targetIndex"] = 0, ["title"] = "Daily events", ["query"] = "MissingTable | count" });
        }

        int proposalCall = repairInvalidDraft ? 3 : 2;
        if (call == proposalCall)
        {
            if (repairInvalidDraft)
            {
                Assert.Contains("local validation failed", ResultText(messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Last()), StringComparison.Ordinal);
            }

            return Tool("propose_query", new() { ["targetIndex"] = 0, ["title"] = "Daily events", ["query"] = query });
        }

        return call == proposalCall + 1 ? CompleteArtifact(messages, "Query proposal ") : Reply("The complete query is schema-validated and has not been executed.");
    }

    private static ChatResponse ReviewCorrection(int review, int call)
    {
        string assessment = review == 2 ? "Reviewed bounded findings; no causation inferred." : "Do not infer causation from a count. Correct that claim.";
        return call == 1 ? Tool("submit_review", new() { ["accept"] = review == 2, ["assessment"] = assessment }) : Reply("Verification submitted.");
    }

    private static ChatResponse ProduceFindings(IReadOnlyList<ChatMessage> messages, int call)
    {
        if (call > 5)
        {
            Assert.Contains(messages, message => message.Role == ChatRole.User && message.Text.Contains("Do not infer causation", StringComparison.Ordinal));
            return Reply("The successful count is a bounded observation, not proof of causation.");
        }

        return call switch
        {
            1 => Plan("Findings"),
            2 => Tool("execute_query", new() { ["targetIndex"] = 0, ["query"] = "Activity | take 1" }),
            3 => Tool("execute_query", new() { ["targetIndex"] = 0, ["query"] = "Activity | count" }),
            4 => CompleteEvidence(messages),
            _ => Reply("The count proves causation."),
        };
    }

    private static ChatResponse Plan(string kind) => Tool("set_plan", new()
    {
        ["definition"] = $$"""[{"id":"deliver","description":"Deliver the requested output","kind":"{{kind}}"}]""",
    });

    private static ChatResponse CompleteArtifact(IReadOnlyList<ChatMessage> messages, string marker)
    {
        string text = ResultText(messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Last());
        int start = text.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        string id = Guid.Parse(text.AsSpan(start, 36)).ToString("D");
        return Tool("complete_task", new() { ["taskId"] = "deliver", ["artifactId"] = id });
    }

    private static ChatResponse CompleteEvidence(IReadOnlyList<ChatMessage> messages)
    {
        using JsonDocument evidence = JsonDocument.Parse(ResultText(messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Last()));
        return Tool("complete_task", new() { ["taskId"] = "deliver", ["artifactId"] = evidence.RootElement.GetProperty("evidenceId").GetString() });
    }

    private static string ResultText(FunctionResultContent result) => result.Result is JsonElement { ValueKind: JsonValueKind.String } json
        ? json.GetString()!
        : result.Result?.ToString() ?? string.Empty;

    private static ChatResponse Review(IReadOnlyList<ChatMessage> messages, ChatOptions options, int call)
    {
        Assert.DoesNotContain(options.Tools!, tool => tool.Name == "stage_dashboard");
        Assert.DoesNotContain(options.Tools!, tool => tool.Name == "stage_graph");
        Assert.DoesNotContain(options.Tools!, tool => tool.Name == "investigate");
        Assert.DoesNotContain(options.Tools!, tool => tool.Name is "set_plan" or "complete_task" or "propose_query");
        if (call == 1)
        {
            const string Marker = "Available query evidence IDs: ";
            string prompt = messages.Last(message => message.Role == ChatRole.User).Text;
            int start = prompt.IndexOf(Marker, StringComparison.Ordinal) + Marker.Length;
            return Tool("read_evidence", new() { ["evidenceId"] = Guid.Parse(prompt.AsSpan(start, 36)).ToString("D") });
        }

        if (call == 2)
        {
            return Tool("submit_review", new() { ["accept"] = true, ["assessment"] = "Independent review: the preview supports this count. The staged dashboard still requires explicit publication." });
        }

        return Reply("Independent review: the preview supports this count. The staged dashboard still requires explicit publication.");
    }

    private static ChatResponse Tool(string name, Dictionary<string, object?> arguments)
    {
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"{name}-call", name, arguments)]));
    }

    private static ChatResponse Reply(string text) => new(new ChatMessage(ChatRole.Assistant, text));

    private sealed class ActivityProgress(Action<KustoAgentActivity> report) : IProgress<KustoAgentActivity>
    {
        public void Report(KustoAgentActivity value) => report(value);
    }
}
