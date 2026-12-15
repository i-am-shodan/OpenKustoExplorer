using System.Runtime.InteropServices.JavaScript;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenKustoExplorer.Desktop;
using OpenKustoExplorer.Desktop.Controls;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Browser;

/// <summary>
/// Exposes constrained fixture actions to the loopback Browser performance runner.
/// </summary>
public static partial class BrowserPerformanceExports
{
    private static BrowserPerformanceFixture? fixture;
    private static int largeDocumentIndex;
    private static int resultQueryIndex;
    private static WorkbenchView? workbench;
    private static Guid? agentDocumentId;

    /// <summary>
    /// Gets whether this Browser assembly was compiled without Debug instrumentation.
    /// </summary>
    /// <returns><see langword="true"/> for a Release build.</returns>
    [JSExport]
    public static bool IsReleaseBuild()
    {
#if DEBUG
        return false;
#else
        return true;
#endif
    }

    /// <summary>
    /// Gets the current Explorer pane width from the active performance fixture.
    /// </summary>
    /// <returns>The pane width, or zero before fixture initialization.</returns>
    [JSExport]
    public static double GetExplorerPaneWidth() => workbench?.ExplorerPaneWidth ?? 0;

    /// <summary>
    /// Prepares fixture data or focuses one real Avalonia interaction target.
    /// </summary>
    /// <param name="action">The constrained fixture action name.</param>
    /// <returns><see langword="true"/> when the action was accepted.</returns>
    [JSExport]
    public static bool Invoke(string action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        BrowserPerformanceFixture? currentFixture = fixture;
        WorkbenchView? currentWorkbench = workbench;
        if (currentFixture is null || currentWorkbench is null || !Dispatcher.UIThread.CheckAccess())
        {
            return false;
        }

        if (string.Equals(action, "prepare", StringComparison.Ordinal))
        {
            return currentFixture.Prepare();
        }

        if (string.Equals(action, "run-query", StringComparison.Ordinal))
        {
            return currentWorkbench.RunPerformanceQuery();
        }

        if (string.Equals(action, "repair-query", StringComparison.Ordinal))
        {
            return currentWorkbench.SetPerformanceQuery(BrowserPerformanceFixture.GetRepairQueryText());
        }

        if (string.Equals(action, "trend-query", StringComparison.Ordinal))
        {
            return currentWorkbench.SetPerformanceQuery(BrowserPerformanceFixture.GetTrendQueryText());
        }

        if (string.Equals(action, "render-timechart", StringComparison.Ordinal))
        {
            return currentWorkbench.RenderPerformanceTimeChart();
        }

        if (string.Equals(action, "open-custom-time-range", StringComparison.Ordinal))
        {
            return currentWorkbench.OpenPerformanceCustomTimeRange();
        }

        if (string.Equals(action, "record-large-result", StringComparison.Ordinal))
        {
            return currentWorkbench.StartPerformanceRecordedQuery(
                BrowserPerformanceFixture.LargeResultQueryText,
                BrowserPerformanceFixture.ResultRowCount);
        }

        if (string.Equals(action, "recording-ready", StringComparison.Ordinal))
        {
            return currentWorkbench.IsPerformanceRecordingReady();
        }

        if (string.Equals(action, "large-result-query", StringComparison.Ordinal))
        {
            return currentWorkbench.SetPerformanceQuery(
                BrowserPerformanceFixture.LargeResultQueryText);
        }

        if (string.Equals(action, "next-large-result-query", StringComparison.Ordinal))
        {
            resultQueryIndex++;
            return currentWorkbench.SetPerformanceQuery(
                BrowserPerformanceFixture.GetLargeResultQueryText(resultQueryIndex));
        }

        return InvokeDocumentAction(currentWorkbench, action)
            ?? currentWorkbench.InvokeShardFixture(action)
            ?? currentWorkbench.InvokeVisualizationFixture(action)
            ?? InvokeTargetAction(currentWorkbench, action)
            ?? currentWorkbench.FocusPerformanceTarget(action);
    }

