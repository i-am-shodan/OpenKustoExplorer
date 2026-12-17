using System.IO.Compression;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Dashboards;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Graph;
using OpenKustoExplorer.Portable.Assistance;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Workbench;

/// <summary>
/// Verifies shared goal/scope/approval state does not silently widen execution or sharing.
/// </summary>
public sealed class KustoAgentRunViewModelTests
{
    private const string SecurityInvestigationPrompt = """
        There is a new PHP 0day CVE-2026-109618 / CVE-2026-109619

        Links:
        * https://www.php.net/archive/2026.php#2026-10-20-1
        * https://discourse.roots.io/t/upgrading-php-on-trellis-servers-for-the-oct-21-security-release/30439/4
        * https://x.com/J4ck3LSyN/status/2112703096443097263?s=20
        * https://www.huntress.com/blog/php2shell-leaked-critical-php-vulnerabilities
        * https://watchtowr.com/intelligence/php-cve-2026-109618-faq/
        * https://ma.ttias.be/php-cve-2026-109618-early-mitigation/
        * https://www.vincentschmalbach.com/cve-2026-109618-and-cve-2026-109619-what-you-should-do-now/
        * https://raw.githubusercontent.com/php/php-src/PHP-8.5/main/rfc1867.c

        POST request with headers containing multipart/form-data. And fields like PHP_SESSION_UPLOAD_PROGRESS and PHPSESSID. Look in RawData LoginRelatedInformation for these fields and see if we can come up with a detection query from our data
        """;

