using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Desktop.Charts;
using OpenKustoExplorer.Desktop.Controls;
using OpenKustoExplorer.Local;
using OpenKustoExplorer.Presentation.Workbench;
using SkiaSharp;

namespace OpenKustoExplorer.Presentation.Tests.Desktop;

/// <summary>Verifies real renderer-backed chart previews and responsive gallery interactions.</summary>
/// <param name="renderedSession">The collection-owned headless rendering session.</param>
[Collection("Rendered workbench")]
public sealed class KustoVisualizationGalleryTests(WorkbenchTestSession renderedSession)
{
    /// <summary>Verifies double-clicking a chart icon applies that chart only when the existing command permits it.</summary>
    /// <param name="width">The available view width.</param>
    /// <param name="hasTimeColumn">Whether the result is compatible with a time chart.</param>
    /// <param name="isRunning">Whether a query is currently running.</param>
    /// <param name="hasRows">Whether the result contains any data.</param>
    /// <returns>A task that completes after real single- and double-click input reaches the gallery icon.</returns>
    [Theory]
    [InlineData(320, true, false, true)]
    [InlineData(1440, true, false, true)]
    [InlineData(320, false, false, true)]
    [InlineData(1440, false, false, true)]
    [InlineData(320, true, true, true)]
    [InlineData(1440, true, true, true)]
    [InlineData(320, true, false, false)]
    [InlineData(1440, true, false, false)]
    public async Task DoubleClickingChartIconUsesGuardedApplyCommand(int width, bool hasTimeColumn, bool isRunning, bool hasRows)
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                string timestamp = hasTimeColumn ? "2026-01-01T00:00:00Z" : "Category";
                KustoResultTable table = new(
                    "PrimaryResult",
                    [new("Timestamp", hasTimeColumn ? "datetime" : "string"), new("Value", "long")],
                    hasRows ? [new([timestamp, "10"])] : []);
                List<KustoVisualizationKind> rendered = [];
                List<string> opened = [];
                KustoVisualizationWorkspaceViewModel workspace = new(rendered.Add, (_, query) => opened.Add(query));
                workspace.Update(Guid.NewGuid(), table, null, isRunning);
                workspace.SelectedChoice = workspace.Choices.Single(choice => choice.Kind == KustoVisualizationKind.LineChart);
                KustoVisualizationWorkspaceView view = new() { DataContext = workspace, Background = Brushes.White };
                Window window = new() { Content = view, Width = width, Height = 280, WindowDecorations = WindowDecorations.None };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    KustoVisualizationPreview icon = Assert.Single(view.GetVisualDescendants().OfType<KustoVisualizationPreview>(), preview => preview.Kind == KustoVisualizationKind.TimeChart);
                    Point position = icon.TranslatePoint(new Point(icon.Bounds.Width / 2, icon.Bounds.Height / 2), window)
                        ?? throw new InvalidOperationException("The chart icon is not attached to its window.");

                    window.MouseDown(position, MouseButton.Left);
                    window.MouseUp(position, MouseButton.Left);

                    Assert.Empty(rendered);
                    Assert.Equal(KustoVisualizationKind.TimeChart, workspace.SelectedChoice.Kind);
                    bool canApply = hasTimeColumn && !isRunning && hasRows;
                    Assert.Equal(canApply, workspace.ApplyChartCommand.CanExecute(null));

                    window.MouseDown(position, MouseButton.Left);
                    window.MouseUp(position, MouseButton.Left);
                    Dispatcher.UIThread.RunJobs();

                    if (canApply)
                    {
                        Assert.Equal(KustoVisualizationKind.TimeChart, Assert.Single(rendered));
                    }
                    else
                    {
                        Assert.Empty(rendered);
                    }

