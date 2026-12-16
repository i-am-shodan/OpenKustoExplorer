using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Workbench;

/// <summary>
/// Verifies Kusto-compatible visualization role and series inference.
/// </summary>
public sealed class KustoVisualizationViewModelTests
{
    /// <summary>
    /// Verifies that an unused text column becomes a dimension with one time series per distinct value.
    /// </summary>
    [Fact]
    public void TimeChartInfersSeriesFromProtocolValues()
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [
                new KustoResultColumn("Protocol", "string"),
                new KustoResultColumn("count_", "long"),
                new KustoResultColumn("FirstConnection", "datetime"),
            ],
            [
                new KustoResultRow(["TCP", "12", "2026-07-21T00:00:00Z"]),
                new KustoResultRow(["UDP", "7", "2026-07-21T00:00:00Z"]),
                new KustoResultRow(["TCP", "18", "2026-07-21T04:00:00Z"]),
                new KustoResultRow(["UDP", "9", "2026-07-21T04:00:00Z"]),
            ]);

        bool created = KustoVisualizationViewModel.TryCreate(
            table,
            new KustoVisualization(KustoVisualizationKind.TimeChart),
            out KustoVisualizationViewModel? visualization,
            out string message);

        Assert.True(created, message);
        Assert.NotNull(visualization);
        Assert.Equal(KustoChartAxisKind.Time, visualization.XAxisKind);
        Assert.Equal(["TCP", "UDP"], visualization.Series.Select(series => series.Name));
        Assert.All(visualization.Series, series => Assert.Equal(2, series.Points.Count));
        Assert.Equal("FirstConnection", visualization.XAxisTitle);
    }

    /// <summary>
    /// Verifies continuous render types honor explicit x, y, and series roles.
    /// </summary>
    /// <param name="kind">The Kusto visualization kind.</param>
    [Theory]
    [InlineData(KustoVisualizationKind.AreaChart)]
    [InlineData(KustoVisualizationKind.BarChart)]
    [InlineData(KustoVisualizationKind.ColumnChart)]
    [InlineData(KustoVisualizationKind.LadderChart)]
    [InlineData(KustoVisualizationKind.LineChart)]
    [InlineData(KustoVisualizationKind.PivotChart)]
    [InlineData(KustoVisualizationKind.ScatterChart)]
    [InlineData(KustoVisualizationKind.StackedAreaChart)]
    public void ContinuousVisualizationKindsCreateSeries(KustoVisualizationKind kind)
    {
        KustoResultTable table = CreateContinuousTable();
        KustoVisualization instructions = new(
            kind,
            xColumn: "Bucket",
            seriesColumns: ["Region"],
            yColumns: ["Value"]);

        bool created = KustoVisualizationViewModel.TryCreate(
            table,
            instructions,
            out KustoVisualizationViewModel? visualization,
            out string message);

        Assert.True(created, message);
        Assert.NotNull(visualization);
        Assert.Equal(kind, visualization.Kind);
        Assert.Equal(["East", "West"], visualization.Series.Select(series => series.Name));
    }

    /// <summary>
    /// Verifies time-oriented Kusto render types use a datetime x-axis.
    /// </summary>
    /// <param name="kind">The time-oriented visualization kind.</param>
    [Theory]
    [InlineData(KustoVisualizationKind.AnomalyChart)]
    [InlineData(KustoVisualizationKind.TimeChart)]
    [InlineData(KustoVisualizationKind.TimePivot)]
    public void TimeVisualizationKindsCreateTimeSeries(KustoVisualizationKind kind)
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [
                new KustoResultColumn("Timestamp", "datetime"),
                new KustoResultColumn("Service", "string"),
                new KustoResultColumn("Requests", "long"),
            ],
            [
                new KustoResultRow(["2026-07-21T00:00:00Z", "API", "100"]),
                new KustoResultRow(["2026-07-21T01:00:00Z", "API", "120"]),
            ]);

        bool created = KustoVisualizationViewModel.TryCreate(
            table,
            new KustoVisualization(kind),
            out KustoVisualizationViewModel? visualization,
            out string message);

        Assert.True(created, message);
        Assert.NotNull(visualization);
        Assert.Equal(KustoChartAxisKind.Time, visualization.XAxisKind);
    }

    /// <summary>
    /// Verifies that timepivot can display timestamped events without a numeric measure.
    /// </summary>
    [Fact]
    public void TimePivotCreatesInteractiveEventsWithoutNumericColumn()
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [new KustoResultColumn("Timestamp", "datetime"), new KustoResultColumn("EventType", "string")],
            [
                new KustoResultRow(["2026-07-21T00:00:00Z", "Started"]),
                new KustoResultRow(["2026-07-21T01:00:00Z", "Stopped"]),
            ]);

        bool created = KustoVisualizationViewModel.TryCreate(
            table,
            new KustoVisualization(KustoVisualizationKind.TimePivot),
            out KustoVisualizationViewModel? visualization,
            out string message);

        Assert.True(created, message);
        Assert.NotNull(visualization);
        Assert.True(visualization.IsTimePivot);
        Assert.False(visualization.IsPlot);
        Assert.NotNull(visualization.TimePivot);
        Assert.Equal(2, visualization.TimePivot.EventCount);
        Assert.Contains("EventType", visualization.TimePivot.AvailableDimensions);
        Assert.Empty(visualization.Series);
    }

    /// <summary>
    /// Verifies pie and treemap visualizations aggregate repeated category values.
    /// </summary>
    /// <param name="kind">The partition visualization kind.</param>
    [Theory]
    [InlineData(KustoVisualizationKind.PieChart)]
    [InlineData(KustoVisualizationKind.TreeMap)]
    public void PartitionVisualizationKindsAggregateCategories(KustoVisualizationKind kind)
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [new KustoResultColumn("Protocol", "string"), new KustoResultColumn("Events", "long")],
            [
                new KustoResultRow(["TCP", "10"]),
                new KustoResultRow(["UDP", "7"]),
                new KustoResultRow(["TCP", "5"]),
            ]);

        bool created = KustoVisualizationViewModel.TryCreate(
            table,
            new KustoVisualization(kind),
            out KustoVisualizationViewModel? visualization,
            out string message);

        Assert.True(created, message);
        Assert.NotNull(visualization);
        Assert.Equal(["TCP", "UDP"], visualization.Series.Select(series => series.Name));
        Assert.Equal(15, visualization.Series[0].Points[0].Value);
    }

    /// <summary>
    /// Verifies card visualizations expose every scalar in the first result row.
    /// </summary>
    [Fact]
    public void CardVisualizationUsesFirstResultRow()
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [new KustoResultColumn("Total", "long"), new KustoResultColumn("State", "string")],
            [new KustoResultRow(["42", "Healthy"])]);

        bool created = KustoVisualizationViewModel.TryCreate(
            table,
            new KustoVisualization(KustoVisualizationKind.Card),
            out KustoVisualizationViewModel? visualization,
            out string message);

        Assert.True(created, message);
        Assert.NotNull(visualization);
        Assert.True(visualization.IsCard);
        Assert.Equal(["Total", "State"], visualization.Cards.Select(card => card.Label));
    }

    /// <summary>
    /// Verifies large values use compact human-readable units on chart scales.
    /// </summary>
    [Fact]
    public void NumericScaleUsesHumanReadableLabels()
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [new KustoResultColumn("Bucket", "long"), new KustoResultColumn("Value", "long")],
            [new KustoResultRow(["1", "1250000"]), new KustoResultRow(["2", "2750000"])]);
        KustoVisualization instructions = new(
            KustoVisualizationKind.LineChart,
            xColumn: "Bucket",
            yColumns: ["Value"]);

        bool created = KustoVisualizationViewModel.TryCreate(
            table,
            instructions,
            out KustoVisualizationViewModel? visualization,
            out string message);

        Assert.True(created, message);
        Assert.NotNull(visualization);
        Assert.Contains(visualization.YAxisTicks, tick => tick.Label.Contains('M', StringComparison.Ordinal));
        Assert.Equal("1.25M", KustoVisualizationViewModel.FormatNumber(1_250_000));
        Assert.Equal("3.5B", KustoVisualizationViewModel.FormatNumber(3_500_000_000));
    }

    /// <summary>
    /// Verifies that legend actions toggle rendered series and increment the redraw revision.
    /// </summary>
    [Fact]
    public void LegendCommandTogglesSeriesVisibility()
    {
        KustoVisualizationViewModel.TryCreate(
            CreateContinuousTable(),
            new KustoVisualization(
                KustoVisualizationKind.LineChart,
                xColumn: "Bucket",
                seriesColumns: ["Region"],
                yColumns: ["Value"]),
            out KustoVisualizationViewModel? visualization,
            out string message);
        Assert.NotNull(visualization);
        KustoChartSeriesViewModel firstSeries = visualization.Series[0];

        firstSeries.ToggleVisibilityCommand.Execute(null);

        Assert.False(firstSeries.IsVisible, message);
        Assert.DoesNotContain(firstSeries, visualization.VisibleSeries);
        Assert.Equal(1, visualization.Revision);

        firstSeries.ToggleVisibilityCommand.Execute(null);

        Assert.True(firstSeries.IsVisible);
        Assert.Contains(firstSeries, visualization.VisibleSeries);
        Assert.Equal(2, visualization.Revision);
    }

    /// <summary>
    /// Verifies hiding a dominant series rescales the remaining values and restoring it restores the scale.
    /// </summary>
    /// <param name="kind">The plotted visualization kind.</param>
    [Theory]
    [InlineData(KustoVisualizationKind.AnomalyChart)]
    [InlineData(KustoVisualizationKind.AreaChart)]
    [InlineData(KustoVisualizationKind.BarChart)]
    [InlineData(KustoVisualizationKind.ColumnChart)]
    [InlineData(KustoVisualizationKind.LadderChart)]
    [InlineData(KustoVisualizationKind.LineChart)]
    [InlineData(KustoVisualizationKind.PivotChart)]
    [InlineData(KustoVisualizationKind.ScatterChart)]
    [InlineData(KustoVisualizationKind.StackedAreaChart)]
    [InlineData(KustoVisualizationKind.TimeChart)]
    public void HidingDominantSeriesRescalesVisibleValues(KustoVisualizationKind kind)
    {
        KustoVisualizationViewModel.TryCreate(
            CreateDominantSeriesTable(),
            new KustoVisualization(kind),
            out KustoVisualizationViewModel? visualization,
            out string message);
        Assert.NotNull(visualization);
        double originalMinimum = visualization.YMinimum;
        double originalMaximum = visualization.YMaximum;
        double originalXMinimum = visualization.XMinimum;
        double originalXMaximum = visualization.XMaximum;
        (double Position, string Label)[] originalTicks = visualization.YAxisTicks
            .Select(tick => (tick.Position, tick.Label))
            .ToArray();
        KustoChartSeriesViewModel largeSeries = visualization.Series.Single(series => series.Name == "Large");
        List<string?> changedProperties = [];
        visualization.PropertyChanged += (_, eventArguments) => changedProperties.Add(eventArguments.PropertyName);

        largeSeries.ToggleVisibilityCommand.Execute(null);

        Assert.InRange(visualization.YMaximum, visualization.IsStacked ? 350 : 200, 500);
        Assert.True(visualization.YMaximum < originalMaximum / 100, message);
        Assert.Equal(originalXMinimum, visualization.XMinimum);
        Assert.Equal(originalXMaximum, visualization.XMaximum);
        Assert.Contains(nameof(visualization.YMinimum), changedProperties);
        Assert.Contains(nameof(visualization.YMaximum), changedProperties);
        Assert.Contains(nameof(visualization.YAxisTicks), changedProperties);
        Assert.Contains(nameof(visualization.HorizontalAxisTicks), changedProperties);
        Assert.Contains(nameof(visualization.VerticalAxisTicks), changedProperties);
        if (visualization.IsHorizontalBar)
        {
            Assert.Equal(visualization.YAxisTicks.Reverse(), visualization.HorizontalAxisTicks);
            Assert.Equal(visualization.XAxisTicks, visualization.VerticalAxisTicks);
            Assert.Equal(0, visualization.YMinimum);
        }
        else
        {
            Assert.Equal(visualization.YAxisTicks, visualization.VerticalAxisTicks);
            Assert.Equal(visualization.XAxisTicks, visualization.HorizontalAxisTicks);
        }

        largeSeries.ToggleVisibilityCommand.Execute(null);

        Assert.Equal(originalMinimum, visualization.YMinimum);
        Assert.Equal(originalMaximum, visualization.YMaximum);
        Assert.Equal(originalTicks, visualization.YAxisTicks.Select(tick => (tick.Position, tick.Label)));
    }

    /// <summary>
    /// Verifies visibility changes keep explicit axis bounds and a finite, nonempty value range.
    /// </summary>
    /// <param name="minimum">The optional fixed minimum.</param>
    /// <param name="maximum">The optional fixed maximum.</param>
    /// <param name="keepLargeSeries">Whether the large series remains visible instead of the smaller series.</param>
    [Theory]
    [InlineData(0d, 500_000d, false)]
    [InlineData(0d, null, false)]
    [InlineData(null, 500_000d, false)]
    [InlineData(1_000d, null, false)]
    [InlineData(null, 1_000d, true)]
    public void VisibilityChangesPreserveExplicitAxisBounds(double? minimum, double? maximum, bool keepLargeSeries)
    {
        KustoVisualizationViewModel.TryCreate(
            CreateDominantSeriesTable(),
            new KustoVisualization(KustoVisualizationKind.TimeChart, yMinimum: minimum, yMaximum: maximum),
            out KustoVisualizationViewModel? visualization,
            out string message);
        Assert.NotNull(visualization);

        foreach (KustoChartSeriesViewModel series in visualization.Series)
        {
            series.IsVisible = keepLargeSeries == (series.Name == "Large");
        }

        Assert.True(double.IsFinite(visualization.YMinimum), message);
        Assert.True(double.IsFinite(visualization.YMaximum), message);
        Assert.True(visualization.YMaximum > visualization.YMinimum);
        Assert.NotEmpty(visualization.YAxisTicks);
        if (minimum.HasValue)
        {
            Assert.Equal(minimum.Value, visualization.YMinimum);
        }

        if (maximum.HasValue)
        {
            Assert.Equal(maximum.Value, visualization.YMaximum);
        }
    }

    /// <summary>
    /// Verifies hiding a dominant series retains logarithmic scaling with smaller axis bounds.
    /// </summary>
    [Fact]
    public void HidingDominantSeriesRescalesLogarithmicAxis()
    {
        KustoVisualizationViewModel.TryCreate(
            CreateDominantSeriesTable(),
            new KustoVisualization(KustoVisualizationKind.TimeChart, yAxisLogarithmic: true),
            out KustoVisualizationViewModel? visualization,
            out string message);
        Assert.NotNull(visualization);
        double originalMaximum = visualization.YMaximum;

        visualization.Series.Single(series => series.Name == "Large").ToggleVisibilityCommand.Execute(null);

        Assert.True(visualization.YAxisLogarithmic, message);
        Assert.Equal(10, visualization.YMinimum);
        Assert.Equal(1_000, visualization.YMaximum);
        Assert.True(visualization.YMaximum < originalMaximum);
    }

    /// <summary>
    /// Verifies normalized stacks retain the zero-to-one-hundred scale when a series is hidden.
    /// </summary>
    /// <param name="kind">The stacked visualization kind.</param>
    [Theory]
    [InlineData(KustoVisualizationKind.BarChart)]
    [InlineData(KustoVisualizationKind.ColumnChart)]
    [InlineData(KustoVisualizationKind.StackedAreaChart)]
    [InlineData(KustoVisualizationKind.TimeChart)]
    public void HidingSeriesPreservesPercentageScale(KustoVisualizationKind kind)
    {
        KustoVisualizationViewModel.TryCreate(
            CreateDominantSeriesTable(),
            new KustoVisualization(kind, kindOption: "stacked100"),
            out KustoVisualizationViewModel? visualization,
            out string message);
        Assert.NotNull(visualization);

        visualization.Series.Single(series => series.Name == "Large").ToggleVisibilityCommand.Execute(null);

        Assert.True(visualization.IsStacked100, message);
        Assert.Equal(0, visualization.YMinimum);
        Assert.Equal(100, visualization.YMaximum);
    }

    /// <summary>
    /// Verifies the chart-wide visibility command hides and then restores every series.
    /// </summary>
    [Fact]
    public void ToggleAllSeriesVisibilityCommandHidesAndShowsEverySeries()
    {
        KustoVisualizationViewModel.TryCreate(
            CreateContinuousTable(),
            new KustoVisualization(
                KustoVisualizationKind.LineChart,
                xColumn: "Bucket",
                seriesColumns: ["Region"],
                yColumns: ["Value"]),
            out KustoVisualizationViewModel? visualization,
            out string message);
        Assert.NotNull(visualization);
        Assert.True(visualization.AreAllSeriesVisible);
        Assert.Equal("Hide all series", visualization.AllSeriesVisibilityActionText);
        double originalMinimum = visualization.YMinimum;
        double originalMaximum = visualization.YMaximum;

        visualization.ToggleAllSeriesVisibilityCommand.Execute(null);

        Assert.All(visualization.Series, series => Assert.False(series.IsVisible, message));
        Assert.Empty(visualization.VisibleSeries);
        Assert.False(visualization.AreAllSeriesVisible);
        Assert.Equal("Show all series", visualization.AllSeriesVisibilityActionText);
        Assert.True(visualization.ToggleAllSeriesVisibilityCommand.CanExecute(null));
        Assert.True(double.IsFinite(visualization.YMinimum));
        Assert.True(double.IsFinite(visualization.YMaximum));
        Assert.True(visualization.YMaximum > visualization.YMinimum);
        Assert.NotEmpty(visualization.YAxisTicks);

        visualization.ToggleAllSeriesVisibilityCommand.Execute(null);

        Assert.All(visualization.Series, series => Assert.True(series.IsVisible));
        Assert.Equal(visualization.Series, visualization.VisibleSeries);
        Assert.True(visualization.AreAllSeriesVisible);
        Assert.Equal("Hide all series", visualization.AllSeriesVisibilityActionText);
        Assert.Equal(originalMinimum, visualization.YMinimum);
        Assert.Equal(originalMaximum, visualization.YMaximum);
    }

    /// <summary>
    /// Verifies the chart-wide visibility command restores all series from a mixed visibility state.
    /// </summary>
    [Fact]
    public void ToggleAllSeriesVisibilityCommandShowsAllFromMixedState()
    {
        KustoVisualizationViewModel.TryCreate(
            CreateContinuousTable(),
            new KustoVisualization(
                KustoVisualizationKind.LineChart,
                xColumn: "Bucket",
                seriesColumns: ["Region"],
                yColumns: ["Value"]),
            out KustoVisualizationViewModel? visualization,
            out string message);
        Assert.NotNull(visualization);

        KustoChartSeriesViewModel firstSeries = visualization.Series[0];
        firstSeries.ToggleVisibilityCommand.Execute(null);

        Assert.False(firstSeries.IsVisible, message);
        Assert.Equal("Show all series", visualization.AllSeriesVisibilityActionText);

        visualization.ToggleAllSeriesVisibilityCommand.Execute(null);

        Assert.All(visualization.Series, series => Assert.True(series.IsVisible));
        Assert.Equal(visualization.Series, visualization.VisibleSeries);
    }

    private static KustoResultTable CreateDominantSeriesTable()
    {
        return new KustoResultTable(
            "PrimaryResult",
            [
                new KustoResultColumn("Timestamp", "datetime"),
                new KustoResultColumn("Large", "long"),
                new KustoResultColumn("Small", "long"),
                new KustoResultColumn("Other", "long"),
            ],
            [
                new KustoResultRow(["2026-07-21T00:00:00Z", "200000", "100", "50"]),
                new KustoResultRow(["2026-07-21T01:00:00Z", "400000", "200", "150"]),
            ]);
    }

    private static KustoResultTable CreateContinuousTable()
    {
        return new KustoResultTable(
            "PrimaryResult",
            [
                new KustoResultColumn("Bucket", "double"),
                new KustoResultColumn("Region", "string"),
                new KustoResultColumn("Value", "double"),
            ],
            [
                new KustoResultRow(["1", "East", "10"]),
                new KustoResultRow(["1", "West", "8"]),
                new KustoResultRow(["2", "East", "14"]),
                new KustoResultRow(["2", "West", "12"]),
            ]);
    }
}