    private static readonly KustoDataSourceTarget Target = KustoDataSourceTarget.CreateAdx(new Uri("https://cluster.kusto.windows.net"), "Events");
    private static readonly KustoDatabaseSchema Schema = new(
        "cluster.kusto.windows.net",
        "Events",
        [new KustoTableSchema("Activity", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime)])]);

    /// <summary>Verifies raw tool identifiers are replaced by useful purposes while retaining inspectable context.</summary>
    [Fact]
    public void ToolMessagesExplainTheirPurposeAndKeepTechnicalDetailsSeparate()
    {
        KustoAgentChatMessageViewModel message = new("Tool", "read_evidence\nGoal: Inspect failed sign-ins.\nClusters: cluster.kusto.windows.net\nevidenceId: synthetic-evidence");

        Assert.Equal("Inspecting query results", message.Title);
        Assert.Contains("queries that actually ran", message.DisplayText, StringComparison.Ordinal);
        Assert.DoesNotContain("read_evidence", message.DisplayText, StringComparison.Ordinal);
        Assert.True(message.IsOperation);
        Assert.True(message.HasContext);
        Assert.True(message.IsStatus);
        Assert.False(message.IsNarrative);
        Assert.False(message.HasOutcome);
        Assert.Contains("Inspect failed sign-ins.", message.DisplayText, StringComparison.Ordinal);
        Assert.Contains("cluster.kusto.windows.net", message.DisplayText, StringComparison.Ordinal);
        Assert.Contains("synthetic-evidence", message.Details, StringComparison.Ordinal);
        Assert.NotEqual(new KustoAgentChatMessageViewModel("You", "Inspect these results.").BackgroundHex, message.BackgroundHex);
    }

    /// <summary>Verifies compact URL approval state clears when either decision completes.</summary>
    [Fact]
    public void UrlApprovalUsesACompactReviewAndRecordsRejection()
    {
        KustoAgentChatMessageViewModel message = new("Approval required", "Please approve access to https://public.example/source", isPending: true);

        Assert.True(message.IsUrlApproval);
        Assert.False(message.IsDetailedApproval);
        message.Complete("Rejected");
        Assert.False(message.IsUrlApproval);
        Assert.False(message.IsDetailedApproval);
        Assert.Equal("Rejected", message.Outcome);
    }

    /// <summary>Verifies selecting a suggestion waits for explicit Continue and can submit only once.</summary>
    [Fact]
    public void QuestionSuggestionsWaitForExplicitSingleUseSubmission()
    {
        List<string> answers = [];
        KustoAgentQuestionViewModel question = new("What time span should I use?", ["24 hours", "7 days", "30 days"], answers.Add);
        Assert.Null(question.SelectedOption);
        Assert.False(question.SubmitCommand.CanExecute(null));

        question.SelectedOption = "7 days";

        Assert.Empty(answers);
        Assert.True(question.SubmitCommand.CanExecute(null));
        question.SubmitCommand.Execute(null);
        question.SubmitCommand.Execute(null);
        Assert.Equal(["7 days"], answers);
        Assert.False(question.IsPending);
    }

    /// <summary>Verifies custom text replaces a suggestion rather than accidentally submitting both.</summary>
    [Fact]
    public void CustomQuestionAnswerClearsSelectionAndPreservesExactUserText()
    {
        string? answer = null;
        KustoAgentQuestionViewModel question = new("What period?", ["24 hours", "7 days"], value => answer = value);
        question.SelectedOption = "24 hours";

        question.CustomAnswer = "  From 2026-10-01 to 2026-10-05  ";

        Assert.Null(question.SelectedOption);
        question.SubmitCommand.Execute(null);
        Assert.Equal("From 2026-10-01 to 2026-10-05", answer);
    }

    /// <summary>Verifies a canceled picker cannot answer another pending question.</summary>
    [Fact]
    public void CompletedQuestionCannotSubmitAStaleAnswer()
    {
        KustoAgentQuestionViewModel question = new("What period?", ["24 hours", "7 days"], _ => throw new InvalidOperationException("A stale answer must not be delivered."));
        question.SelectedOption = "7 days";
        question.Complete();

        question.SubmitCommand.Execute(null);

        Assert.False(question.SubmitCommand.CanExecute(null));
    }

    /// <summary>
    /// Verifies scope refresh never guesses a table selection or event-time column.
    /// </summary>
    [Fact]
    public void RefreshRequiresExplicitTableAndTimestampSelection()
    {
        using KustoAgentRunViewModel viewModel = Create(new StubAgentService());

        viewModel.RefreshScopeCommand.Execute(null);

        KustoAgentTableScopeViewModel table = Assert.Single(viewModel.Tables);
        Assert.False(table.IsSelected);
        Assert.Null(table.SelectedTimestampColumn);
        Assert.Equal(["Timestamp"], table.TimestampColumns);
        Assert.False(viewModel.AutonomousQueries);
        Assert.False(viewModel.ShareResults);
    }

    /// <summary>
    /// Verifies selected scope and independent sharing/autonomy choices are captured once per run.
    /// </summary>
    /// <returns>A task that completes after the service receives the immutable request.</returns>
    [Fact]
    public async Task RunCapturesOnlyExplicitSelections()
    {
        StubAgentService service = new();
        using KustoAgentRunViewModel viewModel = Create(service);
        Prepare(viewModel);
        viewModel.ShareResults = true;

        await viewModel.RunCommand.ExecuteAsync(null);

        KustoAgentRunRequest request = Assert.IsType<KustoAgentRunRequest>(service.Request);
        Assert.Equal("Build a dashboard.", request.Goal);
        Assert.False(request.Grant.AutonomousQueries);
        Assert.True(request.Grant.ShareResults);
        Assert.Equal("Timestamp", Assert.Single(request.Grant.TableScopes).TimestampColumn);
        Assert.Equal("Completed", viewModel.StatusText);
        Assert.False(viewModel.IsRunning);
    }

    /// <summary>Verifies follow-up prompts preserve earlier conversation entries instead of replacing a report.</summary>
    /// <returns>A task that completes after two independently bounded turns.</returns>
    [Fact]
    public async Task ConversationRetainsPromptsAndReportsAcrossTurns()
    {
        using KustoAgentRunViewModel viewModel = Create(new StubAgentService());
        Prepare(viewModel);

        await viewModel.RunCommand.ExecuteAsync(null);
        viewModel.Goal = "Compare the findings with the previous day.";
        await viewModel.RunCommand.ExecuteAsync(null);

        Assert.Equal(["Build a dashboard.", "Compare the findings with the previous day."], viewModel.Messages.Where(message => message.Role == "You").Select(message => message.Text));
        Assert.Equal(2, viewModel.Messages.Count(message => message.Role == "Assistant"));
    }

    /// <summary>Verifies query authoring skips time scoping and retains exact structured draft context for follow-ups.</summary>
    /// <returns>A task that completes after a follow-up reads the prior artifact without query evidence.</returns>
    [Fact]
    public async Task QueryAuthoringNeedsNoTimePickerAndFollowUpsReadThePreviousArtifact()
    {
        KustoAgentQueryProposal proposal = new(Guid.NewGuid(), Target, "Activity count", "Activity | count");
        int turns = 0;
        string previousGoal = string.Empty;
        string previousQuery = string.Empty;
        int investigations = 0;
        StubAgentService service = new()
        {
            InspectContext = async (invoke, token) =>
            {
                if (++turns == 2)
                {
                    previousGoal = await invoke("conversation.goal", "{}", token);
                    previousQuery = await invoke("conversation.goal", $$"""{"queryId":"{{proposal.Id:D}}"}""", token);
                }
            },
            CreateReply = request => new(request.RunId, "KQL ready; not executed.", [], queries: [proposal], tasks: [new("query", "Write the query", KustoAgentTaskKind.Query, ArtifactId: proposal.Id.ToString("D"))]),
        };
        using KustoAgentRunViewModel viewModel = new(
            service,
            () => [(Target, Schema)],
            _ => Task.FromResult((KustoAIProviderKind.OpenAI, "synthetic")),
            (_, _) => Task.CompletedTask,
            completeInvestigation: (_, _) => investigations++);
        viewModel.Input = "Write an activity-count query.";

        await viewModel.SendCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.False(service.Request!.Grant.TimeWindowApproved);
        Assert.DoesNotContain(viewModel.Messages, message => message.Role == "Question");
        Assert.Equal("Completed", viewModel.StatusText);
        Assert.Same(proposal, Assert.Single(viewModel.Queries));
        Assert.Empty(viewModel.Evidence);
        Assert.Equal(0, investigations);
        viewModel.Input = "Now group that query by day.";
        await viewModel.SendCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Contains(proposal.Id.ToString("D"), previousGoal, StringComparison.Ordinal);
        Assert.Contains("Write the query", previousGoal, StringComparison.Ordinal);
        Assert.Contains(proposal.QueryText, previousQuery, StringComparison.Ordinal);
        viewModel.NewConversationCommand.Execute(null);
        Assert.Empty(viewModel.Queries);
        Assert.Empty(viewModel.Tasks);
    }

    /// <summary>Verifies a real frontend question can be answered while the original send remains active.</summary>
    /// <returns>A task that completes after the answer reaches the active service.</returns>
    [Fact]
    public async Task ComposerAnswersTheActiveAgentQuestion()
    {
        StubAgentService service = new() { AskQuestion = true };
        using KustoAgentRunViewModel viewModel = Create(service);
        Prepare(viewModel);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, arguments) =>
        {
            if (arguments.PropertyName == nameof(viewModel.HasPendingQuestion) && viewModel.HasPendingQuestion)
            {
                shown.TrySetResult();
            }
        };
        viewModel.Input = "Investigate activity during the last 24 hours.";
        Task run = viewModel.SendCommand.ExecuteAsync(null);
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(60));

        viewModel.Input = "Focus on failed authentications.";
        Assert.True(viewModel.SendCommand.CanExecute(null));
        await viewModel.SendCommand.ExecuteAsync(null);
        await run;

        Assert.Equal("Focus on failed authentications.", service.Answer);
        Assert.False(viewModel.HasPendingQuestion);
        Assert.Contains(viewModel.Messages, message => message.Role == "Question" && message.Outcome == "Answered");
    }

    /// <summary>Verifies missing time context is requested only when the running service needs query execution.</summary>
    /// <returns>A task that completes after the answer reaches the execution boundary.</returns>
    [Fact]
    public async Task MissingTimeRangeWaitsAtExecutionRatherThanBlockingGoalInterpretation()
    {
        StubAgentService service = new() { RequestTimeWindow = true };
        using KustoAgentRunViewModel viewModel = Create(service);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, arguments) =>
        {
            if (arguments.PropertyName == nameof(viewModel.HasPendingQuestion) && viewModel.HasPendingQuestion)
            {
                shown.TrySetResult();
            }
        };
        viewModel.Input = "Investigate failed authentications.";
        Task running = viewModel.SendCommand.ExecuteAsync(null);
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.NotNull(service.Request);
        Assert.False(service.Request.Grant.TimeWindowApproved);
        Assert.False(running.IsCompleted);
        Assert.Contains("What time span", viewModel.Messages[1].Text, StringComparison.Ordinal);
        viewModel.Input = "Use seven days.";
        await viewModel.SendCommand.ExecuteAsync(null);
        await running.WaitAsync(TimeSpan.FromSeconds(60));

        KustoAgentRunRequest request = Assert.IsType<KustoAgentRunRequest>(service.Request);
        Assert.False(request.Grant.TimeWindowApproved);
        Assert.Equal(TimeSpan.FromDays(7), service.ExecutionWindow!.Value.EndUtc - service.ExecutionWindow.Value.StartUtc);
        Assert.False(viewModel.HasPendingQuestion);
    }

    /// <summary>Verifies a real security-investigation prompt reaches scoping without interpreting CVE IDs or URL dates as time bounds.</summary>
    /// <param name="autonomous">Whether the conversation uses automatic query approval.</param>
    /// <returns>A task that completes after the user supplies the missing time range.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SecurityPromptWithUrlsReachesQuestionAndPreservesTheFullRequest(bool autonomous)
    {
        StubAgentService service = new() { RequestTimeWindow = true };
        using KustoAgentRunViewModel viewModel = Create(service);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, arguments) =>
        {
            if (arguments.PropertyName == nameof(viewModel.HasPendingQuestion) && viewModel.HasPendingQuestion)
            {
                shown.TrySetResult();
            }
        };
        viewModel.AutonomousQueries = autonomous;
        viewModel.Input = SecurityInvestigationPrompt;
        Task run = viewModel.SendCommand.ExecuteAsync(null);
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.NotNull(service.Request);
        Assert.False(service.Request.Grant.TimeWindowApproved);
        Assert.Empty(viewModel.ErrorText);
        KustoAgentQuestionViewModel question = Assert.IsType<KustoAgentQuestionViewModel>(viewModel.CurrentQuestion);
        question.SelectedOption = "30 days";
        question.SubmitCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(SecurityInvestigationPrompt, service.Request.Goal);
        Assert.Equal(TimeSpan.FromDays(30), service.ExecutionWindow!.Value.EndUtc - service.ExecutionWindow.Value.StartUtc);
        Assert.Equal("Completed", viewModel.StatusText);
    }

    /// <summary>Verifies the initial picker offers three real durations and only Continue resumes investigation.</summary>
    /// <returns>A task that completes after the selected duration becomes the query grant.</returns>
    [Fact]
    public async Task InitialQuestionPickerSubmitsTheSelectedDurationToTheWaitingRun()
    {
        StubAgentService service = new() { RequestTimeWindow = true };
        using KustoAgentRunViewModel viewModel = Create(service);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, arguments) =>
        {
            if (arguments.PropertyName == nameof(viewModel.HasPendingQuestion) && viewModel.HasPendingQuestion)
            {
                shown.TrySetResult();
            }
        };
        viewModel.Input = "Investigate activity.";
        Task run = viewModel.SendCommand.ExecuteAsync(null);
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(60));
        KustoAgentQuestionViewModel question = Assert.IsType<KustoAgentQuestionViewModel>(viewModel.CurrentQuestion);
        Assert.Equal(["24 hours", "7 days", "30 days"], question.Options);

        question.SelectedOption = "7 days";
        Assert.NotNull(service.Request);
        Assert.Null(service.ExecutionWindow);
        question.SubmitCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(TimeSpan.FromDays(7), service.ExecutionWindow!.Value.EndUtc - service.ExecutionWindow.Value.StartUtc);
        Assert.Null(viewModel.CurrentQuestion);
        Assert.False(question.IsPending);
    }

    /// <summary>Verifies an explicit prompt period is respected without asking it again.</summary>
    /// <param name="period">The explicit relative or absolute period.</param>
    /// <param name="hours">The expected grant duration.</param>
    /// <returns>A task that completes after the provider receives the specified range.</returns>
    [Theory]
    [InlineData("during the last 48 hours", 48)]
    [InlineData("over the last seven days", 168)]
    [InlineData("from 2026-10-01 to 2026-10-08", 168)]
    public async Task PromptTimeRangeDoesNotAskTheSameQuestionAgain(string period, int hours)
    {
        StubAgentService service = new();
        using KustoAgentRunViewModel viewModel = Create(service);
        viewModel.Input = "Investigate failed authentications " + period;

        await viewModel.SendCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(TimeSpan.FromHours(hours), service.Request!.Grant.EndUtc - service.Request.Grant.StartUtc);
        Assert.DoesNotContain(viewModel.Messages, message => message.Role == "Question");
    }

    /// <summary>Verifies canceling execution scoping restores the conversation without selecting a window.</summary>
    /// <returns>A task that completes after the unanswered scope question is canceled.</returns>
    [Fact]
    public async Task CancelingExecutionTimeQuestionDoesNotSelectAWindow()
    {
        StubAgentService service = new() { RequestTimeWindow = true };
        using KustoAgentRunViewModel viewModel = Create(service);
        viewModel.PropertyChanged += (_, arguments) =>
        {
            if (arguments.PropertyName == nameof(viewModel.HasPendingQuestion) && viewModel.HasPendingQuestion)
            {
                viewModel.CancelCommand.Execute(null);
            }
        };
        viewModel.Input = "Investigate failed logins.";

        await viewModel.SendCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.NotNull(service.Request);
        Assert.Null(service.ExecutionWindow);
        Assert.Equal("Canceled", viewModel.StatusText);
        Assert.False(viewModel.IsRunning);
        Assert.False(viewModel.HasPendingQuestion);
    }

    /// <summary>Verifies ambiguous or invalid scope answers keep the conversation waiting rather than guessing.</summary>
    /// <param name="answer">The unsupported first answer.</param>
    /// <returns>A task that completes after a second clear answer is accepted.</returns>
    [Theory]
    [InlineData("A while")]
    [InlineData("-5 hours")]
    [InlineData("90 days")]
    public async Task UnclearTimeAnswerAsksAgainWithoutStartingWork(string answer)
    {
        StubAgentService service = new() { RequestTimeWindow = true };
        using KustoAgentRunViewModel viewModel = Create(service);
        viewModel.PropertyChanged += (_, arguments) =>
        {
            if (arguments.PropertyName == nameof(viewModel.HasPendingQuestion) && viewModel.HasPendingQuestion)
            {
                Assert.NotNull(service.Request);
                viewModel.Input = viewModel.Messages.Count(message => message.Role == "Question") == 1 ? answer : "48 hours";
                viewModel.SendCommand.Execute(null);
            }
        };
        viewModel.Input = "Investigate failed logins.";

        await viewModel.SendCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(2, viewModel.Messages.Count(message => message.Role == "Question"));
        Assert.Equal(TimeSpan.FromHours(48), service.ExecutionWindow!.Value.EndUtc - service.ExecutionWindow.Value.StartUtc);
    }

    /// <summary>Verifies query autonomy is an explicit conversation command and resets for a fresh conversation.</summary>
    /// <returns>A task that completes after permission commands have been handled locally.</returns>
    [Fact]
    public async Task YoloCommandDoesNotStartAProviderAndResetsWithNewConversation()
    {
        StubAgentService service = new();
        using KustoAgentRunViewModel viewModel = Create(service);
        viewModel.Input = "/yolo";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(viewModel.AutonomousQueries);
        Assert.Null(service.Request);
        viewModel.NewConversationCommand.Execute(null);
        Assert.False(viewModel.AutonomousQueries);
        Assert.Empty(viewModel.Messages);
    }

    /// <summary>Verifies a chat request needs no table checklist or per-run capability toggles.</summary>
    /// <returns>A task that completes after automatic loaded scope reaches the provider.</returns>
    [Fact]
    public async Task ChatAutomaticallyOffersLoadedScopeAndConversationTools()
    {
        StubAgentService service = new();
        using KustoAgentRunViewModel viewModel = Create(service);
        viewModel.Input = "Investigate activity during the last 24 hours.";

        await viewModel.SendCommand.ExecuteAsync(null);

        KustoAgentRunRequest request = Assert.IsType<KustoAgentRunRequest>(service.Request);
        Assert.Equal("Timestamp", Assert.Single(request.Grant.TableScopes).TimestampColumn);
        Assert.Contains(Target, request.Grant.Targets);
        Assert.True(request.Grant.ShareResults);
        Assert.False(request.Grant.AutonomousQueries);
        Assert.Contains("conversation.ask", request.ClientCapabilities);
        Assert.NotNull(request.PublicResearchBrief);
        Assert.False(viewModel.ShareResults);
    }

    /// <summary>Verifies /yolo bypasses only exact query approval, not independent actions or data consent.</summary>
    /// <param name="query">Whether the pending action is an exact read-only KQL request.</param>
    /// <returns>A task that completes after the appropriate inline decision.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task YoloOnlyBypassesExactQueryApproval(bool query)
    {
        StubAgentService service = new() { RequireApproval = true, ApprovalDetail = query ? "Execute read-only query on approved target:\nActivity | count" : "Publish a dashboard?" };
        using KustoAgentRunViewModel viewModel = Create(service);
        viewModel.ShareResults = true;
        viewModel.Input = "/yolo";
        await viewModel.SendCommand.ExecuteAsync(null);
        viewModel.PropertyChanged += (_, arguments) =>
        {
            if (arguments.PropertyName == nameof(viewModel.HasPendingApproval) && viewModel.HasPendingApproval)
            {
                Assert.False(query);
                viewModel.DenyCommand.Execute(null);
            }
        };
        viewModel.Input = "Investigate activity during the last 24 hours.";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(query, service.Approved);
        Assert.False(service.Request!.Grant.AutonomousQueries);
        Assert.Contains(viewModel.Messages, message => message.Role == (query ? "Query approved (/yolo)" : "Approval required"));
    }

    /// <summary>
    /// Verifies denying a pending exact action sends a negative decision back to the host service.
    /// </summary>
    /// <returns>A task that completes after the denied action is resolved.</returns>
    [Fact]
    public async Task PendingActionCanBeInspectedAndDenied()
    {
        StubAgentService service = new() { RequireApproval = true };
        using KustoAgentRunViewModel viewModel = Create(service);
        Prepare(viewModel);
        TaskCompletionSource shown = new(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, arguments) =>
        {
            if (arguments.PropertyName == nameof(viewModel.HasPendingApproval) && viewModel.HasPendingApproval)
            {
                shown.TrySetResult();
            }
        };
        Task run = viewModel.RunCommand.ExecuteAsync(null);
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Contains("Activity | count", viewModel.ApprovalText, StringComparison.Ordinal);
        viewModel.DenyCommand.Execute(null);
        await run;

        Assert.False(service.Approved);
        Assert.False(viewModel.HasPendingApproval);
        KustoAgentChatMessageViewModel approval = Assert.Single(viewModel.Messages, message => message.Role == "Approval required");
        Assert.Contains("Activity | count", approval.Text, StringComparison.Ordinal);
        Assert.False(approval.IsPending);
        Assert.Equal("Denied", approval.Outcome);
    }

    /// <summary>
    /// Verifies a denied action keeps its outcome when the UI context runs posted work out of order.
    /// </summary>
    /// <returns>A task that completes after the denied action is resolved.</returns>
    [Fact]
    public async Task DeniedActionOutcomeDoesNotDependOnPostedWorkOrder()
    {
        StubAgentService service = new() { RequireApproval = true };
        ReversingSynchronizationContext context = new();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        KustoAgentRunViewModel viewModel;
        try
        {
            viewModel = Create(service);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        using (viewModel)
        {
            Prepare(viewModel);
            context.RunPending();
            Task run;
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                // Run continuations also flow through the reversing context, so nothing advances unpumped.
                run = viewModel.RunCommand.ExecuteAsync(null);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }

            await PumpUntilAsync(context, () => viewModel.HasPendingApproval);

            viewModel.DenyCommand.Execute(null);
            await PumpUntilAsync(context, () => run.IsCompleted);
            await run;
            context.RunPending();

            KustoAgentChatMessageViewModel approval = Assert.Single(viewModel.Messages, message => message.Role == "Approval required");
            Assert.False(approval.IsPending);
            Assert.Equal("Denied", approval.Outcome);
        }
    }

    /// <summary>Verifies invalid time bounds never reach the provider and leave controls usable.</summary>
    /// <param name="hours">The invalid user input.</param>
    /// <returns>A task that completes after validation denies the run.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(721)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task InvalidTimeScopeNeverStartsAProvider(double hours)
    {
        StubAgentService service = new();
        using KustoAgentRunViewModel viewModel = Create(service);
        Prepare(viewModel);
        viewModel.LookbackHours = hours;

        await viewModel.RunCommand.ExecuteAsync(null);

        Assert.Null(service.Request);
        Assert.Equal("Failed", viewModel.StatusText);
        Assert.NotEmpty(viewModel.ErrorText);
        Assert.False(viewModel.IsRunning);
        Assert.True(viewModel.RefreshScopeCommand.CanExecute(null));
    }

    /// <summary>Verifies separate research consent requires an explicit public brief before provider access.</summary>
    /// <returns>A task that completes after the empty public brief is rejected.</returns>
    [Fact]
    public async Task PublicResearchRequiresItsOwnNonemptyBrief()
    {
        StubAgentService service = new();
        using KustoAgentRunViewModel viewModel = Create(service);
        Prepare(viewModel);
        viewModel.AllowPublicResearch = true;

        await viewModel.RunCommand.ExecuteAsync(null);

        Assert.Null(service.Request);
        Assert.Equal("Failed", viewModel.StatusText);
        Assert.False(viewModel.HasPendingApproval);
    }

    /// <summary>Verifies cancellation ends the actual pending action and resets approval controls.</summary>
    /// <returns>A task that completes after the pending user decision is canceled.</returns>
    [Fact]
    public async Task CancelStopsThePendingDecisionAndRestoresRunControls()
    {
        StubAgentService service = new() { RequireApproval = true };
        using KustoAgentRunViewModel viewModel = Create(service);
        Prepare(viewModel);
        viewModel.PropertyChanged += (_, arguments) =>
        {
            if (arguments.PropertyName == nameof(viewModel.HasPendingApproval) && viewModel.HasPendingApproval)
            {
                Assert.False(viewModel.RunCommand.CanExecute(null));
                viewModel.CancelCommand.Execute(null);
            }
        };

        await viewModel.RunCommand.ExecuteAsync(null);

        Assert.Equal("Canceled", viewModel.StatusText);
        Assert.False(viewModel.IsRunning);
        Assert.False(viewModel.HasPendingApproval);
        Assert.Empty(viewModel.ApprovalText);
        Assert.True(viewModel.RunCommand.CanExecute(null));
    }

    /// <summary>Verifies loading history is passive and only an explicit resume invokes the owning callback.</summary>
    /// <returns>A task that completes after passive load, resume and reviewed deletion.</returns>
    [Fact]
    public async Task HistoryPreviewDoesNotExecuteAndResumePreservesTheCheckpoint()
    {
        MemoryHistory history = new();
        KustoAgentRunCheckpoint? resumed = null;
        using KustoAgentHistoryViewModel viewModel = new(
            history,
            (checkpoint, _) =>
            {
                resumed = checkpoint;
                return Task.CompletedTask;
            },
            (_, _) => Task.FromResult(true));
        Assert.Empty(viewModel.Preview);
        Assert.False(viewModel.ResumeCommand.CanExecute(null));
        await viewModel.RefreshCommand.ExecuteAsync(null);
        viewModel.Selected = Assert.Single(viewModel.Runs);
        await viewModel.LoadCommand.ExecuteAsync(null);

        Assert.Null(resumed);
        Assert.Contains("Retained reviewed report", viewModel.Preview, StringComparison.Ordinal);
        await viewModel.ResumeCommand.ExecuteAsync(null);
        Assert.Same(history.Checkpoint, resumed);
        await viewModel.DeleteCommand.ExecuteAsync(null);
        Assert.True(history.Deleted);
        Assert.Empty(viewModel.Runs);
        Assert.Empty(viewModel.Preview);
    }

    /// <summary>Verifies explicit management decisions remain distinct from per-run selection.</summary>
    /// <returns>A task that completes after reviewed enablement, invalidation, export and removal.</returns>
    [Fact]
    public async Task ExtensionManagementKeepsTrustEnablementAndRunSelectionSeparate()
    {
        using KustoAgentExtensionService service = ExtensionService();
        List<string> decisions = [];
        using KustoAgentExtensionsViewModel viewModel = new(service, (text, _) =>
        {
            decisions.Add(text);
            return Task.FromResult(true);
        });
        Assert.True(viewModel.IsAvailable);
        Assert.False(viewModel.SupportsLocalProcesses);
        Assert.False(viewModel.ImportCommand.CanExecute(null));
        Assert.False(viewModel.TrustCommand.CanExecute(null));
        viewModel.ViewIndex = 1;
        viewModel.DefinitionText = KustoAgentExtensionJson.WriteSkill(Skill("Inspect approved primary cells."));
        await viewModel.ImportCommand.ExecuteAsync(null);
        viewModel.Selected = Assert.Single(viewModel.VisibleItems);
        Assert.Empty(viewModel.CaptureSelections());
        Assert.False(viewModel.Selected.Info.IsTrusted);
        await viewModel.TrustCommand.ExecuteAsync(null);
        Assert.True(viewModel.Selected.Info.IsTrusted);
        await viewModel.InspectCommand.ExecuteAsync(null);
        Assert.True(viewModel.Selected.Info.IsReviewed);
        Assert.Contains("Inspect approved primary cells", viewModel.ReviewText, StringComparison.Ordinal);
        await viewModel.ToggleEnabledCommand.ExecuteAsync(null);
        Assert.True(viewModel.Selected.Info.IsEnabled);
        Assert.Empty(viewModel.CaptureSelections());
        viewModel.Selected.IsSelectedForRun = true;
        KustoAgentExtensionSelection selection = Assert.Single(viewModel.CaptureSelections());
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(selection.ContentHash, Assert.Single(viewModel.CaptureSelections()).ContentHash);
        await viewModel.ExportCommand.ExecuteAsync(null);
        Assert.Equal(selection.ContentHash, KustoAgentExtensionJson.ReadSkill(viewModel.DefinitionText).ContentHash);
        await viewModel.ToggleEnabledCommand.ExecuteAsync(null);
        Assert.False(viewModel.Selected.Info.IsEnabled);
        Assert.Empty(viewModel.CaptureSelections());
        Assert.Equal(3, decisions.Count);
        await service.ImportSkillAsync(Skill("Changed instructions require new review."));
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.False(viewModel.Selected.Info.IsReviewed);
        Assert.NotEqual(selection.ContentHash, viewModel.Selected.Info.ContentHash);
        await viewModel.RemoveCommand.ExecuteAsync(null);
        Assert.Empty(viewModel.Items);
        viewModel.ViewIndex = 0;
        viewModel.DefinitionText = """{"id":"intel","name":"Intel","transport":"http","endpoint":"https://intel.example/mcp","tools":["lookup"]}""";
        await viewModel.ImportCommand.ExecuteAsync(null);
        Assert.False(Assert.Single(viewModel.VisibleItems).IsSkill);
        viewModel.ViewIndex = 1;
        Assert.Empty(viewModel.VisibleItems);
        Assert.Null(viewModel.Selected);
        Assert.Empty(viewModel.ErrorText);
    }

    /// <summary>Verifies management never interprets a denied review as permission.</summary>
    /// <param name="action">The independently denied action.</param>
    /// <returns>A task that completes after unchanged owner authority is confirmed.</returns>
    [Theory]
    [InlineData("trust")]
    [InlineData("inspect")]
    [InlineData("enable")]
    [InlineData("remove")]
    public async Task DeniedExtensionReviewsDoNotChangeOwnerAuthority(string action)
    {
        using KustoAgentExtensionService service = ExtensionService();
        await service.ImportSkillAsync(Skill("Read retained values only."));
        KustoAgentExtensionInfo imported = Assert.Single(await service.GetAsync());
        if (action is "inspect" or "enable")
        {
            await service.TrustAsync(imported.Id, imported.ContentHash);
        }

        if (action == "enable")
        {
            await service.InspectAsync(imported.Id, imported.ContentHash);
        }

        KustoAgentExtensionInfo before = Assert.Single(await service.GetAsync());
        int decisions = 0;
        using KustoAgentExtensionsViewModel viewModel = new(service, (_, _) =>
        {
            decisions++;
            return Task.FromResult(false);
        });
        viewModel.ViewIndex = 1;
        await viewModel.RefreshCommand.ExecuteAsync(null);
        viewModel.Selected = Assert.Single(viewModel.VisibleItems);
        IAsyncRelayCommand command = action switch
        {
            "trust" => viewModel.TrustCommand,
            "inspect" => viewModel.InspectCommand,
            "enable" => viewModel.ToggleEnabledCommand,
            _ => viewModel.RemoveCommand,
        };

        await command.ExecuteAsync(null);

        KustoAgentExtensionInfo after = Assert.Single(await service.GetAsync());
        Assert.Equal(before.IsTrusted, after.IsTrusted);
        Assert.Equal(before.IsReviewed, after.IsReviewed);
        Assert.Equal(before.IsEnabled, after.IsEnabled);
        Assert.Equal(1, decisions);
        Assert.Empty(viewModel.CaptureSelections());
    }

    /// <summary>Verifies selected standard text and ZIP packages import disabled without implicit trust.</summary>
    /// <param name="archive">Whether to use the portable ZIP package instead of one SKILL.md.</param>
    /// <returns>A task that completes after the exact selected package is imported.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectedSkillFileImportsOnlyItsBoundedContent(bool archive)
    {
        using KustoAgentExtensionService service = ExtensionService();
        using KustoAgentExtensionsViewModel viewModel = new(service, (_, _) => throw new InvalidOperationException("Import must not grant trust."));
        KustoAgentSkillPackage package = Skill("Use reviewed tools.");
        viewModel.PackageName = package.Id;
        viewModel.ViewIndex = 1;
        byte[] content = archive ? Zip(package) : Encoding.UTF8.GetBytes(package.Files["SKILL.md"]);

        await viewModel.ImportSkillFileAsync(archive ? "package.zip" : "SKILL.md", content);

        KustoAgentExtensionItemViewModel item = Assert.Single(viewModel.Items);
        Assert.False(item.Info.IsEnabled);
        Assert.False(item.Info.IsTrusted);
        Assert.False(item.Info.IsReviewed);
        Assert.False(viewModel.IsBusy);
        Assert.Empty(viewModel.ErrorText);
    }

    /// <summary>Verifies invalid selected files leave no imported state or raw exception details.</summary>
    /// <param name="kind">The invalid encoding, archive or payload limit.</param>
    /// <returns>A task that completes after bounded failure and control reset.</returns>
    [Theory]
    [InlineData("encoding")]
    [InlineData("archive")]
    [InlineData("limit")]
    public async Task InvalidSkillFileCannotAcquireTrustOrLeakDetails(string kind)
    {
        using KustoAgentExtensionService service = ExtensionService();
        using KustoAgentExtensionsViewModel viewModel = new(service, (_, _) => Task.FromResult(true));
        byte[] content = kind == "limit" ? new byte[(1024 * 1024) + 1] : [0xff, 0xfe];

        await viewModel.ImportSkillFileAsync(kind == "archive" ? "unsafe.zip" : "SKILL.md", content);

        Assert.Empty(await service.GetAsync());
        Assert.NotEmpty(viewModel.ErrorText);
        Assert.DoesNotContain("Exception", viewModel.ErrorText, StringComparison.Ordinal);
        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.RefreshCommand.CanExecute(null));
    }

    /// <summary>Verifies absent services, cancellation and backend failures keep management state bounded and usable.</summary>
    /// <returns>A task that completes after all error paths reset their controls.</returns>
    [Fact]
    public async Task ExtensionErrorsAreSanitizedAndUnavailableHostsStayDisabled()
    {
        using KustoAgentExtensionsViewModel unavailable = new(null, (_, _) => Task.FromResult(true));
        Assert.False(unavailable.IsAvailable);
        Assert.False(unavailable.RefreshCommand.CanExecute(null));
        await unavailable.ImportSkillFileAsync("SKILL.md", ReadOnlyMemory<byte>.Empty);
        Assert.Empty(unavailable.ErrorText);
        using KustoAgentExtensionService failing = new(false, _ => throw new IOException("Synthetic credential must not be shown."), (_, _) => Task.CompletedTask, (_, _, _) => throw new InvalidOperationException());
        using KustoAgentExtensionsViewModel viewModel = new(failing, (_, _) => Task.FromResult(true));
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.NotEmpty(viewModel.ErrorText);
        Assert.DoesNotContain("credential", viewModel.ErrorText, StringComparison.Ordinal);
        viewModel.DefinitionText = "invalid";
        await viewModel.ImportCommand.ExecuteAsync(null);
        Assert.NotEmpty(viewModel.ErrorText);
        Assert.False(viewModel.IsBusy);
        using KustoAgentExtensionService canceled = new(false, _ => throw new OperationCanceledException(), (_, _) => Task.CompletedTask, (_, _, _) => throw new InvalidOperationException());
        using KustoAgentExtensionsViewModel canceledView = new(canceled, (_, _) => Task.FromResult(true));
        await canceledView.RefreshCommand.ExecuteAsync(null);
        Assert.Contains("canceled", canceledView.ErrorText, StringComparison.Ordinal);
        canceledView.DefinitionText = KustoAgentExtensionJson.WriteSkill(Skill("Approved tools only."));
        canceledView.ViewIndex = 1;
        await canceledView.ImportCommand.ExecuteAsync(null);
        Assert.Contains("canceled", canceledView.ErrorText, StringComparison.Ordinal);
    }

    /// <summary>Verifies history deletion requires its own approval and parent state controls resume availability.</summary>
    /// <returns>A task that completes after passive preview and denied deletion.</returns>
    [Fact]
    public async Task HistoryDeleteDenialPreservesEvidenceAndParentAvailability()
    {
        MemoryHistory history = new();
        bool available = false;
        using KustoAgentHistoryViewModel viewModel = new(history, (_, _) => throw new InvalidOperationException("No resume was selected."), (_, _) => Task.FromResult(false), () => available);
        await viewModel.RefreshCommand.ExecuteAsync(null);
        viewModel.Selected = Assert.Single(viewModel.Runs);
        Assert.False(viewModel.LoadCommand.CanExecute(null));
        available = true;
        viewModel.NotifyAvailabilityChanged();
        await viewModel.LoadCommand.ExecuteAsync(null);
        Assert.True(viewModel.ResumeCommand.CanExecute(null));
        await viewModel.DeleteCommand.ExecuteAsync(null);
        Assert.False(history.Deleted);
        Assert.Contains("Retained reviewed report", viewModel.Preview, StringComparison.Ordinal);
        available = false;
        viewModel.NotifyAvailabilityChanged();
        Assert.False(viewModel.ResumeCommand.CanExecute(null));
    }

    /// <summary>Verifies an initially shared graph cannot be silently replaced on resume before proposals exist.</summary>
    /// <param name="change">The unchanged, replaced or additively modified graph.</param>
    /// <returns>A task that completes after the provider is entered only for a matching original graph scope.</returns>
    [Theory]
    [InlineData("unchanged")]
    [InlineData("graph")]
    [InlineData("revision")]
    public async Task ResumePreservesInitialGraphScopeBeforeAnyProposal(string change)
    {
        StubAgentService service = new();
        MemoryHistory history = new();
        Guid graph = Guid.NewGuid();
        Guid generation = Guid.NewGuid();
        GraphStateSummary current = new(graph, "Investigation", null, generation, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 0, 0, 0, 0);
        using KustoAgentRunViewModel viewModel = new(
            service,
            () => [(Target, Schema)],
            _ => Task.FromResult((KustoAIProviderKind.OpenAI, "synthetic-model")),
            (_, _) => throw new InvalidOperationException("No dashboard publication was approved."),
            createGraphWorkspace: (_, _) => Task.FromResult<IKustoAgentGraphWorkspace>(new StubGraphWorkspace(current)),
            history: history);
        Prepare(viewModel);
        viewModel.ShareGraph = true;
        viewModel.KeepHistory = true;
        await viewModel.RunCommand.ExecuteAsync(null);
        KustoAgentRunRequest original = Assert.IsType<KustoAgentRunRequest>(service.Request);
        Assert.Equal(new GraphWriteTarget(graph, generation, 0), original.GraphScope);
        history.Checkpoint = new KustoAgentRunCheckpoint(original, new KustoAgentRunResult(original.RunId, "Retained graph investigation.", []), "Paused", DateTimeOffset.UnixEpoch, TimeSpan.FromMinutes(7), 0, 0, 0);
        current = new GraphStateSummary(change == "graph" ? Guid.NewGuid() : graph, "Investigation", null, generation, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 0, 0, change == "revision" ? 1 : 0, 0);
        await viewModel.History.RefreshCommand.ExecuteAsync(null);
        viewModel.History.Selected = Assert.Single(viewModel.History.Runs);
        await viewModel.History.LoadCommand.ExecuteAsync(null);

        await viewModel.History.ResumeCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsRunning);
        if (change == "unchanged")
        {
            Assert.True(service.Request.Resume);
            Assert.Equal(original.GraphScope, service.Request.GraphScope);
            Assert.Empty(viewModel.History.ErrorText);
        }
        else
        {
            Assert.Same(original, service.Request);
            Assert.NotEmpty(viewModel.History.ErrorText);
        }
    }

    /// <summary>Verifies a staged dashboard remains uncommitted until an exact independent publication decision.</summary>
    /// <param name="approved">Whether the user approves publication.</param>
    /// <param name="fail">Whether durable publication reports a failure.</param>
    /// <returns>A task that completes after publication or retained-proposal review.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DashboardPublicationRequiresOwnedProposalAndIndependentReview(bool approved, bool fail)
    {
        KustoDashboardWidget widget = new(Guid.NewGuid(), "Observed activity", Target.ClusterUri!, Target.DatabaseName, "Activity | take 1", TimeSpan.FromMinutes(5), KustoDashboardWidgetDisplayMode.Table, KustoVisualizationKind.Table, new KustoDashboardWidgetLayout(0, 0, 48, 10), "#FFFFFF", "#222222", "#167D8D");
        KustoDashboard dashboard = new(Guid.NewGuid(), "Agent draft", "#FFFFFF", [widget]);
        StubAgentService service = new() { CreateReply = request => new KustoAgentRunResult(request.RunId, "Reviewed proposal.", [], [dashboard]) };
        int published = 0;
        int decisions = 0;
        using KustoAgentRunViewModel viewModel = new(service, () => [(Target, Schema)], _ => Task.FromResult((KustoAIProviderKind.OpenAI, "synthetic-model")), (proposal, _) =>
        {
            Assert.Same(dashboard, proposal);
            published++;
            return fail ? Task.FromException(new IOException("Synthetic credential-bearing storage error.")) : Task.CompletedTask;
        });
        Prepare(viewModel);
        await viewModel.RunCommand.ExecuteAsync(null);
        Assert.Equal(0, published);
        await viewModel.PublishDashboardCommand.ExecuteAsync(new KustoDashboard(Guid.NewGuid(), "Detached", "#FFFFFF", [widget]));
        await viewModel.PublishDashboardCommand.ExecuteAsync(null);
        Assert.Equal(0, published);
        viewModel.PropertyChanged += (_, arguments) =>
        {
            if (arguments.PropertyName == nameof(viewModel.HasPendingApproval) && viewModel.HasPendingApproval)
            {
                decisions++;
                Assert.Contains(widget.QueryText, viewModel.ApprovalText, StringComparison.Ordinal);
                Assert.Contains("five-minute refresh", viewModel.ApprovalText, StringComparison.Ordinal);
                (approved ? viewModel.ApproveCommand : viewModel.DenyCommand).Execute(null);
            }
        };

        await viewModel.PublishDashboardCommand.ExecuteAsync(dashboard);

        Assert.True(decisions > 0);
        Assert.Equal(approved ? 1 : 0, published);
        Assert.Same(dashboard, Assert.Single(viewModel.Dashboards));
        Assert.False(viewModel.IsRunning);
        Assert.False(viewModel.HasPendingApproval);
        Assert.DoesNotContain("credential", viewModel.ErrorText, StringComparison.Ordinal);
        if (approved && !fail)
        {
            Assert.Contains("Dashboard published", viewModel.StatusText, StringComparison.Ordinal);
        }
        else if (fail)
        {
            Assert.NotEmpty(viewModel.ErrorText);
        }
    }

    /// <summary>Verifies run-local connections require an independent Explorer save and survive denied or failed persistence.</summary>
    /// <param name="outcome">The approved, denied, failed or canceled persistence boundary.</param>
    /// <returns>A task that completes after controls reset without implicit target navigation.</returns>
    [Theory]
    [InlineData("approved")]
    [InlineData("denied")]
    [InlineData("failed")]
    [InlineData("canceled")]
    public async Task ConnectionSuggestionRequiresItsOwnReviewedSave(string outcome)
    {
        KustoClusterConnection connection = new(new Uri("https://new-cluster.kusto.windows.net"), "Run-local cluster", []);
        StubAgentService service = new() { CreateReply = request => new KustoAgentRunResult(request.RunId, "Reviewed connection suggestion.", [], connections: [connection]) };
        int saves = 0;
        using KustoAgentRunViewModel viewModel = new(
            service,
            () => [(Target, Schema)],
            _ => Task.FromResult((KustoAIProviderKind.OpenAI, "synthetic-model")),
            (_, _) => throw new InvalidOperationException("No dashboard publication was selected."),
            saveConnection: (suggestion, _) =>
            {
                Assert.Same(connection, suggestion);
                saves++;
                return outcome switch
                {
                    "failed" => Task.FromException(new IOException("Synthetic secret-bearing failure.")),
                    "canceled" => Task.FromCanceled(new CancellationToken(true)),
                    _ => Task.CompletedTask,
                };
            });
        Prepare(viewModel);
        await viewModel.RunCommand.ExecuteAsync(null);
        Assert.Equal(0, saves);
        await viewModel.SaveConnectionCommand.ExecuteAsync(new KustoClusterConnection(connection.ClusterUri, "Detached", []));
        await viewModel.SaveConnectionCommand.ExecuteAsync(null);
        viewModel.PropertyChanged += (_, arguments) =>
        {
            if (arguments.PropertyName == nameof(viewModel.HasPendingApproval) && viewModel.HasPendingApproval)
            {
                Assert.Contains(connection.ClusterUri.AbsoluteUri, viewModel.ApprovalText, StringComparison.Ordinal);
                Assert.Contains("does not run a query or change the active tab/target", viewModel.ApprovalText, StringComparison.Ordinal);
                (outcome == "denied" ? viewModel.DenyCommand : viewModel.ApproveCommand).Execute(null);
            }
        };

        await viewModel.SaveConnectionCommand.ExecuteAsync(connection);

        Assert.Equal(outcome == "denied" ? 0 : 1, saves);
        Assert.Same(connection, Assert.Single(viewModel.Connections));
        Assert.False(viewModel.IsRunning);
        Assert.False(viewModel.HasPendingApproval);
        Assert.DoesNotContain("secret", viewModel.ErrorText, StringComparison.Ordinal);
        if (outcome == "approved")
        {
            Assert.Contains("saved to Explorer", viewModel.StatusText, StringComparison.Ordinal);
        }
        else if (outcome == "canceled")
        {
            Assert.Contains("canceled", viewModel.StatusText, StringComparison.Ordinal);
        }
        else if (outcome == "failed")
        {
            Assert.NotEmpty(viewModel.ErrorText);
        }
    }

    private static KustoAgentExtensionService ExtensionService()
    {
        string? storage = null;
        return new KustoAgentExtensionService(
            false,
            _ => Task.FromResult(storage),
            (json, _) =>
            {
                storage = json;
                return Task.CompletedTask;
            },
            (_, _, _) => throw new InvalidOperationException("No connector startup is authorized in this UI fixture."));
    }

    private static KustoAgentSkillPackage Skill(string instructions) => new("inspect-payload", new Dictionary<string, string>
    {
        ["SKILL.md"] = "---\nname: inspect-payload\ndescription: Inspect retained primary cells.\n---\n" + instructions + "\n",
    });

    private static byte[] Zip(KustoAgentSkillPackage package)
    {
        using MemoryStream bytes = new();
        using (ZipArchive archive = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (KeyValuePair<string, string> file in package.Files)
            {
                using StreamWriter writer = new(archive.CreateEntry(file.Key).Open(), Encoding.UTF8);
                writer.Write(file.Value);
            }
        }

        return bytes.ToArray();
    }

    private static KustoAgentRunViewModel Create(IKustoAgentService service)
    {
        return new KustoAgentRunViewModel(
            service,
            () => [(Target, Schema)],
            _ => Task.FromResult((KustoAIProviderKind.OpenAI, "synthetic-model")),
            (_, _) => throw new InvalidOperationException("No publication was approved."));
    }

    private static void Prepare(KustoAgentRunViewModel viewModel)
    {
        viewModel.RefreshScopeCommand.Execute(null);
        KustoAgentTableScopeViewModel table = Assert.Single(viewModel.Tables);
        table.IsSelected = true;
        table.SelectedTimestampColumn = "Timestamp";
        viewModel.Goal = "Build a dashboard.";
    }

    private static async Task PumpUntilAsync(ReversingSynchronizationContext context, Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        while (!condition())
        {
            context.RunPending();
            await Task.Delay(10, timeout.Token);
        }
    }

    /// <summary>Runs posted UI work only when pumped, newest first, to expose order-dependent updates.</summary>
    private sealed class ReversingSynchronizationContext : SynchronizationContext
    {
        private readonly Lock gate = new();
        private readonly List<(SendOrPostCallback Callback, object? State)> posted = [];

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (gate)
            {
                posted.Add((d, state));
            }
        }

        public void RunPending()
        {
            (SendOrPostCallback Callback, object? State)[] batch;
            lock (gate)
            {
                batch = [.. posted];
                posted.Clear();
            }

            for (int index = batch.Length - 1; index >= 0; index--)
            {
                batch[index].Callback(batch[index].State);
            }
        }
    }

    private sealed class MemoryHistory : IKustoAgentHistory
    {
        public KustoAgentRunCheckpoint Checkpoint { get; set; } = CreateCheckpoint();

        public bool Deleted { get; private set; }

        public Task<IReadOnlyList<KustoAgentRunSummary>> GetAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<KustoAgentRunSummary>>(Deleted ? [] : [new(Checkpoint.Request.RunId, Checkpoint.Request.Goal, Checkpoint.Phase, Checkpoint.UpdatedAtUtc, 1, Checkpoint.RemainingActiveTime)]);

        public Task<KustoAgentRunCheckpoint?> LoadAsync(Guid runId, CancellationToken cancellationToken = default)
            => Task.FromResult<KustoAgentRunCheckpoint?>(Checkpoint.Request.RunId == runId ? Checkpoint : null);

        public Task DeleteAsync(Guid runId, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Checkpoint.Request.RunId, runId);
            Deleted = true;
            return Task.CompletedTask;
        }

        private static KustoAgentRunCheckpoint CreateCheckpoint()
        {
            KustoAgentRunRequest request = new("Inspect retained evidence.", new KustoAgentRunGrant([], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)), KustoAIProviderKind.OpenAI, "synthetic-model", keepHistory: true);
            return new KustoAgentRunCheckpoint(request, new KustoAgentRunResult(request.RunId, "Retained reviewed report.", [], isPartial: true), "Paused", DateTimeOffset.UnixEpoch, TimeSpan.FromMinutes(7), 1, 0, 0);
        }
    }

    private sealed class StubGraphWorkspace(GraphStateSummary state) : IKustoAgentGraphWorkspace
    {
        public GraphStateSummary BaseState => state;

        public bool IsSeedLimited => false;

        public IReadOnlyList<GraphImportBatch> Drafts => [];

        public void Dispose()
        {
        }

        public Task<string> InvokeAsync(string action, string parameters, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("No graph read was requested by this fixture.");

        public Task RestoreDraftAsync(KustoAgentGraphProposal proposal, KustoAgentQueryEvidence evidence, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("No graph proposal exists in this fixture.");

        public Task PublishAsync(Guid ingestionId, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("No graph publication was approved.");
    }

    private sealed class StubAgentService : IKustoAgentService
    {
        public KustoAgentRunRequest? Request { get; private set; }

        public bool RequireApproval { get; init; }

        public string ApprovalDetail { get; init; } = "Execute exact query: Activity | count";

        public bool Approved { get; private set; }

        public bool AskQuestion { get; init; }

        public string? Answer { get; private set; }

        public bool RequestTimeWindow { get; init; }

        public (DateTimeOffset StartUtc, DateTimeOffset EndUtc)? ExecutionWindow { get; private set; }

        public Func<Func<string, string, CancellationToken, Task<string>>, CancellationToken, Task>? InspectContext { get; init; }

        public Func<KustoAgentRunRequest, KustoAgentRunResult>? CreateReply { get; init; }

        public async Task<KustoAgentRunResult> RunAsync(
            KustoAgentRunRequest request,
            Func<string, CancellationToken, Task<bool>>? approve = null,
            IProgress<KustoAgentActivity>? progress = null,
            Func<string, string, CancellationToken, Task<string>>? clientTools = null,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            if (RequestTimeWindow && !request.Grant.TimeWindowApproved)
            {
                string response = await clientTools!("conversation.time", "{}", cancellationToken);
                using JsonDocument window = JsonDocument.Parse(response);
                ExecutionWindow = (window.RootElement.GetProperty("startUtc").GetDateTimeOffset(), window.RootElement.GetProperty("endUtc").GetDateTimeOffset());
            }

            if (InspectContext is not null && clientTools is not null)
            {
                await InspectContext(clientTools, cancellationToken);
            }

            if (AskQuestion)
            {
                Assert.Contains("conversation.ask", request.ClientCapabilities);
                Answer = await clientTools!("conversation.ask", "Which activity should I focus on?", cancellationToken);
            }

            if (RequireApproval)
            {
                Approved = await approve!(ApprovalDetail, cancellationToken);
            }

            return CreateReply?.Invoke(request) ?? new KustoAgentRunResult(request.RunId, "Reviewed synthetic result.", []);
        }
    }
}