                    Assert.Empty(opened);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>Verifies a selected visualization reclaims picker space while remaining changeable by keyboard.</summary>
    /// <param name="width">The available view width.</param>
    /// <returns>A task that completes after collapsing and reopening the production gallery control.</returns>
    [Theory]
    [InlineData(320)]
    [InlineData(1440)]
    public async Task RenderedVisualizationHidesPickerAndCanReopenIt(int width)
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                KustoResultTable table = new("PrimaryResult", [new("Timestamp", "datetime"), new("Value", "long")], [new(["2026-01-01T00:00:00Z", "10"])]);
                List<KustoVisualizationKind> rendered = [];
                KustoVisualizationWorkspaceViewModel workspace = new(rendered.Add, (_, _) => { });
                Guid owner = Guid.NewGuid();
                workspace.Update(owner, table, null, false);
                KustoVisualizationWorkspaceView view = new() { DataContext = workspace, Background = Brushes.White };
                Window window = new() { Content = view, Width = width, Height = 280, WindowDecorations = WindowDecorations.None };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    ListBox gallery = Assert.Single(view.GetVisualDescendants().OfType<ListBox>());
                    Button apply = Assert.Single(view.GetVisualDescendants().OfType<Button>(), button => Avalonia.Automation.AutomationProperties.GetName(button) == "Apply selected visualization");
                    Assert.True(gallery.IsEffectivelyVisible);
                    Assert.True(apply.IsEnabled);
                    Assert.Same(workspace.ApplyChartCommand, apply.Command);
                    Assert.True(apply.Focus());
                    workspace.ApplyChartCommand.Execute(null);
                    Assert.Equal(KustoVisualizationKind.TimeChart, Assert.Single(rendered));
                    Assert.True(KustoVisualizationViewModel.TryCreate(table, new(KustoVisualizationKind.TimeChart), out KustoVisualizationViewModel? chart, out string message), message);

                    workspace.Update(owner, table, chart, false);
                    Dispatcher.UIThread.RunJobs();

                    Assert.False(gallery.IsEffectivelyVisible);
                    Assert.False(apply.IsEffectivelyVisible);
                    Button change = Assert.IsType<Button>(view.FindControl<Button>("ChangeVisualizationButton"));
                    Assert.True(change.IsEffectivelyVisible);
                    Assert.True(change.IsEnabled);
                    Assert.True(change.IsFocused);
                    Assert.True(change.Bounds.Height < gallery.Bounds.Height);
                    Assert.Same(workspace.ChangeVisualizationCommand, change.Command);
                    workspace.ChangeVisualizationCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(gallery.IsEffectivelyVisible);
                    Assert.False(change.IsEffectivelyVisible);
                    Assert.Single(rendered);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>Verifies an automatic query visualization does not steal focus from outside the picker.</summary>
    /// <returns>A task that completes after the picker collapses while another input retains focus.</returns>
    [Fact]
    public async Task AutomaticVisualizationPreservesEditorFocus()
    {
        await renderedSession.Session.Dispatch(
            () =>
            {
                KustoVisualizationWorkspaceViewModel workspace = new(_ => { }, (_, _) => { });
                KustoResultTable table = new("PrimaryResult", [new("Timestamp", "datetime"), new("Value", "long")], [new(["2026-01-01T00:00:00Z", "10"])]);
                Guid owner = Guid.NewGuid();
                workspace.Update(owner, table, null, false);
                KustoVisualizationWorkspaceView view = new() { DataContext = workspace };
                TextBox editor = new();
                Grid layout = new() { RowDefinitions = new RowDefinitions("Auto,*") };
                layout.Children.Add(view);
                Grid.SetRow(editor, 1);
                layout.Children.Add(editor);
                Window window = new() { Content = layout, Width = 700, Height = 400 };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(editor.Focus());
                    Assert.True(KustoVisualizationViewModel.TryCreate(table, new(KustoVisualizationKind.TimeChart), out KustoVisualizationViewModel? chart, out string message), message);

                    workspace.Update(owner, table, chart, false);
                    Dispatcher.UIThread.RunJobs();

                    Assert.False(workspace.IsPickerVisible);
                    Assert.True(editor.IsFocused);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);
    }

    /// <summary>Verifies every catalog example renders nonblank and has an embedded preview.</summary>
    /// <returns>A task that completes after all actual chart kinds are rendered.</returns>
    [Fact]
    public async Task EveryChartHasNonblankRendererBackedPreview()
    {
        List<(KustoVisualizationDescriptor Descriptor, KustoVisualizationViewModel Visualization)> samples = await CreateSamplesAsync();
        string? output = Environment.GetEnvironmentVariable("OPEN_KUSTO_EXPLORER_PREVIEW_OUTPUT");
        await renderedSession.Session.Dispatch(
            () =>
        {
            foreach ((KustoVisualizationDescriptor descriptor, KustoVisualizationViewModel visualization) in samples)
            {
                Border preview = CreatePreview(visualization);
                Window window = new() { Content = preview, Width = 320, Height = 180, WindowDecorations = WindowDecorations.None };
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    using RenderTargetBitmap bitmap = Render(preview, 320, 180);
                    using MemoryStream stream = new();
                    bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                    AssertNonblank(stream);
                    string fileName = descriptor.RenderName + ".png";
                    if (output is not null)
                    {
                        Directory.CreateDirectory(output);
                        using FileStream file = File.Create(Path.Combine(output, fileName));
                        stream.Position = 0;
                        stream.CopyTo(file);
                    }
                    else
                    {
                        Uri uri = new("avares://OpenKustoExplorer.Avalonia/Assets/Visualizations/" + fileName);
                        Assert.True(AssetLoader.Exists(uri), fileName);
                        using Stream embedded = AssetLoader.Open(uri);
                        AssertNonblank(embedded);
                    }
                }
                finally
                {
                    window.Close();
                }
            }
        },
            CancellationToken.None);
    }

