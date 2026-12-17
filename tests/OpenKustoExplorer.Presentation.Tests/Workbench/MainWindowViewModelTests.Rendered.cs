using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using OpenKustoExplorer.Application.Automations;
using OpenKustoExplorer.Application.Documents;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Desktop;
using OpenKustoExplorer.Desktop.Appearance;
using OpenKustoExplorer.Presentation.Tests.Desktop;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Workbench;

/// <summary>
/// Exercises the production workbench visual tree with the existing deterministic presentation fixtures.
/// </summary>
[Collection("Rendered workbench")]
public sealed partial class MainWindowViewModelTests
{
    private static readonly string[] RenderedAutomationControlNames =
        ["NewQueryButton", "QueryEditor", "SchemaSearch", "RunOptionsButton"];

    private readonly WorkbenchTestSession renderedSession;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindowViewModelTests"/> class.
    /// </summary>
    /// <param name="renderedSession">The collection-owned UI session.</param>
    public MainWindowViewModelTests(WorkbenchTestSession renderedSession)
    {
        this.renderedSession = renderedSession;
    }

    /// <summary>
    /// Verifies a real keyboard run action reaches the service and populates bound result controls.
    /// </summary>
    /// <returns>A task that completes after result binding.</returns>
    [Fact]
    public Task RenderedRunCommandPopulatesResultControl()
    {
        return RunRenderedAsync(async () =>
        {
            StubKustoQueryService query = new()
            {
                Result = new KustoQueryResult(
                    [new KustoResultTable("Result", [new KustoResultColumn("Value", "long")], [new KustoResultRow(["42"])])],
                    TimeSpan.FromMilliseconds(1)),
            };
            using RenderedWorkbench host = new(CreateViewModel(queryService: query));
            ClickRenderedControl(host, host.View.FindControl<ToggleButton>("DocumentTabsToggleButton")!);
            ClickRenderedControl(host, host.View.FindControl<ToggleButton>("QueryToolbarToggleButton")!);
            host.Editor.Focus();
            host.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            host.Window.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            Task execution = Assert.IsAssignableFrom<Task>(host.ViewModel.RunQueryCommand.ExecutionTask);
            await execution.WaitAsync(TimeSpan.FromSeconds(60));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, query.ExecuteCount);
            Assert.Equal("42", Assert.Single(host.ViewModel.ResultRows).Cells[0].Text);
            ListBox results = Assert.IsAssignableFrom<ListBox>(host.View.FindControl<ListBox>("ResultsList"));
            Assert.Single(results.Items);
            Assert.True(results.Bounds.Height > 0);
            Assert.False(host.ViewModel.IsRunningQuery);
        });
    }

    /// <summary>
    /// Verifies the real cancel shortcut cancels pending transport work and restores command state.
    /// </summary>
    /// <returns>A task that completes after cancellation.</returns>
    [Fact]
    public Task RenderedCancelSignalsPendingRequest()
    {
        return RunRenderedAsync(async () =>
        {
            CancellationToken receivedToken = default;
            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<KustoQueryResult> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            StubKustoQueryService query = new()
            {
                Handler = (_, cancellationToken) =>
                {
                    receivedToken = cancellationToken;
                    started.SetResult();
                    return pending.Task.WaitAsync(cancellationToken);
                },
            };
            using RenderedWorkbench host = new(CreateViewModel(queryService: query));
            host.Editor.Focus();
            host.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            host.Window.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(host.ViewModel.IsRunningQuery);
            Task execution = Assert.IsAssignableFrom<Task>(host.ViewModel.RunQueryCommand.ExecutionTask);

            host.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.Window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await execution.WaitAsync(TimeSpan.FromSeconds(60));
            Dispatcher.UIThread.RunJobs();

            Assert.True(receivedToken.IsCancellationRequested);
            Assert.False(host.ViewModel.IsRunningQuery);
            Assert.True(host.ViewModel.RunQueryCommand.CanExecute(null));
            Assert.False(host.ViewModel.CancelQueryCommand.CanExecute(null));
        });
    }

    /// <summary>
    /// Verifies restored selection and tab changes synchronize the real editor with the saved documents.
    /// </summary>
    /// <returns>A task that completes after tab selection.</returns>
    [Fact]
    public Task RenderedRestoredTabsSynchronizeEditor()
    {
        return RunRenderedAsync(() =>
        {
            Guid firstId = Guid.NewGuid();
            Guid secondId = Guid.NewGuid();
            StubKustoDocumentStore documents = new()
            {
                Workspace = new KustoDocumentWorkspace(
                    [
                        new KustoDocument(firstId, "First", "print Value=1", 0, null, null),
                        new KustoDocument(secondId, "Second", "print Value=2", 0, null, null),
                    ],
                    secondId),
            };
            using RenderedWorkbench host = new(CreateViewModel(documentStore: documents));
            TabStrip tabs = Assert.IsAssignableFrom<TabStrip>(host.View.FindControl<TabStrip>("DocumentTabs"));
            Assert.Equal(2, tabs.Items.Count);
            Assert.Equal(secondId, Assert.IsType<KustoDocumentViewModel>(tabs.SelectedItem).Id);
            Assert.Equal("print Value=2", host.Editor.Text);

            tabs.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(firstId, host.ViewModel.SelectedDocument!.Id);
            Assert.Equal("print Value=1", host.Editor.Text);
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// Verifies key controls expose runtime automation names and keyboard focus can leave a toolbar button.
    /// </summary>
    /// <returns>A task that completes after focus navigation.</returns>
    [Fact]
    public Task RenderedControlsExposeNamesAndKeyboardNavigation()
    {
        return RunRenderedAsync(() =>
        {
            using RenderedWorkbench host = new(CreateViewModel());
            foreach (string name in RenderedAutomationControlNames)
            {
                Control control = Assert.IsAssignableFrom<Control>(host.View.FindControl<Control>(name));
                AutomationPeer peer = Assert.IsAssignableFrom<AutomationPeer>(ControlAutomationPeer.CreatePeerForElement(control));
                Assert.False(string.IsNullOrWhiteSpace(peer.GetName()), $"Missing runtime automation name: {name}");
            }

            Button newQuery = Assert.IsAssignableFrom<Button>(host.View.FindControl<Button>("NewQueryButton"));
            Assert.True(newQuery.Focus());
            Assert.Same(newQuery, host.Window.FocusManager.GetFocusedElement());
            host.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");
            host.Window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, "\t");

            Assert.NotNull(host.Window.FocusManager.GetFocusedElement());
            Assert.NotSame(newQuery, host.Window.FocusManager.GetFocusedElement());
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// Verifies each top row can reclaim space independently without losing the active query.
    /// </summary>
    /// <param name="width">The workbench viewport width.</param>
    /// <param name="height">The workbench viewport height.</param>
    /// <returns>A task that completes after collapsing and restoring both rows.</returns>
    [Theory]
    [InlineData(1440, 1000)]
    [InlineData(1024, 768)]
    [InlineData(768, 1024)]
    [InlineData(390, 844)]
    public Task RenderedTopRowsCollapseIndependentlyAndReclaimSpace(double width, double height)
    {
        return RunRenderedAsync(() =>
        {
            KustoDocument[] documents = [
                .. Enumerable.Range(1, 12).Select(index =>
                new KustoDocument(Guid.NewGuid(), $"Investigation query {index}", $"print Value={index}", 0, null, null)),
            ];
            StubKustoDocumentStore store = new() { Workspace = new KustoDocumentWorkspace(documents, documents[0].Id) };
            using RenderedWorkbench host = new(CreateViewModel(documentStore: store), width, height);
            Border tabs = host.View.FindControl<Border>("DocumentTabsBar")!;
            Border toolbar = host.View.FindControl<Border>("QueryToolbar")!;
            ToggleButton tabsToggle = host.View.FindControl<ToggleButton>("DocumentTabsToggleButton")!;
            ToggleButton toolbarToggle = host.View.FindControl<ToggleButton>("QueryToolbarToggleButton")!;
            Guid? selectedId = host.ViewModel.SelectedDocument?.Id;
            string query = host.Editor.Text;
            double tabsHeight = tabs.Bounds.Height;
            double toolbarHeight = toolbar.Bounds.Height;
            double editorHeight = host.Editor.Bounds.Height;
            double editorTop = Assert.IsType<Point>(host.Editor.TranslatePoint(default, host.View)).Y;
            Assert.True(tabsHeight > 0);
            Assert.True(toolbarHeight > 0);

            ClickRenderedControl(host, tabsToggle);

            Assert.False(tabs.IsVisible);
            Assert.True(toolbar.IsVisible);
            Assert.InRange(
                editorTop - Assert.IsType<Point>(host.Editor.TranslatePoint(default, host.View)).Y,
                tabsHeight - 1,
                tabsHeight + 1);
            Assert.True(host.Editor.Bounds.Height > editorHeight);

            ClickRenderedControl(host, toolbarToggle);

            Assert.False(tabs.IsVisible);
            Assert.False(toolbar.IsVisible);
            Assert.True(tabsToggle.IsEffectivelyVisible);
            Assert.True(toolbarToggle.IsEffectivelyVisible);
            Assert.InRange(
                editorTop - Assert.IsType<Point>(host.Editor.TranslatePoint(default, host.View)).Y,
                tabsHeight + toolbarHeight - 1,
                tabsHeight + toolbarHeight + 1);
            Assert.True(host.Editor.Bounds.Height > editorHeight);

            host.Editor.Focus();
            host.Window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
            host.Window.KeyRelease(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
            Assert.Same(host.View.FindControl<Button>("ConnectionsButton"), host.Window.FocusManager.GetFocusedElement());

            ClickRenderedControl(host, tabsToggle);
            Assert.True(tabs.IsVisible);
            Assert.False(toolbar.IsVisible);
            ClickRenderedControl(host, toolbarToggle);
            Assert.True(toolbar.IsVisible);
            Assert.Equal(selectedId, host.ViewModel.SelectedDocument?.Id);
            Assert.Equal(query, host.Editor.Text);
            Assert.Equal(documents.Length, host.ViewModel.Documents.Count);
            Assert.InRange(host.Editor.Bounds.Height, editorHeight - 1, editorHeight + 1);
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// Verifies Explorer can be collapsed from its header and restored after crossing responsive breakpoints.
    /// </summary>
    /// <param name="width">The initial workbench width.</param>
    /// <returns>A task that completes after restoring the Explorer pane.</returns>
    [Theory]
    [InlineData(1440)]
    [InlineData(1024)]
    public Task RenderedExplorerCollapseChoiceSurvivesViewportChanges(double width)
    {
        return RunRenderedAsync(() =>
        {
            using RenderedWorkbench host = new(CreateViewModel(), width);
            SplitView explorer = host.View.FindControl<SplitView>("NavigationSplitView")!;
            Button connections = host.View.FindControl<Button>("ConnectionsButton")!;
            Button collapse = host.View.FindControl<Button>("ExplorerCollapseButton")!;
            if (!explorer.IsPaneOpen)
            {
                ClickRenderedControl(host, connections);
            }

            double paneWidth = explorer.OpenPaneLength;
            double editorWidth = host.Editor.Bounds.Width;
            ClickRenderedControl(host, collapse);

            Assert.False(explorer.IsPaneOpen);
            Assert.Same(connections, host.Window.FocusManager.GetFocusedElement());
            if (width >= 1080)
            {
                Assert.True(host.Editor.Bounds.Width >= editorWidth + paneWidth - 1);
            }

            double otherWidth = width >= 1080 ? 768 : 1440;
            foreach (double viewportWidth in new[] { otherWidth, width })
            {
                host.Window.Width = viewportWidth;
                Dispatcher.UIThread.RunJobs();
                Assert.False(explorer.IsPaneOpen);
            }

            ClickRenderedControl(host, connections);
            Assert.True(explorer.IsPaneOpen);
            Assert.Equal(paneWidth, explorer.OpenPaneLength);
            foreach (double viewportWidth in new[] { otherWidth, width })
            {
                host.Window.Width = viewportWidth;
                Dispatcher.UIThread.RunJobs();
                Assert.True(explorer.IsPaneOpen);
            }

            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// Verifies a shard action chosen from the Run menu leaves the dialog immediately clickable and shows the combined rows.
    /// </summary>
    /// <returns>A task that completes after the shard run renders its result.</returns>
    [Fact]
    public Task RenderedShardMenuDialogAcceptsFirstClickAndShowsCombinedRows()
    {
        return RunRenderedAsync(async () =>
        {
            const int RowCount = 120;
            StubKustoShardedQueryService shardedQueryService = new()
            {
                Result = new KustoShardedQueryResult(
                    2,
                    RowCount,
                    new KustoQueryResult(
                        [
                            new KustoResultTable(
                            "PrimaryResult",
                            [new KustoResultColumn("Index", "long")],
                            [.. Enumerable.Range(0, RowCount).Select(index => new KustoResultRow([index.ToString(System.Globalization.CultureInfo.InvariantCulture)]))]),
                        ],
                        TimeSpan.FromMilliseconds(12))),
            };
            MainWindowViewModel viewModel = CreateViewModel(
                connectionStore: new StubKustoConnectionStore
                {
                    Catalog = new OpenKustoExplorer.Application.Connections.KustoConnectionCatalog(
                        [CreateConnection("https://adx.contoso.com", "Contoso", folderName: null)]),
                },
                languageService: new StubKustoLanguageService
                {
                    DeclaredParameters = [new KustoDeclaredQueryParameter("region", "string")],
                },
                shardedQueryService: shardedQueryService,
                localWorkspaceService: new StubKustoLocalWorkspaceService());
            using RenderedWorkbench host = new(viewModel);
            await viewModel.SelectDatabaseCommand.ExecuteAsync(
                Assert.Single(viewModel.Clusters.Single(cluster => cluster.IsRemote).Databases));
            SplitButton run = host.View.FindControl<SplitButton>("RunOptionsButton")!;
            Button arrow = Assert.Single(run.GetVisualDescendants().OfType<Button>(), button => button.Name == "PART_SecondaryButton");
            arrow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(run.Flyout!.IsOpen);
            Button shardAndImport = Assert.IsType<Button>(Assert.IsAssignableFrom<Control>(((Flyout)run.Flyout).Content)
                .GetLogicalDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Run query in shards and import"));

            shardAndImport.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // The dialog opens only after the click finishes so the menu popup is not torn down mid-click.
            Assert.False(viewModel.IsShardQueryOpen);
            Dispatcher.UIThread.RunJobs();
            Assert.False(run.Flyout.IsOpen);
            Assert.True(viewModel.IsShardQueryOpen);
            Assert.Single(viewModel.ShardConfiguration.ValueDimensions).ValuesText = "'west'\n'east'";
            Dispatcher.UIThread.RunJobs();
            Button runShards = Assert.Single(
                host.View.GetVisualDescendants().OfType<Button>(),
                button => button.IsEffectivelyVisible && button.Command == viewModel.RunShardedQueryCommand);
            ClickRenderedControl(host, runShards);
            await Assert.IsAssignableFrom<Task>(viewModel.RunShardedQueryCommand.ExecutionTask).WaitAsync(TimeSpan.FromSeconds(60));
            Dispatcher.UIThread.RunJobs();

            Assert.NotNull(shardedQueryService.Request);
            Assert.False(viewModel.IsShardQueryOpen);
            ListBox results = host.View.FindControl<ListBox>("ResultsList")!;
            Assert.True(results.IsEffectivelyVisible);
            Assert.Equal(50, results.ItemCount);
            Assert.Equal(RowCount, viewModel.ResultViewRowCount);
        });
    }

    /// <summary>
    /// Verifies the automatic time-shard confirmation accepts a single click on its primary action.
    /// </summary>
    /// <param name="width">The workbench viewport width.</param>
    /// <returns>A task that completes after the query update is applied.</returns>
    [Theory]
    [InlineData(1440)]
    [InlineData(1024)]
    public Task RenderedShardRewriteConfirmationAcceptsFirstClick(double width)
    {
        return RunRenderedAsync(async () =>
        {
            MainWindowViewModel viewModel = CreateViewModel(
                connectionStore: new StubKustoConnectionStore
                {
                    Catalog = new OpenKustoExplorer.Application.Connections.KustoConnectionCatalog(
                        [CreateConnection("https://adx.contoso.com", "Contoso", folderName: null)]),
                },
                languageService: new OpenKustoExplorer.Kusto.Language.KustoLanguageService(),
                shardedQueryService: new StubKustoShardedQueryService
                {
                    Result = new KustoShardedQueryResult(
                        3,
                        120,
                        new KustoQueryResult(
                            [
                                new KustoResultTable(
                                "PrimaryResult",
                                [new KustoResultColumn("Protocol", "string")],
                                [.. Enumerable.Range(0, 120).Select(index => new KustoResultRow([$"P{index}"]))]),
                            ],
                            TimeSpan.FromMilliseconds(12))),
                },
                localWorkspaceService: new StubKustoLocalWorkspaceService());
            using RenderedWorkbench host = new(viewModel, width);
            viewModel.IsCopilotPanelOpen = true;
            await viewModel.SelectDatabaseCommand.ExecuteAsync(
                Assert.Single(viewModel.Clusters.Single(cluster => cluster.IsRemote).Databases));
            viewModel.QueryText = "RawLogs\n| where FirstConnection >= ago(3d)\n| summarize by Protocol";
            SplitView explorer = host.View.FindControl<SplitView>("NavigationSplitView")!;
            if (!explorer.IsPaneOpen)
            {
                ClickRenderedControl(host, host.View.FindControl<Button>("ConnectionsButton")!);
            }

            Assert.True(explorer.IsPaneOpen);
            Dispatcher.UIThread.RunJobs();
            SplitButton run = host.View.FindControl<SplitButton>("RunOptionsButton")!;
            ClickRenderedControl(host, Assert.Single(run.GetVisualDescendants().OfType<Button>(), button => button.Name == "PART_SecondaryButton"));
            Assert.True(run.Flyout!.IsOpen);
            Button shard = Assert.IsAssignableFrom<Control>(((Flyout)run.Flyout).Content)
                .GetLogicalDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Run query in shards");
            ClickPopupControl(shard);
            Assert.True(viewModel.HasPendingShardQueryRewrite);

            Button update = Assert.Single(
                host.View.GetVisualDescendants().OfType<Button>(),
                button => button.IsEffectivelyVisible && button.Command == viewModel.ApplyShardQueryRewriteCommand);
            ClickRenderedControl(host, update);

            Assert.False(run.Flyout.IsOpen);
            Assert.False(viewModel.HasPendingShardQueryRewrite);
            Assert.True(viewModel.HasShardQueryConfiguration);

            viewModel.ShardConfiguration.PersistToLocalhost = true;
            viewModel.ShardConfiguration.IntervalHours = 24;
            Dispatcher.UIThread.RunJobs();
            Button runShards = Assert.Single(
                host.View.GetVisualDescendants().OfType<Button>(),
                button => button.IsEffectivelyVisible && button.Command == viewModel.RunShardedQueryCommand);
            ClickRenderedControl(host, runShards);
            await Assert.IsAssignableFrom<Task>(viewModel.RunShardedQueryCommand.ExecutionTask).WaitAsync(TimeSpan.FromSeconds(60));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(string.Empty, viewModel.ShardQueryErrorText);
            Assert.False(viewModel.IsShardQueryOpen);
            ListBox results = host.View.FindControl<ListBox>("ResultsList")!;
            Assert.True(results.IsEffectivelyVisible, viewModel.StatusText);
            Assert.Equal(50, results.ItemCount);
        });
    }

    private static void ClickPopupControl(Control control)
    {
        TopLevel popupRoot = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(control));
        Point point = Assert.IsType<Point>(control.TranslatePoint(
            new Point(control.Bounds.Width / 2, control.Bounds.Height / 2),
            popupRoot));
        popupRoot.MouseDown(point, MouseButton.Left);
        popupRoot.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void ClickRenderedControl(RenderedWorkbench host, Control control)
    {
        Assert.True(control.IsEffectivelyVisible);
        Point point = Assert.IsType<Point>(control.TranslatePoint(
            new Point(control.Bounds.Width / 2, control.Bounds.Height / 2),
            host.Window));
        host.Window.MouseDown(point, MouseButton.Left);
        host.Window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private async Task RunRenderedAsync(Func<Task> action)
    {
        await renderedSession.Session.Dispatch(action, CancellationToken.None);
    }

    private sealed class RenderedWorkbench : IDisposable
    {
        private readonly AppearanceSettings appearance = AppearanceSettings.CreateTransient();

        internal RenderedWorkbench(MainWindowViewModel viewModel, double width = 1440, double height = 1000)
        {
            ViewModel = viewModel;
            appearance.Initialize(global::Avalonia.Application.Current!);
            View = new WorkbenchView(viewModel, appearance, new EmptyIdentityService(), new EmptyNotificationDispatcher());
            Window = new Window { Content = View, Width = width, Height = height };
            Window.Show();
            Dispatcher.UIThread.RunJobs();
            Editor = View.FindControl<TextEditor>("QueryEditor")!;
        }

        internal MainWindowViewModel ViewModel { get; }

        internal WorkbenchView View { get; }

        internal Window Window { get; }

        internal TextEditor Editor { get; }

        public void Dispose()
        {
            Window.Close();
            View.Dispose();
            appearance.Dispose();
        }
    }

    private sealed class EmptyIdentityService : IKustoIdentityService
    {
        public event EventHandler? SignedInUsersChanged
        {
            add { _ = value; }
            remove { _ = value; }
        }

        public Task<IReadOnlyList<KustoSignedInUser>> GetSignedInUsersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<KustoSignedInUser>>([]);

        public Task SignOutAsync(string accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class EmptyNotificationDispatcher : IWorkbenchAutomationNotificationDispatcher
    {
        public Task DispatchAsync(KustoAutomationNotification notification, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
