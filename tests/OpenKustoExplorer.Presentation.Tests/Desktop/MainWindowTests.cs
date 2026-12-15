using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Microsoft.Extensions.DependencyInjection;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Documents;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Desktop;
using OpenKustoExplorer.Desktop.Appearance;
using OpenKustoExplorer.Desktop.Controls;
using OpenKustoExplorer.Desktop.Editor;
using OpenKustoExplorer.Presentation.Tests.Workbench;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Desktop;

/// <summary>
/// Verifies desktop workbench interactions.
/// </summary>
/// <param name="renderedSession">The collection-owned headless rendering session.</param>
[Collection("Rendered workbench")]
public sealed class MainWindowTests(WorkbenchTestSession renderedSession)
{
    private static readonly string[] ChartSurfaceNames = ["VisualizationSurface", "AutomationVisualizationSurface"];

    /// <summary>Verifies menu-copy payloads contain the entire caret query without selecting or executing it.</summary>
    /// <returns>A task that completes after the production editor controller creates clipboard payloads.</returns>
    [Fact]
    public async Task CopyQueryIncludesWholeBlockWithoutSelectionOrExecution()
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                const string Query = "RawLogs\n| where Protocol == \"HTTP\"\n| where Alerts contains \"Forti\"\n| take 10\n| project FirstConnection, IPAddress, Alerts";
                const string OtherQuery = "print NotTheSelectedQuery = 42";
                string path = Path.Combine(Path.GetTempPath(), "OKE-Copy-" + Guid.NewGuid().ToString("N"), "settings.json");
                try
                {
                    using MainWindowViewModel model = MainWindowViewModelTests.CreateShardDialogViewModel();
                    model.QueryText = OtherQuery + "\n\n" + Query;
                    model.CaretPosition = model.QueryText.IndexOf("Protocol", StringComparison.Ordinal);
                    using AppearanceSettings appearance = new(path);
                    TextEditor editor = new();
                    using KustoEditorController controller = new(editor, model, appearance);
                    editor.CaretOffset = model.QueryText.IndexOf("Protocol", StringComparison.Ordinal);
                    Assert.Equal(0, editor.SelectionLength);

                    KustoRichClipboardContent noSelection = Assert.IsType<KustoRichClipboardContent>(controller.CreateQueryClipboardContent());

                    Assert.Contains(Query, noSelection.PlainText, StringComparison.Ordinal);
                    Assert.DoesNotContain(OtherQuery, noSelection.PlainText, StringComparison.Ordinal);
                    Assert.Contains("Execute: [Web]", noSelection.PlainText, StringComparison.Ordinal);
                    Assert.Contains("<code class=\"language-kusto\">", noSelection.Html, StringComparison.Ordinal);
                    editor.Select(editor.Text.IndexOf("Protocol", StringComparison.Ordinal), "Protocol".Length);
                    KustoRichClipboardContent partialSelection = Assert.IsType<KustoRichClipboardContent>(controller.CreateQueryClipboardContent());
                    Assert.Equal(noSelection.PlainText, partialSelection.PlainText);
                    Assert.Equal(OtherQuery + "\n\n" + Query, model.QueryText);
                    Assert.False(model.HasResultTable);
                }
                finally
                {
                    string? directory = Path.GetDirectoryName(path);
                    if (directory is not null && Directory.Exists(directory))
                    {
                        Directory.Delete(directory, recursive: true);
                    }
                }
            },
            CancellationToken.None);
    }

    /// <summary>Verifies time fields remain keyboard-editable after automatically parameterizing a query.</summary>
    /// <returns>A task that completes after editing the actual production dialog controls.</returns>
    [Fact]
    public async Task ShardDialogAllowsEditingTimeRangeAfterAutomaticRewrite()
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                using MainWindowViewModel model = MainWindowViewModelTests.CreateShardDialogViewModel();
                using WorkbenchView view = new() { DataContext = model };
                Window window = new() { Content = view, Width = 1100, Height = 900 };
                try
                {
                    window.Show();
                    Assert.True(view.InvokeShardFixture("shard-open") == true);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(model.HasPendingShardQueryRewrite);

                    Assert.True(view.InvokeShardFixture("shard-update") == true);
                    Dispatcher.UIThread.RunJobs();

                    TextBox start = Assert.Single(view.GetVisualDescendants().OfType<TextBox>(), control => AutomationProperties.GetName(control) == "Start UTC");
                    TextBox end = Assert.Single(view.GetVisualDescendants().OfType<TextBox>(), control => AutomationProperties.GetName(control) == "End UTC (exclusive)");
                    NumericUpDown interval = Assert.Single(view.GetVisualDescendants().OfType<NumericUpDown>(), control => AutomationProperties.GetName(control) == "Interval hours");
                    Assert.True(start.IsEffectivelyVisible && start.IsEnabled && !start.IsReadOnly);
                    Assert.True(end.IsEffectivelyVisible && end.IsEnabled && !end.IsReadOnly);
                    Assert.True(interval.IsEffectivelyVisible && interval.IsEnabled);
                    Assert.Equal(model.ShardConfiguration.StartUtcText, start.Text);
                    Assert.Equal(model.ShardConfiguration.EndUtcText, end.Text);
                    Assert.DoesNotContain(view.GetVisualDescendants().OfType<CheckBox>(), control => AutomationProperties.GetName(control) == "Use time shard dimension");
                    Assert.DoesNotContain(view.GetVisualDescendants().OfType<Expander>(), control => control.IsEffectivelyVisible && control.Header?.ToString() == "Value parameter shards");

                    Assert.True(view.InvokeShardFixture("shard-start") == true);
                    start.SelectAll();
                    window.KeyTextInput("2026-10-20T00:00:00Z");
                    Assert.True(view.InvokeShardFixture("shard-end") == true);
                    end.SelectAll();
                    window.KeyTextInput("2026-10-20T06:00:00Z");
                    Assert.True(view.InvokeShardFixture("shard-size") == true);
                    interval.Value = 2;
                    Dispatcher.UIThread.RunJobs();

                    Assert.Equal("2026-10-20T00:00:00Z", model.ShardConfiguration.StartUtcText);
                    Assert.Equal("2026-10-20T06:00:00Z", model.ShardConfiguration.EndUtcText);
                    Assert.Equal(2, model.ShardConfiguration.IntervalHours);
                    Assert.Equal("3 requests", model.ShardConfiguration.PreviewText);
                    Assert.True(view.InvokeShardFixture("shard-edited") == true);
                    Assert.True(model.RunShardedQueryCommand.CanExecute(null));

                    model.ShardConfiguration.IntervalHours = 3;
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(3m, interval.Value);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>Verifies actual Desktop composition owns the Agent services without creating live adapters or reading personal stores.</summary>
    /// <returns>A task that completes after registration validation and async container cleanup.</returns>
    [Fact]
    public async Task DesktopCompositionRegistersHostOwnedAgentLifetimes()
    {
        ServiceCollection services = Program.CreateServices();
        foreach (Type serviceType in new[] { typeof(IKustoAgentService), typeof(IKustoAgentExtensionService), typeof(IKustoAgentHistory), typeof(Func<Guid, CancellationToken, Task<IKustoAgentGraphWorkspace>>), typeof(MainWindowViewModel) })
        {
            ServiceDescriptor descriptor = Assert.Single(services, candidate => candidate.ServiceType == serviceType);
            Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);
        }

        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        Assert.Same(TimeProvider.System, provider.GetRequiredService<TimeProvider>());
        Assert.True(provider.GetRequiredService<WorkbenchHostCapabilities>().SupportsMcp);
    }

    /// <summary>Verifies Agent chat keeps its composer and transcript in frame without a setup checklist.</summary>
    /// <param name="width">The narrow or desktop panel width.</param>
    /// <param name="height">The available panel height.</param>
    /// <returns>A task that completes after shared control measurement and keyboard focus.</returns>
    [Theory]
    [InlineData(320, 480)]
    [InlineData(390, 640)]
    [InlineData(700, 720)]
    public async Task AgentConversationKeepsComposerInFrameWithoutSetupLists(int width, int height)
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                using KustoAgentRunViewModel agent = new(null, () => [], _ => Task.FromResult((OpenKustoExplorer.Application.Assistance.KustoAIProviderKind.OpenAI, "synthetic")), (_, _) => Task.CompletedTask);
                agent.Messages.Add(new KustoAgentChatMessageViewModel("You", "Investigate this activity."));
                agent.Messages.Add(new KustoAgentChatMessageViewModel("Investigator", "I will inspect the event schema, then propose a bounded query."));
                agent.Messages.Add(new KustoAgentChatMessageViewModel("Tool", "investigate\nGoal: Inspect failed sign-ins.\nClusters: cluster.kusto.windows.net"));
                KustoAgentRunView view = new() { DataContext = agent };
                Window window = new() { Content = view, Width = width, Height = height };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    TextBox composer = Assert.IsType<TextBox>(view.FindControl<TextBox>("AgentComposer"));
                    Assert.True(composer.IsEnabled);
                    Assert.True(composer.Focus());
                    Expander settings = Assert.IsType<Expander>(view.FindControl<Expander>("AgentSettingsPanel"));
                    Assert.False(settings.IsExpanded);
                    Assert.Contains("workspace data", Assert.IsType<TextBlock>(view.FindControl<TextBlock>("AgentAccessNotice")).Text, StringComparison.Ordinal);
                    Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), button => button.Flyout is not null);
                    Point position = Assert.IsType<Point>(composer.TranslatePoint(default, view));
                    Assert.True(position.X >= 0 && position.Y >= 0);
                    Assert.True(position.X + composer.Bounds.Width <= view.Bounds.Width + 1);
                    Assert.True(position.Y + composer.Bounds.Height <= view.Bounds.Height + 1);
                    Assert.Empty(view.GetVisualDescendants().OfType<ListBox>());
                    Assert.DoesNotContain(view.GetVisualDescendants().OfType<Expander>(), control => control.Header?.ToString() == "Operation details");
                    Assert.Single(view.GetVisualDescendants().OfType<TextBox>(), control => control.IsEffectivelyVisible && control.AcceptsReturn && !control.IsReadOnly);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>Verifies the pinned question control supports choice and custom submission at narrow widths.</summary>
    /// <param name="width">The available question-bubble width.</param>
    /// <returns>A task that completes after a real keyboard answer and stable layout.</returns>
    [Theory]
    [InlineData(300)]
    [InlineData(390)]
    [InlineData(700)]
    public async Task AgentQuestionBubbleSupportsChoicesAndCustomKeyboardAnswer(int width)
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                string? answer = null;
                KustoAgentQuestionViewModel question = new("What time span should I use for this investigation?", ["24 hours", "7 days", "30 days"], value => answer = value);
                KustoAgentQuestionView view = new() { DataContext = question };
                Window window = new() { Content = view, Width = width, Height = 280 };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    ListBox options = Assert.IsType<ListBox>(view.FindControl<ListBox>("QuestionOptions"));
                    TextBox custom = Assert.IsType<TextBox>(view.FindControl<TextBox>("CustomQuestionAnswer"));
                    options.SelectedItem = "7 days";
                    Assert.Null(answer);
                    Assert.Equal("7 days", question.SelectedOption);
                    custom.Text = "48 hours";
                    Dispatcher.UIThread.RunJobs();
                    Assert.Null(question.SelectedOption);

                    custom.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

                    Assert.Equal("48 hours", answer);
                    Assert.False(question.IsPending);
                    Assert.True(view.Bounds.Width <= window.Width);
                    Assert.True(view.Bounds.Height <= window.Height);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>Verifies native Markdown rendering preserves formatted content without loading untrusted media.</summary>
    /// <returns>A task that completes after rendering common model response structures.</returns>
    [Fact]
    public async Task AgentMarkdownRendersFormattingCodeAndTablesWithoutRemoteMedia()
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                KustoMarkdownView markdown = new() { Text = "## Findings\n\n**Observed** events and `Count`.\n\n- First result\n- Second result\n\n```kql\nEvents | count\n```\n\n| State | Count |\n| --- | --- |\n| Failed | 3 |\n\n![remote](https://untrusted.example/pixel.png)\n\n[Unsafe](javascript:alert(1))" };
                Window window = new() { Content = markdown, Width = 320, Height = 600 };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    SelectableTextBlock[] text = markdown.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
                    Assert.Contains(text, control => control.FontWeight == Avalonia.Media.FontWeight.SemiBold);
                    Assert.Contains(text, control => control.Text == "Events | count");
                    Assert.Contains(text, control => control.Inlines?.OfType<Avalonia.Controls.Documents.Span>().Any() == true);
                    Assert.Empty(markdown.GetVisualDescendants().OfType<Image>());
                    Assert.Empty(markdown.GetVisualDescendants().OfType<HyperlinkButton>());
                    Assert.True(markdown.Bounds.Width <= 320);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>
    /// Verifies modal opening prefers Cancel and closing restores an available background control.
    /// </summary>
    /// <param name="hideInvoker">Whether the original command disappears while the dialog is open.</param>
    /// <returns>A task that completes after modal focus restoration.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModalFocusUsesSafeActionAndRestoresVisibleControl(bool hideInvoker)
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                Button invoker = new() { Content = "Delete automation" };
                Button fallback = new() { Content = "Back to queries" };
                Button cancel = new() { Content = "Cancel" };
                Button confirm = new() { Content = "Delete automation" };
                Border overlay = new()
                {
                    IsVisible = false,
                    Child = new ResponsiveDialog
                    {
                        MaxWidth = 440,
                        DialogContent = new StackPanel { Children = { cancel, confirm } },
                    },
                };
                Grid root = new()
                {
                    Children =
                    {
                        new StackPanel { Children = { invoker, fallback } },
                        overlay,
                    },
                };
                ModalDialog.SetIsEnabled(overlay, true);
                Window window = new() { Content = root, Width = 640, Height = 480 };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(invoker.Focus(NavigationMethod.Tab));
                    overlay.IsVisible = true;
                    Dispatcher.UIThread.RunJobs();

                    Assert.True(ModalDialog.HasOpenDialog(root));
                    Assert.Same(cancel, window.FocusManager.GetFocusedElement());

                    invoker.IsVisible = !hideInvoker;
                    overlay.IsVisible = false;
                    Dispatcher.UIThread.RunJobs();

                    Assert.False(ModalDialog.HasOpenDialog(root));
                    Assert.Same(hideInvoker ? fallback : invoker, window.FocusManager.GetFocusedElement());
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>
    /// Verifies actual cell focus follows navigation into a previously virtualized result row.
    /// </summary>
    /// <returns>A task that completes after result-row realization and focus.</returns>
    [Fact]
    public async Task KeyboardGridFocusCrossesVirtualizedRows()
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                KustoResultColumn[] columns = [new("Row", "long"), new("Value", "string")];
                KustoResultRowViewModel[] rows = Enumerable.Range(0, 120)
                    .Select(index => new KustoResultRowViewModel(
                        new KustoResultRow([index.ToString(System.Globalization.CultureInfo.InvariantCulture), "value"]),
                        index,
                        columns))
                    .ToArray();
                KustoResultGrid grid = new()
                {
                    ItemsSource = rows,
                    SelectedIndex = 0,
                    ItemTemplate = new FuncDataTemplate<KustoResultRowViewModel>((row, nameScope) =>
                    {
                        KustoResultRowPanel panel = new();
                        if (row is not null)
                        {
                            foreach (KustoResultCellViewModel value in row.Cells)
                            {
                                panel.Children.Add(new KustoResultCell
                                {
                                    DataContext = value,
                                    MinWidth = 150,
                                    MinHeight = 32,
                                    Child = new TextBlock { Text = value.Text },
                                });
                            }
                        }

                        return panel;
                    }),
                };
                Window window = new() { Content = grid, Width = 400, Height = 200 };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    KustoResultCell first = Assert.IsType<KustoResultCell>(grid.ContainerFromIndex(0)?
                        .GetVisualDescendants().OfType<KustoResultCell>().FirstOrDefault());
                    Assert.True(first.Focus(NavigationMethod.Tab));
                    first.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
                    Dispatcher.UIThread.RunJobs();
                    KustoResultCell focused = Assert.IsType<KustoResultCell>(window.FocusManager.GetFocusedElement());
                    Assert.Same(rows[0].Cells[1], focused.DataContext);

                    focused.RaiseEvent(new KeyEventArgs
                    {
                        RoutedEvent = InputElement.KeyDownEvent,
                        Key = Key.End,
                        KeyModifiers = KeyModifiers.Control,
                    });
                    Dispatcher.UIThread.RunJobs();

                    focused = Assert.IsType<KustoResultCell>(window.FocusManager.GetFocusedElement());
                    Assert.Same(rows[^1].Cells[1], focused.DataContext);
                    Assert.Same(rows[^1].Cells[1], grid.CurrentCell);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>
    /// Verifies large dialog content remains reachable within compact and desktop viewports.
    /// </summary>
    /// <param name="width">The viewport width.</param>
    /// <param name="height">The viewport height.</param>
    /// <returns>A task that completes after dialog layout.</returns>
    [Theory]
    [InlineData(320, 240)]
    [InlineData(640, 360)]
    [InlineData(1440, 900)]
    public async Task ResponsiveDialogFitsViewportAndScrollsOverflow(double width, double height)
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                ResponsiveDialog dialog = new()
                {
                    MaxWidth = 680,
                    Padding = new Thickness(20),
                    DialogContent = new Border { Height = 1200 },
                };
                Window window = new() { Content = dialog, Width = width, Height = height };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    ScrollViewer viewport = Assert.IsType<ScrollViewer>(dialog.Child);

                    Assert.InRange(dialog.Bounds.Width, 1, window.ClientSize.Width - 24);
                    Assert.InRange(dialog.Bounds.Height, 1, window.ClientSize.Height - 24);
                    Assert.True(viewport.Extent.Height > viewport.Viewport.Height);
                    Assert.Equal(Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, viewport.HorizontalScrollBarVisibility);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>
    /// Verifies production workbench XAML, styles, and editor templates load in a real visual tree.
    /// </summary>
    /// <returns>A task that completes after layout.</returns>
    [Fact]
    public async Task WorkbenchLoadsAndLaysOutProductionControls()
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                using WorkbenchView view = new();
                Window window = new() { Content = view, Width = 1440, Height = 1000 };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    TextEditor editor = Assert.IsAssignableFrom<TextEditor>(view.FindControl<TextEditor>("QueryEditor"));
                    Assert.True(editor.Bounds.Width > 300);
                    Assert.True(editor.Bounds.Height > 100);
                    TextBlock beta = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(), control => control.Inlines?.OfType<Avalonia.Controls.Documents.Run>()
                        .Any(run => run.Text == " Beta" && run.BaselineAlignment == Avalonia.Media.BaselineAlignment.Superscript) == true);
                    Assert.True(beta.Bounds.Width > 0);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>Verifies Run executes directly while only the split-button arrow opens its options.</summary>
    /// <returns>A task that completes after both real template buttons are exercised.</returns>
    [Fact]
    public async Task RunPrimaryClickExecutesWithoutFlyoutAndArrowOnlyOpensOptions()
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                using WorkbenchView view = new();
                Window window = new() { Content = view, Width = 1440, Height = 1000 };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    SplitButton run = Assert.IsType<SplitButton>(view.FindControl<SplitButton>("RunOptionsButton"));
                    int executions = 0;
                    run.Command = new CommunityToolkit.Mvvm.Input.RelayCommand(() => executions++);
                    Button primary = Assert.Single(run.GetVisualDescendants().OfType<Button>(), button => button.Name == "PART_PrimaryButton");
                    Button arrow = Assert.Single(run.GetVisualDescendants().OfType<Button>(), button => button.Name == "PART_SecondaryButton");

                    primary.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();

                    Assert.Equal(1, executions);
                    Assert.False(run.Flyout!.IsOpen);

                    arrow.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();

                    Assert.Equal(1, executions);
                    Assert.True(run.Flyout.IsOpen);
                    run.Flyout.Hide();
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>Verifies chart copying provides the same rendered pixels as PNG export from both chart menus.</summary>
    /// <returns>A task that completes after the clipboard bitmap is read back.</returns>
    [Fact]
    public async Task ChartCopyProvidesRenderedBitmapFromBothChartMenus()
    {
        await renderedSession.Session.Dispatch(
            async () =>
            {
                using WorkbenchView view = new();
                Border chart = new() { Width = 120, Height = 45, Background = Avalonia.Media.Brushes.Lime };
                Window window = new() { Content = chart, Width = 200, Height = 100 };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();

                    IAsyncDataTransferItem item = WorkbenchView.CreateChartClipboardItem(chart);

                    Avalonia.Media.Imaging.Bitmap bitmap = Assert.IsAssignableFrom<Avalonia.Media.Imaging.Bitmap>(
                        await item.TryGetRawAsync(DataFormat.Bitmap));
                    Assert.Equal(new PixelSize(120, 45), bitmap.PixelSize);
                    byte[] pixel = new byte[4];
                    System.Runtime.InteropServices.GCHandle handle = System.Runtime.InteropServices.GCHandle.Alloc(pixel, System.Runtime.InteropServices.GCHandleType.Pinned);
                    try
                    {
                        bitmap.CopyPixels(new PixelRect(60, 20, 1, 1), handle.AddrOfPinnedObject(), pixel.Length, pixel.Length);
                    }
                    finally
                    {
                        handle.Free();
                    }

                    Assert.Equal(255, pixel[1]);
                    Assert.Equal(255, pixel[3]);
                    foreach (string surfaceName in ChartSurfaceNames)
                    {
                        ContextMenu menu = Assert.IsType<ContextMenu>(view.FindControl<Grid>(surfaceName)!.ContextMenu);
                        Assert.Contains(menu.Items.OfType<MenuItem>(), menuItem => menuItem.Header as string == "Copy chart as PNG");
                    }
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>
    /// Verifies the extracted search control preserves focus, navigation, accessibility, and viewport bounds.
    /// </summary>
    /// <param name="width">The workbench viewport width.</param>
    /// <param name="key">The completion key, or no key for result selection.</param>
    /// <param name="expectNavigation">Whether the interaction should navigate to a match.</param>
    /// <returns>A task that completes after the headless interaction.</returns>
    [Theory]
    [InlineData(320, Key.Enter, true)]
    [InlineData(320, Key.Escape, false)]
    [InlineData(1440, Key.Enter, true)]
    [InlineData(1440, Key.Escape, false)]
    [InlineData(1440, Key.None, true)]
    public async Task TabSearchControlPreservesInteractionAndViewportBounds(double width, Key key, bool expectNavigation)
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                KustoDocumentViewModel document = new(
                    new KustoDocument(Guid.NewGuid(), "Scratch", "let target = 'needle';", 0, null, null),
                    _ => { },
                    _ => { },
                    _ => { },
                    _ => { });
                List<int> positions = [];
                using KustoTabSearchViewModel search = new([document], (_, position) => positions.Add(position));
                KustoTabSearchView view = new() { DataContext = search };
                view.SetViewportWidth(double.NaN, useCompactLayout: false);
                Assert.Equal(420, Assert.IsType<Border>(view.FindControl<Border>("TabSearchResultsPanel")).MaxWidth);
                view.SetViewportWidth(width, useCompactLayout: width < 620);
                bool completed = false;
                view.SearchCompleted += (_, _) => completed = true;
                Window window = new() { Content = view, Width = width, Height = 768 };
                try
                {
                    window.Show();
                    search.SearchText = "needle";
                    Dispatcher.UIThread.RunJobs();
                    view.FocusSearch();
                    TextBox input = Assert.IsType<TextBox>(view.FindControl<TextBox>("TabSearchBox"));
                    ListBox results = Assert.IsType<ListBox>(view.FindControl<ListBox>("TabSearchResults"));
                    Border panel = Assert.IsType<Border>(view.FindControl<Border>("TabSearchResultsPanel"));
                    Popup popup = Assert.IsType<Popup>(view.FindControl<Popup>("TabSearchPopup"));
                    Assert.True(input.IsFocused);
                    Assert.Equal("needle", input.SelectedText);
                    Assert.Equal("Search all query tabs", AutomationProperties.GetName(input));
                    Assert.Equal("Tab search results", AutomationProperties.GetName(results));
                    Assert.True(popup.IsOpen);
                    Assert.InRange(panel.Bounds.Width, 1, Math.Min(420, width - 24));

                    if (key == Key.None)
                    {
                        results.SelectedIndex = 0;
                    }
                    else
                    {
                        input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
                    }

                    Dispatcher.UIThread.RunJobs();
                    Assert.True(completed);
                    Assert.False(search.IsOpen);
                    Assert.False(popup.IsOpen);
                    Assert.Equal(expectNavigation ? [14] : Array.Empty<int>(), positions);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>
    /// Verifies wheel input moves result rows in the expected direction without crossing a boundary.
    /// </summary>
    /// <param name="currentOffset">The starting vertical offset.</param>
    /// <param name="maximumOffset">The maximum vertical offset.</param>
    /// <param name="wheelDelta">The requested vertical wheel delta.</param>
    /// <param name="expectedOffset">The expected bounded vertical offset.</param>
    [Theory]
    [InlineData(300, 1000, 1, 210)]
    [InlineData(300, 1000, -1, 390)]
    [InlineData(30, 1000, 1, 0)]
    [InlineData(970, 1000, -1, 1000)]
    public void ResultWheelOffsetMovesAndClamps(
        double currentOffset,
        double maximumOffset,
        double wheelDelta,
        double expectedOffset)
    {
        double offset = MainWindow.CalculateResultWheelOffset(
            currentOffset,
            maximumOffset,
            wheelDelta);

        Assert.Equal(expectedOffset, offset);
    }

    /// <summary>
    /// Verifies only effectively visible modal overlays block workbench shortcuts.
    /// </summary>
    /// <param name="isModal">Whether modal behavior is enabled.</param>
    /// <param name="dialogVisible">Whether the dialog is visible.</param>
    /// <param name="containerVisible">Whether the parent is visible.</param>
    /// <param name="expected">Whether shortcuts must be blocked.</param>
    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, true, true, false)]
    public void ModalVisibilityBlocksWorkbenchShortcuts(
        bool isModal,
        bool dialogVisible,
        bool containerVisible,
        bool expected)
    {
        Border dialog = new() { IsVisible = dialogVisible };
        Border root = new() { Child = dialog, IsVisible = containerVisible };
        ModalDialog.SetIsEnabled(dialog, isModal);

        Assert.Equal(expected, ModalDialog.HasOpenDialog(root));
    }

    /// <summary>
    /// Verifies tab-close buttons provide a target of at least 24 device-independent pixels.
    /// </summary>
    [Fact]
    public void TabCloseButtonsMeetMinimumTargetSize()
    {
        string repositoryRoot = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        XDocument styles = XDocument.Load(Path.Combine(
            repositoryRoot,
            "src",
            "OpenKustoExplorer.Avalonia",
            "WorkbenchStyles.axaml"));
        XElement tabCloseStyle = Assert.Single(
            styles.Descendants(),
            element => (string?)element.Attribute("Selector") == "TabStrip.documentTabs Button.treeAction");

        foreach (string dimension in new[] { "Width", "Height" })
        {
            XElement setter = Assert.Single(
                tabCloseStyle.Elements(),
                element => (string?)element.Attribute("Property") == dimension);
            double size = double.Parse(
                (string)setter.Attribute("Value")!,
                System.Globalization.CultureInfo.InvariantCulture);

            Assert.InRange(size, 24d, double.MaxValue);
        }
    }

    /// <summary>
    /// Verifies every modal uses a scrollable card with a maximum rather than fixed width.
    /// </summary>
    [Fact]
    public void ModalCardsUseResponsiveViewportConstraints()
    {
        string repositoryRoot = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        XDocument view = XDocument.Load(Path.Combine(
            repositoryRoot,
            "src",
            "OpenKustoExplorer.Avalonia",
            "WorkbenchView.axaml"));
        XNamespace desktopNamespace = "using:OpenKustoExplorer.Desktop";
        XElement[] modals = view.Descendants()
            .Where(element => (bool?)element.Attribute(desktopNamespace + "ModalDialog.IsEnabled") is true)
            .ToArray();

        Assert.NotEmpty(modals);
        Assert.All(modals, modal =>
        {
            XElement card = Assert.Single(
                modal.Descendants(),
                element => element.Name == desktopNamespace + "ResponsiveDialog");

            Assert.Null(card.Attribute("Width"));
            Assert.NotNull(card.Attribute("MaxWidth"));
        });
    }

    /// <summary>
    /// Verifies workbench inputs expose explicit names or programmatically associated labels.
    /// </summary>
    [Fact]
    public void WorkbenchInputsHaveAccessibleLabels()
    {
        string repositoryRoot = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        XDocument view = XDocument.Load(Path.Combine(
            repositoryRoot,
            "src",
            "OpenKustoExplorer.Avalonia",
            "WorkbenchView.axaml"));
        string[] inputControlNames =
        [
            "TextBox",
            "ComboBox",
            "ListBox",
            "KustoResultGrid",
            "NumericUpDown",
            "Slider",
            "ToggleSwitch",
            "DatePicker",
            "CalendarDatePicker",
            "TimePicker",
            "ColorPicker",
        ];
        XElement[] inputs = view.Descendants()
            .Where(control => inputControlNames.Contains(control.Name.LocalName))
            .ToArray();

        Assert.NotEmpty(inputs);
        Assert.All(inputs, control => Assert.True(
            !string.IsNullOrWhiteSpace((string?)control.Attribute("AutomationProperties.Name"))
            || !string.IsNullOrWhiteSpace((string?)control.Attribute("AutomationProperties.LabeledBy")),
            $"The input requires an accessible label: {control.ToString(SaveOptions.DisableFormatting)}"));
    }
}