    /// <summary>
    /// Connects the exported fixture bridge to the active Browser workbench.
    /// </summary>
    /// <param name="view">The active workbench view.</param>
    /// <param name="performanceFixture">The active synthetic fixture.</param>
    internal static void Initialize(WorkbenchView view, BrowserPerformanceFixture performanceFixture)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(performanceFixture);
        workbench = view;
        fixture = performanceFixture;
        largeDocumentIndex = 0;
        resultQueryIndex = 0;
    }

    private static bool? InvokeDocumentAction(WorkbenchView currentWorkbench, string action)
    {
        switch (action)
        {
            case "query-document":
                return currentWorkbench.FocusPerformanceDocument(BrowserPerformanceFixture.GetDefaultDocumentId());
            case "next-large-editor":
                IReadOnlyList<Guid> documentIds = BrowserPerformanceFixture.GetLargeDocumentIds();
                largeDocumentIndex = (largeDocumentIndex + 1) % documentIds.Count;
                return currentWorkbench.FocusPerformanceDocument(documentIds[largeDocumentIndex]);
            case "large-editor":
                largeDocumentIndex = 0;
                return currentWorkbench.FocusPerformanceDocument(BrowserPerformanceFixture.GetLargeDocumentId());
            default:
                return null;
        }
    }

    private static bool? InvokeTargetAction(WorkbenchView currentWorkbench, string action)
    {
        if (string.Equals(action, "query-idle", StringComparison.Ordinal))
        {
            return currentWorkbench.DataContext is MainWindowViewModel model && !model.RunQueryCommand.IsRunning;
        }

        if (action.StartsWith("agent-", StringComparison.Ordinal) && currentWorkbench.DataContext is MainWindowViewModel viewModel)
        {
            return InvokeAgentAction(currentWorkbench, viewModel, action);
        }

        const string ResultPagePrefix = "result-page-";
        if (action.StartsWith(ResultPagePrefix, StringComparison.Ordinal))
        {
            return action[ResultPagePrefix.Length..] switch
            {
                "next" => currentWorkbench.ActivatePerformanceResultPage(next: true),
                "previous" => currentWorkbench.ActivatePerformanceResultPage(next: false),
                _ => false,
            };
        }

        const string ActivatePrefix = "activate-";
        if (action.StartsWith(ActivatePrefix, StringComparison.Ordinal))
        {
            return currentWorkbench.ActivatePerformanceTarget(action[ActivatePrefix.Length..]);
        }

        return null;
    }

    private static bool InvokeAgentAction(WorkbenchView view, MainWindowViewModel viewModel, string action)
    {
        if (action == "agent-pane")
        {
            viewModel.IsCopilotPanelOpen = true;
            viewModel.AssistantModeIndex = 1;
            return viewModel.Agent.IsAvailable;
        }

        if (action == "agent-prepare-run")
        {
            viewModel.Agent.ShareTabQueries = true;
            if (viewModel.Agent.Tabs.FirstOrDefault() is not { } tab)
            {
                return false;
            }

            tab.IsSelected = true;
            agentDocumentId = viewModel.SelectedDocument?.Id;
            return true;
        }

        if (action == "agent-awaiting-approval")
        {
            return viewModel.Agent.HasPendingApproval;
        }

        if (action == "agent-rejection-ready")
        {
            return viewModel.Agent.HasPendingApproval && viewModel.Agent.ApprovalText.Contains("other-source", StringComparison.Ordinal);
        }

        if (action == "agent-awaiting-question")
        {
            return viewModel.Agent.HasPendingQuestion;
        }

        if (action == "agent-awaiting-followup")
        {
            return viewModel.Agent.HasPendingQuestion && viewModel.Agent.Messages.LastOrDefault(message => message.Role == "Question")?.Text.StartsWith("Which events", StringComparison.Ordinal) == true;
        }

        if (action is "agent-start" or "agent-approve" or "agent-reject")
        {
            return ExecuteAgentCommand(viewModel, action);
        }

        if (action == "agent-report-ready")
        {
            return IsAgentReportReady(viewModel);
        }

        return InvokeAgentControl(view, action);
    }

    private static bool ExecuteAgentCommand(MainWindowViewModel viewModel, string action)
    {
        System.Windows.Input.ICommand command = action switch
        {
            "agent-start" => viewModel.Agent.SendCommand,
            "agent-reject" => viewModel.Agent.DenyCommand,
            _ => viewModel.Agent.ApproveCommand,
        };
        if (!command.CanExecute(null))
        {
            return false;
        }

        command.Execute(null);
        return true;
    }

    private static bool IsAgentReportReady(MainWindowViewModel viewModel) => !viewModel.Agent.IsRunning && viewModel.Agent.StatusText == "Partial"
        && viewModel.Agent.Report.StartsWith("Reviewed synthetic Browser investigation; no backend evidence was claimed.", StringComparison.Ordinal)
        && viewModel.SelectedDocument?.Id == agentDocumentId;

    private static bool InvokeAgentControl(WorkbenchView view, string action)
    {
        if (action.StartsWith("agent-query-", StringComparison.Ordinal) && view.DataContext is MainWindowViewModel model)
        {
            return InvokeAgentQueryControl(view, model, action);
        }

        if (action.StartsWith("agent-question-", StringComparison.Ordinal))
        {
            return InvokeAgentQuestionControl(view, action);
        }

        if (action == "agent-markdown")
        {
            return IsAgentMarkdownRendered(view);
        }

        if (action is "agent-extensions" or "agent-history" or "agent-settings" or "agent-settings-collapsed")
        {
            return ShowAgentSettings(view, action);
        }

        if (action == "agent-report")
        {
            KustoMarkdownView? report = view.GetVisualDescendants().OfType<KustoMarkdownView>().FirstOrDefault(control => control.Text.StartsWith("Reviewed synthetic Browser investigation", StringComparison.Ordinal));
            report?.BringIntoView();
            return report?.IsEffectivelyVisible == true;
        }

        string target = action switch
        {
            "agent-approval-framed" => "Agent exact action approval",
            _ => "Agent goal",
        };
        Control? goal = view.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => AutomationProperties.GetName(control) == target && control.IsEffectivelyVisible);
        if (goal is null || !goal.IsEffectivelyVisible)
        {
            return false;
        }

        if (action == "agent-goal")
        {
            goal.BringIntoView();
            return goal.Focus();
        }

        goal.BringIntoView();
        return action is "agent-framed" or "agent-approval-framed" && IsAgentControlFramed(view, goal);
    }

    private static bool InvokeAgentQueryControl(WorkbenchView view, MainWindowViewModel model, string action)
    {
        return action switch
        {
            "agent-query-ready" => IsAgentQueryReady(model),
            "agent-query-opened" => IsAgentQueryOpened(model),
            _ => FocusAgentQueryControl(view, action == "agent-query-open" ? "Open agent query in new tab" : "Agent KQL proposal"),
        };
    }

    private static bool IsAgentQueryReady(MainWindowViewModel model) => !model.Agent.IsRunning
        && model.Agent.StatusText == "Completed"
        && model.Agent.Queries.Count == 1
        && !model.Agent.HasPendingQuestion
        && model.Agent.Evidence.Count == 0
        && model.SelectedDocument?.Id == agentDocumentId;

    private static bool IsAgentQueryOpened(MainWindowViewModel model) => model.Agent.Queries.Count == 1
        && model.SelectedDocument?.Id != agentDocumentId
        && model.QueryText == model.Agent.Queries[0].QueryText
        && Equals(model.SelectedDocument?.Target, model.Agent.Queries[0].Target)
        && !model.HasResultTable;

    private static bool FocusAgentQueryControl(WorkbenchView view, string name)
    {
        Control? control = view.GetVisualDescendants().OfType<Control>().FirstOrDefault(candidate => AutomationProperties.GetName(candidate) == name);
        control?.BringIntoView();
        return control?.IsEffectivelyVisible == true && control.Focus();
    }

    private static bool IsAgentControlFramed(WorkbenchView view, Control control) => control.TranslatePoint(default, view) is Point point
        && point.X >= 0 && point.Y >= 0 && control.Bounds.Width >= 100
        && point.X + control.Bounds.Width <= view.Bounds.Width + 1 && point.Y + control.Bounds.Height <= view.Bounds.Height + 1;

    private static bool InvokeAgentQuestionControl(WorkbenchView view, string action)
    {
        if (action == "agent-question-framed")
        {
            return IsPinnedQuestionFramed(view);
        }

        string name = action == "agent-question-options" ? "Agent suggested answers" : "Agent custom answer";
        Control? control = view.GetVisualDescendants().OfType<Control>().FirstOrDefault(candidate => AutomationProperties.GetName(candidate) == name && candidate.IsEffectivelyVisible);
        return control is not null && control.Focus();
    }

    private static bool IsPinnedQuestionFramed(WorkbenchView view)
    {
        KustoAgentQuestionView? question = view.GetVisualDescendants().OfType<KustoAgentQuestionView>().FirstOrDefault(control => control.IsEffectivelyVisible);
        TextBox? composer = view.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(control => AutomationProperties.GetName(control) == "Agent goal");
        return question is not null && composer is not null && !composer.IsEnabled
            && IsAgentControlFramed(view, question) && question.TranslatePoint(default, composer) is Point position
            && position.Y + question.Bounds.Height <= 1;
    }

    private static bool IsAgentMarkdownRendered(WorkbenchView view)
    {
        KustoMarkdownView? markdown = view.GetVisualDescendants().OfType<KustoMarkdownView>().FirstOrDefault(control => control.Text.Contains("## Findings", StringComparison.Ordinal));
        if (markdown is null)
        {
            return false;
        }

        SelectableTextBlock[] text = markdown.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
        bool heading = text.Any(control => control.FontWeight == Avalonia.Media.FontWeight.SemiBold && control.Inlines?.OfType<Run>().Any(run => run.Text == "Findings") == true);
        bool code = text.Any(control => control.Text == "Events | count");
        return heading && code && !text.Any(control => control.Text?.Contains("**", StringComparison.Ordinal) == true);
    }

    private static bool ShowAgentSettings(WorkbenchView view, string action)
    {
        Expander? settings = view.GetVisualDescendants().OfType<Expander>().FirstOrDefault(control => control.Name == "AgentSettingsPanel");
        if (settings is null)
        {
            return false;
        }

        if (action == "agent-settings-collapsed")
        {
            return !settings.IsExpanded && HasAgentBetaAndNotice(view);
        }

        settings.IsExpanded = true;
        if (action == "agent-settings")
        {
            settings.BringIntoView();
            return settings.IsEffectivelyVisible;
        }

        string name = action == "agent-extensions" ? "AgentExtensionsPanel" : "AgentSavedHistoryPanel";
        Expander? expander = settings.GetVisualDescendants().OfType<Expander>().FirstOrDefault(control => control.Name == name);
        if (expander is null)
        {
            return false;
        }

        expander.IsExpanded = true;
        expander.BringIntoView();
        return expander.IsEffectivelyVisible;
    }

    private static bool HasAgentBetaAndNotice(WorkbenchView view)
    {
        bool beta = view.GetVisualDescendants().OfType<TextBlock>().Any(control => control.Inlines?.OfType<Run>()
            .Any(run => run.Text == " Beta" && run.BaselineAlignment == Avalonia.Media.BaselineAlignment.Superscript) == true);
        return beta && view.GetVisualDescendants().OfType<TextBlock>().Any(control => control.Name == "AgentAccessNotice" && control.IsEffectivelyVisible);
    }
}
