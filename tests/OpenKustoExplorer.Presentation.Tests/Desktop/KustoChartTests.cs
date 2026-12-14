using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Input;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Desktop.Charts;
using OpenKustoExplorer.Desktop.Controls;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Desktop;

/// <summary>
/// Verifies shared chart geometry used by native and browser hosts.
/// </summary>
public sealed class KustoChartTests
{
    /// <summary>Verifies a keyboard-selected timeline bin filters exact original event rows.</summary>
    [Fact]
    public void TimePivotKeyboardSelectionPreservesOriginalRow()
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [new("Timestamp", "datetime"), new("Event", "string")],
            [new(["2026-01-01T00:00:00Z", "First"]), new(["2026-01-01T01:00:00Z", "Last"])]);
        Assert.True(KustoTimePivotViewModel.TryCreate(table, new(KustoVisualizationKind.TimePivot), out KustoTimePivotViewModel? pivot, out string message), message);
        Assert.NotNull(pivot);
        KustoTimePivotTimeline timeline = new() { Pivot = pivot, Row = pivot.VisibleRows[0] };
        KeyEventArgs lastBin = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.End };
        KeyEventArgs select = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space };

        timeline.RaiseEvent(lastBin);
        timeline.RaiseEvent(select);

        Assert.True(lastBin.Handled);
        Assert.True(select.Handled);
        Assert.Equal([1], pivot.FilteredRowOrdinals);
        Assert.Equal("Last", Assert.Single(pivot.Rows).Cells[1].Text);
        Assert.Contains("events", AutomationProperties.GetName(timeline), StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies keyboard inspection exposes the same point values through automation.
    /// </summary>
    [Fact]
    public void KeyboardInspectionReportsPointAndSeriesValues()
    {
        KustoChart chart = new() { Visualization = CreateVisualization() };
        AutomationPeer peer = Assert.IsAssignableFrom<AutomationPeer>(
            ControlAutomationPeer.CreatePeerForElement(chart));
        IValueProvider provider = Assert.IsAssignableFrom<IValueProvider>(peer);
        KeyEventArgs nextPoint = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right };
        KeyEventArgs nextSeries = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down };

        Assert.True(chart.Focusable);
        Assert.Contains("East", provider.Value, StringComparison.Ordinal);
        chart.RaiseEvent(nextPoint);
        Assert.Contains("20", provider.Value, StringComparison.Ordinal);
        Assert.Contains("point 2 of 2", provider.Value, StringComparison.Ordinal);
        chart.RaiseEvent(nextSeries);
        Assert.Contains("West", provider.Value, StringComparison.Ordinal);
        Assert.Contains("40", provider.Value, StringComparison.Ordinal);
        Assert.True(nextPoint.Handled);
        Assert.True(nextSeries.Handled);
        Assert.True(provider.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => provider.SetValue("0"));
    }

    /// <summary>
    /// Verifies navigation clamps to the available points in a shorter series.
    /// </summary>
    [Fact]
    public void InspectionClampsAndIgnoresEmptyCharts()
    {
        KustoChartSeriesViewModel[] series =
        [
            new("East", "#3675C8", [new(1, "1", 10, "10", false), new(2, "2", 20, "20", false)]),
            new("West", "#27864A", [new(1, "1", 30, "30", false)]),
        ];

        Assert.Equal((1, 0), KustoChart.GetInspectionTarget(series, 0, 1, Key.Down));
        Assert.Equal((0, 0), KustoChart.GetInspectionTarget(series, 0, 0, Key.Left));
        Assert.Equal((0, 1), KustoChart.GetInspectionTarget(series, 0, 0, Key.End));
        Assert.Equal((0, 0), KustoChart.GetInspectionTarget(series, 0, 1, Key.Home));
        Assert.Null(KustoChart.GetInspectionTarget([], 0, 0, Key.Right));
        Assert.Null(KustoChart.GetInspectionTarget(series, 0, 0, Key.C));
    }

    /// <summary>
    /// Verifies replacing a chart clears stale inspected values when no data remains.
    /// </summary>
    [Fact]
    public void ReplacingVisualizationClearsInspection()
    {
        KustoChart chart = new() { Visualization = CreateVisualization() };
        AutomationPeer peer = Assert.IsAssignableFrom<AutomationPeer>(
            ControlAutomationPeer.CreatePeerForElement(chart));
        IValueProvider provider = Assert.IsAssignableFrom<IValueProvider>(peer);

        chart.Visualization = null;

        Assert.Equal("No visible chart data", provider.Value);
    }

    /// <summary>
    /// Verifies the data-table alternative exposes every visible point and excludes hidden series.
    /// </summary>
    [Fact]
    public void DataTableContainsVisibleSeriesAndPointValues()
    {
        KustoVisualizationViewModel visualization = CreateVisualization();
        KustoChart chart = new() { Visualization = visualization };
        IReadOnlyList<KustoResultRowViewModel> rows = chart.CreateDataRows();

        Assert.Equal(4, rows.Count);
        Assert.Equal(["East", "1", "10", "false"], rows[0].Cells.Select(cell => cell.Text));
        Assert.Equal(["West", "2", "40", "false"], rows[3].Cells.Select(cell => cell.Text));

        visualization.Series[0].IsVisible = false;

        Assert.Equal(2, chart.CreateDataRows().Count);
        Assert.All(chart.CreateDataRows(), row => Assert.Equal("West", row.Cells[0].Text));
        visualization.Series[1].IsVisible = false;
        Assert.Empty(chart.CreateDataRows());
    }

    /// <summary>
    /// Verifies categorical values remain centered within the plot at both axis edges.
    /// </summary>
    /// <param name="normalizedPosition">The normalized category position.</param>
    /// <param name="expected">The expected plot coordinate.</param>
    [Theory]
    [InlineData(0, 20)]
    [InlineData(0.5, 50)]
    [InlineData(1, 80)]
    public void CategoricalPositionsReserveHalfSlotAtEdges(
        double normalizedPosition,
        double expected)
    {
        double actual = KustoChart.MapCategoricalPosition(
            start: 10,
            length: 80,
            normalizedPosition,
            slotLength: 20);

        Assert.Equal(expected, actual, precision: 10);
    }

    private static KustoVisualizationViewModel CreateVisualization()
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [new("Bucket", "long"), new("Region", "string"), new("Value", "long")],
            [
                new(["1", "East", "10"]),
                new(["2", "East", "20"]),
                new(["1", "West", "30"]),
                new(["2", "West", "40"]),
            ]);
        bool created = KustoVisualizationViewModel.TryCreate(
            table,
            new KustoVisualization(KustoVisualizationKind.LineChart, xColumn: "Bucket", seriesColumns: ["Region"], yColumns: ["Value"]),
            out KustoVisualizationViewModel? visualization,
            out string message);

        Assert.True(created, message);
        return Assert.IsType<KustoVisualizationViewModel>(visualization);
    }
}
