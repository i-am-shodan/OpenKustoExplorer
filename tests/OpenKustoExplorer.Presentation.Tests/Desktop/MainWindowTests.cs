using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using OpenKustoExplorer.Application.Documents;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Desktop;
using OpenKustoExplorer.Desktop.Controls;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Desktop;

/// <summary>
/// Verifies desktop workbench interactions.
/// </summary>
[Collection("Rendered workbench")]
public sealed class MainWindowTests(WorkbenchTestSession renderedSession)
{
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
