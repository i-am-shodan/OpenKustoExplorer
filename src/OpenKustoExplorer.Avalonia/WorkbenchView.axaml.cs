using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using CommunityToolkit.Mvvm.Input;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Automations;
using OpenKustoExplorer.Application.Diagnostics;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Graphs;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Application.Sessions;
using OpenKustoExplorer.Desktop.Appearance;
using OpenKustoExplorer.Desktop.Controls;
using OpenKustoExplorer.Desktop.Editor;
using OpenKustoExplorer.Desktop.Graphs;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop;

/// <summary>
/// Hosts the primary Open Kusto Explorer workbench.
/// </summary>
public sealed partial class WorkbenchView : UserControl, IDisposable
{
    private const double ActivityRailWidth = 48;
    private const double CompactLayoutBreakpoint = 1080;
    private const double CopilotPanelWidth = 440;
    private const double ExplorerMaximumWidth = 600;
    private const double ExplorerMinimumWidth = 220;
    private const double MinimumQueryWorkspaceWidth = 420;
    private const double MobileLayoutBreakpoint = 620;
    private const int DashboardGridColumnCount = 48;
    private const int DashboardGridMaximumRowCount = 80;
    private const int DashboardMinimumColumnSpan = 8;
    private const int DashboardMinimumRowSpan = 6;
    private const double DocumentTabDragThreshold = 6;
    private const double ResultWheelScrollDistance = 90;
    private static readonly TimeSpan AutomationTickInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ResultTextCommitDelay = TimeSpan.FromMilliseconds(150);

    private static readonly (string ResourceKey, string LightColor, string DarkColor)[] HighContrastBrushSpecifications =
    [
        ("CanvasBrush", "#FFFFFF", "#000000"),
        ("SurfaceBrush", "#FFFFFF", "#000000"),
        ("RaisedSurfaceBrush", "#F2F2F2", "#090909"),
        ("SubtleSurfaceBrush", "#E6E6E6", "#161616"),
        ("ChromeSurfaceBrush", "#FFFFFF", "#000000"),
        ("ToolbarSurfaceBrush", "#F2F2F2", "#090909"),
        ("TabBarSurfaceBrush", "#E6E6E6", "#161616"),
        ("DecorativeDividerBrush", "#000000", "#FFFFFF"),
        ("ControlBoundaryBrush", "#000000", "#FFFFFF"),
        ("TextPrimaryBrush", "#000000", "#FFFFFF"),
        ("TextSecondaryBrush", "#000000", "#FFFFFF"),
        ("TextTertiaryBrush", "#1A1A1A", "#F2F2F2"),
        ("AccentBrush", "#004FCC", "#00E5FF"),
        ("AccentHoverBrush", "#003A99", "#8CEEFF"),
        ("AccentSubtleBrush", "#DDE8FF", "#003A42"),
        ("SelectionBrush", "#B8D2FF", "#005A66"),
        ("FocusBrush", "#004FCC", "#FFFF00"),
        ("SuccessBrush", "#006B3C", "#54FF9F"),
        ("WarningBrush", "#6D4600", "#FFFF00"),
        ("ErrorBrush", "#A40000", "#FF8080"),
        ("QueryErrorHighlightBrush", "#33A40000", "#55FF8080"),
        ("InfoBrush", "#004FCC", "#00E5FF"),
        ("OnAccentBrush", "#FFFFFF", "#000000"),
        ("SyntaxCommentBrush", "#333333", "#E6E6E6"),
        ("SyntaxKeywordBrush", "#004FCC", "#8CEEFF"),
        ("SyntaxEntityBrush", "#6D4600", "#FFFF00"),
        ("SyntaxNameBrush", "#004FCC", "#00E5FF"),
        ("SyntaxFunctionBrush", "#A40000", "#FF8080"),
        ("SyntaxLiteralBrush", "#006B3C", "#54FF9F"),
        ("SyntaxVariableBrush", "#6D4600", "#FFFF00"),
    ];

    private static readonly Dictionary<string, Func<WorkbenchView, MainWindowViewModel, bool>> ShardFixtureActions = new(StringComparer.Ordinal)
    {
        ["shard-open"] = OpenShardFixture,
        ["shard-pending"] = IsShardFixturePending,
        ["shard-configured"] = IsShardFixtureConfigured,
        ["shard-update"] = UpdateShardFixture,
        ["shard-start"] = FocusShardFixtureStart,
        ["shard-end"] = FocusShardFixtureEnd,
        ["shard-size"] = FocusShardFixtureSize,
        ["shard-edited"] = IsShardFixtureEdited,
    };

    private static readonly Dictionary<string, Func<WorkbenchView, MainWindowViewModel, bool>> VisualizationFixtureActions = new(StringComparer.Ordinal)
    {
        ["visualization-open"] = OpenVisualizationFixture,
        ["visualization-images"] = AreVisualizationFixtureImagesVisible,
        ["visualization-picker-collapsed"] = IsVisualizationFixturePickerCollapsed,
        ["visualization-example"] = ShowVisualizationFixtureExample,
        ["visualization-pivot"] = RenderVisualizationFixturePivot,
        ["visualization-pivot-ready"] = IsVisualizationFixturePivotReady,
        ["visualization-add-slice"] = AddVisualizationFixtureSlice,
        ["visualization-select-group"] = SelectVisualizationFixtureGroupAction,
        ["visualization-open-example"] = OpenVisualizationFixtureExample,
        ["visualization-example-ready"] = IsVisualizationFixtureExampleReady,
    };

    private readonly CancellationTokenSource automationCancellationSource = new();
    private readonly ObservableCollection<SignedInUserAvatarViewModel> signedInUsers = [];
    private readonly DispatcherTimer resultColumnFilterCommitTimer;
    private readonly DispatcherTimer resultSearchCommitTimer;
    private Button? appearanceButton;
    private AppearanceSettings? appearanceSettings;
    private Button? automationButton;
    private IWorkbenchAutomationNotificationDispatcher? automationNotificationDispatcher;
    private Grid? automationVisualizationSurface;
    private DispatcherTimer? automationTimer;
    private Button? connectionsButton;
    private Button? copilotExpandButton;
    private Border? copilotPanel;
    private TextBox? copilotPrompt;
    private TextBlock? densityDescription;
    private ToggleSwitch? densityToggle;
    private Button? dashboardButton;
    private ItemsControl? dashboardCanvas;
    private Control? dashboardInteractionControl;
    private Point dashboardInteractionOrigin;
    private int dashboardInteractionStartColumn;
    private int dashboardInteractionStartColumnSpan;
    private int dashboardInteractionStartRow;
    private int dashboardInteractionStartRowSpan;
    private KustoDashboardWidgetViewModel? dashboardInteractionWidget;
    private bool isDashboardResize;
    private bool documentTabDropAfter;
    private TabStripItem? documentTabDropTarget;
    private Point documentTabDragOrigin;
    private IPointer? documentTabPointer;
    private TabStrip? documentTabs;
    private ToggleButton? documentTabsToggleButton;
    private KustoDocumentViewModel? draggedDocument;
    private Control? draggedDocumentTab;
    private bool? explorerPaneOpenPreference;
    private double explorerPaneWidth = 280;
    private IPointer? explorerResizePointer;
    private double explorerResizeStartPointerX;
    private double explorerResizeStartWidth;
    private Border? explorerResizeHandle;
    private int focusRegionIndex = -1;
    private Button? graphButton;
    private KustoGraphControl? graphCanvas;
    private TextBox? graphCypherEditor;
    private TextBox? graphSearch;
    private Grid? graphViewport;
    private Border? graphViewportToolbar;
    private StackPanel? headerBrand;
    private Border? headerDivider;
    private Border? highContrastNotice;
    private KustoEditorController? editorController;
    private RadioButton? darkThemeOption;
    private RadioButton? settingsDarkThemeOption;
    private ComboBox? settingsAIProvider;
    private ComboBox? settingsAzureOpenAIAuthentication;
    private TextBox? settingsAzureOpenAIApiKeyEnvironmentVariable;
    private Grid? settingsAzureOpenAIApiKeyRow;
    private TextBox? settingsAzureOpenAIDeployment;
    private TextBox? settingsAzureOpenAIEndpoint;
    private StackPanel? settingsAzureOpenAIOptions;
    private ToggleSwitch? settingsCopilotAzureMcpToggle;
    private Grid? settingsCopilotAzureMcpRow;
    private ComboBox? settingsCopilotDefaultModel;
    private Grid? settingsCopilotDefaultModelRow;
    private ToggleSwitch? settingsCopilotMicrosoftLearnMcpToggle;
    private Grid? settingsCopilotMicrosoftLearnMcpRow;
    private ToggleSwitch? settingsCopilotShareResultDataToggle;
    private ToggleSwitch? settingsCopilotShareSchemaToggle;
    private ToggleSwitch? settingsCopilotShareTabContentToggle;
    private ToggleSwitch? settingsDensityToggle;
    private Border? settingsDialog;
    private ToggleSwitch? settingsKqlHoverHelpToggle;
    private RadioButton? settingsLightThemeOption;
    private Button? settingsLocalDataAction;
    private TextBlock? settingsLocalDataActionText;
    private TextBox? settingsOpenAIApiKeyEnvironmentVariable;
    private TextBox? settingsOpenAIEndpoint;
    private TextBox? settingsOpenAIModel;
    private StackPanel? settingsOpenAIOptions;
    private Slider? settingsResultTextZoomSlider;
    private TextBlock? settingsResultTextZoomValue;
    private Button? settingsButton;
    private RadioButton? settingsSystemThemeOption;
    private Slider? settingsTextZoomSlider;
    private TextBlock? settingsTextZoomValue;
    private bool suppressSettingsAIProviderChange;
    private bool suppressSettingsAzureOpenAIAuthenticationChange;
    private bool suppressSettingsCopilotDefaultModelChange;
    private bool isDisposed;
    private bool isDocumentTabDragging;
    private CancellationTokenSource? identityRefreshCancellationSource;
    private IKustoIdentityService? identityService;
    private bool isNarrowLayout;
    private RadioButton? lightThemeOption;
    private SplitView? navigationSplitView;
    private Button? newQueryButton;
    private KustoResultColumnViewModel? pendingResultColumnFilter;
    private long pendingResultColumnFilterOperationId;
    private string? pendingResultColumnFilterText;
    private long pendingResultContainersOperationId;
    private long pendingResultFirstRowOperationId;
    private EventHandler? pendingResultRowsLayoutHandler;
    private EventHandler? pendingWorkspaceLayoutHandler;
    private string? pendingWorkspaceName;
    private long pendingWorkspaceOperationId;
    private SplitView? pertinentValuesSplitView;
    private IWorkbenchPerformanceSink performanceSink = NullWorkbenchPerformanceSink.Instance;
    private Action? storageManagementAction;
    private TextEditor? queryEditor;
    private Button? recordButton;
    private Border? resultHorizontalOverflowHint;
    private ScrollBar? resultHorizontalScrollBar;
    private ScrollViewer? resultRowsScrollViewer;
    private Slider? resultTextZoomSlider;
    private TextBlock? resultTextZoomValue;
    private long pendingResultSearchOperationId;
    private string? pendingResultSearchText;
    private Task? performanceFixtureTask;
    private Guid? visualizationFixtureDocumentId;
    private string? visualizationFixtureQuery;
    private int visualizationFixtureDocumentCount;
    private string? performanceRecordingName;
    private ScrollViewer? resultScrollViewer;
    private TabControl? resultTabs;
    private ScrollBar? resultVerticalScrollBar;
    private Grid? resultView;
    private ListBox? resultsList;
    private TextBox? schemaSearch;
    private Button? sessionsButton;
    private ItemsControl? signedInUsersList;
    private RadioButton? systemThemeOption;
    private KustoTabSearchView? tabSearchView;
    private ToggleButton? queryToolbarToggleButton;
    private Slider? textZoomSlider;
    private TextBlock? textZoomValue;
    private Button? updateButton;
    private Grid? visualizationSurface;

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkbenchView"/> class for compiled XAML and design tools.
    /// </summary>
    public WorkbenchView()
    {
        resultSearchCommitTimer = new DispatcherTimer(
            ResultTextCommitDelay,
            DispatcherPriority.Background,
            OnResultSearchCommitTimerTick);
        resultColumnFilterCommitTimer = new DispatcherTimer(
            ResultTextCommitDelay,
            DispatcherPriority.Background,
            OnResultColumnFilterCommitTimerTick);
        using (KustoPerformanceTrace.Measure("startup.main_window.xaml.load"))
        {
            AvaloniaXamlLoader.Load(this);
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkbenchView"/> class.
    /// </summary>
    /// <param name="viewModel">The workbench presentation model.</param>
    /// <param name="appearanceSettings">The desktop appearance settings.</param>
    /// <param name="identityService">The process-lifetime signed-in account service.</param>
    /// <param name="notificationDispatcher">The required host notification dispatcher.</param>
    /// <param name="performanceSink">The optional detailed workbench performance sink.</param>
    /// <param name="storageManagementAction">The optional host browser-storage management action.</param>
    /// <exception cref="ArgumentNullException"><paramref name="viewModel"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="appearanceSettings"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="identityService"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The compiled editor control cannot be located.</exception>
    public WorkbenchView(
        MainWindowViewModel viewModel,
        AppearanceSettings appearanceSettings,
        IKustoIdentityService identityService,
        IWorkbenchAutomationNotificationDispatcher notificationDispatcher,
        IWorkbenchPerformanceSink? performanceSink = null,
        Action? storageManagementAction = null)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(appearanceSettings);
        ArgumentNullException.ThrowIfNull(identityService);
        ArgumentNullException.ThrowIfNull(notificationDispatcher);
        if (viewModel.HostCapabilities.StorageManagementMode == WorkbenchStorageManagementMode.BrowserDialog
            && storageManagementAction is null)
        {
            throw new ArgumentNullException(
                nameof(storageManagementAction),
                "Browser storage management requires a host action.");
        }

        this.performanceSink = performanceSink ?? NullWorkbenchPerformanceSink.Instance;
        this.storageManagementAction = storageManagementAction;
        DataContext = viewModel;
        InitializeInteractiveControls();
        if (this.performanceSink.IsEnabled)
        {
            viewModel.ResultRows.CollectionChanged += OnResultRowsCollectionChanged;
        }

        if (storageManagementAction is not null)
        {
            AutomationProperties.SetName(settingsLocalDataAction!, "Manage browser storage");
            settingsLocalDataActionText!.Text = "Manage storage";
        }

        automationNotificationDispatcher = notificationDispatcher;
        viewModel.AutomationNotificationRequested += OnAutomationNotificationRequested;
        this.appearanceSettings = appearanceSettings;
        viewModel.ApplyCopilotDefaults(CreateCopilotDefaults(appearanceSettings, viewModel.HostCapabilities));
        this.identityService = identityService;
        signedInUsersList!.ItemsSource = signedInUsers;
        identityService.SignedInUsersChanged += OnSignedInUsersChanged;
        QueueSignedInUsersRefresh();
        appearanceSettings.PropertyChanged += OnAppearancePropertyChanged;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        UpdateAppearanceClasses();
        UpdateResponsiveLayout(Width);

        editorController = new KustoEditorController(
            queryEditor!,
            viewModel,
            appearanceSettings,
            this.performanceSink);
        automationTimer = new DispatcherTimer(
            AutomationTickInterval,
            DispatcherPriority.Background,
            OnAutomationTimerTick);
        automationTimer.Start();
    }

    /// <summary>
    /// Occurs when the user invokes an available host-managed update.
    /// </summary>
    internal event EventHandler? OpenUpdateRequested;

    /// <summary>
    /// Gets the current Explorer pane width for Browser interaction verification.
    /// </summary>
    internal double ExplorerPaneWidth => explorerPaneWidth;

    /// <summary>
    /// Releases editor event subscriptions owned by this window.
    /// </summary>
    public void Dispose()
    {
        if (!isDisposed)
        {
            isDisposed = true;
            automationTimer?.Stop();
            automationTimer = null;
            CancelPendingResultTextCommits("disposed");
            resultSearchCommitTimer.Tick -= OnResultSearchCommitTimerTick;
            resultColumnFilterCommitTimer.Tick -= OnResultColumnFilterCommitTimerTick;
            automationCancellationSource.Cancel();
            identityRefreshCancellationSource?.Cancel();
            identityRefreshCancellationSource?.Dispose();
            identityRefreshCancellationSource = null;
            editorController?.Dispose();
            ActualThemeVariantChanged -= OnActualThemeVariantChanged;

            if (DataContext is MainWindowViewModel viewModel)
            {
                viewModel.AutomationNotificationRequested -= OnAutomationNotificationRequested;
                viewModel.ResultRows.CollectionChanged -= OnResultRowsCollectionChanged;
            }

            if (automationNotificationDispatcher is IDisposable disposableDispatcher)
            {
                disposableDispatcher.Dispose();
            }

            automationNotificationDispatcher = null;
            OpenUpdateRequested = null;
            storageManagementAction = null;
            CancelPendingResultRowsPaint("disposed");
            CancelPendingWorkspaceOperation("disposed");

            if (appearanceSettings is not null)
            {
                appearanceSettings.PropertyChanged -= OnAppearancePropertyChanged;
            }

            if (identityService is not null)
            {
                identityService.SignedInUsersChanged -= OnSignedInUsersChanged;
                identityService = null;
            }

            foreach (SignedInUserAvatarViewModel user in signedInUsers)
            {
                user.Dispose();
            }

            signedInUsers.Clear();

            if (DataContext is IDisposable disposableViewModel)
            {
                disposableViewModel.Dispose();
            }

            automationCancellationSource.Dispose();
        }
    }

    /// <summary>
    /// Applies one bounded keyboard move or resize step to a dashboard widget.
    /// </summary>
    /// <param name="widget">The widget to adjust.</param>
    /// <param name="key">The requested arrow direction.</param>
    /// <param name="isResize">Whether to resize instead of move.</param>
    /// <returns><see langword="true"/> when the key represents a layout action.</returns>
    internal static bool AdjustDashboardWidgetLayout(
        KustoDashboardWidgetViewModel widget,
        Key key,
        bool isResize)
    {
        ArgumentNullException.ThrowIfNull(widget);
        if (key is not (Key.Left or Key.Right or Key.Up or Key.Down))
        {
            return false;
        }

        int column = widget.Column;
        int row = widget.Row;
        int columnSpan = widget.ColumnSpan;
        int rowSpan = widget.RowSpan;
        if (isResize)
        {
            columnSpan = key switch
            {
                Key.Left => Math.Max(DashboardMinimumColumnSpan, columnSpan - 1),
                Key.Right => Math.Min(DashboardGridColumnCount - column, columnSpan + 1),
                _ => columnSpan,
            };
            rowSpan = key switch
            {
                Key.Up => Math.Max(DashboardMinimumRowSpan, rowSpan - 1),
                Key.Down => Math.Min(DashboardGridMaximumRowCount - row, rowSpan + 1),
                _ => rowSpan,
            };
        }
        else
        {
            column = key switch
            {
                Key.Left => Math.Max(0, column - 1),
                Key.Right => Math.Min(DashboardGridColumnCount - columnSpan, column + 1),
                _ => column,
            };
            row = key switch
            {
                Key.Up => Math.Max(0, row - 1),
                Key.Down => Math.Min(DashboardGridMaximumRowCount - rowSpan, row + 1),
                _ => row,
            };
        }

        widget.PreviewLayout(column, row, columnSpan, rowSpan);
        widget.CommitLayout();
        return true;
    }

    /// <summary>
    /// Calculates the bounded row offset produced by vertical wheel input.
    /// </summary>
    /// <param name="currentOffset">The current vertical row offset.</param>
    /// <param name="maximumOffset">The maximum vertical row offset.</param>
    /// <param name="wheelDelta">The vertical wheel delta, where positive values scroll up.</param>
    /// <returns>The next bounded vertical row offset.</returns>
    internal static double CalculateResultWheelOffset(
        double currentOffset,
        double maximumOffset,
        double wheelDelta)
    {
        return Math.Clamp(
            currentOffset - (wheelDelta * ResultWheelScrollDistance),
            0,
            Math.Max(0, maximumOffset));
    }

    /// <summary>
    /// Renders a chart surface into a bitmap clipboard item matching the saved PNG.
    /// </summary>
    /// <param name="chartSurface">The rendered chart surface.</param>
    /// <returns>A clipboard item containing the chart bitmap.</returns>
    internal static DataTransferItem CreateChartClipboardItem(Control chartSurface)
    {
        ArgumentNullException.ThrowIfNull(chartSurface);
        using RenderTargetBitmap rendered = RenderChartBitmap(chartSurface);
        using MemoryStream png = new();
        rendered.Save(png, PngBitmapEncoderOptions.Default);
        png.Position = 0;

        // The clipboard owns this bitmap until the platform has consumed it.
        return DataTransferItem.Create(DataFormat.Bitmap, new Bitmap(png));
    }

    /// <summary>
    /// Focuses one constrained control used by the Browser performance fixture.
    /// </summary>
    /// <param name="target">The fixture target name.</param>
    /// <returns><see langword="true"/> when the target exists and was focused.</returns>
    internal bool FocusPerformanceTarget(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        if (target == "run-options-open")
        {
            return this.FindControl<SplitButton>("RunOptionsButton")?.Flyout?.IsOpen == true;
        }

        if (target is "explorer-open" or "explorer-closed")
        {
            return navigationSplitView is not null
                && navigationSplitView.IsPaneOpen == (target == "explorer-open");
        }

        Control? control = FindPerformanceTarget(target);
        if (control is null || !control.IsEffectivelyVisible)
        {
            return false;
        }

        control.Focus();
        return true;
    }

    /// <summary>Exercises time-shard dialog editing without executing remote queries.</summary>
    /// <param name="action">The constrained sharding fixture action.</param>
    /// <returns>The action result, or <see langword="null"/> for another fixture feature.</returns>
    internal bool? InvokeShardFixture(string action)
    {
        if (!action.StartsWith("shard-", StringComparison.Ordinal))
        {
            return null;
        }

        return DataContext is MainWindowViewModel model
            && ShardFixtureActions.TryGetValue(action, out Func<WorkbenchView, MainWindowViewModel, bool>? invoke)
            && invoke(this, model);
    }

    /// <summary>Exercises the shared visualization controls for a synthetic Browser smoke session.</summary>
    /// <param name="action">The constrained visualization fixture action.</param>
    /// <returns>The action result, or <see langword="null"/> for another fixture feature.</returns>
    internal bool? InvokeVisualizationFixture(string action)
    {
        if (!action.StartsWith("visualization-", StringComparison.Ordinal))
        {
            return null;
        }

        return DataContext is MainWindowViewModel model
            && VisualizationFixtureActions.TryGetValue(action, out Func<WorkbenchView, MainWindowViewModel, bool>? invoke)
            && invoke(this, model);
    }

    /// <summary>
    /// Activates one real button through its routed click event for deterministic stress workloads.
    /// </summary>
    /// <param name="target">The constrained fixture target name.</param>
    /// <returns><see langword="true"/> when a visible enabled button was activated.</returns>
    internal bool ActivatePerformanceTarget(string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        if (FindPerformanceTarget(target) is not Button { IsEffectivelyVisible: true, IsEnabled: true } button)
        {
            return false;
        }

        if (button.Command is { } command)
        {
            if (!command.CanExecute(button.CommandParameter))
            {
                return false;
            }

            command.Execute(button.CommandParameter);
        }
        else
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        return true;
    }

    /// <summary>
    /// Executes one live-result paging command for a sustained Browser workload.
    /// </summary>
    /// <param name="next">Whether to advance instead of returning to the previous page.</param>
    /// <returns><see langword="true"/> when the requested page change was available.</returns>
    internal bool ActivatePerformanceResultPage(bool next)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return false;
        }

