using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Dashboards;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Graph;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>
/// Owns goal, scope, exact-action approvals, public activity, evidence and staged artifacts.
/// </summary>
public sealed class KustoAgentRunViewModel : ObservableObject, IDisposable
{
    private readonly IKustoAgentService? service;
    private readonly Func<IReadOnlyList<(KustoDataSourceTarget Target, KustoDatabaseSchema Schema)>> getSchemas;
    private readonly Func<CancellationToken, Task<(KustoAIProviderKind Provider, string Model)>> getProvider;
    private readonly Func<KustoDashboard, CancellationToken, Task> publishDashboard;
    private readonly Func<IReadOnlyList<KustoAgentWorkspaceTab>> captureWorkspace;
    private readonly Func<Guid, CancellationToken, Task<IKustoAgentGraphWorkspace>>? createGraphWorkspace;
    private readonly Func<KustoClusterConnection, CancellationToken, Task>? saveConnection;
    private readonly Action<string, KustoAgentRunResult>? completeInvestigation;
    private readonly Func<Guid?>? getActiveDocumentId;
    private readonly Action<KustoAgentWorkspaceTab, KustoAgentQueryProposal, bool>? applyQuery;
    private readonly Action<KustoAgentQueryProposal>? openQuery;
    private readonly SynchronizationContext? uiContext = SynchronizationContext.Current;
    private readonly Channel<bool> approvalGate = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.Wait });
    private readonly HashSet<string> withheldContext = new(StringComparer.Ordinal);
    private Channel<string> steering = Channel.CreateBounded<string>(8);
    private TaskCompletionSource<bool>? pendingApproval;
    private KustoAgentChatMessageViewModel? pendingApprovalMessage;
    private TaskCompletionSource<string>? pendingQuestion;
    private KustoAgentQuestionViewModel? currentQuestion;
    private string input = string.Empty;
    private bool conversationTurn;
    private (DateTimeOffset StartUtc, DateTimeOffset EndUtc)? conversationTimeRange;
    private string goal = string.Empty;
    private string statusText = "Ready";
    private string errorText = string.Empty;
    private string approvalText = string.Empty;
    private bool isRunning;
    private bool autonomousQueries;
    private bool shareResults;
    private bool shareTabQueries;
    private bool shareTabResults;
    private bool shareGraph;
    private bool allowPublicResearch;
    private bool keepHistory;
    private Guid activeAttempt;
    private string publicResearchBrief = string.Empty;
    private bool disposed;
    private IKustoAgentGraphWorkspace? graphWorkspace;
    private double lookbackHours = 24;
    private KustoAgentRunResult? result;
    private KustoAgentWorkspaceTab? querySource;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentRunViewModel"/> class.
    /// </summary>
    /// <param name="service">The host-owned service, or null when the capability is unavailable.</param>
    /// <param name="getSchemas">Captures loaded schemas without changing selected tabs or targets.</param>
    /// <param name="getProvider">Resolves the selected provider and model before grant capture.</param>
    /// <param name="publishDashboard">Explicitly applies a reviewed new dashboard through its owning workspace.</param>
    /// <param name="captureWorkspace">Captures open-tab context without navigation or materialization.</param>
    /// <param name="createGraphWorkspace">Creates an isolated local graph only after independent context consent.</param>
    /// <param name="extensionService">The current host/owner's user-only extension management service.</param>
    /// <param name="saveConnection">Explicitly persists one reviewed suggestion through the owning Explorer.</param>
    /// <param name="history">The current host/owner's explicitly retained history.</param>
    /// <param name="completeInvestigation">Creates an ordinary KQL document from actual receipts, without re-executing queries.</param>
    /// <param name="getActiveDocumentId">Captures the originating query tab without navigating.</param>
    /// <param name="applyQuery">Explicitly replaces or appends within the unchanged originating tab.</param>
    /// <param name="openQuery">Explicitly opens a proposal in a new tab with its pinned target.</param>
    public KustoAgentRunViewModel(
        IKustoAgentService? service,
        Func<IReadOnlyList<(KustoDataSourceTarget Target, KustoDatabaseSchema Schema)>> getSchemas,
        Func<CancellationToken, Task<(KustoAIProviderKind Provider, string Model)>> getProvider,
        Func<KustoDashboard, CancellationToken, Task> publishDashboard,
        Func<IReadOnlyList<KustoAgentWorkspaceTab>>? captureWorkspace = null,
        Func<Guid, CancellationToken, Task<IKustoAgentGraphWorkspace>>? createGraphWorkspace = null,
        IKustoAgentExtensionService? extensionService = null,
        Func<KustoClusterConnection, CancellationToken, Task>? saveConnection = null,
        IKustoAgentHistory? history = null,
        Action<string, KustoAgentRunResult>? completeInvestigation = null,
        Func<Guid?>? getActiveDocumentId = null,
        Action<KustoAgentWorkspaceTab, KustoAgentQueryProposal, bool>? applyQuery = null,
        Action<KustoAgentQueryProposal>? openQuery = null)
    {
        ArgumentNullException.ThrowIfNull(getSchemas);
        ArgumentNullException.ThrowIfNull(getProvider);
        ArgumentNullException.ThrowIfNull(publishDashboard);
        this.service = service;
        this.getSchemas = getSchemas;
        this.getProvider = getProvider;
        this.publishDashboard = publishDashboard;
        this.captureWorkspace = captureWorkspace ?? (() => []);
        this.createGraphWorkspace = createGraphWorkspace;
        this.saveConnection = saveConnection;
        this.completeInvestigation = completeInvestigation;
        this.getActiveDocumentId = getActiveDocumentId;
        this.applyQuery = applyQuery;
        this.openQuery = openQuery;
        Extensions = new KustoAgentExtensionsViewModel(extensionService, RequestApprovalAsync);
        History = new KustoAgentHistoryViewModel(history, ResumeFromHistoryAsync, RequestApprovalAsync, () => IsAvailable && !IsRunning && !Extensions.IsBusy && !HasPendingApproval);
        RunCommand = new AsyncRelayCommand(RunAsync, CanStartRun);
        SendCommand = new AsyncRelayCommand(SendAsync, CanSend, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        NewConversationCommand = new RelayCommand(NewConversation, () => !IsRunning && !HasPendingApproval);
        CancelCommand = new RelayCommand(Cancel, () => IsRunning);
        RefreshScopeCommand = new RelayCommand(RefreshScope, () => !IsRunning);
        ApproveCommand = new RelayCommand(() => pendingApproval?.TrySetResult(true), () => HasPendingApproval);
        DenyCommand = new RelayCommand(() => pendingApproval?.TrySetResult(false), () => HasPendingApproval);
        PublishDashboardCommand = new AsyncRelayCommand<KustoDashboard>(PublishDashboardAsync, dashboard => dashboard is not null && CanPublish());
        PublishGraphCommand = new AsyncRelayCommand<GraphImportBatch>(PublishGraphAsync, draft => draft is not null && CanPublish());
        SaveConnectionCommand = new AsyncRelayCommand<KustoClusterConnection>(SaveConnectionAsync, connection => connection is not null && this.saveConnection is not null && CanPublish());
        ApplyQueryCommand = new RelayCommand<KustoAgentQueryProposal>(proposal => ApplyQuery(proposal, false), CanApplyQuery);
        AppendQueryCommand = new RelayCommand<KustoAgentQueryProposal>(proposal => ApplyQuery(proposal, true), CanApplyQuery);
        OpenQueryCommand = new RelayCommand<KustoAgentQueryProposal>(OpenQuery, proposal => OwnsQuery(proposal) && this.openQuery is not null && !IsRunning);
        Extensions.PropertyChanged += OnExtensionsPropertyChanged;
        History.PropertyChanged += OnExtensionsPropertyChanged;
    }

    /// <summary>Gets a value indicating whether the host provides agent execution.</summary>
    public bool IsAvailable => service is not null;

    /// <summary>Gets user-only extension review, enablement and independent per-run selections.</summary>
    public KustoAgentExtensionsViewModel Extensions { get; }

    /// <summary>Gets user-only opt-in retained runs, preview, deletion and explicit fresh-session resume.</summary>
    public KustoAgentHistoryViewModel History { get; }

    /// <summary>Gets or sets a value indicating whether sensitive approved evidence may be retained for resume.</summary>
    public bool KeepHistory { get => keepHistory; set => SetProperty(ref keepHistory, value); }

    /// <summary>Gets or sets the user goal.</summary>
    public string Goal
    {
        get
        {
            return goal;
        }

        set
        {
            if (SetProperty(ref goal, value))
            {
                RunCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Gets or sets a value indicating whether approved read-only queries may execute autonomously.</summary>
    public bool AutonomousQueries
    {
        get
        {
            return autonomousQueries;
        }

        set
        {
            if (SetProperty(ref autonomousQueries, value))
            {
                OnPropertyChanged(nameof(QueryPermissionIndex));
                if (value && ApprovalText.StartsWith("Execute read-only query on ", StringComparison.Ordinal))
                {
                    pendingApproval?.TrySetResult(true);
                }
            }
        }
    }

    /// <summary>Gets the conversation's query permission choices.</summary>
    public IReadOnlyList<string> QueryPermissions { get; } = ["Approve each query", "YOLO queries"];

    /// <summary>Gets or sets the query permission mode without changing other action approvals.</summary>
    public int QueryPermissionIndex { get => AutonomousQueries ? 1 : 0; set => AutonomousQueries = value == 1; }

    /// <summary>Gets or sets the always-available conversation composer.</summary>
    public string Input
    {
        get
        {
            return input;
        }

        set
        {
            if (SetProperty(ref input, value))
            {
                SendCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Gets a value indicating whether the composer answers an agent question.</summary>
    public bool HasPendingQuestion => pendingQuestion is not null;

    /// <summary>Gets the exact pending question picker displayed above the composer.</summary>
    public KustoAgentQuestionViewModel? CurrentQuestion { get => currentQuestion; private set => SetProperty(ref currentQuestion, value); }

    /// <summary>Gets the current composer prompt.</summary>
    public string InputPlaceholder
    {
        get
        {
            if (HasPendingQuestion)
            {
                return "Your answer...";
            }

            return IsRunning ? "Steer the current goal..." : "What would you like to accomplish?";
        }
    }

    /// <summary>Gets or sets a value indicating whether bounded result sharing is independently approved.</summary>
    public bool ShareResults { get => shareResults; set => SetProperty(ref shareResults, value); }

    /// <summary>Gets or sets a value indicating whether selected tab query text may enter model context.</summary>
    public bool ShareTabQueries { get => shareTabQueries; set => SetProperty(ref shareTabQueries, value); }

    /// <summary>Gets or sets a value indicating whether selected tab cells/derived values may enter model context.</summary>
    public bool ShareTabResults { get => shareTabResults; set => SetProperty(ref shareTabResults, value); }

    /// <summary>Gets a value indicating whether the host can create an isolated graph workspace.</summary>
    public bool IsGraphAvailable => createGraphWorkspace is not null;

    /// <summary>Gets or sets a value indicating whether bounded graph context and working enrichment are approved.</summary>
    public bool ShareGraph { get => shareGraph; set => SetProperty(ref shareGraph, value); }

    /// <summary>Gets or sets a value indicating whether a separately entered public brief enables reviewed web requests.</summary>
    public bool AllowPublicResearch { get => allowPublicResearch; set => SetProperty(ref allowPublicResearch, value); }

    /// <summary>Gets or sets the explicitly public-only brief; it never implicitly declassifies private context.</summary>
    public string PublicResearchBrief { get => publicResearchBrief; set => SetProperty(ref publicResearchBrief, value); }

    /// <summary>Gets or sets the approved relative lookback resolved once at run start.</summary>
    public double LookbackHours { get => lookbackHours; set => SetProperty(ref lookbackHours, value); }

    /// <summary>Gets the current public status.</summary>
    public string StatusText { get => statusText; private set => SetProperty(ref statusText, value); }

    /// <summary>Gets the current credential-free error.</summary>
    public string ErrorText { get => errorText; private set => SetProperty(ref errorText, value); }

    /// <summary>Gets the exact pending query or action text.</summary>
    public string ApprovalText { get => approvalText; private set => SetProperty(ref approvalText, value); }

    /// <summary>Gets a value indicating whether one exact action needs approval.</summary>
    public bool HasPendingApproval => pendingApproval is not null;

    /// <summary>Gets a value indicating whether a run is active.</summary>
    public bool IsRunning { get => isRunning; private set => SetProperty(ref isRunning, value); }

    /// <summary>Gets the public goal outcome, if present.</summary>
    public string Report => result?.Report ?? string.Empty;

    /// <summary>Gets the retained execution evidence.</summary>
    public IReadOnlyList<KustoAgentQueryEvidence> Evidence => result?.Evidence ?? [];

    /// <summary>Gets locally validated KQL proposals, never automatically applied or executed.</summary>
    public IReadOnlyList<KustoAgentQueryProposal> Queries => result?.Queries ?? [];

    /// <summary>Gets requested deliverables and their verified completion receipts.</summary>
    public IReadOnlyList<KustoAgentTask> Tasks => result?.Tasks ?? [];

    /// <summary>Gets the uncommitted dashboard proposals.</summary>
    public IReadOnlyList<KustoDashboard> Dashboards => result?.Dashboards ?? [];

    /// <summary>Gets the isolated, uncommitted graph observations requiring publication review.</summary>
    public IReadOnlyList<GraphImportBatch> GraphDrafts => graphWorkspace?.Drafts ?? [];

    /// <summary>Gets run-local discovered connections that have not been saved to Explorer.</summary>
    public IReadOnlyList<KustoClusterConnection> Connections => result?.Connections ?? [];

    /// <summary>Gets separately labeled external sources and explicit withheld response state.</summary>
    public IReadOnlyList<KustoAgentResearchEvidence> Research => result?.Research ?? [];

    /// <summary>Gets a value indicating whether this turn produced publishable proposals.</summary>
    public bool HasProposals => Queries.Count > 0 || Dashboards.Count > 0 || GraphDrafts.Count > 0 || Connections.Count > 0;

    /// <summary>Gets the explicit table/time mapping rows.</summary>
    public ObservableCollection<KustoAgentTableScopeViewModel> Tables { get; } = [];

    /// <summary>Gets the explicitly selectable open tabs; none are selected automatically.</summary>
    public ObservableCollection<KustoAgentTabScopeViewModel> Tabs { get; } = [];

    /// <summary>Gets bounded public activity.</summary>
    public ObservableCollection<KustoAgentActivity> Activities { get; } = [];

    /// <summary>Gets the conversation retained across prompts, live activity and exact decisions.</summary>
    public ObservableCollection<KustoAgentChatMessageViewModel> Messages { get; } = [];

    /// <summary>Gets the run command.</summary>
    public IAsyncRelayCommand RunCommand { get; }

    /// <summary>Gets the new-prompt, question-answer and active-steering command.</summary>
    public IAsyncRelayCommand SendCommand { get; }

    /// <summary>Gets the explicit fresh-conversation command.</summary>
    public IRelayCommand NewConversationCommand { get; }

    /// <summary>Gets the active-run cancellation command.</summary>
    public IRelayCommand CancelCommand { get; }

    /// <summary>Gets the loaded-schema scope refresh command.</summary>
    public IRelayCommand RefreshScopeCommand { get; }

    /// <summary>Gets the exact-action approval command.</summary>
    public IRelayCommand ApproveCommand { get; }

    /// <summary>Gets the exact-action denial command.</summary>
    public IRelayCommand DenyCommand { get; }

    /// <summary>Gets the explicit new-dashboard publication command.</summary>
    public IAsyncRelayCommand<KustoDashboard> PublishDashboardCommand { get; }

    /// <summary>Gets the independently approved graph publication command.</summary>
    public IAsyncRelayCommand<GraphImportBatch> PublishGraphCommand { get; }

    /// <summary>Gets the independent Explorer connection save command.</summary>
    public IAsyncRelayCommand<KustoClusterConnection> SaveConnectionCommand { get; }

    /// <summary>Gets the explicit application command for the unchanged originating query scope.</summary>
    public IRelayCommand<KustoAgentQueryProposal> ApplyQueryCommand { get; }

    /// <summary>Gets the explicit append command for the unchanged originating query tab.</summary>
    public IRelayCommand<KustoAgentQueryProposal> AppendQueryCommand { get; }

    /// <summary>Gets the explicit new-tab command using the proposal's original target.</summary>
    public IRelayCommand<KustoAgentQueryProposal> OpenQueryCommand { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        disposed = true;
        approvalGate.Writer.TryComplete();
        steering.Writer.TryComplete();
        Extensions.PropertyChanged -= OnExtensionsPropertyChanged;
        Extensions.Dispose();
        History.PropertyChanged -= OnExtensionsPropertyChanged;
        History.Dispose();
        RunCommand.Cancel();
        SendCommand.Cancel();
        PublishDashboardCommand.Cancel();
        PublishGraphCommand.Cancel();
        SaveConnectionCommand.Cancel();
        pendingApproval?.TrySetResult(false);
        pendingQuestion?.TrySetCanceled();
        if (!IsRunning)
        {
            graphWorkspace?.Dispose();
            graphWorkspace = null;
        }
    }

    private static string CapturePreviousGoal(KustoAgentRunResult? previous, string parameters)
    {
        if (previous is null)
        {
            return "There is no previous goal or query proposal in this conversation.";
        }

        using JsonDocument document = JsonDocument.Parse(parameters, new JsonDocumentOptions { MaxDepth = 2 });
        JsonElement root = document.RootElement;
        return previous.DescribeGoal(
            root.TryGetProperty("queryId", out JsonElement query) ? query.GetString() ?? string.Empty : string.Empty,
            root.TryGetProperty("offset", out JsonElement offset) ? offset.GetInt32() : 0);
    }

    private static bool ShouldCreateInvestigation(KustoAgentRunResult completed) => completed.Evidence.Count > 0
        && (completed.Tasks.Count == 0 || completed.Tasks.Any(task => task.Kind == KustoAgentTaskKind.Findings));

    private static void ValidateGraphResumeScope(KustoAgentRunCheckpoint checkpoint, KustoAgentRunRequest local)
    {
        if (local.GraphScope is not GraphWriteTarget current)
        {
            return;
        }

        if (checkpoint.Request.GraphScope is not GraphWriteTarget original || current.Snapshot != original.Snapshot)
        {
            throw new InvalidOperationException("The retained run requires its original named graph and generation. Start a new reviewed run for a different graph scope.");
        }

        int completedProposals = checkpoint.Result.GraphProposals.Count(proposal => proposal.IngestionRevision < current.ExpectedIngestionCount);
        if (current.ExpectedIngestionCount - completedProposals != original.ExpectedIngestionCount)
        {
            throw new InvalidOperationException("The original graph changed outside retained proposals. Review a new graph scope rather than silently rebasing.");
        }
    }

    private bool CanStartRun() => IsAvailable && !IsRunning && !Extensions.IsBusy && !History.IsBusy && !HasPendingApproval && !string.IsNullOrWhiteSpace(Goal);

    private bool CanSend() => IsAvailable && !disposed && !string.IsNullOrWhiteSpace(Input) && Input.Length <= 4_096
        && (!IsRunning || activeAttempt != Guid.Empty || HasPendingQuestion);

    private async Task SendAsync(CancellationToken cancellationToken)
    {
        string text = Input.Trim();
        Input = string.Empty;
        if (ApplyConversationCommand(text))
        {
            return;
        }

        if (pendingQuestion is not null && CurrentQuestion is not null)
        {
            CurrentQuestion.CustomAnswer = text;
            CurrentQuestion.SubmitCommand.Execute(null);
            return;
        }

        if (IsRunning)
        {
            if (!steering.Writer.TryWrite(text))
            {
                Input = text;
                ErrorText = "The pending message queue is full. Your message remains in the composer.";
                return;
            }

            Messages.Add(new KustoAgentChatMessageViewModel("You", text));
            pendingApproval?.TrySetResult(false);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Goal = text;
        conversationTurn = true;
        try
        {
            await RunCommand.ExecuteAsync(null);
        }
        finally
        {
            conversationTurn = false;
        }
    }

    private bool ApplyConversationCommand(string text)
    {
        if (text is not ("/yolo" or "/yolo off"))
        {
            return false;
        }

        AutonomousQueries = text == "/yolo";
        Messages.Add(new KustoAgentChatMessageViewModel("You", text));
        Messages.Add(new KustoAgentChatMessageViewModel("Permissions", AutonomousQueries ? "YOLO queries enabled for this conversation." : "Each KQL query requires approval."));
        return true;
    }

    private void NewConversation()
    {
        Messages.Clear();
        Activities.Clear();
        Input = string.Empty;
        Goal = string.Empty;
        conversationTimeRange = null;
        AutonomousQueries = false;
        ShareResults = false;
        ShareTabQueries = false;
        ShareTabResults = false;
        ShareGraph = false;
        withheldContext.Clear();
        result = null;
        querySource = null;
        graphWorkspace?.Dispose();
        graphWorkspace = null;
        OnPropertyChanged(nameof(Report));
        OnPropertyChanged(nameof(Evidence));
        OnPropertyChanged(nameof(Queries));
        OnPropertyChanged(nameof(Tasks));
        OnPropertyChanged(nameof(Dashboards));
        OnPropertyChanged(nameof(GraphDrafts));
        OnPropertyChanged(nameof(Connections));
        OnPropertyChanged(nameof(Research));
        OnPropertyChanged(nameof(HasProposals));
        ErrorText = string.Empty;
        StatusText = "Ready";
        steering.Writer.TryComplete();
        steering = Channel.CreateBounded<string>(8);
        NotifyCommands();
    }

    private void RefreshScope()
    {
        Tabs.Clear();
        foreach (KustoAgentWorkspaceTab tab in captureWorkspace().Take(32))
        {
            Tabs.Add(new KustoAgentTabScopeViewModel(tab.Id, tab.Title));
        }

        Tables.Clear();
        foreach ((KustoDataSourceTarget target, KustoDatabaseSchema schema) in getSchemas().Take(32))
        {
            foreach (KustoTableSchema table in schema.Tables.Take(100))
            {
                Tables.Add(new KustoAgentTableScopeViewModel(target, table));
            }
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        ErrorText = string.Empty;
        IsRunning = true;
        NotifyCommands();
        Activities.Clear();
        Messages.Add(new KustoAgentChatMessageViewModel("You", Goal));
        try
        {
            querySource = captureWorkspace().FirstOrDefault(tab => tab.Id == getActiveDocumentId?.Invoke());
            if (conversationTurn)
            {
                PrepareConversationTurn();
            }

            if (!double.IsFinite(LookbackHours) || LookbackHours <= 0 || LookbackHours > 720)
            {
                throw new InvalidOperationException("Choose a lookback between zero and 720 hours.");
            }

            KustoAgentTableScope[] scopes = Tables.Where(table => table.IsSelected).Select(table => table.Capture()).ToArray();
            (DateTimeOffset StartUtc, DateTimeOffset EndUtc)? selectedRange = conversationTurn ? conversationTimeRange : null;
            DateTimeOffset end = selectedRange?.EndUtc ?? DateTimeOffset.UtcNow;
            KustoAgentRunGrant grant = new(
                CaptureTargets(scopes),
                selectedRange?.StartUtc ?? end.AddHours(-LookbackHours),
                end,
                AutonomousQueries && !conversationTurn,
                ShareResults || conversationTurn,
                tableScopes: scopes,
                timeWindowApproved: !conversationTurn || selectedRange is not null);
            (KustoAIProviderKind provider, string model) = await getProvider(cancellationToken);
            (KustoAgentRunRequest request, Func<string, string, CancellationToken, Task<string>> context) = await CaptureRunContextAsync(grant, provider, model, cancellationToken);
            await ExecuteRunAsync(request, context, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Canceled";
        }
        catch (Exception)
        {
            ErrorText = "Agent run failed. Review scope, host configuration, original budgets and permissions; retained receipts are not replayed automatically.";
            StatusText = "Failed";
        }
        finally
        {
            pendingApproval?.TrySetResult(false);
            pendingApproval = null;
            ApprovalText = string.Empty;
            activeAttempt = Guid.Empty;
            IsRunning = false;
            DisposeGraphIfClosed();
            NotifyCommands();
        }
    }

    private IEnumerable<KustoDataSourceTarget> CaptureTargets(KustoAgentTableScope[] scopes) => conversationTurn
        ? getSchemas().Select(item => item.Target).Distinct().OrderBy(target => target.Equals(querySource?.Target) ? 0 : 1)
        : scopes.Select(table => table.Target).Distinct();

    private void PrepareConversationTurn()
    {
        if (KustoAgentTimeRangeParser.TryParse(Goal, DateTimeOffset.UtcNow, isAnswer: false, out (DateTimeOffset StartUtc, DateTimeOffset EndUtc) stated))
        {
            conversationTimeRange = stated;
        }

        PrepareConversationScope();
    }

    private async Task ResolveConversationTimeAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset reference = DateTimeOffset.UtcNow;
        if (KustoAgentTimeRangeParser.TryParse(Goal, reference, isAnswer: false, out (DateTimeOffset StartUtc, DateTimeOffset EndUtc) stated))
        {
            conversationTimeRange = stated;
        }

        string question = "What time span should I use for query execution? For example, the last 24 hours or seven days.";
        while (conversationTimeRange is null)
        {
            string answer = await RequestQuestionAsync(new KustoAgentQuestion(question, ["24 hours", "7 days", "30 days"]).ToJson(), cancellationToken);
            if (KustoAgentTimeRangeParser.TryParse(answer, reference, isAnswer: true, out stated))
            {
                conversationTimeRange = stated;
            }
            else
            {
                question = "What exact period should I use? Please give a duration such as 48 hours or seven days, or an ISO date range up to 30 days.";
            }
        }

        LookbackHours = (conversationTimeRange.Value.EndUtc - conversationTimeRange.Value.StartUtc).TotalHours;
        Messages.Add(new KustoAgentChatMessageViewModel("Status", $"Query execution is scoped from {conversationTimeRange.Value.StartUtc:yyyy-MM-dd HH:mm} to {conversationTimeRange.Value.EndUtc:yyyy-MM-dd HH:mm} UTC."));
    }

    private async Task<string> CaptureTimeWindowAsync(CancellationToken cancellationToken)
    {
        await ResolveConversationTimeAsync(cancellationToken);
        (DateTimeOffset start, DateTimeOffset end) = conversationTimeRange
            ?? throw new InvalidOperationException("No execution period was selected.");
        return string.Create(CultureInfo.InvariantCulture, $"{{\"startUtc\":\"{start:O}\",\"endUtc\":\"{end:O}\"}}");
    }

    private void PrepareConversationScope()
    {
        RefreshScope();
        foreach (KustoAgentTableScopeViewModel table in Tables)
        {
            table.SelectedTimestampColumn = table.TimestampColumns.FirstOrDefault(column => column.Equals("TimeGenerated", StringComparison.OrdinalIgnoreCase))
                ?? table.TimestampColumns.FirstOrDefault(column => column.Equals("Timestamp", StringComparison.OrdinalIgnoreCase))
                ?? (table.TimestampColumns.Count > 0 ? table.TimestampColumns[0] : null);
            table.IsSelected = table.SelectedTimestampColumn is not null;
        }

        foreach (KustoAgentTabScopeViewModel tab in Tabs)
        {
            tab.IsSelected = true;
        }
    }

    private async Task<(KustoAgentRunRequest Request, Func<string, string, CancellationToken, Task<string>> Invoke)> CaptureRunContextAsync(
        KustoAgentRunGrant grant,
        KustoAIProviderKind provider,
        string model,
        CancellationToken cancellationToken,
        Guid? existingRunId = null)
    {
        Guid[] selectedTabIds = Tabs.Where(tab => tab.IsSelected).Select(tab => tab.Id).ToArray();
        KustoAgentWorkspaceTab[] selectedTabs = captureWorkspace().Where(tab => selectedTabIds.Contains(tab.Id)).ToArray();
        if (selectedTabs.Length != selectedTabIds.Length)
        {
            throw new InvalidOperationException("An attached tab was closed. Refresh and review the run scope.");
        }

        KustoWorkspaceSnapshotService workspace = new(selectedTabs, ShareTabQueries || conversationTurn, ShareTabResults || conversationTurn);
        Guid runId = existingRunId ?? Guid.NewGuid();
        graphWorkspace?.Dispose();
        graphWorkspace = await CaptureGraphContextAsync(runId, cancellationToken);
        IKustoAgentGraphWorkspace? capturedGraph = graphWorkspace;
        string[] graphActions = capturedGraph is null ? [] : ["graph.inspect", "graph.query", "graph.routes", "graph.stage"];
        if (AllowPublicResearch && string.IsNullOrWhiteSpace(PublicResearchBrief))
        {
            throw new InvalidOperationException("Enter the separately approved public-only research brief before enabling web tools.");
        }

        KustoAgentRunRequest request = new(
            Goal,
            grant,
            provider,
            model,
            runId,
            [.. workspace.Capabilities, .. graphActions, "conversation.ask", "conversation.steer", "conversation.history", "conversation.time", "conversation.goal"],
            conversationTurn ? await Extensions.CaptureEnabledAsync(cancellationToken) : Extensions.CaptureSelections(),
            CapturePublicResearchBrief(),
            KeepHistory,
            graphScope: capturedGraph is null ? null : new GraphWriteTarget(capturedGraph.BaseState.GraphId, capturedGraph.BaseState.GenerationId, capturedGraph.BaseState.IngestionCount));
        KustoAgentRunResult? previous = result;
        return (request, (action, parameters, token) => InvokeRunContextAsync(workspace, capturedGraph, previous, action, parameters, token));
    }

    private async Task<IKustoAgentGraphWorkspace?> CaptureGraphContextAsync(Guid runId, CancellationToken cancellationToken)
    {
        if (createGraphWorkspace is null || (!ShareGraph && !conversationTurn))
        {
            return null;
        }

        try
        {
            return await createGraphWorkspace(runId, cancellationToken);
        }
        catch (InvalidOperationException) when (conversationTurn && !ShareGraph)
        {
            return null;
        }
    }

    private string? CapturePublicResearchBrief()
    {
        if (AllowPublicResearch)
        {
            return PublicResearchBrief;
        }

        return conversationTurn ? "Public research only. Ask for public search terms; private workspace content is not an approved search brief." : null;
    }

    private async Task<string> InvokeRunContextAsync(
        KustoWorkspaceSnapshotService workspace,
        IKustoAgentGraphWorkspace? capturedGraph,
        KustoAgentRunResult? previous,
        string action,
        string parameters,
        CancellationToken cancellationToken)
    {
        if (conversationTurn && !await EnsureContextConsentAsync(action, cancellationToken))
        {
            return "{\"withheld\":true,\"message\":\"The user did not approve sharing this context.\"}";
        }

        return await (action switch
        {
            "conversation.ask" => RequestQuestionAsync(parameters, cancellationToken),
            "conversation.steer" => Task.FromResult(steering.Reader.TryRead(out string? message) ? message : string.Empty),
            "conversation.history" => Task.FromResult(CaptureConversationHistory()),
            "conversation.time" => CaptureTimeWindowAsync(cancellationToken),
            "conversation.goal" => Task.FromResult(CapturePreviousGoal(previous, parameters)),
            _ => action.StartsWith("graph.", StringComparison.Ordinal) && capturedGraph is not null
                ? capturedGraph.InvokeAsync(action, parameters, cancellationToken)
                : workspace.InvokeAsync(action, parameters, cancellationToken),
        });
    }

    private string CaptureConversationHistory() => string.Join("\n\n", Messages.Where(message => message.Role is "You" or "Assistant")
        .TakeLast(8).Select(message => $"{message.Role}: {message.Text[..Math.Min(message.Text.Length, 1_024)]}"));

    private async Task<bool> EnsureContextConsentAsync(string action, CancellationToken cancellationToken)
    {
        string? category = action switch
        {
            "workspace.search" or "workspace.read" => "tab queries",
            "workspace.result" or "workspace.process" => "tab results",
            _ => action.StartsWith("graph.", StringComparison.Ordinal) ? "graph" : null,
        };
        if (category is null)
        {
            return true;
        }

        bool allowed = category switch
        {
            "tab queries" => ShareTabQueries,
            "tab results" => ShareTabResults,
            _ => ShareGraph,
        };
        if (allowed || withheldContext.Contains(category))
        {
            return allowed;
        }

        allowed = await RequestApprovalAsync($"Share bounded {category} from this workspace with the selected AI provider for this conversation? Query execution and publication remain separate actions.", cancellationToken);
        if (!allowed)
        {
            withheldContext.Add(category);
            return false;
        }

        switch (category)
        {
            case "tab queries": ShareTabQueries = true; break;
            case "tab results": ShareTabResults = true; break;
            default: ShareGraph = true; break;
        }

        return true;
    }

    private async Task ExecuteRunAsync(KustoAgentRunRequest request, Func<string, string, CancellationToken, Task<string>> context, CancellationToken cancellationToken)
    {
        Guid attempt = Guid.NewGuid();
        activeAttempt = attempt;
        StatusText = request.Resume ? "Resuming with fresh sessions" : "Running";
        AgentProgress progress = new(activity => OnUi(() =>
        {
            if (!IsRunning || activeAttempt != attempt)
            {
                return;
            }

            if (!activity.Phase.EndsWith(".delta", StringComparison.Ordinal) && Activities.Count < 500)
            {
                Activities.Add(activity);
            }

            AddActivityMessage(activity);
            StatusText = activity.Phase.EndsWith(".delta", StringComparison.Ordinal) ? activity.Phase[..^6] : activity.Phase;
        }));
        result = await service!.RunAsync(request, RequestApprovalAsync, progress, context, cancellationToken);
        Messages.Add(new KustoAgentChatMessageViewModel("Assistant", result.Report));
        if (ShouldCreateInvestigation(result))
        {
            completeInvestigation?.Invoke(request.Goal, result);
        }

        OnPropertyChanged(nameof(Report));
        OnPropertyChanged(nameof(Evidence));
        OnPropertyChanged(nameof(Queries));
        OnPropertyChanged(nameof(Tasks));
        OnPropertyChanged(nameof(Dashboards));
        OnPropertyChanged(nameof(GraphDrafts));
        OnPropertyChanged(nameof(Connections));
        OnPropertyChanged(nameof(Research));
        OnPropertyChanged(nameof(HasProposals));
        activeAttempt = Guid.Empty;
        StatusText = result.IsPartial ? "Partial" : "Completed";
    }

    private bool OwnsQuery(KustoAgentQueryProposal? proposal) => proposal is not null && Queries.Contains(proposal);

    private bool CanApplyQuery(KustoAgentQueryProposal? proposal) => proposal is not null && OwnsQuery(proposal) && !IsRunning
        && applyQuery is not null && querySource?.Target is not null && querySource.Target.Equals(proposal.Target);

    private void ApplyQuery(KustoAgentQueryProposal? proposal, bool append)
    {
        if (!CanApplyQuery(proposal) || proposal is null || querySource is null || applyQuery is null)
        {
            ErrorText = "This query proposal cannot be applied to its originating tab. Open it in a new tab instead.";
            return;
        }

        try
        {
            applyQuery(querySource, proposal, append);
            ErrorText = string.Empty;
            StatusText = append ? "Query appended" : "Query applied";
        }
        catch (InvalidOperationException)
        {
            ErrorText = "The originating tab was closed, edited or retargeted. Existing work was not changed; open the proposal in a new tab instead.";
        }
    }

    private void OpenQuery(KustoAgentQueryProposal? proposal)
    {
        if (!OwnsQuery(proposal) || proposal is null || openQuery is null || IsRunning)
        {
            ErrorText = "This query proposal is no longer available for application.";
            return;
        }

        openQuery(proposal);
        StatusText = "Query opened in a new tab; not executed";
    }

    private void AddActivityMessage(KustoAgentActivity activity)
    {
        if (activity.Phase.EndsWith(".delta", StringComparison.Ordinal))
        {
            string role = activity.Phase[..^6];
            if (Messages.Count > 0 && Messages[^1].Role == role)
            {
                Messages[^1].Append(activity.Message);
            }
            else
            {
                Messages.Add(new KustoAgentChatMessageViewModel(role, activity.Message));
            }

            return;
        }

        Messages.Add(new KustoAgentChatMessageViewModel(activity.Phase, activity.Message));
    }

    private async Task ResumeFromHistoryAsync(KustoAgentRunCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        if (IsRunning || service is null)
        {
            throw new InvalidOperationException("The workspace is already running another action.");
        }

        IsRunning = true;
        ErrorText = string.Empty;
        Activities.Clear();
        NotifyCommands();
        try
        {
            (KustoAIProviderKind provider, string model) = await getProvider(cancellationToken);
            if (provider != checkpoint.Request.ProviderKind || model != checkpoint.Request.Model)
            {
                throw new InvalidOperationException("The original provider/model changed; start a new independently reviewed run.");
            }

            Goal = checkpoint.Request.Goal;
            KeepHistory = true;
            (KustoAgentRunRequest local, Func<string, string, CancellationToken, Task<string>> context) = await CaptureRunContextAsync(checkpoint.Request.Grant, provider, model, cancellationToken, checkpoint.Request.RunId);
            ValidateGraphResumeScope(checkpoint, local);
            await RestoreGraphProposalsAsync(checkpoint.Result, cancellationToken);
            KustoAgentRunRequest resumed = new(
                local.Goal,
                checkpoint.Request.Grant,
                provider,
                model,
                checkpoint.Request.RunId,
                local.ClientCapabilities,
                checkpoint.Request.Extensions,
                checkpoint.Request.PublicResearchBrief,
                keepHistory: true,
                resume: true,
                graphScope: checkpoint.Request.GraphScope);
            await ExecuteRunAsync(resumed, context, cancellationToken);
        }
        finally
        {
            activeAttempt = Guid.Empty;
            pendingApproval?.TrySetResult(false);
            pendingApproval = null;
            ApprovalText = string.Empty;
            IsRunning = false;
            DisposeGraphIfClosed();
            NotifyCommands();
        }
    }

    private async Task<bool> RequestApprovalAsync(string detail, CancellationToken cancellationToken)
    {
        if (conversationTurn && !ShareResults && detail.StartsWith("Execute read-only query on ", StringComparison.Ordinal))
        {
            ShareResults = !withheldContext.Contains("query results") && await RequestApprovalAsync("Share bounded results from Agent queries with the selected AI provider for this conversation?", cancellationToken);
            if (!ShareResults)
            {
                withheldContext.Add("query results");
                return false;
            }
        }

        if (conversationTurn && AutonomousQueries && detail.StartsWith("Execute read-only query on ", StringComparison.Ordinal))
        {
            OnUi(() => Messages.Add(new KustoAgentChatMessageViewModel("Query approved (/yolo)", detail)));
            return true;
        }

        await approvalGate.Writer.WriteAsync(true, cancellationToken).ConfigureAwait(false);
        TaskCompletionSource<bool> decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        OnUi(() =>
        {
            pendingApproval = decision;
            ApprovalText = detail;
            StatusText = "Approval required";
            pendingApprovalMessage = new KustoAgentChatMessageViewModel("Approval required", detail, isPending: true);
            Messages.Add(pendingApprovalMessage);
            OnPropertyChanged(nameof(HasPendingApproval));
            NotifyCommands();
        });
        try
        {
            bool approved = await decision.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            OnUi(() => pendingApprovalMessage?.Complete(approved ? "Approved" : "Denied"));
            return approved;
        }
        finally
        {
            OnUi(() =>
            {
                if (ReferenceEquals(pendingApproval, decision))
                {
                    if (pendingApprovalMessage?.IsPending == true)
                    {
                        pendingApprovalMessage.Complete("Canceled");
                    }

                    pendingApprovalMessage = null;
                    pendingApproval = null;
                    ApprovalText = string.Empty;
                    OnPropertyChanged(nameof(HasPendingApproval));
                    NotifyCommands();
                }
            });
            approvalGate.Reader.TryRead(out _);
        }
    }

    private async Task<string> RequestQuestionAsync(string question, CancellationToken cancellationToken)
    {
        KustoAgentQuestion definition = KustoAgentQuestion.Read(question);
        await approvalGate.Writer.WriteAsync(true, cancellationToken).ConfigureAwait(false);
        TaskCompletionSource<string> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        KustoAgentChatMessageViewModel message = new("Question", definition.Question);
        KustoAgentQuestionViewModel picker = new(
            definition.Question,
            definition.Options,
            response => OnUi(() =>
            {
                if (ReferenceEquals(pendingQuestion, answer) && !answer.Task.IsCompleted)
                {
                    Messages.Add(new KustoAgentChatMessageViewModel("You", response));
                    message.Complete("Answered");
                    answer.TrySetResult(response);
                }
            }));
        OnUi(() =>
        {
            pendingQuestion = answer;
            CurrentQuestion = picker;
            Messages.Add(message);
            StatusText = "Waiting for your answer";
            NotifyCommands();
        });
        try
        {
            string response = await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return response;
        }
        finally
        {
            OnUi(() =>
            {
                if (ReferenceEquals(pendingQuestion, answer))
                {
                    picker.Complete();
                    if (!message.HasOutcome)
                    {
                        message.Complete("Canceled");
                    }

                    CurrentQuestion = null;
                    pendingQuestion = null;
                    NotifyCommands();
                }
            });
            approvalGate.Reader.TryRead(out _);
        }
    }

    private async Task RestoreGraphProposalsAsync(KustoAgentRunResult retained, CancellationToken cancellationToken)
    {
        if (graphWorkspace is null)
        {
            return;
        }

        foreach (KustoAgentGraphProposal proposal in retained.GraphProposals)
        {
            KustoAgentQueryEvidence source = retained.Evidence.Single(evidence => evidence.Id == proposal.EvidenceId);
            await graphWorkspace.RestoreDraftAsync(proposal, source, cancellationToken);
        }

        OnPropertyChanged(nameof(GraphDrafts));
    }

    private void Cancel()
    {
        RunCommand.Cancel();
        PublishDashboardCommand.Cancel();
        PublishGraphCommand.Cancel();
        SaveConnectionCommand.Cancel();
        History.ResumeCommand.Cancel();
        History.ResumeCommand.Cancel();
    }

    private async Task PublishDashboardAsync(KustoDashboard? dashboard, CancellationToken cancellationToken)
    {
        if (dashboard is null || result is null || !result.Dashboards.Contains(dashboard))
        {
            return;
        }

        IsRunning = true;
        NotifyCommands();
        try
        {
            string details = $"Publish dashboard '{dashboard.Title}' with {dashboard.Widgets.Count} widgets and five-minute refresh?\n\n"
                + string.Join("\n\n", dashboard.Widgets.Select(widget => $"{widget.Title}: {widget.ClusterUri}/{widget.DatabaseName}\n{widget.QueryText}"));
            if (await RequestApprovalAsync(details, cancellationToken))
            {
                await publishDashboard(dashboard, cancellationToken);
                StatusText = "Dashboard published; approved refresh is enabled.";
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Publication canceled";
        }
        catch (Exception)
        {
            ErrorText = "Dashboard publication failed; the proposal remains available for review.";
        }
        finally
        {
            IsRunning = false;
            DisposeGraphIfClosed();
            NotifyCommands();
        }
    }

    private bool CanPublish() => !IsRunning && !Extensions.IsBusy && !History.IsBusy && !HasPendingApproval;

    private async Task SaveConnectionAsync(KustoClusterConnection? connection, CancellationToken cancellationToken)
    {
        if (connection is null || saveConnection is null || result is null || !result.Connections.Contains(connection))
        {
            return;
        }

        IsRunning = true;
        NotifyCommands();
        try
        {
            if (await RequestApprovalAsync($"Save {connection.ClusterUri.AbsoluteUri} to Explorer with {connection.Databases.Count} discovered databases? This does not run a query or change the active tab/target.", cancellationToken))
            {
                await saveConnection(connection, cancellationToken);
                StatusText = "Reviewed connection saved to Explorer.";
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Connection save canceled";
        }
        catch (Exception)
        {
            ErrorText = "The connection was not saved. The run-local suggestion remains available for review.";
        }
        finally
        {
            IsRunning = false;
            DisposeGraphIfClosed();
            NotifyCommands();
        }
    }

    private async Task PublishGraphAsync(GraphImportBatch? draft, CancellationToken cancellationToken)
    {
        if (draft is null || graphWorkspace is null || !graphWorkspace.Drafts.Contains(draft))
        {
            return;
        }

        IsRunning = true;
        NotifyCommands();
        try
        {
            GraphStateSummary target = graphWorkspace.BaseState;
            string details = $"Add {draft.RelationshipObservations.Count} observed relationships to '{target.GraphName}' ({target.GraphId:D})?\n"
                + $"Reviewed generation: {target.GenerationId:D}; ingestion revision: {target.IngestionCount}. Active graph will not change.\n\n"
                + draft.Ingestion.SourceName + "\n" + draft.Ingestion.QueryText + "\n\n"
                + string.Join("\n", draft.RelationshipObservations.Select(observation => observation.Relationship.ToString()));
            if (await RequestApprovalAsync(details, cancellationToken))
            {
                await graphWorkspace.PublishAsync(draft.Ingestion.Id, cancellationToken);
                StatusText = "Reviewed graph observations published.";
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Graph publication canceled";
        }
        catch (Exception)
        {
            ErrorText = "Graph publication was not applied. Check changed source content or identity ambiguity before reviewing again.";
        }
        finally
        {
            IsRunning = false;
            DisposeGraphIfClosed();
            NotifyCommands();
        }
    }

    private void DisposeGraphIfClosed()
    {
        if (disposed)
        {
            graphWorkspace?.Dispose();
            graphWorkspace = null;
        }
    }

    private void OnUi(Action action)
    {
        if (uiContext is not null && !ReferenceEquals(SynchronizationContext.Current, uiContext))
        {
            uiContext.Post(_ => action(), null);
        }
        else
        {
            action();
        }
    }

    private void OnExtensionsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs arguments)
    {
        if (arguments.PropertyName == nameof(KustoAgentExtensionsViewModel.IsBusy))
        {
            NotifyCommands();
        }
    }

    private void NotifyCommands()
    {
        RunCommand.NotifyCanExecuteChanged();
        SendCommand.NotifyCanExecuteChanged();
        NewConversationCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RefreshScopeCommand.NotifyCanExecuteChanged();
        ApproveCommand.NotifyCanExecuteChanged();
        DenyCommand.NotifyCanExecuteChanged();
        PublishDashboardCommand.NotifyCanExecuteChanged();
        PublishGraphCommand.NotifyCanExecuteChanged();
        SaveConnectionCommand.NotifyCanExecuteChanged();
        ApplyQueryCommand.NotifyCanExecuteChanged();
        AppendQueryCommand.NotifyCanExecuteChanged();
        OpenQueryCommand.NotifyCanExecuteChanged();
        History.NotifyAvailabilityChanged();
        OnPropertyChanged(nameof(HasPendingApproval));
        OnPropertyChanged(nameof(HasPendingQuestion));
        OnPropertyChanged(nameof(InputPlaceholder));
    }

    private sealed class AgentProgress(Action<KustoAgentActivity> report) : IProgress<KustoAgentActivity>
    {
        public void Report(KustoAgentActivity value) => report(value);
    }
}
