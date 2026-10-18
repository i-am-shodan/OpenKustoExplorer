using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using AvaloniaEdit;
using OpenKustoExplorer.Application.Automations;
using OpenKustoExplorer.Application.Documents;
using OpenKustoExplorer.Application.Execution;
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
            host.Editor.Focus();
            host.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            host.Window.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
            Task execution = Assert.IsAssignableFrom<Task>(host.ViewModel.RunQueryCommand.ExecutionTask);
            await execution.WaitAsync(TimeSpan.FromSeconds(5));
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
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(host.ViewModel.IsRunningQuery);
            Task execution = Assert.IsAssignableFrom<Task>(host.ViewModel.RunQueryCommand.ExecutionTask);

            host.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            host.Window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await execution.WaitAsync(TimeSpan.FromSeconds(5));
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

    private async Task RunRenderedAsync(Func<Task> action)
    {
        await renderedSession.Session.Dispatch(action, CancellationToken.None);
    }

    private sealed class RenderedWorkbench : IDisposable
    {
        private readonly AppearanceSettings appearance = AppearanceSettings.CreateTransient();

        internal RenderedWorkbench(MainWindowViewModel viewModel)
        {
            ViewModel = viewModel;
            appearance.Initialize(global::Avalonia.Application.Current!);
            View = new WorkbenchView(viewModel, appearance, new EmptyIdentityService(), new EmptyNotificationDispatcher());
            Window = new Window { Content = View, Width = 1440, Height = 1000 };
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