        IRelayCommand command = next
            ? viewModel.NextResultPageCommand
            : viewModel.PreviousResultPageCommand;
        if (!command.CanExecute(null))
        {
            return false;
        }

        command.Execute(null);
        return true;
    }

    /// <summary>
    /// Selects the custom dashboard time range for the Browser performance fixture.
    /// </summary>
    /// <returns><see langword="true"/> when the custom time-range selection was accepted.</returns>
    internal bool OpenPerformanceCustomTimeRange()
    {
        if (DataContext is not MainWindowViewModel viewModel
            || viewModel.Dashboard.SelectedDashboard is null)
        {
            return false;
        }

        KustoDashboardTimeRangeOptionViewModel? customOption = viewModel.Dashboard.TimeRangeOptions
            .FirstOrDefault(option => option.IsCustom);
        if (customOption is null)
        {
            return false;
        }

        viewModel.Dashboard.SelectedTimeRangeOption = customOption;
        return true;
    }

    /// <summary>
    /// Selects and focuses one query document for a constrained Browser performance fixture.
    /// </summary>
    /// <param name="documentId">The fixture document identifier.</param>
    /// <returns><see langword="true"/> when the document exists and the editor is visible.</returns>
    internal bool FocusPerformanceDocument(Guid documentId)
    {
        if (DataContext is not MainWindowViewModel viewModel
            || queryEditor is null
            || !queryEditor.IsEffectivelyVisible
            || viewModel.Documents.FirstOrDefault(document => document.Id == documentId)
                is not KustoDocumentViewModel document)
        {
            return false;
        }

        viewModel.SelectedDocument = document;
        queryEditor.TextArea.Focus();
        return true;
    }

    /// <summary>
    /// Runs the active query for a constrained Browser performance fixture.
    /// </summary>
    /// <returns><see langword="true"/> when query execution was started.</returns>
    internal bool RunPerformanceQuery()
    {
        if (DataContext is not MainWindowViewModel viewModel
            || !viewModel.RunQueryCommand.CanExecute(null))
        {
            return false;
        }

        viewModel.RunQueryCommand.Execute(null);
        return true;
    }

    /// <summary>
    /// Starts, records, and stops one deterministic large query for Browser performance profiling.
    /// </summary>
    /// <param name="queryText">The deterministic query text.</param>
    /// <param name="expectedRowCount">The expected result row count.</param>
    /// <returns><see langword="true"/> when the operation was started.</returns>
    internal bool StartPerformanceRecordedQuery(string queryText, int expectedRowCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedRowCount);
        if (DataContext is not MainWindowViewModel viewModel
            || performanceFixtureTask is { IsCompleted: false })
        {
            return false;
        }

        performanceFixtureTask = RunPerformanceRecordedQueryAsync(
            this,
            viewModel,
            queryText,
            expectedRowCount);
        _ = ObservePerformanceTaskAsync(performanceFixtureTask);
        return true;
    }

    /// <summary>
    /// Gets whether the fixture recording completed and its primary table is visible in Localhost Explorer.
    /// </summary>
    /// <returns><see langword="true"/> when recording and Explorer refresh both completed.</returns>
    internal bool IsPerformanceRecordingReady()
    {
        if (performanceFixtureTask is not { IsCompletedSuccessfully: true }
            || performanceRecordingName is null
            || DataContext is not MainWindowViewModel viewModel
            || viewModel.Recording.HasActiveRecording)
        {
            return false;
        }

        return viewModel.Clusters
            .Where(cluster => cluster.IsLocalhost)
            .SelectMany(cluster => cluster.Databases)
            .Any(database => string.Equals(database.Name, performanceRecordingName, StringComparison.Ordinal)
                && database.Tables.Any(table => string.Equals(
                    table.Name,
                    "Query_000001",
                    StringComparison.Ordinal)));
    }

    /// <summary>
    /// Loads a deterministic query into the active document for a Browser fixture capture.
    /// </summary>
    /// <param name="queryText">The query text to load.</param>
    /// <returns><see langword="true"/> when the active query document was updated.</returns>
    internal bool SetPerformanceQuery(string queryText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        if (DataContext is not MainWindowViewModel viewModel || queryEditor is null)
        {
            return false;
        }

        viewModel.QueryText = queryText;
        viewModel.CaretPosition = queryText.Length;
        queryEditor.TextArea.Focus();
        return true;
    }

    /// <summary>
    /// Renders the active fixture result as a time chart.
    /// </summary>
    /// <returns><see langword="true"/> when the visualization command was available.</returns>
    internal bool RenderPerformanceTimeChart()
    {
        const string VisualizationName = "TimeChart";
        if (DataContext is not MainWindowViewModel viewModel
            || !viewModel.RenderVisualizationCommand.CanExecute(VisualizationName))
        {
            return false;
        }

        viewModel.RenderVisualizationCommand.Execute(VisualizationName);
        return true;
    }

    /// <summary>
    /// Reveals the host-managed update action for an available release.
    /// </summary>
    /// <param name="tagName">The release tag shown in accessible text.</param>
    internal void ShowAvailableUpdate(string tagName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tagName);
        AutomationProperties.SetName(updateButton!, $"Update to {tagName}");
        ToolTip.SetTip(updateButton!, $"{tagName} is available. Open the official GitHub release.");
        updateButton!.IsVisible = true;
    }

    /// <inheritdoc />
    protected override void OnUnloaded(RoutedEventArgs e)
    {
        Dispose();
        base.OnUnloaded(e);
    }

    /// <inheritdoc />
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        KustoPerformanceTrace.RecordStartupMilestone("startup.main_window.opened");

        if (DataContext is MainWindowViewModel viewModel
            && !automationCancellationSource.IsCancellationRequested)
        {
            _ = RunAutomationTickAsync(viewModel);
        }
    }

    private static bool SelectVisualizationFixtureGroup(MainWindowViewModel model)
    {
        if (model.Visualization?.TimePivot is not { } pivot || pivot.RefreshCommand.IsRunning)
        {
            return false;
        }

        KustoTimePivotRowViewModel? group = pivot.VisibleRows.FirstOrDefault(row => row.Depth == 1);
        if (group is null)
        {
            return false;
        }

        pivot.SelectGroup(group);
        return pivot.FilteredRowOrdinals.Count > 0 && pivot.FilteredRowOrdinals.Count < pivot.EventCount;
    }

    private static async Task RunPerformanceRecordedQueryAsync(
        WorkbenchView view,
        MainWindowViewModel viewModel,
        string queryText,
        int expectedRowCount)
    {
        long operationId = view.performanceSink.StartOperation(
            "fixture.recording.query",
            expectedRowCount);
        try
        {
            if (viewModel.Recording.HasActiveRecording)
            {
                await viewModel.Recording.StopRecordingCommand.ExecuteAsync(null);
            }

            await viewModel.Recording.OpenRecordingCommand.ExecuteAsync(null);
            view.performanceRecordingName = $"Performance recording {Guid.NewGuid():N}";
            viewModel.Recording.NewSessionName = view.performanceRecordingName;
            await viewModel.Recording.StartRecordingCommand.ExecuteAsync(null);
            viewModel.ShowQueryWorkbenchCommand.Execute(null);
            viewModel.QueryText = queryText;
            viewModel.CaretPosition = queryText.Length;
            await viewModel.RunQueryCommand.ExecuteAsync(null);
            await viewModel.Recording.StopRecordingCommand.ExecuteAsync(null);
            await view.performanceSink.CompleteOperationAfterRenderAsync(
                operationId,
                viewModel.Recording.HasRecordingError ? "failed" : "completed");
        }
        catch
        {
            view.performanceSink.CompleteOperation(operationId, "failed");
            throw;
        }
    }

    private static void CancelActiveExecution(MainWindowViewModel viewModel)
    {
        if (viewModel.Graph.IsFindingRoutes)
        {
            viewModel.Graph.CancelRouteCommand.Execute(null);
        }
        else if (viewModel.Graph.IsCypherRunning)
        {
            viewModel.Graph.CancelCypherCommand.Execute(null);
        }
        else
        {
            viewModel.CancelQueryCommand.Execute(null);
        }
    }

    private static KustoCopilotDefaults CreateCopilotDefaults(
        AppearanceSettings settings,
        WorkbenchHostCapabilities capabilities)
    {
        return new KustoCopilotDefaults(
            settings.CopilotShareTabContentByDefault,
            settings.CopilotShareSchemaByDefault,
            settings.CopilotShareResultDataByDefault,
            capabilities.SupportsMcp && settings.CopilotEnableMicrosoftLearnMcpByDefault,
            capabilities.SupportsMcp && settings.CopilotEnableAzureMcpByDefault,
            settings.CopilotDefaultModel);
    }

    private static bool IsCopilotDefaultProperty(string? propertyName)
    {
        return propertyName is nameof(AppearanceSettings.CopilotShareTabContentByDefault)
            or nameof(AppearanceSettings.CopilotDefaultModel)
            or nameof(AppearanceSettings.CopilotShareSchemaByDefault)
            or nameof(AppearanceSettings.CopilotShareResultDataByDefault)
            or nameof(AppearanceSettings.CopilotEnableMicrosoftLearnMcpByDefault)
            or nameof(AppearanceSettings.CopilotEnableAzureMcpByDefault);
    }

    private static bool IsAIProviderProperty(string? propertyName)
    {
        return propertyName is nameof(AppearanceSettings.ProviderKind)
            or nameof(AppearanceSettings.AzureOpenAIEndpoint)
            or nameof(AppearanceSettings.AzureOpenAIDeployment)
            or nameof(AppearanceSettings.AzureOpenAIAuthenticationKind)
            or nameof(AppearanceSettings.AzureOpenAIApiKeyEnvironmentVariable)
            or nameof(AppearanceSettings.OpenAIEndpoint)
            or nameof(AppearanceSettings.OpenAIModel)
            or nameof(AppearanceSettings.OpenAIApiKeyEnvironmentVariable);
    }

    private static bool IsWorkspaceActive(MainWindowViewModel viewModel, string workspaceName)
    {
        return workspaceName switch
        {
            "query" => viewModel.IsQueryWorkbenchView,
            "dashboard" => viewModel.IsDashboardView,
            "automation" => viewModel.IsAutomationView,
            "sessions" => viewModel.IsSessionsView,
            "graph" => viewModel.IsGraphView,
            _ => false,
        };
    }

    private static async Task ObservePerformanceTaskAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceError(
                "Unexpected workbench performance instrumentation failure: {0}",
                exception);
        }
    }

    private static int GetDocumentShortcutIndex(Key key)
    {
        return key switch
        {
            Key.D1 => 0,
            Key.D2 => 1,
            Key.D3 => 2,
            Key.D4 => 3,
            Key.D5 => 4,
            Key.D6 => 5,
            Key.D7 => 6,
            _ => -1,
        };
    }

    private static FilePickerFileType CreateRecordedSessionArchiveFileType()
    {
        return new FilePickerFileType("Open Kusto Explorer session archive")
        {
            Patterns = ["*.okesession"],
            MimeTypes = ["application/vnd.openkustoexplorer.session+zip"],
        };
    }

    private static bool TryGetLocalDataFormat(string fileName, out KustoLocalDataFormat format)
    {
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        format = extension switch
        {
            ".csv" => KustoLocalDataFormat.Csv,
            ".tsv" => KustoLocalDataFormat.Tsv,
            ".json" => KustoLocalDataFormat.Json,
            ".jsonl" => KustoLocalDataFormat.JsonLines,
            ".xlsx" or ".xls" or ".xlsb" => KustoLocalDataFormat.Excel,
            ".parquet" => KustoLocalDataFormat.Parquet,
            ".txt" => KustoLocalDataFormat.Text,
            _ => default,
        };
        return extension is
            ".csv" or ".tsv" or ".json" or ".jsonl" or ".xlsx" or ".xls" or ".xlsb" or ".parquet" or ".txt";
    }

    private static void OnDashboardWidgetKeyDown(object? sender, KeyEventArgs eventArguments)
    {
        bool isMove = eventArguments.KeyModifiers == KeyModifiers.Alt;
        bool isResize = eventArguments.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift);
        if ((isMove || isResize)
            && sender is Control { DataContext: KustoDashboardWidgetViewModel widget }
            && AdjustDashboardWidgetLayout(widget, eventArguments.Key, isResize))
        {
            eventArguments.Handled = true;
        }
    }

    private static void OnFlyoutItemClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (eventArguments.Source is not Button button
            || button is ToggleButton
            || sender is not Control content
            || content.FindLogicalAncestorOfType<Popup>() is not { } popup)
        {
            return;
        }

        FlyoutBase? flyout = popup.PlacementTarget switch
        {
            SplitButton splitButton => splitButton.Flyout,
            Button owner => owner.Flyout,
            _ => null,
        };
        ICommand? command = button.Command;
        object? parameter = button.CommandParameter;
        if (command is not null)
        {
            // Opening a dialog disables the owner and closes its native popup while the click is still being
            // processed, which leaves desktop pointer state stale until the next click. Run it afterwards instead.
            eventArguments.Handled = true;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                flyout?.Hide();
                if (command?.CanExecute(parameter) == true)
                {
                    command.Execute(parameter);
                }
            },
            DispatcherPriority.Input);
    }

    private static void OnResultRowContainerPrepared(object? sender, ContainerPreparedEventArgs eventArguments)
    {
        _ = sender;
        if (eventArguments.Container is ListBoxItem item
            && item.DataContext is KustoResultRowViewModel row)
        {
            AutomationProperties.SetName(item, row.AutomationText);
            AutomationProperties.SetControlTypeOverride(item, AutomationControlType.DataItem);
        }
    }

    private static T FindRequiredDescendant<T>(Control root, string controlName)
        where T : Control
    {
        T control = root.GetVisualDescendants()
            .OfType<T>()
            .FirstOrDefault(candidate => string.Equals(candidate.Name, controlName, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"The {controlName} control was not created by compiled XAML.");

        return control;
    }

    private static bool OpenShardFixture(WorkbenchView view, MainWindowViewModel model)
    {
        model.QueryText = "RawLogs\n| where FirstConnection >= ago(3d)\n| summarize by Protocol";
        model.CaretPosition = model.QueryText.Length;
        model.OpenShardQueryCommand.Execute(null);
        return model.HasPendingShardQueryRewrite;
    }

    private static bool IsShardFixturePending(WorkbenchView view, MainWindowViewModel model)
        => model.IsShardQueryOpen && model.HasPendingShardQueryRewrite;

    private static bool IsShardFixtureConfigured(WorkbenchView view, MainWindowViewModel model)
        => model.IsShardQueryOpen && model.HasShardQueryConfiguration;

    private static bool UpdateShardFixture(WorkbenchView view, MainWindowViewModel model)
    {
        if (model.HasPendingShardQueryRewrite)
        {
            model.ApplyShardQueryRewriteCommand.Execute(null);
        }

        return model.HasShardQueryConfiguration && model.ShardConfiguration.UseTimeDimension;
    }

    private static bool IsShardFixtureEdited(WorkbenchView view, MainWindowViewModel model)
        => model.ShardConfiguration.StartUtcText == "2026-10-20T00:00:00Z"
            && model.ShardConfiguration.EndUtcText == "2026-10-20T06:00:00Z"
            && Math.Abs(model.ShardConfiguration.IntervalHours - 2) < 0.001
            && model.ShardConfiguration.PreviewText == "3 requests";

    private static bool FocusShardFixtureInput(WorkbenchView view, string name, bool numeric)
    {
        TextBox? input = numeric
            ? view.GetVisualDescendants().OfType<NumericUpDown>()
                .FirstOrDefault(control => AutomationProperties.GetName(control) == name)?
                .GetVisualDescendants().OfType<TextBox>().FirstOrDefault()
            : view.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(control => AutomationProperties.GetName(control) == name);
        return input is { IsEffectivelyVisible: true, IsEnabled: true, IsReadOnly: false } && input.Focus();
    }

    private static bool FocusShardFixtureStart(WorkbenchView view, MainWindowViewModel model)
        => FocusShardFixtureInput(view, "Start UTC", numeric: false);

    private static bool FocusShardFixtureEnd(WorkbenchView view, MainWindowViewModel model)
        => FocusShardFixtureInput(view, "End UTC (exclusive)", numeric: false);

    private static bool FocusShardFixtureSize(WorkbenchView view, MainWindowViewModel model)
        => FocusShardFixtureInput(view, "Interval hours", numeric: true);

    private static bool OpenVisualizationFixture(WorkbenchView view, MainWindowViewModel model)
    {
        model.SelectedOutputTabIndex = 1;
        if (!model.VisualizationWorkspace.IsPickerVisible)
        {
            model.VisualizationWorkspace.ChangeVisualizationCommand.Execute(null);
        }

        return true;
    }

    private static bool AreVisualizationFixtureImagesVisible(WorkbenchView view, MainWindowViewModel model)
        => view.GetVisualDescendants().OfType<KustoVisualizationPreview>().Count(image => image.Source is not null && image.IsEffectivelyVisible) == 14;

    private static bool IsVisualizationFixturePickerCollapsed(WorkbenchView view, MainWindowViewModel model)
        => !model.VisualizationWorkspace.IsPickerVisible
            && view.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == "Change visualization");

    private static bool ShowVisualizationFixtureExample(WorkbenchView view, MainWindowViewModel model)
    {
        model.VisualizationWorkspace.SelectedChoice = model.VisualizationWorkspace.Choices.Single(choice => choice.Kind == KustoVisualizationKind.TimePivot);
        model.VisualizationWorkspace.ShowExample = true;
        return true;
    }

    private static bool RenderVisualizationFixturePivot(WorkbenchView view, MainWindowViewModel model)
    {
        model.VisualizationWorkspace.ShowExample = false;
        model.RenderVisualizationCommand.Execute(nameof(KustoVisualizationKind.TimePivot));
        return true;
    }

    private static bool IsVisualizationFixturePivotReady(WorkbenchView view, MainWindowViewModel model)
        => model.Visualization?.TimePivot is { EventCount: > 0 }
            && view.GetVisualDescendants().OfType<KustoTimePivotTimeline>().Any(control => control.IsEffectivelyVisible);

    private static bool AddVisualizationFixtureSlice(WorkbenchView view, MainWindowViewModel model)
    {
        model.Visualization?.TimePivot?.AddSlice("Region");
        return true;
    }

    private static bool SelectVisualizationFixtureGroupAction(WorkbenchView view, MainWindowViewModel model)
        => SelectVisualizationFixtureGroup(model);

    private static bool OpenVisualizationFixtureExample(WorkbenchView view, MainWindowViewModel model)
    {
        view.visualizationFixtureDocumentId = model.SelectedDocument?.Id;
        view.visualizationFixtureQuery = model.QueryText;
        view.visualizationFixtureDocumentCount = model.Documents.Count;
        model.VisualizationWorkspace.OpenExampleCommand.Execute(null);
        return true;
    }

    private static bool IsVisualizationFixtureExampleReady(WorkbenchView view, MainWindowViewModel model)
        => model.Documents.Count == view.visualizationFixtureDocumentCount + 1
            && model.SelectedDocument?.Id != view.visualizationFixtureDocumentId
            && model.SelectedDocument?.Title == "Time pivot example"
            && model.QueryText.Contains("| render timepivot", StringComparison.Ordinal)
            && model.Documents.Single(document => document.Id == view.visualizationFixtureDocumentId).Text == view.visualizationFixtureQuery;

    private static bool ShouldOverlayCopilot(double width)
    {
        return OperatingSystem.IsBrowser() || width < CompactLayoutBreakpoint;
    }

    private static RenderTargetBitmap RenderChartBitmap(Control chartSurface)
    {
        PixelSize pixelSize = new(
            Math.Max(1, (int)Math.Ceiling(chartSurface.Bounds.Width)),
            Math.Max(1, (int)Math.Ceiling(chartSurface.Bounds.Height)));
        RenderTargetBitmap bitmap = new(pixelSize, new Vector(96, 96));
        bitmap.Render(chartSurface);
        return bitmap;
    }

    private Control? FindPerformanceTarget(string target)
    {
        return target switch
        {
            "connections" => connectionsButton,
            "create-dashboard" => this.FindControl<Button>("CreateDashboardButton"),
            "custom-time-range-start-date" => this.GetVisualDescendants()
                .OfType<CalendarDatePicker>()
                .FirstOrDefault(item => string.Equals(
                    AutomationProperties.GetName(item),
                    "Custom time range start date",
                    StringComparison.Ordinal)),
            "copilot-apply-edit" => this.FindControl<Button>("CopilotApplyEditButton"),
            "copilot-open" => copilotExpandButton,
            "copilot-prompt" => copilotPrompt,
            "copilot-send" => this.FindControl<Button>("CopilotSendButton"),
            "dashboard" => dashboardButton,
            "dashboard-name" => this.GetVisualDescendants()
                .OfType<TextBox>()
                .FirstOrDefault(item => AutomationProperties.GetName(item) == "Dashboard name"),
            "dashboard-time-range" => this.FindControl<ComboBox>("DashboardTimeRangeSelector"),
            "editor" => queryEditor,
            "explorer-collapse" => this.FindControl<Button>("ExplorerCollapseButton"),
            "fix-query" => this.FindControl<Button>("FixQueryWithCopilotButton"),
            "graph" => graphButton,
            "clear-result-filters" => this.FindControl<Button>("ClearResultFiltersButton"),
            "next-result-page" => this.FindControl<Button>("NextResultPageButton"),
            "previous-result-page" => this.FindControl<Button>("PreviousResultPageButton"),
            "query-tabs" => documentTabs,
            "query-tabs-toggle" => documentTabsToggleButton,
            "query-toolbar-toggle" => queryToolbarToggleButton,
            "result-search" => this.FindControl<TextBox>("ResultSearchBox"),
            "run-options" => this.FindControl<SplitButton>("RunOptionsButton"),
            "sort-first-result-column" => this.GetVisualDescendants()
                .OfType<Button>()
                .FirstOrDefault(button => button.DataContext is KustoResultColumnViewModel { ColumnIndex: 0 }
                    && AutomationProperties.GetName(button)?.StartsWith("Sort by ", StringComparison.Ordinal) == true),
            "sessions" => sessionsButton,
            _ => null,
        };
    }

    private void OnAppearancePropertyChanged(object? sender, PropertyChangedEventArgs eventArguments)
    {
        if (sender is AppearanceSettings settings
            && DataContext is MainWindowViewModel viewModel)
        {
            if (IsCopilotDefaultProperty(eventArguments.PropertyName))
            {
                viewModel.ApplyCopilotDefaults(CreateCopilotDefaults(settings, viewModel.HostCapabilities));
            }
            else if (viewModel.HostCapabilities.IsAIProviderUserConfigured
                && IsAIProviderProperty(eventArguments.PropertyName))
            {
                viewModel.RefreshCopilotProvider();
            }
        }

        UpdateAppearanceClasses();
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs eventArguments)
    {
        UpdateHighContrastResources();
    }

    private void OnSignedInUsersChanged(object? sender, EventArgs eventArguments)
    {
        Dispatcher.UIThread.Post(QueueSignedInUsersRefresh);
    }

    private void QueueSignedInUsersRefresh()
    {
        if (!isDisposed && identityService is not null)
        {
            identityRefreshCancellationSource?.Cancel();
            identityRefreshCancellationSource?.Dispose();
            identityRefreshCancellationSource = new CancellationTokenSource();
            _ = RefreshSignedInUsersAsync(
                identityService,
                identityRefreshCancellationSource.Token);
        }
    }

    private async Task RefreshSignedInUsersAsync(
        IKustoIdentityService service,
        CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<KustoSignedInUser> users = await service.GetSignedInUsersAsync(cancellationToken)
                .ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(
                () => ApplySignedInUsers(users),
                DispatcherPriority.Background,
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A newer authentication result superseded this account refresh.
        }
    }

    private void ApplySignedInUsers(IReadOnlyList<KustoSignedInUser> users)
    {
        foreach (SignedInUserAvatarViewModel user in signedInUsers)
        {
            user.Dispose();
        }

        signedInUsers.Clear();

        foreach (KustoSignedInUser user in users)
        {
            signedInUsers.Add(new SignedInUserAvatarViewModel(user));
        }
    }

    private async void OnSignOutClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Button { CommandParameter: string accountId }
            && identityService is not null)
        {
            await identityService.SignOutAsync(
                accountId,
                automationCancellationSource.Token).ConfigureAwait(true);
        }
    }

    private void OnOpenUpdateClick(object? sender, RoutedEventArgs eventArguments)
    {
        OpenUpdateRequested?.Invoke(this, EventArgs.Empty);
        eventArguments.Handled = true;
    }

    private void OnConnectionsClick(object? sender, RoutedEventArgs eventArguments)
    {
        MarkWorkspaceRequest("query");
        bool returningFromWorkspace = false;
        MainWindowViewModel? viewModel = DataContext as MainWindowViewModel;

        if (viewModel is not null)
        {
            returningFromWorkspace = !viewModel.IsQueryWorkbenchView;
        }

        SetExplorerPaneOpen(returningFromWorkspace || navigationSplitView?.IsPaneOpen != true);

        viewModel?.ShowQueryWorkbenchCommand.Execute(null);

        connectionsButton?.Classes.Add("selected");
        dashboardButton?.Classes.Remove("selected");
        automationButton?.Classes.Remove("selected");
        sessionsButton?.Classes.Remove("selected");
        graphButton?.Classes.Remove("selected");
    }

    private void OnExplorerCollapseClick(object? sender, RoutedEventArgs eventArguments)
    {
        SetExplorerPaneOpen(false);
        connectionsButton?.Focus();
    }

    private void SetExplorerPaneOpen(bool isOpen)
    {
        explorerPaneOpenPreference = isOpen;
        if (navigationSplitView is not null)
        {
            navigationSplitView.IsPaneOpen = isOpen;
            Classes.Set("explorerOpen", isOpen);
        }
    }

    private void OnDashboardsClick(object? sender, RoutedEventArgs eventArguments)
    {
        MarkWorkspaceRequest("dashboard");
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ShowDashboardsCommand.Execute(null);
        }

        connectionsButton?.Classes.Remove("selected");
        dashboardButton?.Classes.Add("selected");
        automationButton?.Classes.Remove("selected");
        sessionsButton?.Classes.Remove("selected");
        graphButton?.Classes.Remove("selected");

        if (navigationSplitView is not null)
        {
            navigationSplitView.IsPaneOpen = false;
            Classes.Set("explorerOpen", false);
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                if (!isDisposed && DataContext is MainWindowViewModel { IsDashboardView: true } viewModel)
                {
                    _ = RunAutomationTickAsync(viewModel);
                }
            },
            DispatcherPriority.Background);
    }

    private void OnAutomationsClick(object? sender, RoutedEventArgs eventArguments)
    {
        MarkWorkspaceRequest("automation");
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ShowAutomationsCommand.Execute(null);
        }

        connectionsButton?.Classes.Remove("selected");
        dashboardButton?.Classes.Remove("selected");
        automationButton?.Classes.Add("selected");
        sessionsButton?.Classes.Remove("selected");
        graphButton?.Classes.Remove("selected");
    }

    private async void OnSessionsClick(object? sender, RoutedEventArgs eventArguments)
    {
        MarkWorkspaceRequest("sessions");
        Task? activationTask = null;
        if (DataContext is MainWindowViewModel viewModel)
        {
            activationTask = viewModel.ShowSessionsCommand.ExecuteAsync(null);
        }

        connectionsButton?.Classes.Remove("selected");
        dashboardButton?.Classes.Remove("selected");
        automationButton?.Classes.Remove("selected");
        sessionsButton?.Classes.Add("selected");
        graphButton?.Classes.Remove("selected");

        if (navigationSplitView is not null)
        {
            navigationSplitView.IsPaneOpen = false;
            Classes.Set("explorerOpen", false);
        }

        if (activationTask is not null)
        {
            await activationTask;
        }
    }

    private void OnGraphClick(object? sender, RoutedEventArgs eventArguments)
    {
        MarkWorkspaceRequest("graph");
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ShowGraphCommand.Execute(null);
        }

        connectionsButton?.Classes.Remove("selected");
        dashboardButton?.Classes.Remove("selected");
        automationButton?.Classes.Remove("selected");
        sessionsButton?.Classes.Remove("selected");
        graphButton?.Classes.Add("selected");

        if (navigationSplitView is not null)
        {
            navigationSplitView.IsPaneOpen = false;
            Classes.Set("explorerOpen", false);
        }

        graphSearch?.Focus();
    }

    private void OnGraphLayoutLoaded(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Control graphLayout)
        {
            graphCanvas = FindRequiredDescendant<KustoGraphControl>(graphLayout, "GraphCanvas");
            graphViewportToolbar = FindRequiredDescendant<Border>(graphLayout, "GraphViewportToolbar");
            performanceSink.Mark("graph.layout.materialized");
        }
    }

    private void OnGraphFitClick(object? sender, RoutedEventArgs eventArguments)
    {
        graphCanvas?.FitToView();
    }

    private void OnGraphResetLayoutClick(object? sender, RoutedEventArgs eventArguments)
    {
        graphCanvas?.ResetNodePositions();
    }

    private void OnSaveGraphPngClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = SaveGraphPngAsync();
    }

    private void OnSaveGraphMlClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = SaveGraphMlAsync();
    }

    private void OnGraphZoomInClick(object? sender, RoutedEventArgs eventArguments)
    {
        graphCanvas?.ZoomIn();
    }

    private void OnGraphZoomOutClick(object? sender, RoutedEventArgs eventArguments)
    {
        graphCanvas?.ZoomOut();
    }

    private void OnAutomationTimerTick(object? sender, EventArgs eventArguments)
    {
        if (DataContext is MainWindowViewModel viewModel && !automationCancellationSource.IsCancellationRequested)
        {
            _ = RunAutomationTickAsync(viewModel);
        }
    }

    private void OnAutomationNotificationEditorLoaded(object? sender, RoutedEventArgs eventArguments)
    {
        _ = eventArguments;
        if (sender is not Control root || automationNotificationDispatcher is null)
        {
            return;
        }

        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        WorkbenchHostCapabilities capabilities = viewModel.HostCapabilities;
        ToggleSwitch toastAction = FindRequiredDescendant<ToggleSwitch>(root, "AutomationToastAction");
        ToggleSwitch emailAction = FindRequiredDescendant<ToggleSwitch>(root, "AutomationEmailAction");
        ToggleSwitch applicationAction = FindRequiredDescendant<ToggleSwitch>(root, "AutomationApplicationAction");
        ToggleSwitch webhookAction = FindRequiredDescendant<ToggleSwitch>(root, "AutomationWebhookAction");
        toastAction.Content = capabilities.ToastNotificationName;
        toastAction.IsVisible = capabilities.SupportsToastNotifications;
        AutomationProperties.SetName(
            toastAction,
            $"{capabilities.ToastNotificationName} automation notifications");
        emailAction.IsVisible = capabilities.SupportsEmailNotifications;
        applicationAction.IsVisible = capabilities.SupportsApplicationLaunchNotifications;
        webhookAction.IsVisible = capabilities.SupportsWebhookNotifications;
        if (!capabilities.SupportsEmailNotifications)
        {
            viewModel.AutomationNotifications.EmailEnabled = false;
            FindRequiredDescendant<Grid>(root, "AutomationEmailSettings").IsVisible = false;
        }

        if (!capabilities.SupportsApplicationLaunchNotifications)
        {
            viewModel.AutomationNotifications.RunApplicationEnabled = false;
            FindRequiredDescendant<Grid>(root, "AutomationApplicationSettings").IsVisible = false;
        }

        if (!capabilities.SupportsWebhookNotifications)
        {
            viewModel.AutomationNotifications.WebhookEnabled = false;
            FindRequiredDescendant<StackPanel>(root, "AutomationWebhookSettings").IsVisible = false;
        }
    }

    private void OnDashboardWidgetDeleteClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoDashboardWidgetViewModel widget }
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Dashboard.OpenDeleteWidgetCommand.Execute(widget);
        }
    }

    private void OnDashboardThemeClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoDashboardThemeViewModel theme }
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Dashboard.ApplyDashboardThemeCommand.Execute(theme);
        }
    }

    private void OnDashboardWidgetEditClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoDashboardWidgetViewModel widget }
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Dashboard.OpenEditWidgetCommand.Execute(widget);
        }
    }

    [SuppressMessage("Major Code Smell", "S2325", Justification = "Avalonia compiled XAML resolves this instance event handler.")]
    private void OnDashboardWidgetRefreshClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoDashboardWidgetViewModel widget })
        {
            widget.RefreshCommand.Execute(null);
        }
    }

    private void OnWidgetThemeClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoDashboardThemeViewModel theme }
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Dashboard.ApplyWidgetThemeCommand.Execute(theme);
        }
    }

    private void OnDashboardWidgetPointerPressed(object? sender, PointerPressedEventArgs eventArguments)
    {
        BeginDashboardWidgetInteraction(sender, eventArguments, isResize: false);
    }

    private void OnDashboardWidgetResizePointerPressed(object? sender, PointerPressedEventArgs eventArguments)
    {
        BeginDashboardWidgetInteraction(sender, eventArguments, isResize: true);
    }

    private void OnDashboardWidgetPointerMoved(object? sender, PointerEventArgs eventArguments)
    {
        if (dashboardCanvas is null
            || dashboardInteractionControl is null
            || dashboardInteractionWidget is null
            || !ReferenceEquals(sender, dashboardInteractionControl))
        {
            return;
        }

        Point position = eventArguments.GetPosition(dashboardCanvas);
        double gridUnitSize = KustoDashboardWidgetViewModel.GridUnitSize;
        int columnDelta = (int)Math.Round(
            (position.X - dashboardInteractionOrigin.X) / gridUnitSize,
            MidpointRounding.AwayFromZero);
        int rowDelta = (int)Math.Round(
            (position.Y - dashboardInteractionOrigin.Y) / gridUnitSize,
            MidpointRounding.AwayFromZero);

        if (isDashboardResize)
        {
            int maximumColumnSpan = DashboardGridColumnCount - dashboardInteractionWidget.Column;
            int maximumRowSpan = DashboardGridMaximumRowCount - dashboardInteractionWidget.Row;
            int columnSpan = Math.Clamp(
                dashboardInteractionStartColumnSpan + columnDelta,
                DashboardMinimumColumnSpan,
                maximumColumnSpan);
            int rowSpan = Math.Clamp(
                dashboardInteractionStartRowSpan + rowDelta,
                DashboardMinimumRowSpan,
                maximumRowSpan);
            dashboardInteractionWidget.PreviewLayout(
                dashboardInteractionWidget.Column,
                dashboardInteractionWidget.Row,
                columnSpan,
                rowSpan);
        }
        else
        {
            int maximumColumn = DashboardGridColumnCount - dashboardInteractionStartColumnSpan;
            int maximumRow = DashboardGridMaximumRowCount - dashboardInteractionStartRowSpan;
            int column = Math.Clamp(dashboardInteractionStartColumn + columnDelta, 0, maximumColumn);
            int row = Math.Clamp(dashboardInteractionStartRow + rowDelta, 0, maximumRow);
            dashboardInteractionWidget.PreviewLayout(
                column,
                row,
                dashboardInteractionStartColumnSpan,
                dashboardInteractionStartRowSpan);
        }

        eventArguments.Handled = true;
    }

    private void OnDashboardWidgetPointerReleased(object? sender, PointerReleasedEventArgs eventArguments)
    {
        if (dashboardInteractionWidget is not null
            && dashboardInteractionControl is not null
            && ReferenceEquals(sender, dashboardInteractionControl))
        {
            dashboardInteractionWidget.CommitLayout();
            eventArguments.Pointer.Capture(null);
            dashboardInteractionWidget = null;
            dashboardInteractionControl = null;
            isDashboardResize = false;
            eventArguments.Handled = true;
        }
    }

    private void OnImportDashboardClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = ImportDashboardAsync();
    }

    private void OnImportLocalDataClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = ImportLocalDataAsync();
    }

    private void OnExportDashboardClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = ExportDashboardAsync();
    }

    private async void OnAutomationNotificationRequested(
        object? sender,
        KustoAutomationNotificationEventArgs eventArguments)
    {
        if (automationNotificationDispatcher is not null)
        {
            try
            {
                await automationNotificationDispatcher.DispatchAsync(
                    eventArguments.Notification,
                    automationCancellationSource.Token);
            }
            catch (OperationCanceledException) when (automationCancellationSource.IsCancellationRequested)
            {
                // Application shutdown cancels pending email delivery.
            }
        }
    }

    private void OnResultScrollChanged(object? sender, ScrollChangedEventArgs eventArguments)
    {
        if (sender is ScrollViewer scrollViewer)
        {
            double maximumOffset = Math.Max(0, scrollViewer.Extent.Width - scrollViewer.Viewport.Width);
            if (resultHorizontalOverflowHint is not null)
            {
                resultHorizontalOverflowHint.IsVisible = maximumOffset - scrollViewer.Offset.X > 1;
            }

            if (resultHorizontalScrollBar is not null)
            {
                resultHorizontalScrollBar.Maximum = maximumOffset;
                resultHorizontalScrollBar.ViewportSize = scrollViewer.Viewport.Width;
                resultHorizontalScrollBar.LargeChange = Math.Max(1, scrollViewer.Viewport.Width);
                resultHorizontalScrollBar.SmallChange = 32;
                resultHorizontalScrollBar.Value = Math.Clamp(scrollViewer.Offset.X, 0, maximumOffset);
                resultHorizontalScrollBar.IsEnabled = maximumOffset > 1;
            }
        }
    }

    private void OnResultHorizontalScroll(object? sender, ScrollEventArgs eventArguments)
    {
        if (sender is ScrollBar scrollBar && resultScrollViewer is not null)
        {
            resultScrollViewer.Offset = new Vector(
                Math.Clamp(eventArguments.NewValue, 0, scrollBar.Maximum),
                resultScrollViewer.Offset.Y);
        }
    }

    private void OnResultRowsScrollChanged(object? sender, ScrollChangedEventArgs eventArguments)
    {
        _ = eventArguments;
        if (sender is ScrollViewer scrollViewer)
        {
            UpdateResultVerticalScrollBar(scrollViewer);
        }
    }

    private void OnResultRowsCollectionChanged(
        object? sender,
        NotifyCollectionChangedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        CancelPendingResultRowsPaint("superseded");
        if (viewModel.ResultRows.Count == 0)
        {
            return;
        }

        pendingResultFirstRowOperationId = performanceSink.StartOperation(
            "results.first-row.paint",
            viewModel.ResultViewRowCount);
        pendingResultContainersOperationId = performanceSink.StartOperation(
            "results.containers.realized",
            viewModel.ResultViewRowCount);
        EventHandler? layoutUpdatedHandler = null;
        layoutUpdatedHandler = (_, _) =>
        {
            if (resultsList is null)
            {
                return;
            }

            KustoResultRowViewModel[] realizedRows = resultsList
                .GetVisualDescendants()
                .OfType<ListBoxItem>()
                .Select(item => item.DataContext)
                .OfType<KustoResultRowViewModel>()
                .ToArray();
            if (realizedRows.Length == 0)
            {
                return;
            }

            LayoutUpdated -= layoutUpdatedHandler;
            pendingResultRowsLayoutHandler = null;
            int firstRowIndex = realizedRows.Min(row => row.RowIndex);
            long firstRowOperationId = pendingResultFirstRowOperationId;
            long containersOperationId = pendingResultContainersOperationId;
            pendingResultFirstRowOperationId = 0;
            pendingResultContainersOperationId = 0;
            _ = ObservePerformanceTaskAsync(performanceSink.CompleteOperationAfterRenderAsync(
                firstRowOperationId,
                $"row:{firstRowIndex}"));
            _ = ObservePerformanceTaskAsync(performanceSink.CompleteOperationAfterRenderAsync(
                containersOperationId,
                $"realized:{realizedRows.Length}"));
        };
        pendingResultRowsLayoutHandler = layoutUpdatedHandler;
        LayoutUpdated += layoutUpdatedHandler;
    }

    private void CancelPendingResultRowsPaint(string outcome)
    {
        if (pendingResultRowsLayoutHandler is not null)
        {
            LayoutUpdated -= pendingResultRowsLayoutHandler;
            pendingResultRowsLayoutHandler = null;
        }

        if (pendingResultFirstRowOperationId > 0)
        {
            performanceSink.CompleteOperation(pendingResultFirstRowOperationId, outcome);
            pendingResultFirstRowOperationId = 0;
        }

        if (pendingResultContainersOperationId > 0)
        {
            performanceSink.CompleteOperation(pendingResultContainersOperationId, outcome);
            pendingResultContainersOperationId = 0;
        }
    }

    private void OnResultSearchTextChanged(object? sender, TextChangedEventArgs eventArguments)
    {
        _ = eventArguments;
        if (sender is not TextBox input || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        string text = input.Text ?? string.Empty;
        if (string.Equals(text, viewModel.ResultSearchText, StringComparison.Ordinal))
        {
            CancelPendingResultSearch("synchronized");
            return;
        }

        CancelPendingResultSearch("superseded");
        pendingResultSearchText = text;
        pendingResultSearchOperationId = performanceSink.StartOperation(
            "results.search.paint",
            viewModel.ResultRows.Count);
        resultSearchCommitTimer.Start();
    }

    private void OnResultSearchLostFocus(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        CommitPendingResultSearch();
    }

    private void OnResultSearchKeyDown(object? sender, KeyEventArgs eventArguments)
    {
        if (eventArguments.Key == Key.Enter)
        {
            CommitPendingResultSearch();
            eventArguments.Handled = true;
        }
        else if (eventArguments.Key == Key.Escape
            && sender is TextBox input
            && DataContext is MainWindowViewModel viewModel)
        {
            CancelPendingResultSearch("canceled");
            input.Text = viewModel.ResultSearchText;
            input.CaretIndex = input.Text?.Length ?? 0;
            eventArguments.Handled = true;
        }
    }

    private void OnResultSearchCommitTimerTick(object? sender, EventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        CommitPendingResultSearch();
    }

    private void OnResultColumnFilterTextChanged(object? sender, TextChangedEventArgs eventArguments)
    {
        _ = eventArguments;
        if (sender is not TextBox { DataContext: KustoResultColumnViewModel column } input)
        {
            return;
        }

        string text = input.Text ?? string.Empty;
        if (string.Equals(text, column.FilterText, StringComparison.Ordinal))
        {
            if (ReferenceEquals(pendingResultColumnFilter, column))
            {
                CancelPendingResultColumnFilter("synchronized");
            }

            return;
        }

        if (pendingResultColumnFilter is not null
            && !ReferenceEquals(pendingResultColumnFilter, column))
        {
            CommitPendingResultColumnFilter();
        }

        CancelPendingResultColumnFilter("superseded");
        pendingResultColumnFilter = column;
        pendingResultColumnFilterText = text;
        pendingResultColumnFilterOperationId = performanceSink.StartOperation(
            "results.filter.paint",
            DataContext is MainWindowViewModel viewModel ? viewModel.ResultRows.Count : 0);
        resultColumnFilterCommitTimer.Start();
    }

    private void OnResultColumnFilterLostFocus(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        CommitPendingResultColumnFilter();
    }

    private void OnResultColumnFilterKeyDown(object? sender, KeyEventArgs eventArguments)
    {
        if (eventArguments.Key == Key.Enter)
        {
            CommitPendingResultColumnFilter();
            eventArguments.Handled = true;
        }
        else if (eventArguments.Key == Key.Escape
            && sender is TextBox { DataContext: KustoResultColumnViewModel column } input)
        {
            CancelPendingResultColumnFilter("canceled");
            input.Text = column.FilterText;
            input.CaretIndex = input.Text?.Length ?? 0;
            eventArguments.Handled = true;
        }
    }

    private void OnResultColumnFilterCommitTimerTick(object? sender, EventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        CommitPendingResultColumnFilter();
    }

    private void CommitPendingResultSearch()
    {
        resultSearchCommitTimer.Stop();
        string? text = pendingResultSearchText;
        long operationId = pendingResultSearchOperationId;
        pendingResultSearchText = null;
        pendingResultSearchOperationId = 0;
        if (text is not null && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ResultSearchText = text;
        }

        if (operationId > 0)
        {
            _ = ObservePerformanceTaskAsync(
                performanceSink.CompleteOperationAfterRenderAsync(operationId));
        }
    }

    private void CommitPendingResultColumnFilter()
    {
        resultColumnFilterCommitTimer.Stop();
        KustoResultColumnViewModel? column = pendingResultColumnFilter;
        string? text = pendingResultColumnFilterText;
        long operationId = pendingResultColumnFilterOperationId;
        pendingResultColumnFilter = null;
        pendingResultColumnFilterText = null;
        pendingResultColumnFilterOperationId = 0;
        if (column is not null && text is not null)
        {
            column.FilterText = text;
        }

        if (operationId > 0)
        {
            _ = ObservePerformanceTaskAsync(
                performanceSink.CompleteOperationAfterRenderAsync(operationId));
        }
    }

    private void CancelPendingResultTextCommits(string outcome)
    {
        CancelPendingResultSearch(outcome);
        CancelPendingResultColumnFilter(outcome);
    }

    private void CancelPendingResultSearch(string outcome)
    {
        resultSearchCommitTimer.Stop();
        pendingResultSearchText = null;
        if (pendingResultSearchOperationId > 0)
        {
            performanceSink.CompleteOperation(pendingResultSearchOperationId, outcome);
            pendingResultSearchOperationId = 0;
        }
    }

    private void CancelPendingResultColumnFilter(string outcome)
    {
        resultColumnFilterCommitTimer.Stop();
        pendingResultColumnFilter = null;
        pendingResultColumnFilterText = null;
        if (pendingResultColumnFilterOperationId > 0)
        {
            performanceSink.CompleteOperation(pendingResultColumnFilterOperationId, outcome);
            pendingResultColumnFilterOperationId = 0;
        }
    }

    private void OnResultPointerWheelChanged(object? sender, PointerWheelEventArgs eventArguments)
    {
        _ = sender;
        if (resultRowsScrollViewer is null || eventArguments.Delta.Y == 0)
        {
            return;
        }

        double maximumOffset = Math.Max(
            0,
            resultRowsScrollViewer.Extent.Height - resultRowsScrollViewer.Viewport.Height);
        double nextOffset = CalculateResultWheelOffset(
            resultRowsScrollViewer.Offset.Y,
            maximumOffset,
            eventArguments.Delta.Y);
        if (Math.Abs(nextOffset - resultRowsScrollViewer.Offset.Y) < 0.01)
        {
            return;
        }

        resultRowsScrollViewer.Offset = new Vector(resultRowsScrollViewer.Offset.X, nextOffset);
        eventArguments.Handled = true;
    }

    [SuppressMessage("Major Code Smell", "S2325", Justification = "Avalonia compiled XAML resolves this instance event handler.")]
    private void OnResultsListTemplateApplied(object? sender, TemplateAppliedEventArgs eventArguments)
    {
        _ = sender;
        ScrollViewer? scrollViewer = eventArguments.NameScope.Find<ScrollViewer>("PART_ScrollViewer")
            ?? resultsList?
                .GetVisualDescendants()
                .OfType<ScrollViewer>()
                .FirstOrDefault();

        if (!ReferenceEquals(resultRowsScrollViewer, scrollViewer))
        {
            if (resultRowsScrollViewer is not null)
            {
                resultRowsScrollViewer.ScrollChanged -= OnResultRowsScrollChanged;
            }

            resultRowsScrollViewer = scrollViewer;

            if (resultRowsScrollViewer is not null)
            {
                resultRowsScrollViewer.ScrollChanged += OnResultRowsScrollChanged;
                UpdateResultVerticalScrollBar(resultRowsScrollViewer);
            }
        }
    }

    private void OnResultVerticalScroll(object? sender, ScrollEventArgs eventArguments)
    {
        if (sender is ScrollBar scrollBar && resultRowsScrollViewer is not null)
        {
            resultRowsScrollViewer.Offset = new Vector(
                resultRowsScrollViewer.Offset.X,
                Math.Clamp(eventArguments.NewValue, 0, scrollBar.Maximum));
        }
    }

    private void UpdateResultVerticalScrollBar(ScrollViewer scrollViewer)
    {
        if (resultVerticalScrollBar is not null)
        {
            double maximumOffset = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height);
            resultVerticalScrollBar.Maximum = maximumOffset;
            resultVerticalScrollBar.ViewportSize = scrollViewer.Viewport.Height;
            resultVerticalScrollBar.LargeChange = Math.Max(1, scrollViewer.Viewport.Height);
            resultVerticalScrollBar.SmallChange = 30;
            resultVerticalScrollBar.Value = Math.Clamp(scrollViewer.Offset.Y, 0, maximumOffset);
            resultVerticalScrollBar.IsEnabled = maximumOffset > 1;
        }
    }

    private async Task RunAutomationTickAsync(MainWindowViewModel viewModel)
    {
        try
        {
            await viewModel.RunDueAutomationsAsync(
                DateTimeOffset.UtcNow,
                automationCancellationSource.Token);

            if (viewModel.IsDashboardView)
            {
                await viewModel.Dashboard.RefreshDueWidgetsAsync(
                    DateTimeOffset.UtcNow,
                    automationCancellationSource.Token);
            }
        }
        catch (OperationCanceledException) when (automationCancellationSource.IsCancellationRequested)
        {
            // Window shutdown cancels any active scheduled execution.
        }
    }

    private void OnConnectionTreeContainerPrepared(object? sender, ContainerPreparedEventArgs eventArguments)
    {
        if (eventArguments.Container is TreeViewItem treeViewItem)
        {
            treeViewItem.ContainerPrepared -= OnConnectionTreeContainerPrepared;
            treeViewItem.ContainerPrepared += OnConnectionTreeContainerPrepared;

            string? automationName = treeViewItem.DataContext switch
            {
                KustoClusterViewModel cluster => cluster.DisplayName,
                KustoDatabaseViewModel database => database.DisplayName,
                SchemaFunctionsFolderViewModel folder => folder.Name,
                SchemaFunctionViewModel function => function.Signature,
                SchemaTableViewModel table => table.Name,
                SchemaColumnViewModel column => $"{column.Name}, {column.TypeName}",
                _ => null,
            };

            if (automationName is not null)
            {
                AutomationProperties.SetName(treeViewItem, automationName);
            }

            bool isSelectedDatabase = DataContext is MainWindowViewModel viewModel
                && ReferenceEquals(viewModel.SelectedExplorerItem, treeViewItem.DataContext);
            bool containsSelectedCluster = DataContext is MainWindowViewModel clusterViewModel
                && treeViewItem.DataContext is KustoFolderViewModel clusterFolder
                && clusterViewModel.SelectedExplorerItem is KustoClusterViewModel selectedCluster
                && clusterFolder.Clusters.Contains(selectedCluster);
            treeViewItem.IsExpanded = treeViewItem.DataContext is KustoClusterViewModel
                || isSelectedDatabase
                || containsSelectedCluster;
        }
    }

    private void OnDarkThemeChecked(object? sender, RoutedEventArgs eventArguments)
    {
        if (appearanceSettings is not null && sender is RadioButton { IsChecked: true })
        {
            appearanceSettings.ThemePreference = ThemePreference.Dark;
        }
    }

    private void OnDensityToggleChanged(object? sender, RoutedEventArgs eventArguments)
    {
        if (appearanceSettings is not null && sender is ToggleSwitch toggle)
        {
            appearanceSettings.Density = toggle.IsChecked == true
                ? WorkbenchDensity.Comfortable
                : WorkbenchDensity.Compact;
        }
    }

    private void OnSettingsCopilotAzureMcpChanged(object? sender, RoutedEventArgs eventArguments)
    {
        if (appearanceSettings is not null
            && DataContext is MainWindowViewModel { HostCapabilities.SupportsMcp: true }
            && sender is ToggleSwitch toggle)
        {
            appearanceSettings.CopilotEnableAzureMcpByDefault = toggle.IsChecked == true;
        }
    }

    private void OnSettingsAIProviderChanged(object? sender, SelectionChangedEventArgs eventArguments)
    {
        _ = eventArguments;
        if (!suppressSettingsAIProviderChange
            && appearanceSettings is not null
            && DataContext is MainWindowViewModel { HostCapabilities.IsAIProviderUserConfigured: true }
            && sender is ComboBox { SelectedIndex: >= 0 } providerSelector
            && Enum.IsDefined((KustoAIProviderKind)providerSelector.SelectedIndex))
        {
            appearanceSettings.ProviderKind = (KustoAIProviderKind)providerSelector.SelectedIndex;
        }
    }

    private void OnSettingsAzureOpenAIAuthenticationChanged(
        object? sender,
        SelectionChangedEventArgs eventArguments)
    {
        _ = eventArguments;
        if (!suppressSettingsAzureOpenAIAuthenticationChange
            && appearanceSettings is not null
            && DataContext is MainWindowViewModel { HostCapabilities.IsAIProviderUserConfigured: true }
            && sender is ComboBox { SelectedIndex: >= 0 } authenticationSelector
            && Enum.IsDefined(
                (KustoAzureOpenAIAuthenticationKind)authenticationSelector.SelectedIndex))
        {
            appearanceSettings.AzureOpenAIAuthenticationKind =
                (KustoAzureOpenAIAuthenticationKind)authenticationSelector.SelectedIndex;
        }
    }

    private void OnSettingsAIProviderTextLostFocus(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        if (DataContext is MainWindowViewModel { HostCapabilities.IsAIProviderUserConfigured: true })
        {
            ApplyAIProviderSettingsFromControls();
        }
    }

    private void OnSettingsCopilotDefaultModelChanged(object? sender, SelectionChangedEventArgs eventArguments)
    {
        _ = eventArguments;

        if (!suppressSettingsCopilotDefaultModelChange
            && appearanceSettings is not null
            && sender is ComboBox { SelectedItem: KustoCopilotModel model })
        {
            appearanceSettings.CopilotDefaultModel = model;
        }
    }

    private async void OnSettingsCopilotModelsRefreshClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;

        if (DataContext is MainWindowViewModel viewModel)
        {
            await RefreshSettingsCopilotModelsAsync(viewModel);
        }
    }

    private void OnSettingsCopilotMicrosoftLearnMcpChanged(object? sender, RoutedEventArgs eventArguments)
    {
        if (appearanceSettings is not null
            && DataContext is MainWindowViewModel { HostCapabilities.SupportsMcp: true }
            && sender is ToggleSwitch toggle)
        {
            appearanceSettings.CopilotEnableMicrosoftLearnMcpByDefault = toggle.IsChecked == true;
        }
    }

    private void OnSettingsCopilotShareResultDataChanged(object? sender, RoutedEventArgs eventArguments)
    {
        if (appearanceSettings is not null && sender is ToggleSwitch toggle)
        {
            appearanceSettings.CopilotShareResultDataByDefault = toggle.IsChecked == true;
        }
    }

    private void OnSettingsCopilotShareSchemaChanged(object? sender, RoutedEventArgs eventArguments)
    {
        if (appearanceSettings is not null && sender is ToggleSwitch toggle)
        {
            appearanceSettings.CopilotShareSchemaByDefault = toggle.IsChecked == true;
        }
    }

    private void OnSettingsCopilotShareTabContentChanged(object? sender, RoutedEventArgs eventArguments)
    {
        if (appearanceSettings is not null && sender is ToggleSwitch toggle)
        {
            appearanceSettings.CopilotShareTabContentByDefault = toggle.IsChecked == true;
        }
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (settingsDialog is not null)
        {
            _ = sender;
            _ = eventArguments;
            settingsDialog.IsVisible = true;
            UpdateCopilotDefaultControls();
            settingsTextZoomSlider?.Focus();

            if (DataContext is MainWindowViewModel viewModel && !viewModel.Copilot.IsSignedIn)
            {
                await RefreshSettingsCopilotModelsAsync(viewModel);
            }
        }
    }

    private void OnCloseRecordingClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Recording.CloseRecordingCommand.Execute(null);
            recordButton?.Focus();
        }
    }

    private async void OnStartRecordingClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        if (DataContext is MainWindowViewModel viewModel
            && viewModel.Recording.StartRecordingCommand.CanExecute(null))
        {
            await viewModel.Recording.StartRecordingCommand.ExecuteAsync(null);
            if (!viewModel.Recording.IsRecordingDialogOpen)
            {
                viewModel.ShowQueryWorkbenchCommand.Execute(null);
                queryEditor?.Focus();
            }
        }
    }

    private void OnTogglePertinentValuesClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        if (pertinentValuesSplitView is not null)
        {
            pertinentValuesSplitView.IsPaneOpen = !pertinentValuesSplitView.IsPaneOpen;
        }
    }

    private void OnCancelRecordedSessionDeleteClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Recording.CancelDeleteSessionCommand.Execute(null);
            sessionsButton?.Focus();
        }
    }

    private void OnImportRecordedSessionClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        _ = ImportRecordedSessionAsync();
    }

    private void OnCancelRecordedSessionExportClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Recording.CancelExportSessionCommand.Execute(null);
            sessionsButton?.Focus();
        }
    }

    private void OnConfirmRecordedSessionExportClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Recording.CancelExportSessionCommand.Execute(null);
            _ = ExportRecordedSessionAsync();
        }
    }

    private async void OnDeleteRecordedSessionClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        if (DataContext is MainWindowViewModel viewModel
            && viewModel.Recording.DeleteSessionCommand.CanExecute(null))
        {
            await viewModel.Recording.DeleteSessionCommand.ExecuteAsync(null);
            sessionsButton?.Focus();
        }
    }

    private async void OnRecordedSessionSelectionChanged(object? sender, SelectionChangedEventArgs eventArguments)
    {
        _ = eventArguments;
        if (sender is ListBox { SelectedItem: KustoRecordedSessionSummaryViewModel session }
            && DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.Recording.SelectSessionCommand.ExecuteAsync(session);
        }
    }

    private void OnRenameRecordedQueryClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoRecordedExecutionViewModel execution }
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Recording.OpenRenameExecution(execution);
            eventArguments.Handled = true;
        }
    }

    private async Task RefreshSettingsCopilotModelsAsync(MainWindowViewModel viewModel)
    {
        if (!viewModel.Copilot.RefreshModelsCommand.CanExecute(null))
        {
            return;
        }

        suppressSettingsCopilotDefaultModelChange = true;

        try
        {
            await viewModel.Copilot.RefreshModelsCommand.ExecuteAsync(null);
        }
        finally
        {
            suppressSettingsCopilotDefaultModelChange = false;
            UpdateCopilotDefaultControls();
        }
    }

    private void OnSettingsCloseClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (settingsDialog is not null)
        {
            ApplyAIProviderSettingsFromControls();
            settingsDialog.IsVisible = false;
            settingsButton?.Focus();
        }
    }

    private void OnOpenLocalDataFolderClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        if (storageManagementAction is not null)
        {
            storageManagementAction();
            return;
        }

        try
        {
            string localDataPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OpenKustoExplorer");
            Directory.CreateDirectory(localDataPath);
            _ = Process.Start(new ProcessStartInfo(localDataPath)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception exception) when (exception is Win32Exception
            or IOException
            or InvalidOperationException
            or UnauthorizedAccessException)
        {
            ReportDesktopStatus($"Unable to open the local data folder: {exception.Message}");
        }
    }

    private void OnTextZoomChanged(object? sender, RangeBaseValueChangedEventArgs eventArguments)
    {
        _ = eventArguments;
        if (appearanceSettings is not null && sender is Slider slider)
        {
            appearanceSettings.TextZoomPercentage = (int)Math.Round(
                slider.Value,
                MidpointRounding.AwayFromZero);
        }
    }

    private void OnResultTextZoomChanged(object? sender, RangeBaseValueChangedEventArgs eventArguments)
    {
        _ = eventArguments;
        if (appearanceSettings is not null && sender is Slider slider)
        {
            appearanceSettings.ResultTextZoomPercentage = (int)Math.Round(
                slider.Value,
                MidpointRounding.AwayFromZero);
        }
    }

    private void OnSettingsKqlHoverHelpChanged(object? sender, RoutedEventArgs eventArguments)
    {
        _ = eventArguments;
        if (appearanceSettings is not null && sender is ToggleSwitch toggle)
        {
            appearanceSettings.ShowKqlHoverHelp = toggle.IsChecked == true;
        }
    }

    private void OnResultCellGotFocus(object? sender, FocusChangedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoResultCellViewModel cell }
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.SetResultContext(cell);
        }
    }

    private void OnResultCellPointerPressed(object? sender, PointerPressedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoResultCellViewModel cell } control
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.SetResultContext(cell);
            PointerPointProperties properties = eventArguments.GetCurrentPoint(control).Properties;

            if (properties.IsLeftButtonPressed && eventArguments.ClickCount == 2)
            {
                viewModel.OpenResultValue(cell);
                eventArguments.Handled = true;
                return;
            }

            if (properties.IsRightButtonPressed && resultsList?.SelectedItems is { } selectedItems
                && !selectedItems.Contains(cell.Row))
            {
                selectedItems.Clear();
                selectedItems.Add(cell.Row);
            }
        }
    }

    private void OnResultsListContextRequested(object? sender, ContextRequestedEventArgs eventArguments)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        KustoResultCellViewModel? cell = (eventArguments.Source as Control)?.DataContext
            as KustoResultCellViewModel;
        if (cell is null && sender is KustoResultGrid grid)
        {
            cell = grid.CurrentCell;
        }

        if (cell is null
            && sender is ListBox { SelectedItem: KustoResultRowViewModel selectedRow }
            && selectedRow.Cells.Count > 0)
        {
            cell = selectedRow.Cells[0];
        }

        if (cell is not null)
        {
            viewModel.SetResultContext(cell);
        }
    }

    private void OnRecordedResultCellPointerPressed(object? sender, PointerPressedEventArgs eventArguments)
    {
        _ = eventArguments;
        if (sender is Control { DataContext: KustoResultCellViewModel cell }
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Recording.SetResultContext(cell);
        }
    }

    private void OnRecordedResultsContextRequested(object? sender, ContextRequestedEventArgs eventArguments)
    {
        _ = sender;
        if (eventArguments.Source is Control { DataContext: KustoResultCellViewModel cell }
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.Recording.SetResultContext(cell);
        }
    }

    private void OnResultColumnHeaderClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoResultColumnViewModel column }
            && DataContext is MainWindowViewModel viewModel)
        {
            long operationId = performanceSink.StartOperation(
                "results.sort.paint",
                viewModel.ResultViewRowCount);
            try
            {
                viewModel.ToggleResultSort(column);
                _ = ObservePerformanceTaskAsync(
                    performanceSink.CompleteOperationAfterRenderAsync(
                        operationId,
                        column.SortDirection.ToString().ToLowerInvariant()));
            }
            catch
            {
                performanceSink.CompleteOperation(operationId, "failed");
                throw;
            }

            eventArguments.Handled = true;
        }
    }

    private void OnClearResultColumnFilterClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoResultColumnViewModel column }
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ClearResultColumnFilter(column);
            eventArguments.Handled = true;
        }
    }

    private void OnCopyResultValueClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            if (sender is MenuItem { DataContext: KustoResultCellViewModel cell })
            {
                viewModel.SetResultContext(cell);
            }

            CopySelectedResultValues(viewModel);
        }
    }

    private void OnResultsListKeyDown(object? sender, KeyEventArgs eventArguments)
    {
        if (eventArguments.Key == Key.Enter
            && eventArguments.KeyModifiers == KeyModifiers.None
            && sender is KustoResultGrid { CurrentCell: { } cell }
            && DataContext is MainWindowViewModel resultViewModel)
        {
            resultViewModel.OpenResultValue(cell);
            eventArguments.Handled = true;
            return;
        }

        if (eventArguments.Key == Key.C
            && eventArguments.KeyModifiers == KeyModifiers.Control
            && DataContext is MainWindowViewModel viewModel)
        {
            ReadOnlyCollection<KustoResultRowViewModel> selectedRows = GetSelectedResultRows();

            if (!string.IsNullOrEmpty(viewModel.GetContextColumnName()))
            {
                CopySelectedResultValues(viewModel, selectedRows);
            }
            else if (selectedRows.Count > 0)
            {
                _ = CopyTextAsync(
                    viewModel.CreateClipboardText(selectedRows),
                    selectedRows.Count == 1 ? "Copied result row" : $"Copied {selectedRows.Count:N0} result rows");
            }

            eventArguments.Handled = true;
        }
    }

    private void OnCopyQueryErrorClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is MainWindowViewModel { HasQueryError: true } viewModel)
        {
            _ = CopyTextAsync(viewModel.QueryErrorText, "Copied query error");
        }
    }

    private void OnCopyQueryEditorClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (editorController is not null)
        {
            _ = editorController.CopyQueryWithFormattingAsync();
        }
    }

    private void OnCopyCopilotMessageClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is MenuItem { DataContext: KustoCopilotMessageViewModel message })
        {
            _ = CopyTextAsync(message.Content, "Copied Copilot message");
        }
    }

    private void OnCopyGraphInspectorTextClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is MenuItem { CommandParameter: string text })
        {
            _ = CopyTextAsync(text, "Copied graph property value");
            eventArguments.Handled = true;
        }
    }

    private void OnCopilotPromptKeyDown(object? sender, KeyEventArgs eventArguments)
    {
        bool requestsSend = eventArguments.Key == Key.Enter
            && eventArguments.KeyModifiers == KeyModifiers.Control;

        if (requestsSend
            && DataContext is MainWindowViewModel viewModel
            && viewModel.Copilot.SendCommand.CanExecute(null))
        {
            viewModel.Copilot.SendCommand.Execute(null);
            eventArguments.Handled = true;
        }
    }

    private void OnCopyResultRowClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            _ = CopyTextAsync(viewModel.CreateClipboardText([]), "Copied result row");
        }
    }

    private void OnCopyDatatableClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            _ = CopyTextAsync(
                viewModel.CreateKqlDatatable(GetSelectedResultRows()),
                "Copied KQL datatable");
        }
    }

    private void OnCopyAllDatatableClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            _ = CopyTextAsync(
                viewModel.CreateKqlDatatable(),
                "Copied all rows as KQL datatable");
        }
    }

    private void OnCopyResultsClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            _ = CopyTextAsync(
                viewModel.CreateClipboardText(viewModel.ResultRows),
                "Copied query results");
        }
    }

    private void OnAddCellFilterClick(object? sender, RoutedEventArgs eventArguments)
    {
        ExecuteResultContextCommand(
            sender,
            viewModel => viewModel.AddCellFilterFromResults(GetSelectedResultRows()));
        eventArguments.Handled = true;
    }

    private void OnAddRowFilterClick(object? sender, RoutedEventArgs eventArguments)
    {
        ExecuteResultContextCommand(sender, viewModel => viewModel.AddRowFilterCommand.Execute(null));
    }

    private async void OnMarkRecordedCellClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            if (sender is MenuItem { DataContext: KustoResultCellViewModel cell })
            {
                viewModel.SetResultContext(cell);
            }

            await viewModel.MarkRecordedCellCommand.ExecuteAsync(null);
            eventArguments.Handled = true;
        }
    }

    private async void OnMarkRecordedColumnClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            if (sender is MenuItem { DataContext: KustoResultCellViewModel cell })
            {
                viewModel.SetResultContext(cell);
            }

            await viewModel.MarkRecordedColumnCommand.ExecuteAsync(null);
            eventArguments.Handled = true;
        }
    }

    private async void OnUnmarkRecordedCellClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            if (sender is MenuItem { DataContext: KustoResultCellViewModel cell })
            {
                viewModel.SetResultContext(cell);
            }

            await viewModel.UnmarkRecordedCellCommand.ExecuteAsync(null);
            eventArguments.Handled = true;
        }
    }

    private async void OnMarkHistoricalCellClick(object? sender, RoutedEventArgs eventArguments)
    {
        await ExecuteHistoricalContextCommandAsync(
            sender,
            workspace => workspace.MarkSelectedCellCommand.ExecuteAsync(null));
        eventArguments.Handled = true;
    }

    private async void OnMarkHistoricalColumnClick(object? sender, RoutedEventArgs eventArguments)
    {
        await ExecuteHistoricalContextCommandAsync(
            sender,
            workspace => workspace.MarkSelectedColumnCommand.ExecuteAsync(null));
        eventArguments.Handled = true;
    }

    private async void OnUnmarkHistoricalCellClick(object? sender, RoutedEventArgs eventArguments)
    {
        await ExecuteHistoricalContextCommandAsync(
            sender,
            workspace => workspace.UnmarkSelectedCellCommand.ExecuteAsync(null));
        eventArguments.Handled = true;
    }

    private async void OnSetHistoricalChainStartClick(object? sender, RoutedEventArgs eventArguments)
    {
        await ExecuteHistoricalContextCommandAsync(
            sender,
            workspace => workspace.SetChainStartCommand.ExecuteAsync(null));
        eventArguments.Handled = true;
    }

    private async void OnSetHistoricalChainEndClick(object? sender, RoutedEventArgs eventArguments)
    {
        await ExecuteHistoricalContextCommandAsync(
            sender,
            workspace => workspace.SetChainEndCommand.ExecuteAsync(null));
        eventArguments.Handled = true;
    }

    private async void OnSetPertinentValueChainStartClick(object? sender, RoutedEventArgs eventArguments)
    {
        await SetPertinentValueEndpointAsync(sender, KustoChainEndpointRole.Start);
        eventArguments.Handled = true;
    }

    private async void OnSetPertinentValueChainEndClick(object? sender, RoutedEventArgs eventArguments)
    {
        await SetPertinentValueEndpointAsync(sender, KustoChainEndpointRole.End);
        eventArguments.Handled = true;
    }

    private void OnRecordedTimelineValuePointerPressed(object? sender, PointerPressedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoRecordedTimelineValueViewModel value } control
            && DataContext is MainWindowViewModel viewModel
            && eventArguments.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
        {
            viewModel.Recording.SelectTimelineValue(value);
            eventArguments.Handled = true;
        }
    }

    private async void OnSetTimelineValueChainStartClick(object? sender, RoutedEventArgs eventArguments)
    {
        await SetTimelineValueEndpointAsync(sender, KustoChainEndpointRole.Start);
        eventArguments.Handled = true;
    }

    private async void OnSetTimelineValueChainEndClick(object? sender, RoutedEventArgs eventArguments)
    {
        await SetTimelineValueEndpointAsync(sender, KustoChainEndpointRole.End);
        eventArguments.Handled = true;
    }

    private async Task SetPertinentValueEndpointAsync(
        object? sender,
        KustoChainEndpointRole role)
    {
        if (sender is MenuItem { DataContext: KustoRecordedPertinentValueViewModel value }
            && DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.Recording.SetEndpointFromPertinentValueAsync(
                value,
                role,
                automationCancellationSource.Token);
        }
    }

    private async Task SetTimelineValueEndpointAsync(
        object? sender,
        KustoChainEndpointRole role)
    {
        if (sender is MenuItem { DataContext: KustoRecordedTimelineValueViewModel value }
            && DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.Recording.SetEndpointFromTimelineValueAsync(
                value,
                role,
                automationCancellationSource.Token);
        }
    }

    private async Task ExecuteHistoricalContextCommandAsync(
        object? sender,
        Func<KustoRecordingWorkspaceViewModel, Task> action)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            if (sender is MenuItem { DataContext: KustoResultCellViewModel cell })
            {
                viewModel.Recording.SetResultContext(cell);
            }

            await action(viewModel.Recording);
        }
    }

    private void OnConditionalFormattingClick(object? sender, RoutedEventArgs eventArguments)
    {
        ExecuteResultContextCommand(sender, viewModel =>
        {
            viewModel.ConditionalRuleColumnName = viewModel.GetContextColumnName();
            viewModel.OpenConditionalFormattingCommand.Execute(null);
        });
    }

    private void OnExportCsvClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = ExportResultsAsync(KustoResultExportFormat.Csv);
    }

    private void OnExportPertinentValuesCsvClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = sender;
        _ = eventArguments;
        _ = ExportPertinentValuesCsvAsync();
    }

    private void OnExportExcelClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = ExportResultsAsync(KustoResultExportFormat.Excel);
    }

    private void OnExportJsonClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = ExportResultsAsync(KustoResultExportFormat.Json);
    }

    private void OnConditionalColorChanged(object? sender, ColorChangedEventArgs eventArguments)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ConditionalRuleColorHex = $"#{eventArguments.NewColor.R:X2}{eventArguments.NewColor.G:X2}{eventArguments.NewColor.B:X2}";
        }
    }

    private void OnConditionalPresetClick(object? sender, RoutedEventArgs eventArguments)
    {
        if (sender is Button { CommandParameter: string colorHex }
            && DataContext is MainWindowViewModel viewModel)
        {
            viewModel.SetConditionalColorCommand.Execute(colorHex);
            ColorPicker? colorPicker = this.GetVisualDescendants().OfType<ColorPicker>().FirstOrDefault();
            if (colorPicker is not null)
            {
                colorPicker.Color = Color.Parse(colorHex);
            }
        }
    }

    private void OnSaveChartClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = SaveChartAsync(visualizationSurface);
    }

    private void OnSaveAutomationChartClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = SaveChartAsync(automationVisualizationSurface);
    }

    private void OnCopyChartClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = CopyChartAsync(visualizationSurface);
    }

    private void OnCopyAutomationChartClick(object? sender, RoutedEventArgs eventArguments)
    {
        _ = CopyChartAsync(automationVisualizationSurface);
    }

    [SuppressMessage("Major Code Smell", "S2325", Justification = "Avalonia compiled XAML resolves this instance event handler.")]
    private void OnDocumentTabContainerPrepared(object? sender, ContainerPreparedEventArgs eventArguments)
    {
        if (eventArguments.Container is TabStripItem tabStripItem
            && tabStripItem.DataContext is KustoDocumentViewModel document)
        {
            AutomationProperties.SetName(tabStripItem, $"{document.TabAutomationText}, {document.TargetDisplayText}");
        }
    }

    [SuppressMessage("Major Code Smell", "S2325", Justification = "Avalonia compiled XAML resolves this instance event handler.")]
    private void OnDocumentTabPointerPressed(object? sender, PointerPressedEventArgs eventArguments)
    {
        if (sender is Control { DataContext: KustoDocumentViewModel document } control
            && documentTabs is not null
            && eventArguments.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
        {
            bool startedOnButton = eventArguments.Source is Visual sourceVisual
                && sourceVisual.GetSelfAndVisualAncestors()
                    .TakeWhile(visual => !ReferenceEquals(visual, control))
                    .OfType<Button>()
                    .Any();

            if (!startedOnButton)
            {
                ResetDocumentTabDrag(releaseCapture: true);
                draggedDocument = document;
                draggedDocumentTab = control;
                documentTabDragOrigin = eventArguments.GetPosition(documentTabs);
            }
        }
    }

    [SuppressMessage("Major Code Smell", "S2325", Justification = "Avalonia compiled XAML resolves this instance event handler.")]
    private void OnDocumentTabsPointerMoved(object? sender, PointerEventArgs eventArguments)
    {
        if (TryGetDocumentTabDragPosition(eventArguments, out Point position))
        {
            if (!isDocumentTabDragging && !HasPassedDocumentTabDragThreshold(position))
            {
                return;
            }

            BeginDocumentTabDrag(eventArguments.Pointer);
            UpdateDocumentTabDropTarget(position);
            eventArguments.Handled = true;
        }
    }

    [SuppressMessage("Major Code Smell", "S2325", Justification = "Avalonia compiled XAML resolves this instance event handler.")]
    private void OnDocumentTabsPointerReleased(object? sender, PointerReleasedEventArgs eventArguments)
    {
        bool isLeftRelease = documentTabs is not null
            && eventArguments.GetCurrentPoint(documentTabs).Properties.PointerUpdateKind
                == PointerUpdateKind.LeftButtonReleased;

        if (isLeftRelease)
        {
            bool handled = isDocumentTabDragging;
            if (handled
                && draggedDocument is not null
                && documentTabDropTarget?.DataContext is KustoDocumentViewModel target
                && DataContext is MainWindowViewModel viewModel)
            {
                viewModel.MoveDocumentBlock(draggedDocument, target, documentTabDropAfter);
            }

            ResetDocumentTabDrag(releaseCapture: true);
            eventArguments.Handled = handled;
        }
    }

    [SuppressMessage("Major Code Smell", "S2325", Justification = "Avalonia compiled XAML resolves this instance event handler.")]
    private void OnDocumentTabsPointerCaptureLost(object? sender, PointerCaptureLostEventArgs eventArguments)
    {
        ResetDocumentTabDrag(releaseCapture: false);
    }

    [SuppressMessage("Major Code Smell", "S2325", Justification = "Avalonia compiled XAML resolves this instance event handler.")]
    private void OnDocumentTabPointerReleased(object? sender, PointerReleasedEventArgs eventArguments)
    {
        if (sender is Control { ContextMenu: ContextMenu contextMenu, DataContext: KustoDocumentViewModel document } control
            && eventArguments.GetCurrentPoint(control).Properties.PointerUpdateKind
                == PointerUpdateKind.RightButtonReleased)
        {
            if (DataContext is MainWindowViewModel viewModel)
            {
                viewModel.SelectedDocument = document;
            }

            contextMenu.Open(control);
            eventArguments.Handled = true;
        }
    }

    private bool TryGetDocumentTabDragPosition(PointerEventArgs eventArguments, out Point position)
    {
        position = default;
        if (documentTabs is null || draggedDocument is null || draggedDocumentTab is null)
        {
            return false;
        }

        PointerPoint currentPoint = eventArguments.GetCurrentPoint(documentTabs);
        if (!currentPoint.Properties.IsLeftButtonPressed)
        {
            ResetDocumentTabDrag(releaseCapture: true);
            return false;
        }

        position = currentPoint.Position;
        return true;
    }

    private bool HasPassedDocumentTabDragThreshold(Point position)
    {
        return Math.Abs(position.X - documentTabDragOrigin.X) >= DocumentTabDragThreshold
            || Math.Abs(position.Y - documentTabDragOrigin.Y) >= DocumentTabDragThreshold;
    }

    private void BeginDocumentTabDrag(IPointer pointer)
    {
        if (!isDocumentTabDragging)
        {
            isDocumentTabDragging = true;
            documentTabPointer = pointer;
            pointer.Capture(documentTabs);
            draggedDocumentTab?.Classes.Add("dragging");
        }
    }

    private void UpdateDocumentTabDropTarget(Point position)
    {
        KustoDocumentViewModel? source = draggedDocument;
        if (documentTabs is null || source is null)
        {
            return;
        }

        TabStripItem? targetItem = documentTabs
            .GetVisualsAt(position)
            .SelectMany(visual => visual.GetSelfAndVisualAncestors())
            .OfType<TabStripItem>()
            .FirstOrDefault();
        KustoDocumentViewModel? target = targetItem?.DataContext as KustoDocumentViewModel;
        bool isSameBlock = target is null
            || ReferenceEquals(target, source)
            || (target.GroupName is not null
                && string.Equals(target.GroupName, source.GroupName, StringComparison.OrdinalIgnoreCase));

        if (isSameBlock)
        {
            SetDocumentTabDropTarget(null, placeAfter: false);
        }
        else
        {
            TabStripItem dropTarget = targetItem!;
            Point? targetCenter = dropTarget.TranslatePoint(
                new Point(dropTarget.Bounds.Width / 2, dropTarget.Bounds.Height / 2),
                documentTabs);
            bool placeAfter = targetCenter is { } center && position.X >= center.X;
            SetDocumentTabDropTarget(dropTarget, placeAfter);
        }
    }

    private void SetDocumentTabDropTarget(TabStripItem? target, bool placeAfter)
    {
        documentTabDropTarget?.Classes.Remove("dropBefore");
        documentTabDropTarget?.Classes.Remove("dropAfter");
        documentTabDropTarget = target;
        documentTabDropAfter = placeAfter;
        target?.Classes.Add(placeAfter ? "dropAfter" : "dropBefore");
    }

    private void ResetDocumentTabDrag(bool releaseCapture)
    {
        draggedDocumentTab?.Classes.Remove("dragging");
        SetDocumentTabDropTarget(null, placeAfter: false);
        IPointer? pointer = documentTabPointer;
        documentTabPointer = null;
        draggedDocument = null;
        draggedDocumentTab = null;
        isDocumentTabDragging = false;

        if (releaseCapture)
        {
            pointer?.Capture(null);
        }
    }

    private void OnTabSearchCompleted(object? sender, EventArgs eventArguments)
    {
        queryEditor?.Focus();
    }

    private void OnLightThemeChecked(object? sender, RoutedEventArgs eventArguments)
    {
        if (appearanceSettings is not null && sender is RadioButton { IsChecked: true })
        {
            appearanceSettings.ThemePreference = ThemePreference.Light;
        }
    }

    private void OnSystemThemeChecked(object? sender, RoutedEventArgs eventArguments)
    {
        if (appearanceSettings is not null && sender is RadioButton { IsChecked: true })
        {
            appearanceSettings.ThemePreference = ThemePreference.System;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs eventArguments)
    {
        if (ModalDialog.HasOpenDialog(this))
        {
            eventArguments.Handled = TryCloseAutomationDeletion(eventArguments)
                || TryCloseRecordingDialog(eventArguments)
                || TryCloseSettings(eventArguments);
            return;
        }

        bool handled = TryHandleGlobalShortcut(eventArguments)
            || TryHandleDocumentShortcut(eventArguments)
            || TryHandlePanelShortcut(eventArguments)
            || TryHandleVisualizationShortcut(eventArguments);

        if (handled)
        {
            eventArguments.Handled = true;
        }
    }

    private bool TryHandleGlobalShortcut(KeyEventArgs eventArguments)
    {
        bool handled = TryCloseRecordingDialog(eventArguments)
            || TryCloseSettings(eventArguments);

        if (!handled && DataContext is MainWindowViewModel viewModel)
        {
            handled = TryHandleExecutionShortcut(eventArguments, viewModel);
        }

        KeyModifiers focusModifiers = eventArguments.KeyModifiers & ~KeyModifiers.Shift;
        if (!handled
            && eventArguments.Key == Key.F6
            && focusModifiers == KeyModifiers.None)
        {
            MoveFocusRegion(eventArguments.KeyModifiers.HasFlag(KeyModifiers.Shift));
            handled = true;
        }
        else if (!handled
            && eventArguments.Key == Key.F
            && eventArguments.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            tabSearchView?.FocusSearch();
            handled = true;
        }
        else if (!handled
            && eventArguments.Key == Key.F12
            && eventArguments.KeyModifiers == KeyModifiers.Shift)
        {
            ToggleTheme();
            handled = true;
        }

        return handled;
    }

    private bool TryHandleExecutionShortcut(
        KeyEventArgs eventArguments,
        MainWindowViewModel viewModel)
    {
        bool requestsRun = eventArguments.Key == Key.F5
            && eventArguments.KeyModifiers == KeyModifiers.None;
        requestsRun |= eventArguments.Key == Key.Enter
            && eventArguments.KeyModifiers == KeyModifiers.Shift;
        bool requestsCancellation = eventArguments.Key == Key.F5
            && eventArguments.KeyModifiers == KeyModifiers.Shift;
        requestsCancellation |= eventArguments.Key == Key.Escape
            && eventArguments.KeyModifiers == KeyModifiers.None
            && (viewModel.IsRunningQuery
                || viewModel.Graph.IsCypherRunning
                || viewModel.Graph.IsFindingRoutes);
        bool targetsGraphQuery = viewModel.IsGraphView
            && graphCypherEditor?.IsKeyboardFocusWithin == true;

        if (requestsRun)
        {
            if (targetsGraphQuery)
            {
                viewModel.Graph.RunCypherCommand.Execute(null);
            }
            else
            {
                viewModel.RunQueryCommand.Execute(null);
            }
        }
        else if (requestsCancellation)
        {
            CancelActiveExecution(viewModel);
        }

        return requestsRun || requestsCancellation;
    }

    private bool TryCloseAutomationDeletion(KeyEventArgs eventArguments)
    {
        if (eventArguments.Key == Key.Escape
            && eventArguments.KeyModifiers == KeyModifiers.None
            && DataContext is MainWindowViewModel { IsDeleteAutomationOpen: true } viewModel)
        {
            viewModel.CloseDeleteAutomationCommand.Execute(null);
            return true;
        }

        return false;
    }

    private bool TryCloseRecordingDialog(KeyEventArgs eventArguments)
    {
        bool requestsClose = eventArguments.Key == Key.Escape
            && eventArguments.KeyModifiers == KeyModifiers.None;
        if (!requestsClose || DataContext is not MainWindowViewModel viewModel)
        {
            return false;
        }

        if (viewModel.Recording.IsRecordingDialogOpen)
        {
            viewModel.Recording.CloseRecordingCommand.Execute(null);
            recordButton?.Focus();
            return true;
        }

        if (viewModel.Recording.IsDeleteConfirmationOpen)
        {
            viewModel.Recording.CancelDeleteSessionCommand.Execute(null);
            sessionsButton?.Focus();
            return true;
        }

        if (viewModel.Recording.IsExportConfirmationOpen)
        {
            viewModel.Recording.CancelExportSessionCommand.Execute(null);
            sessionsButton?.Focus();
            return true;
        }

        if (viewModel.Recording.IsDeleteExecutionConfirmationOpen)
        {
            viewModel.Recording.CancelDeleteExecutionCommand.Execute(null);
            sessionsButton?.Focus();
            return true;
        }

        if (viewModel.Recording.IsChainGenerationDialogOpen)
        {
            viewModel.Recording.DismissChainGenerationDialogCommand.Execute(null);
            sessionsButton?.Focus();
            return true;
        }

        return false;
    }

    private bool TryCloseSettings(KeyEventArgs eventArguments)
    {
        bool handled = settingsDialog?.IsVisible == true
            && eventArguments.Key == Key.Escape
            && eventArguments.KeyModifiers == KeyModifiers.None;

        if (handled)
        {
            settingsDialog!.IsVisible = false;
            settingsButton?.Focus();
        }

        return handled;
    }

    private bool TryHandleDocumentShortcut(KeyEventArgs eventArguments)
    {
        if (TryHandleDocumentReorderShortcut(eventArguments))
        {
            return true;
        }

        bool handled = false;
        if (eventArguments.KeyModifiers == KeyModifiers.Control
            && DataContext is MainWindowViewModel viewModel)
        {
            int documentIndex = GetDocumentShortcutIndex(eventArguments.Key);

            if (eventArguments.Key == Key.N)
            {
                viewModel.NewQueryCommand.Execute(null);
                handled = true;
            }
            else if (eventArguments.Key == Key.W && viewModel.SelectedDocument is not null)
            {
                viewModel.SelectedDocument.CloseCommand.Execute(null);
                handled = true;
            }
            else if (eventArguments.Key == Key.F2 && viewModel.SelectedDocument is not null)
            {
                viewModel.SelectedDocument.RenameCommand.Execute(null);
                handled = true;
            }
            else if (documentIndex >= 0 && documentIndex < viewModel.Documents.Count)
            {
                viewModel.SelectedDocument = viewModel.Documents[documentIndex];
                queryEditor?.Focus();
                handled = true;
            }
        }

        return handled;
    }

    private bool TryHandleDocumentReorderShortcut(KeyEventArgs eventArguments)
    {
        if (eventArguments.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)
            && DataContext is MainWindowViewModel viewModel
            && viewModel.SelectedDocument is KustoDocumentViewModel selectedDocument
            && eventArguments.Key is Key.PageUp or Key.PageDown)
        {
            int offset = eventArguments.Key == Key.PageUp ? -1 : 1;
            viewModel.MoveDocumentBlock(selectedDocument, offset);
            documentTabs?.Focus();
            return true;
        }

        return false;
    }

    private bool TryHandlePanelShortcut(KeyEventArgs eventArguments)
    {
        bool handled = false;
        KeyModifiers panelModifiers = KeyModifiers.Control | KeyModifiers.Shift;

        if (eventArguments.KeyModifiers == panelModifiers
            && DataContext is MainWindowViewModel viewModel)
        {
            switch (eventArguments.Key)
            {
                case Key.R:
                    FocusOutputPanel(viewModel, 0);
                    handled = true;
                    break;
                case Key.T:
                    FocusConnectionsPanel(viewModel);
                    handled = true;
                    break;
                case Key.Q:
                    viewModel.ShowQueryWorkbenchCommand.Execute(null);
                    documentTabs?.Focus();
                    handled = true;
                    break;
                case Key.Y:
                    viewModel.ShowQueryWorkbenchCommand.Execute(null);
                    queryEditor?.Focus();
                    handled = true;
                    break;
                case Key.P:
                    FocusOutputPanel(viewModel, 1);
                    handled = true;
                    break;
                case Key.I:
                    FocusOutputPanel(viewModel, 2);
                    handled = true;
                    break;
                case Key.G:
                    viewModel.ShowGraphCommand.Execute(null);
                    connectionsButton?.Classes.Remove("selected");
                    automationButton?.Classes.Remove("selected");
                    graphButton?.Classes.Add("selected");
                    graphSearch?.Focus();
                    handled = true;
                    break;
            }
        }

        return handled;
    }

    private bool TryHandleVisualizationShortcut(KeyEventArgs eventArguments)
    {
        string? visualizationName = null;
        KeyModifiers pivotModifiers = KeyModifiers.Control | KeyModifiers.Shift;
        bool editorReservesShortcut = eventArguments.Key == Key.P
            && eventArguments.KeyModifiers == KeyModifiers.Alt
            && queryEditor?.IsKeyboardFocusWithin == true;

        if (!editorReservesShortcut && eventArguments.KeyModifiers == KeyModifiers.Alt)
        {
            visualizationName = eventArguments.Key switch
            {
                Key.C => "ColumnChart",
                Key.T => "TimeChart",
                Key.A => "AnomalyChart",
                Key.P => "PieChart",
                Key.L => "LadderChart",
                Key.V => "PivotChart",
                _ => null,
            };
        }
        else if (eventArguments.Key == Key.V && eventArguments.KeyModifiers == pivotModifiers)
        {
            visualizationName = "TimePivot";
        }

        MainWindowViewModel? viewModel = DataContext as MainWindowViewModel;
        bool handled = visualizationName is not null
            && viewModel?.RenderVisualizationCommand.CanExecute(visualizationName) == true;

        if (handled)
        {
            viewModel!.RenderVisualizationCommand.Execute(visualizationName);
        }

        return handled;
    }

    private void FocusConnectionsPanel(MainWindowViewModel viewModel)
    {
        SetExplorerPaneOpen(true);

        viewModel.ShowQueryWorkbenchCommand.Execute(null);
        connectionsButton?.Classes.Add("selected");
        dashboardButton?.Classes.Remove("selected");
        automationButton?.Classes.Remove("selected");
        sessionsButton?.Classes.Remove("selected");
        graphButton?.Classes.Remove("selected");

        schemaSearch?.Focus();
    }

    private void FocusOutputPanel(MainWindowViewModel viewModel, int outputIndex)
    {
        viewModel.ShowQueryWorkbenchCommand.Execute(null);
        viewModel.SelectedOutputTabIndex = outputIndex;
        resultTabs?.Focus();
    }

    private void ToggleTheme()
    {
        if (appearanceSettings is not null)
        {
            appearanceSettings.ThemePreference = ActualThemeVariant == ThemeVariant.Dark
                ? ThemePreference.Light
                : ThemePreference.Dark;
        }
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs eventArguments)
    {
        UpdateResponsiveLayout(Bounds.Width);
    }

    private T FindRequiredControl<T>(string controlName)
        where T : Control
    {
        T control = this.FindControl<T>(controlName)
            ?? throw new InvalidOperationException($"The {controlName} control was not created by compiled XAML.");

        return control;
    }

    private void MarkWorkspaceRequest(string workspaceName)
    {
        if (!performanceSink.IsEnabled)
        {
            return;
        }

        CancelPendingWorkspaceOperation("superseded");
        pendingWorkspaceName = workspaceName;
        pendingWorkspaceOperationId = performanceSink.StartOperation(
            $"workspace.{workspaceName}.paint");
        EventHandler? layoutUpdatedHandler = null;
        layoutUpdatedHandler = (_, _) =>
        {
            if (DataContext is not MainWindowViewModel viewModel
                || !IsWorkspaceActive(viewModel, workspaceName)
                || pendingWorkspaceOperationId == 0
                || !string.Equals(pendingWorkspaceName, workspaceName, StringComparison.Ordinal))
            {
                return;
            }

            LayoutUpdated -= layoutUpdatedHandler;
            pendingWorkspaceLayoutHandler = null;
            long operationId = pendingWorkspaceOperationId;
            pendingWorkspaceOperationId = 0;
            pendingWorkspaceName = null;
            _ = ObservePerformanceTaskAsync(
                performanceSink.CompleteOperationAfterRenderAsync(operationId));
        };
        pendingWorkspaceLayoutHandler = layoutUpdatedHandler;
        LayoutUpdated += layoutUpdatedHandler;
    }

    private void CancelPendingWorkspaceOperation(string outcome)
    {
        if (pendingWorkspaceLayoutHandler is not null)
        {
            LayoutUpdated -= pendingWorkspaceLayoutHandler;
            pendingWorkspaceLayoutHandler = null;
        }

        if (pendingWorkspaceOperationId > 0)
        {
            performanceSink.CompleteOperation(pendingWorkspaceOperationId, outcome);
            pendingWorkspaceOperationId = 0;
            pendingWorkspaceName = null;
        }
    }

    private List<Control> GetFocusRegions()
    {
        List<Control> focusRegions = [
            .. new Control?[]
        {
            newQueryButton,
            connectionsButton,
            dashboardButton,
            automationButton,
            graphButton,
            documentTabsToggleButton,
            queryToolbarToggleButton,
            copilotExpandButton,
        }.OfType<Control>(),
        ];

        if (DataContext is MainWindowViewModel { IsGraphView: true })
        {
            focusRegions.AddRange(new Control?[]
            {
                graphSearch,
                graphCypherEditor,
            }.OfType<Control>());
        }

        if (navigationSplitView?.IsPaneOpen == true && schemaSearch is not null)
        {
            focusRegions.Add(schemaSearch);
        }

        if (DataContext is MainWindowViewModel { IsQueryWorkbenchView: true }
            && queryEditor is not null)
        {
            focusRegions.Add(queryEditor);
        }

        if (DataContext is MainWindowViewModel { Copilot.IsOpen: true }
            && copilotPrompt is not null)
        {
            focusRegions.Add(copilotPrompt);
        }

        focusRegions.AddRange(new Control?[]
        {
            documentTabs,
            resultTabs,
            appearanceButton,
            settingsButton,
        }.OfType<Control>());

        return [.. focusRegions.Where(control => control.IsEffectivelyVisible && control.IsEnabled)];
    }

    private void InitializeInteractiveControls()
    {
        appearanceButton = FindRequiredControl<Button>("AppearanceButton");
        automationButton = FindRequiredControl<Button>("AutomationButton");
        automationVisualizationSurface = FindRequiredControl<Grid>("AutomationVisualizationSurface");
        connectionsButton = FindRequiredControl<Button>("ConnectionsButton");
        copilotExpandButton = FindRequiredControl<Button>("CopilotExpandButton");
        copilotPanel = FindRequiredControl<Border>("CopilotPanel");
        copilotPrompt = FindRequiredControl<TextBox>("CopilotPrompt");
        darkThemeOption = FindRequiredControl<RadioButton>("DarkThemeOption");
        densityDescription = FindRequiredControl<TextBlock>("DensityDescription");
        densityToggle = FindRequiredControl<ToggleSwitch>("DensityToggle");
        dashboardButton = FindRequiredControl<Button>("DashboardButton");
        dashboardCanvas = FindRequiredControl<ItemsControl>("DashboardCanvas");
        documentTabs = FindRequiredControl<TabStrip>("DocumentTabs");
        documentTabsToggleButton = FindRequiredControl<ToggleButton>("DocumentTabsToggleButton");
        queryToolbarToggleButton = FindRequiredControl<ToggleButton>("QueryToolbarToggleButton");
        graphButton = FindRequiredControl<Button>("GraphButton");
        graphCypherEditor = FindRequiredControl<TextBox>("GraphCypherEditor");
        graphSearch = FindRequiredControl<TextBox>("GraphSearch");
        graphViewport = FindRequiredControl<Grid>("GraphViewport");
        explorerResizeHandle = FindRequiredControl<Border>("ExplorerResizeHandle");
        headerBrand = FindRequiredControl<StackPanel>("HeaderBrand");
        headerDivider = FindRequiredControl<Border>("HeaderDivider");
        highContrastNotice = FindRequiredControl<Border>("HighContrastNotice");
        lightThemeOption = FindRequiredControl<RadioButton>("LightThemeOption");
        navigationSplitView = FindRequiredControl<SplitView>("NavigationSplitView");
        newQueryButton = FindRequiredControl<Button>("NewQueryButton");
        pertinentValuesSplitView = FindRequiredControl<SplitView>("PertinentValuesSplitView");
        queryEditor = FindRequiredControl<TextEditor>("QueryEditor");
        recordButton = FindRequiredControl<Button>("RecordButton");
        resultHorizontalOverflowHint = FindRequiredControl<Border>("ResultHorizontalOverflowHint");
        resultHorizontalScrollBar = FindRequiredControl<ScrollBar>("ResultHorizontalScrollBar");
        resultScrollViewer = FindRequiredControl<ScrollViewer>("ResultScrollViewer");
        resultTabs = FindRequiredControl<TabControl>("ResultTabs");
        resultTextZoomSlider = FindRequiredControl<Slider>("ResultTextZoomSlider");
        resultTextZoomValue = FindRequiredControl<TextBlock>("ResultTextZoomValue");
        resultVerticalScrollBar = FindRequiredControl<ScrollBar>("ResultVerticalScrollBar");
        resultView = FindRequiredControl<Grid>("ResultView");
        resultView.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnResultPointerWheelChanged,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
        resultsList = FindRequiredControl<ListBox>("ResultsList");
        schemaSearch = FindRequiredControl<TextBox>("SchemaSearch");
        sessionsButton = FindRequiredControl<Button>("SessionsButton");
        settingsButton = FindRequiredControl<Button>("SettingsButton");
        settingsAIProvider = FindRequiredControl<ComboBox>("SettingsAIProvider");
        settingsAzureOpenAIAuthentication = FindRequiredControl<ComboBox>(
            "SettingsAzureOpenAIAuthentication");
        settingsAzureOpenAIApiKeyEnvironmentVariable = FindRequiredControl<TextBox>(
            "SettingsAzureOpenAIApiKeyEnvironmentVariable");
        settingsAzureOpenAIApiKeyRow = FindRequiredControl<Grid>("SettingsAzureOpenAIApiKeyRow");
        settingsAzureOpenAIDeployment = FindRequiredControl<TextBox>("SettingsAzureOpenAIDeployment");
        settingsAzureOpenAIEndpoint = FindRequiredControl<TextBox>("SettingsAzureOpenAIEndpoint");
        settingsAzureOpenAIOptions = FindRequiredControl<StackPanel>("SettingsAzureOpenAIOptions");
        settingsCopilotAzureMcpToggle = FindRequiredControl<ToggleSwitch>("SettingsCopilotAzureMcpToggle");
        settingsCopilotAzureMcpRow = FindRequiredControl<Grid>("SettingsCopilotAzureMcpRow");
        settingsCopilotDefaultModel = FindRequiredControl<ComboBox>("SettingsCopilotDefaultModel");
        settingsCopilotDefaultModelRow = FindRequiredControl<Grid>("SettingsCopilotDefaultModelRow");
        settingsCopilotMicrosoftLearnMcpToggle = FindRequiredControl<ToggleSwitch>("SettingsCopilotMicrosoftLearnMcpToggle");
        settingsCopilotMicrosoftLearnMcpRow = FindRequiredControl<Grid>("SettingsCopilotMicrosoftLearnMcpRow");
        settingsCopilotShareResultDataToggle = FindRequiredControl<ToggleSwitch>("SettingsCopilotShareResultDataToggle");
        settingsCopilotShareSchemaToggle = FindRequiredControl<ToggleSwitch>("SettingsCopilotShareSchemaToggle");
        settingsCopilotShareTabContentToggle = FindRequiredControl<ToggleSwitch>("SettingsCopilotShareTabContentToggle");
        settingsDarkThemeOption = FindRequiredControl<RadioButton>("SettingsDarkThemeOption");
        settingsDensityToggle = FindRequiredControl<ToggleSwitch>("SettingsDensityToggle");
        settingsDialog = FindRequiredControl<Border>("SettingsDialog");
        settingsKqlHoverHelpToggle = FindRequiredControl<ToggleSwitch>("SettingsKqlHoverHelpToggle");
        settingsLightThemeOption = FindRequiredControl<RadioButton>("SettingsLightThemeOption");
        settingsLocalDataAction = FindRequiredControl<Button>("SettingsLocalDataAction");
        settingsLocalDataActionText = FindRequiredControl<TextBlock>("SettingsLocalDataActionText");
        settingsOpenAIApiKeyEnvironmentVariable = FindRequiredControl<TextBox>(
            "SettingsOpenAIApiKeyEnvironmentVariable");
        settingsOpenAIEndpoint = FindRequiredControl<TextBox>("SettingsOpenAIEndpoint");
        settingsOpenAIModel = FindRequiredControl<TextBox>("SettingsOpenAIModel");
        settingsOpenAIOptions = FindRequiredControl<StackPanel>("SettingsOpenAIOptions");
        settingsResultTextZoomSlider = FindRequiredControl<Slider>("SettingsResultTextZoomSlider");
        settingsResultTextZoomValue = FindRequiredControl<TextBlock>("SettingsResultTextZoomValue");
        settingsSystemThemeOption = FindRequiredControl<RadioButton>("SettingsSystemThemeOption");
        settingsTextZoomSlider = FindRequiredControl<Slider>("SettingsTextZoomSlider");
        settingsTextZoomValue = FindRequiredControl<TextBlock>("SettingsTextZoomValue");
        signedInUsersList = FindRequiredControl<ItemsControl>("SignedInUsersList");
        systemThemeOption = FindRequiredControl<RadioButton>("SystemThemeOption");
        tabSearchView = FindRequiredControl<KustoTabSearchView>("TabSearch");
        textZoomSlider = FindRequiredControl<Slider>("TextZoomSlider");
        textZoomValue = FindRequiredControl<TextBlock>("TextZoomValue");
        updateButton = FindRequiredControl<Button>("UpdateButton");
        visualizationSurface = FindRequiredControl<Grid>("VisualizationSurface");
    }

    private void CopySelectedResultValues(MainWindowViewModel viewModel)
    {
        CopySelectedResultValues(viewModel, GetSelectedResultRows());
    }

    private void CopySelectedResultValues(
        MainWindowViewModel viewModel,
        ReadOnlyCollection<KustoResultRowViewModel> selectedRows)
    {
        int valueCount = Math.Max(1, selectedRows.Count);
        _ = CopyTextAsync(
            viewModel.CreateSelectedResultValues(selectedRows),
            valueCount == 1 ? "Copied result value" : $"Copied {valueCount:N0} result values");
    }

    private ReadOnlyCollection<KustoResultRowViewModel> GetSelectedResultRows()
    {
        HashSet<KustoResultRowViewModel> selectedRows = resultsList?.SelectedItems?
            .OfType<KustoResultRowViewModel>()
            .ToHashSet() ?? [];
        KustoResultRowViewModel[] rows = DataContext is MainWindowViewModel viewModel
            ? viewModel.ResultRows.Where(selectedRows.Contains).ToArray()
            : selectedRows.OrderBy(row => row.RowIndex).ToArray();
        return Array.AsReadOnly(rows);
    }

    private void ExecuteResultContextCommand(
        object? sender,
        Action<MainWindowViewModel> executeAction)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            if (sender is MenuItem { DataContext: KustoResultCellViewModel cell })
            {
                viewModel.SetResultContext(cell);
            }

            executeAction(viewModel);
        }
    }

    private TopLevel GetRequiredTopLevel()
    {
        return TopLevel.GetTopLevel(this)
            ?? throw new InvalidOperationException("The workbench is not attached to a host.");
    }

    private async Task CopyTextAsync(string text, string successMessage)
    {
        try
        {
            DataTransfer transfer = new();
            transfer.Add(DataTransferItem.CreateText(text));
            IClipboard clipboard = GetRequiredTopLevel().Clipboard
                ?? throw new InvalidOperationException("The system clipboard is unavailable.");
            await clipboard.SetDataAsync(transfer);
            await clipboard.FlushAsync();
            ReportDesktopStatus(successMessage);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            ReportDesktopStatus($"Copy failed: {exception.Message}");
        }
    }

    private async Task ExportResultsAsync(KustoResultExportFormat format)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            try
            {
                KustoResultExportFile export = viewModel.CreateResultExport(format);
                FilePickerFileType fileType = new(format.ToString())
                {
                    Patterns = [$"*{Path.GetExtension(export.SuggestedFileName)}"],
                    MimeTypes = [export.ContentType],
                };
                IStorageFile? file = await GetRequiredTopLevel().StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = $"Export {format}",
                    SuggestedFileName = export.SuggestedFileName,
                    DefaultExtension = Path.GetExtension(export.SuggestedFileName).TrimStart('.'),
                    SuggestedFileType = fileType,
                    FileTypeChoices = [fileType],
                    ShowOverwritePrompt = true,
                });

                if (file is not null)
                {
                    await using Stream stream = await file.OpenWriteAsync();
                    stream.SetLength(0);
                    await stream.WriteAsync(export.Content, automationCancellationSource.Token);
                    viewModel.ReportActionStatus($"Exported {format}");
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                viewModel.ReportActionStatus($"Export failed: {exception.Message}");
            }
        }
    }

    private async Task ExportPertinentValuesCsvAsync()
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            try
            {
                KustoResultExportFile export = viewModel.Recording.CreatePertinentValuesCsvExport();
                FilePickerFileType fileType = new("CSV")
                {
                    Patterns = ["*.csv"],
                    MimeTypes = [export.ContentType],
                };
                IStorageFile? file = await GetRequiredTopLevel().StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Export pertinent values",
                    SuggestedFileName = export.SuggestedFileName,
                    DefaultExtension = "csv",
                    SuggestedFileType = fileType,
                    FileTypeChoices = [fileType],
                    ShowOverwritePrompt = true,
                });

                if (file is not null)
                {
                    await using Stream stream = await file.OpenWriteAsync();
                    stream.SetLength(0);
                    await stream.WriteAsync(export.Content, automationCancellationSource.Token);
                    viewModel.ReportActionStatus("Exported pertinent values");
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException)
            {
                viewModel.ReportActionStatus($"Export failed: {exception.Message}");
            }
        }
    }

    private async Task ExportRecordedSessionAsync()
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            try
            {
                FilePickerFileType fileType = CreateRecordedSessionArchiveFileType();
                IStorageFile? file = await GetRequiredTopLevel().StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Export recorded session",
                    SuggestedFileName = viewModel.Recording.SuggestedArchiveFileName,
                    DefaultExtension = "okesession",
                    SuggestedFileType = fileType,
                    FileTypeChoices = [fileType],
                    ShowOverwritePrompt = true,
                });

                if (file is not null)
                {
                    string sessionName = viewModel.Recording.SelectedSessionSummary?.Name ?? "recorded session";
                    await using Stream stream = await file.OpenWriteAsync();
                    stream.SetLength(0);
                    await viewModel.Recording.ExportSelectedSessionAsync(
                        stream,
                        automationCancellationSource.Token);
                    viewModel.ReportActionStatus($"Exported {sessionName}");
                }
            }
            catch (OperationCanceledException)
            {
                // File-picker cancellation and application shutdown are expected.
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or InvalidOperationException
                or ArgumentException)
            {
                viewModel.ReportActionStatus($"Session export failed: {exception.Message}");
            }
        }
    }

    private async Task ImportRecordedSessionAsync()
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            try
            {
                FilePickerFileType fileType = CreateRecordedSessionArchiveFileType();
                IReadOnlyList<IStorageFile> files = await GetRequiredTopLevel().StorageProvider.OpenFilePickerAsync(
                    new FilePickerOpenOptions
                    {
                        Title = "Import recorded session",
                        AllowMultiple = false,
                        FileTypeFilter = [fileType],
                    });

                if (files.Count == 1)
                {
                    await using Stream stream = await files[0].OpenReadAsync();
                    KustoRecordedSessionSummary imported = await viewModel.Recording.ImportSessionCopyAsync(
                        stream,
                        automationCancellationSource.Token);
                    viewModel.ReportActionStatus($"Imported {imported.Name}");
                }
            }
            catch (OperationCanceledException)
            {
                // File-picker cancellation and application shutdown are expected.
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or InvalidOperationException
                or ArgumentException
                or JsonException)
            {
                viewModel.ReportActionStatus($"Session import failed: {exception.Message}");
            }
        }
    }

    private void BeginDashboardWidgetInteraction(
        object? sender,
        PointerPressedEventArgs eventArguments,
        bool isResize)
    {
        if (sender is Control { DataContext: KustoDashboardWidgetViewModel widget } control
            && dashboardCanvas is not null
            && eventArguments.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
        {
            dashboardInteractionControl = control;
            dashboardInteractionWidget = widget;
            dashboardInteractionOrigin = eventArguments.GetPosition(dashboardCanvas);
            dashboardInteractionStartColumn = widget.Column;
            dashboardInteractionStartRow = widget.Row;
            dashboardInteractionStartColumnSpan = widget.ColumnSpan;
            dashboardInteractionStartRowSpan = widget.RowSpan;
            isDashboardResize = isResize;
            eventArguments.Pointer.Capture(control);
            eventArguments.Handled = true;
        }
    }

    private async Task ExportDashboardAsync()
    {
        if (DataContext is MainWindowViewModel viewModel
            && viewModel.Dashboard.SelectedDashboard is KustoDashboardViewModel dashboard)
        {
            try
            {
                FilePickerFileType fileType = new("Dashboard JSON")
                {
                    Patterns = ["*.json"],
                    MimeTypes = ["application/json"],
                };
                IStorageFile? file = await GetRequiredTopLevel().StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Export dashboard",
                    SuggestedFileName = $"{dashboard.Title}.json",
                    DefaultExtension = "json",
                    SuggestedFileType = fileType,
                    FileTypeChoices = [fileType],
                    ShowOverwritePrompt = true,
                });

                if (file is not null)
                {
                    await using Stream stream = await file.OpenWriteAsync();
                    stream.SetLength(0);
                    viewModel.Dashboard.ExportSelected(stream);
                    viewModel.ReportActionStatus("Exported dashboard JSON");
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException)
            {
                viewModel.ReportActionStatus($"Dashboard export failed: {exception.Message}");
            }
        }
    }

    private async Task ImportDashboardAsync()
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            try
            {
                FilePickerFileType fileType = new("Dashboard JSON")
                {
                    Patterns = ["*.json"],
                    MimeTypes = ["application/json"],
                };
                IReadOnlyList<IStorageFile> files = await GetRequiredTopLevel().StorageProvider.OpenFilePickerAsync(
                    new FilePickerOpenOptions
                    {
                        Title = "Import dashboard",
                        AllowMultiple = false,
                        FileTypeFilter = [fileType],
                    });

                if (files.Count == 1)
                {
                    await using Stream stream = await files[0].OpenReadAsync();
                    KustoDashboardViewModel dashboard = viewModel.Dashboard.Import(stream);
                    viewModel.ShowDashboardsCommand.Execute(null);
                    viewModel.ReportActionStatus($"Imported {dashboard.Title}");
                    await viewModel.Dashboard.RefreshSelectedAsync(
                        DateTimeOffset.UtcNow,
                        automationCancellationSource.Token);
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or JsonException
                or ArgumentException)
            {
                viewModel.ReportActionStatus($"Dashboard import failed: {exception.Message}");
            }
        }
    }

    private async Task ImportLocalDataAsync()
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        try
        {
            FilePickerFileType fileType = new("Tabular data")
            {
                Patterns = ["*.csv", "*.tsv", "*.json", "*.jsonl", "*.xlsx", "*.xls", "*.xlsb", "*.parquet", "*.txt"],
            };
            IReadOnlyList<IStorageFile> files = await GetRequiredTopLevel().StorageProvider.OpenFilePickerAsync(
                new FilePickerOpenOptions
                {
                    Title = "Import data into Localhost",
                    AllowMultiple = true,
                    FileTypeFilter = [fileType],
                });
            foreach (IStorageFile file in files)
            {
                if (!TryGetLocalDataFormat(file.Name, out KustoLocalDataFormat format))
                {
                    viewModel.ReportActionStatus($"Unsupported data format: {file.Name}");
                    continue;
                }

                await using Stream stream = await file.OpenReadAsync();
                await viewModel.ImportLocalDataAsync(
                    stream,
                    file.Name,
                    format,
                    automationCancellationSource.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // File-picker cancellation and application shutdown are expected.
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or InvalidOperationException
            or ArgumentException
            or JsonException)
        {
            viewModel.ReportActionStatus($"Localhost import failed: {exception.Message}");
        }
    }

    private async Task SaveChartAsync(Control? chartSurface)
    {
        if (chartSurface is not null && DataContext is MainWindowViewModel viewModel)
        {
            try
            {
                FilePickerFileType fileType = new("PNG image")
                {
                    Patterns = ["*.png"],
                    MimeTypes = ["image/png"],
                };
                IStorageFile? file = await GetRequiredTopLevel().StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save chart",
                    SuggestedFileName = "kusto-chart.png",
                    DefaultExtension = "png",
                    SuggestedFileType = fileType,
                    FileTypeChoices = [fileType],
                    ShowOverwritePrompt = true,
                });

                if (file is not null)
                {
                    using RenderTargetBitmap bitmap = RenderChartBitmap(chartSurface);
                    await using Stream stream = await file.OpenWriteAsync();
                    stream.SetLength(0);
                    bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                    viewModel.ReportActionStatus("Saved chart image");
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                viewModel.ReportActionStatus($"Chart save failed: {exception.Message}");
            }
        }
    }

    private async Task CopyChartAsync(Control? chartSurface)
    {
        if (chartSurface is not null && DataContext is MainWindowViewModel viewModel)
        {
            try
            {
                // Render before the first await so browser clipboard writes retain the user gesture.
                DataTransfer transfer = new();
                transfer.Add(CreateChartClipboardItem(chartSurface));
                IClipboard clipboard = GetRequiredTopLevel().Clipboard
                    ?? throw new InvalidOperationException("The system clipboard is unavailable.");
                await clipboard.SetDataAsync(transfer);
                await clipboard.FlushAsync();
                viewModel.ReportActionStatus("Copied chart image");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                viewModel.ReportActionStatus($"Chart copy failed: {exception.Message}");
            }
        }
    }

    private async Task SaveGraphPngAsync()
    {
        if (graphViewport is null || graphCanvas?.CreateExportLayout()?.IsEmpty != false)
        {
            return;
        }

        try
        {
            FilePickerFileType fileType = new("PNG image")
            {
                Patterns = ["*.png"],
                MimeTypes = ["image/png"],
            };
            IStorageFile? file = await GetRequiredTopLevel().StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save graph as PNG",
                SuggestedFileName = "kusto-graph.png",
                DefaultExtension = "png",
                SuggestedFileType = fileType,
                FileTypeChoices = [fileType],
                ShowOverwritePrompt = true,
            });

            if (file is not null)
            {
                PixelSize pixelSize = new(
                    Math.Max(1, (int)Math.Ceiling(graphViewport.Bounds.Width)),
                    Math.Max(1, (int)Math.Ceiling(graphViewport.Bounds.Height)));
                using RenderTargetBitmap bitmap = new(pixelSize, new Vector(96, 96));
                RenderGraphViewport(bitmap);
                await using Stream stream = await file.OpenWriteAsync();
                stream.SetLength(0);
                bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                ReportDesktopStatus("Saved graph image");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ReportDesktopStatus($"Graph image save failed: {exception.Message}");
        }
    }

    private void RenderGraphViewport(RenderTargetBitmap bitmap)
    {
        if (graphViewport is null)
        {
            return;
        }

        bool toolbarWasVisible = graphViewportToolbar?.IsVisible == true;
        if (graphViewportToolbar is not null)
        {
            graphViewportToolbar.IsVisible = false;
        }

        try
        {
            bitmap.Render(graphViewport);
        }
        finally
        {
            if (graphViewportToolbar is not null)
            {
                graphViewportToolbar.IsVisible = toolbarWasVisible;
            }
        }
    }

    private async Task SaveGraphMlAsync()
    {
        GraphLayout? graphLayout = graphCanvas?.CreateExportLayout();
        if (graphLayout is null || graphLayout.IsEmpty)
        {
            return;
        }

        try
        {
            FilePickerFileType fileType = new("GraphML graph")
            {
                Patterns = ["*.graphml"],
                MimeTypes = ["application/graphml+xml"],
            };
            IStorageFile? file = await GetRequiredTopLevel().StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save graph as GraphML",
                SuggestedFileName = "kusto-graph.graphml",
                DefaultExtension = "graphml",
                SuggestedFileType = fileType,
                FileTypeChoices = [fileType],
                ShowOverwritePrompt = true,
            });

            if (file is not null)
            {
                byte[] content = KustoGraphMlSerializer.Serialize(graphLayout);
                await using Stream stream = await file.OpenWriteAsync();
                stream.SetLength(0);
                await stream.WriteAsync(content, automationCancellationSource.Token);
                ReportDesktopStatus("Saved graph as GraphML");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ReportDesktopStatus($"GraphML save failed: {exception.Message}");
        }
    }

    private void ReportDesktopStatus(string message)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ReportActionStatus(message);
        }
    }

    private void MoveFocusRegion(bool reverse)
    {
        List<Control> focusRegions = GetFocusRegions();
        if (focusRegions.Count > 0)
        {
            if (focusRegionIndex < 0 || focusRegionIndex >= focusRegions.Count)
            {
                focusRegionIndex = reverse ? 0 : -1;
            }

            int direction = reverse ? -1 : 1;
            focusRegionIndex = (focusRegionIndex + direction + focusRegions.Count) % focusRegions.Count;
            FocusRegion(focusRegions[focusRegionIndex]);
        }
    }

    private void FocusRegion(Control focusRegion)
    {
        if (ReferenceEquals(focusRegion, queryEditor) && queryEditor is not null)
        {
            queryEditor.TextArea.Focus();
        }
        else if (ReferenceEquals(focusRegion, resultTabs) && resultTabs?.SelectedItem is Control selectedTab)
        {
            selectedTab.Focus();
        }
        else
        {
            focusRegion.Focus();
        }
    }

    private void UpdateAppearanceClasses()
    {
        if (appearanceSettings is not null)
        {
            Classes.Set("comfortable", appearanceSettings.Density == WorkbenchDensity.Comfortable);
            Classes.Set("compact", appearanceSettings.Density == WorkbenchDensity.Compact);
            Classes.Set("highContrast", appearanceSettings.IsHighContrast);
            UpdateAppearanceControls();
            UpdateHighContrastResources();
        }
    }

    private void UpdateAppearanceControls()
    {
        if (appearanceSettings is not null)
        {
            UpdateDensityControls(appearanceSettings.Density);
            UpdateCopilotDefaultControls();
            UpdateHighContrastNotice(appearanceSettings.IsHighContrast);
            UpdateResultTextZoomControls(appearanceSettings.ResultTextZoomPercentage);
            UpdateTextZoomControls(appearanceSettings.TextZoomPercentage);
            UpdateThemeControls(appearanceSettings.ThemePreference);

            if (settingsKqlHoverHelpToggle is not null)
            {
                settingsKqlHoverHelpToggle.IsChecked = appearanceSettings.ShowKqlHoverHelp;
            }
        }
    }

    private void UpdateDensityControls(WorkbenchDensity density)
    {
        if (densityToggle is not null)
        {
            densityToggle.IsChecked = density == WorkbenchDensity.Comfortable;
        }

        if (settingsDensityToggle is not null)
        {
            settingsDensityToggle.IsChecked = density == WorkbenchDensity.Comfortable;
        }

        if (densityDescription is not null)
        {
            densityDescription.Text = density == WorkbenchDensity.Comfortable
                ? "Larger controls and rows"
                : "Compact controls and rows";
        }
    }

    private void UpdateTextZoomControls(int textZoomPercentage)
    {
        if (textZoomSlider is not null)
        {
            textZoomSlider.Value = textZoomPercentage;
        }

        if (settingsTextZoomSlider is not null)
        {
            settingsTextZoomSlider.Value = textZoomPercentage;
        }

        string valueText = $"{textZoomPercentage}%";
        if (textZoomValue is not null)
        {
            textZoomValue.Text = valueText;
        }

        if (settingsTextZoomValue is not null)
        {
            settingsTextZoomValue.Text = valueText;
        }
    }

    private void UpdateResultTextZoomControls(int textZoomPercentage)
    {
        if (resultTextZoomSlider is not null)
        {
            resultTextZoomSlider.Value = textZoomPercentage;
        }

        if (settingsResultTextZoomSlider is not null)
        {
            settingsResultTextZoomSlider.Value = textZoomPercentage;
        }

        string valueText = $"{textZoomPercentage}%";
        if (resultTextZoomValue is not null)
        {
            resultTextZoomValue.Text = valueText;
        }

        if (settingsResultTextZoomValue is not null)
        {
            settingsResultTextZoomValue.Text = valueText;
        }
    }

    private void UpdateCopilotDefaultControls()
    {
        if (appearanceSettings is not null && DataContext is MainWindowViewModel viewModel)
        {
            WorkbenchHostCapabilities capabilities = viewModel.HostCapabilities;
            KustoAIProviderKind providerKind = capabilities.IsAIProviderUserConfigured
                ? appearanceSettings.ProviderKind
                : capabilities.ManagedAIProviderKind!.Value;
            suppressSettingsAIProviderChange = true;
            try
            {
                settingsAIProvider!.SelectedIndex = (int)providerKind;
            }
            finally
            {
                suppressSettingsAIProviderChange = false;
            }

            bool usesAzureOpenAI = providerKind == KustoAIProviderKind.AzureOpenAI;
            bool usesOpenAI = providerKind == KustoAIProviderKind.OpenAI;
            bool usesGitHubCopilot = providerKind == KustoAIProviderKind.GitHubCopilot;
            settingsAzureOpenAIOptions!.IsVisible = capabilities.IsAIProviderUserConfigured && usesAzureOpenAI;
            settingsOpenAIOptions!.IsVisible = capabilities.IsAIProviderUserConfigured && usesOpenAI;
            settingsCopilotDefaultModelRow!.IsVisible = capabilities.IsAIProviderUserConfigured
                && usesGitHubCopilot;
            settingsCopilotMicrosoftLearnMcpRow!.IsVisible = capabilities.SupportsMcp
                && usesGitHubCopilot;
            settingsCopilotAzureMcpRow!.IsVisible = capabilities.SupportsMcp
                && usesGitHubCopilot;
            settingsAzureOpenAIEndpoint!.Text = appearanceSettings.AzureOpenAIEndpoint;
            settingsAzureOpenAIDeployment!.Text = appearanceSettings.AzureOpenAIDeployment;
            UpdateAzureOpenAIAuthenticationControls();
            settingsAzureOpenAIApiKeyEnvironmentVariable!.Text =
                appearanceSettings.AzureOpenAIApiKeyEnvironmentVariable;
            settingsOpenAIEndpoint!.Text = appearanceSettings.OpenAIEndpoint;
            settingsOpenAIModel!.Text = appearanceSettings.OpenAIModel;
            settingsOpenAIApiKeyEnvironmentVariable!.Text = appearanceSettings.OpenAIApiKeyEnvironmentVariable;

            if (settingsCopilotDefaultModel is not null)
            {
                KustoCopilotModel? selectedModel = viewModel.Copilot.Models.FirstOrDefault(model => string.Equals(
                    model.Id,
                    appearanceSettings.CopilotDefaultModel.Id,
                    StringComparison.Ordinal));
                suppressSettingsCopilotDefaultModelChange = true;

                try
                {
                    settingsCopilotDefaultModel.SelectedItem = selectedModel;
                }
                finally
                {
                    suppressSettingsCopilotDefaultModelChange = false;
                }
            }

            settingsCopilotShareTabContentToggle!.IsChecked = appearanceSettings.CopilotShareTabContentByDefault;
            settingsCopilotShareSchemaToggle!.IsChecked = appearanceSettings.CopilotShareSchemaByDefault;
            settingsCopilotShareResultDataToggle!.IsChecked = appearanceSettings.CopilotShareResultDataByDefault;
            settingsCopilotMicrosoftLearnMcpToggle!.IsChecked = appearanceSettings.CopilotEnableMicrosoftLearnMcpByDefault;
            settingsCopilotAzureMcpToggle!.IsChecked = appearanceSettings.CopilotEnableAzureMcpByDefault;
            settingsCopilotAzureMcpToggle.IsEnabled = appearanceSettings.CanEnableAzureMcpByDefault;
        }
    }

    private void ApplyAIProviderSettingsFromControls()
    {
        if (appearanceSettings is not null
            && DataContext is MainWindowViewModel { HostCapabilities.IsAIProviderUserConfigured: true })
        {
            appearanceSettings.AzureOpenAIEndpoint = settingsAzureOpenAIEndpoint?.Text ?? string.Empty;
            appearanceSettings.AzureOpenAIDeployment = settingsAzureOpenAIDeployment?.Text ?? string.Empty;
            appearanceSettings.AzureOpenAIApiKeyEnvironmentVariable =
                settingsAzureOpenAIApiKeyEnvironmentVariable?.Text ?? string.Empty;
            appearanceSettings.OpenAIEndpoint = settingsOpenAIEndpoint?.Text ?? string.Empty;
            appearanceSettings.OpenAIModel = settingsOpenAIModel?.Text ?? string.Empty;
            appearanceSettings.OpenAIApiKeyEnvironmentVariable =
                settingsOpenAIApiKeyEnvironmentVariable?.Text ?? string.Empty;
        }
    }

    private void UpdateAzureOpenAIAuthenticationControls()
    {
        if (appearanceSettings is not null)
        {
            suppressSettingsAzureOpenAIAuthenticationChange = true;
            try
            {
                settingsAzureOpenAIAuthentication!.SelectedIndex =
                    (int)appearanceSettings.AzureOpenAIAuthenticationKind;
            }
            finally
            {
                suppressSettingsAzureOpenAIAuthenticationChange = false;
            }

            settingsAzureOpenAIApiKeyRow!.IsVisible =
                appearanceSettings.AzureOpenAIAuthenticationKind
                == KustoAzureOpenAIAuthenticationKind.ApiKey;
        }
    }

    private void UpdateHighContrastNotice(bool isHighContrast)
    {
        if (highContrastNotice is not null)
        {
            highContrastNotice.IsVisible = isHighContrast;
        }
    }

    private void UpdateThemeControls(ThemePreference themePreference)
    {
        if (systemThemeOption is not null)
        {
            systemThemeOption.IsChecked = themePreference == ThemePreference.System;
        }

        if (lightThemeOption is not null)
        {
            lightThemeOption.IsChecked = themePreference == ThemePreference.Light;
        }

        if (darkThemeOption is not null)
        {
            darkThemeOption.IsChecked = themePreference == ThemePreference.Dark;
        }

        if (settingsSystemThemeOption is not null)
        {
            settingsSystemThemeOption.IsChecked = themePreference == ThemePreference.System;
        }

        if (settingsLightThemeOption is not null)
        {
            settingsLightThemeOption.IsChecked = themePreference == ThemePreference.Light;
        }

        if (settingsDarkThemeOption is not null)
        {
            settingsDarkThemeOption.IsChecked = themePreference == ThemePreference.Dark;
        }
    }

    private void UpdateHighContrastResources()
    {
        bool useHighContrast = appearanceSettings?.IsHighContrast == true;
        bool useDarkColors = ActualThemeVariant == ThemeVariant.Dark;

        foreach ((string resourceKey, string lightColor, string darkColor) in HighContrastBrushSpecifications)
        {
            if (useHighContrast)
            {
                string colorText = useDarkColors ? darkColor : lightColor;
                Resources[resourceKey] = new SolidColorBrush(Color.Parse(colorText));
            }
            else
            {
                Resources.Remove(resourceKey);
            }
        }

        queryEditor?.TextArea.TextView.Redraw();
    }

    private void UpdateResponsiveLayout(double width)
    {
        UpdateHeaderLayout(width);
        UpdateExplorerLayout(width);

        if (copilotPanel is not null)
        {
            bool useOverlay = ShouldOverlayCopilot(width);
            copilotPanel.Width = useOverlay
                ? Math.Min(CopilotPanelWidth, Math.Max(0, width - ActivityRailWidth))
                : CopilotPanelWidth;
            Grid.SetColumn(copilotPanel, useOverlay ? 1 : 2);
            copilotPanel.HorizontalAlignment = useOverlay
                ? Avalonia.Layout.HorizontalAlignment.Right
                : Avalonia.Layout.HorizontalAlignment.Stretch;
            copilotPanel.ZIndex = useOverlay ? 20 : 0;
        }

        UpdatePertinentValuesLayout(width);
    }

    private void UpdateExplorerLayout(double width)
    {
        if (navigationSplitView is null)
        {
            return;
        }

        bool useNarrowLayout = width < CompactLayoutBreakpoint;
        if (isNarrowLayout != useNarrowLayout)
        {
            isNarrowLayout = useNarrowLayout;
            navigationSplitView.DisplayMode = useNarrowLayout
                ? SplitViewDisplayMode.Overlay
                : SplitViewDisplayMode.Inline;
            navigationSplitView.IsPaneOpen = explorerPaneOpenPreference ?? !useNarrowLayout;
            Classes.Set("explorerOpen", navigationSplitView.IsPaneOpen);
        }

        navigationSplitView.OpenPaneLength = useNarrowLayout
            ? Math.Min(explorerPaneWidth, Math.Max(0, width - ActivityRailWidth))
            : explorerPaneWidth;
        if (explorerResizeHandle is not null)
        {
            explorerResizeHandle.IsVisible = !useNarrowLayout;
        }
    }

    private void OnExplorerResizePointerPressed(
        object? sender,
        PointerPressedEventArgs eventArguments)
    {
        if (isNarrowLayout
            || navigationSplitView is null
            || sender is not Control control
            || eventArguments.GetCurrentPoint(control).Properties.PointerUpdateKind
                != PointerUpdateKind.LeftButtonPressed)
        {
            return;
        }

        explorerResizePointer = eventArguments.Pointer;
        explorerResizeStartPointerX = eventArguments.GetPosition(this).X;
        explorerResizeStartWidth = navigationSplitView.OpenPaneLength;
        eventArguments.Pointer.Capture(control);
        eventArguments.Handled = true;
    }

    private void OnExplorerResizePointerMoved(object? sender, PointerEventArgs eventArguments)
    {
        if (eventArguments.Pointer != explorerResizePointer || navigationSplitView is null)
        {
            return;
        }

        double requestedWidth = explorerResizeStartWidth
            + eventArguments.GetPosition(this).X
            - explorerResizeStartPointerX;
        double dockedCopilotWidth = copilotPanel?.IsVisible == true
            && Grid.GetColumn(copilotPanel) == 2
                ? CopilotPanelWidth
                : 0;
        double availableWidth = Math.Max(
            ExplorerMinimumWidth,
            Bounds.Width - ActivityRailWidth - MinimumQueryWorkspaceWidth - dockedCopilotWidth);
        explorerPaneWidth = Math.Clamp(
            requestedWidth,
            ExplorerMinimumWidth,
            Math.Min(ExplorerMaximumWidth, availableWidth));
        navigationSplitView.OpenPaneLength = explorerPaneWidth;
        eventArguments.Handled = true;
    }

    private void OnExplorerResizePointerReleased(object? sender, PointerReleasedEventArgs eventArguments)
    {
        if (eventArguments.Pointer == explorerResizePointer)
        {
            EndExplorerResize();
            eventArguments.Handled = true;
        }
    }

    private void OnExplorerResizePointerCaptureLost(
        object? sender,
        PointerCaptureLostEventArgs eventArguments)
    {
        EndExplorerResize();
    }

    private void EndExplorerResize()
    {
        IPointer? pointer = explorerResizePointer;
        explorerResizePointer = null;
        pointer?.Capture(null);
    }

    private void UpdateHeaderLayout(double width)
    {
        bool useMobileLayout = width < MobileLayoutBreakpoint;
        if (headerBrand is not null)
        {
            headerBrand.IsVisible = !useMobileLayout;
        }

        if (headerDivider is not null)
        {
            headerDivider.IsVisible = !useMobileLayout;
        }

        tabSearchView?.SetViewportWidth(width, useMobileLayout);
    }

    private void UpdatePertinentValuesLayout(double width)
    {
        if (pertinentValuesSplitView is not null)
        {
            SplitViewDisplayMode displayMode = width < CompactLayoutBreakpoint
                ? SplitViewDisplayMode.Overlay
                : SplitViewDisplayMode.Inline;
            if (pertinentValuesSplitView.DisplayMode != displayMode)
            {
                pertinentValuesSplitView.DisplayMode = displayMode;
                pertinentValuesSplitView.IsPaneOpen = displayMode == SplitViewDisplayMode.Inline;
            }
        }
    }
}