    /// <summary>Verifies gallery images and example actions remain usable at mobile and desktop widths.</summary>
    /// <param name="width">The available view width.</param>
    /// <returns>A task that completes after real control measurement and selection.</returns>
    [Theory]
    [InlineData(320)]
    [InlineData(1440)]
    public async Task GalleryShowsImagesAndLoadsExamplesWithoutExecution(int width)
    {
        await renderedSession.Session.Dispatch(
            () =>
        {
            List<string> opened = [];
            List<KustoVisualizationKind> rendered = [];
            KustoVisualizationWorkspaceViewModel workspace = new(rendered.Add, (_, query) => opened.Add(query));
            KustoVisualizationWorkspaceView view = new() { DataContext = workspace, Background = Brushes.White };
            Window window = new() { Content = view, Width = width, Height = 280, WindowDecorations = WindowDecorations.None };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                ListBox gallery = Assert.Single(view.GetVisualDescendants().OfType<ListBox>());
                Assert.Equal(14, gallery.ItemCount);
                Assert.Equal(14, view.GetVisualDescendants().OfType<KustoVisualizationPreview>().Count());
                Assert.All(view.GetVisualDescendants().OfType<KustoVisualizationPreview>(), image => Assert.NotNull(image.Source));
                gallery.SelectedItem = workspace.Choices.Single(choice => choice.Kind == KustoVisualizationKind.TimePivot);
                workspace.ShowExample = true;
                Dispatcher.UIThread.RunJobs();

                TextEditor editor = Assert.IsType<TextEditor>(view.FindControl<TextEditor>("ExampleEditor"));
                Assert.True(editor.IsReadOnly);
                Assert.Contains("| render timepivot", editor.Text, StringComparison.Ordinal);
                workspace.OpenExampleCommand.Execute(null);
                Assert.Equal(workspace.ExampleQuery, Assert.Single(opened));
                Assert.Empty(rendered);
                Assert.True(view.Bounds.Width <= width);
                Assert.True(view.Bounds.Height <= window.Height);
                CaptureArtifact(view, width, 280, $"gallery-{width}.png");
            }
            finally
            {
                window.Close();
            }
        },
            CancellationToken.None);
    }

    /// <summary>Verifies real timeline controls and linked raw cells render at mobile and desktop widths.</summary>
    /// <param name="width">The available view width.</param>
    /// <returns>A task that completes after the pivot surface is rendered.</returns>
    [Theory]
    [InlineData(320)]
    [InlineData(1440)]
    public async Task TimePivotRendersTimelineAndLinkedOriginalCells(int width)
    {
        List<(KustoVisualizationDescriptor Descriptor, KustoVisualizationViewModel Visualization)> samples = await CreateSamplesAsync();
        KustoTimePivotViewModel pivot = Assert.IsType<KustoTimePivotViewModel>(samples.Single(sample => sample.Descriptor.Kind == KustoVisualizationKind.TimePivot).Visualization.TimePivot);
        await renderedSession.Session.Dispatch(
            () =>
        {
            KustoTimePivotView view = new() { Pivot = pivot, Background = Brushes.White };
            Window window = new() { Content = view, Width = width, Height = 480, WindowDecorations = WindowDecorations.None };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.NotEmpty(view.GetVisualDescendants().OfType<KustoTimePivotTimeline>());
                ComboBox start = Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), control => Avalonia.Automation.AutomationProperties.GetName(control) == "Time pivot start column");
                ComboBox end = Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), control => Avalonia.Automation.AutomationProperties.GetName(control) == "Time pivot end column");
                ComboBox dimension = Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), control => Avalonia.Automation.AutomationProperties.GetName(control) == "Time pivot slice column");
                ListBox slices = Assert.Single(view.GetVisualDescendants().OfType<ListBox>(), control => Avalonia.Automation.AutomationProperties.GetName(control) == "Time pivot slice levels");
                Assert.Equal("StartTime", start.SelectedItem);
                Assert.Equal("EndTime", end.SelectedItem);
                Assert.Equal("Service", slices.SelectedItem);
                Assert.Equal("Region", dimension.SelectedItem);
                dimension.SelectedItem = "Event";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("Event", pivot.SelectedDimension);
                KustoResultGrid rows = Assert.IsType<KustoResultGrid>(view.FindControl<KustoResultGrid>("PivotResults"));
                Assert.Equal(6, rows.ItemCount);
                pivot.SelectGroup(pivot.VisibleRows.Single(row => row.Label == "Worker"));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, rows.ItemCount);
                Assert.Equal([2, 4], pivot.Rows.Select(row => row.RowIndex));
                Assert.True(view.Bounds.Width <= width);
                Assert.True(view.Bounds.Height <= window.Height);
                CaptureArtifact(view, width, 480, $"timepivot-{width}.png");
            }
            finally
            {
                window.Close();
            }
        },
            CancellationToken.None);
    }

    /// <summary>Verifies a bound pivot survives the view scoping its own controls to the pivot state.</summary>
    /// <returns>A task that completes after the bound pivot surface is rendered.</returns>
    [Fact]
    public async Task BoundTimePivotKeepsItsSourceAndRendersTimeline()
    {
        List<(KustoVisualizationDescriptor Descriptor, KustoVisualizationViewModel Visualization)> samples = await CreateSamplesAsync();
        KustoVisualizationViewModel visualization = samples.Single(sample => sample.Descriptor.Kind == KustoVisualizationKind.TimePivot).Visualization;
        await renderedSession.Session.Dispatch(
            () =>
        {
            KustoTimePivotView view = new() { Background = Brushes.White };
            view.Bind(KustoTimePivotView.PivotProperty, new Avalonia.Data.Binding(nameof(KustoVisualizationViewModel.TimePivot)));
            Window window = new() { DataContext = visualization, Content = view, Width = 1024, Height = 480, WindowDecorations = WindowDecorations.None };
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.Same(visualization.TimePivot, view.Pivot);
                Assert.Same(visualization, view.DataContext);
                Assert.NotEmpty(view.GetVisualDescendants().OfType<KustoTimePivotTimeline>());
                ComboBox start = Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), control => Avalonia.Automation.AutomationProperties.GetName(control) == "Time pivot start column");
                Assert.Equal("StartTime", start.SelectedItem);
            }
            finally
            {
                window.Close();
            }
        },
            CancellationToken.None);
    }

    private static async Task<List<(KustoVisualizationDescriptor Descriptor, KustoVisualizationViewModel Visualization)>> CreateSamplesAsync()
    {
        using KustoLocoLocalQueryEngine engine = new();
        List<(KustoVisualizationDescriptor, KustoVisualizationViewModel)> samples = [];
        foreach (KustoVisualizationDescriptor descriptor in KustoVisualizationCatalog.All)
        {
            KustoQueryResult result = await engine.ExecuteAsync(descriptor.ExampleQuery);
            Assert.NotNull(result.Visualization);
            Assert.True(KustoVisualizationViewModel.TryCreate(Assert.Single(result.Tables), result.Visualization, out KustoVisualizationViewModel? visualization, out string message), message);
            samples.Add((descriptor, Assert.IsType<KustoVisualizationViewModel>(visualization)));
        }

        return samples;
    }

    private static Border CreatePreview(KustoVisualizationViewModel visualization)
    {
        Control content;
        if (visualization.TimePivot is { } pivot)
        {
            pivot.SetViewportWidth(210);
            ItemsControl groups = new() { ItemsSource = pivot.VisibleRows };
            groups.ItemTemplate = new FuncDataTemplate<KustoTimePivotRowViewModel>((row, _) =>
            {
                Grid group = new() { ColumnDefinitions = new ColumnDefinitions("85,*"), Height = 42 };
                group.Children.Add(new TextBlock { Text = row?.Label, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Foreground = Brushes.Black });
                KustoTimePivotTimeline timeline = new() { Row = row, Pivot = pivot };
                Grid.SetColumn(timeline, 1);
                group.Children.Add(timeline);
                return group;
            });
            content = groups;
        }
        else if (visualization.IsCard)
        {
            StackPanel cards = new() { Spacing = 10 };
            foreach (KustoChartCardViewModel card in visualization.Cards)
            {
                cards.Children.Add(new TextBlock { Text = card.Label + ": " + card.Value, FontSize = 24, Foreground = Brushes.Black });
            }

            content = cards;
        }
        else
        {
            content = new KustoChart { Visualization = visualization };
        }

        return new Border { Background = Brushes.White, Padding = new Thickness(8), Child = content };
    }

    private static RenderTargetBitmap Render(Control control, int width, int height)
    {
        control.Measure(new Size(width, height));
        control.Arrange(new Rect(0, 0, width, height));
        Dispatcher.UIThread.RunJobs();
        RenderTargetBitmap bitmap = new(new PixelSize(width, height), new Vector(96, 96));
        bitmap.Render(control);
        return bitmap;
    }

    private static void AssertNonblank(Stream stream)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        using MemoryStream copy = new();
        stream.CopyTo(copy);
        using SKBitmap bitmap = SKBitmap.Decode(copy.ToArray());
        Assert.NotNull(bitmap);
        Assert.True(bitmap.Width >= 100 && bitmap.Height >= 40);
        Assert.True(bitmap.Pixels.Distinct().Take(8).Count() >= 3, "The chart image is blank or transparent.");
    }

    private static void CaptureArtifact(Control control, int width, int height, string name)
    {
        string? output = Environment.GetEnvironmentVariable("OPEN_KUSTO_EXPLORER_VISUALIZATION_ARTIFACTS");
        if (output is not null)
        {
            Directory.CreateDirectory(output);
            using RenderTargetBitmap bitmap = Render(control, width, height);
            using FileStream file = File.Create(Path.Combine(output, name));
            bitmap.Save(file, PngBitmapEncoderOptions.Default);
        }
    }
}
