using System.Collections.ObjectModel;
using System.Text;

namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Defines the inline visualization capabilities shared by the workbench and AI adapters.
/// </summary>
public static class KustoVisualizationCatalog
{
    private const string TimeSample = """
        datatable(Timestamp:datetime, Service:string, Requests:long, Anomaly:long)
        [
            datetime(2026-01-01T00:00:00Z), "API", 40, 0,
            datetime(2026-01-01T01:00:00Z), "API", 65, 0,
            datetime(2026-01-01T02:00:00Z), "API", 130, 1,
            datetime(2026-01-01T03:00:00Z), "API", 55, 0,
            datetime(2026-01-01T00:00:00Z), "Worker", 25, 0,
            datetime(2026-01-01T01:00:00Z), "Worker", 45, 0,
            datetime(2026-01-01T02:00:00Z), "Worker", 35, 0,
            datetime(2026-01-01T03:00:00Z), "Worker", 70, 0
        ]
        """;

    private const string NumericSample = """
        datatable(Bucket:long, Region:string, Value:long)
        [
            1, "East", 10, 2, "East", 25, 3, "East", 18, 4, "East", 40,
            1, "West", 20, 2, "West", 15, 3, "West", 32, 4, "West", 24
        ]
        """;

    private const string CategorySample = """
        datatable(Category:string, Value:long)
        [
            "Compute", 42,
            "Storage", 28,
            "Network", 18,
            "Other", 12
        ]
        """;

    private const string EventSample = """
        datatable(StartTime:datetime, EndTime:datetime, Service:string, Region:string, Event:string)
        [
            datetime(2026-01-01T00:00:00Z), datetime(2026-01-01T00:20:00Z), "API", "East", "Deploy",
            datetime(2026-01-01T00:15:00Z), datetime(2026-01-01T00:40:00Z), "API", "West", "Restart",
            datetime(2026-01-01T00:30:00Z), datetime(2026-01-01T00:55:00Z), "Worker", "East", "Batch",
            datetime(2026-01-01T01:00:00Z), datetime(2026-01-01T01:10:00Z), "API", "East", "Scale",
            datetime(2026-01-01T01:15:00Z), datetime(2026-01-01T01:45:00Z), "Worker", "West", "Batch",
            datetime(2026-01-01T01:30:00Z), datetime(2026-01-01T01:50:00Z), "API", "West", "Deploy"
        ]
        """;

    /// <summary>Gets every supported inline visualization in gallery order.</summary>
    public static ReadOnlyCollection<KustoVisualizationDescriptor> All { get; } = Array.AsReadOnly<KustoVisualizationDescriptor>(
    [
        new(KustoVisualizationKind.TimeChart, "Time chart", "Compare numeric trends over time.", "A datetime axis and numeric measures.", TimeSample, " with (xcolumn=Timestamp, ycolumns=Requests, series=Service)"),
        new(KustoVisualizationKind.LineChart, "Line chart", "Compare continuous numeric trends.", "An ordered axis and numeric measures.", NumericSample, " with (xcolumn=Bucket, ycolumns=Value, series=Region)"),
        new(KustoVisualizationKind.ColumnChart, "Column chart", "Compare category magnitudes with vertical columns.", "A category axis and numeric measures.", CategorySample, " with (xcolumn=Category, ycolumns=Value)"),
        new(KustoVisualizationKind.BarChart, "Bar chart", "Compare category magnitudes with horizontal bars.", "A category axis and numeric measures.", CategorySample, " with (xcolumn=Category, ycolumns=Value)"),
        new(KustoVisualizationKind.AreaChart, "Area chart", "Show the magnitude of continuous trends.", "An ordered axis and numeric measures.", NumericSample, " with (xcolumn=Bucket, ycolumns=Value, series=Region)"),
        new(KustoVisualizationKind.StackedAreaChart, "Stacked area", "Show how series contribute to a total over an ordered axis.", "An ordered axis and numeric measures sharing that axis.", NumericSample, " with (xcolumn=Bucket, ycolumns=Value, series=Region)"),
        new(KustoVisualizationKind.ScatterChart, "Scatter chart", "Inspect the relationship between numeric variables.", "A numeric axis and numeric measures.", NumericSample, " with (xcolumn=Bucket, ycolumns=Value, series=Region)"),
        new(KustoVisualizationKind.PieChart, "Pie chart", "Show a small number of nonnegative parts of a whole.", "Category labels and one numeric measure.", CategorySample, " with (xcolumn=Category, ycolumns=Value)"),
        new(KustoVisualizationKind.TreeMap, "Treemap", "Compare nonnegative category contributions by area.", "Category labels and one numeric measure.", CategorySample, " with (xcolumn=Category, ycolumns=Value)"),
        new(KustoVisualizationKind.Card, "Card", "Display scalar summary values from the first row.", "At least one result row.", "datatable(TotalRequests:long, ErrorRate:real)[12480, 0.7]"),
        new(KustoVisualizationKind.AnomalyChart, "Anomaly chart", "Highlight flagged anomalies in time series.", "A datetime axis, numeric measures and optional numeric anomaly indicators.", TimeSample, " with (xcolumn=Timestamp, ycolumns=Requests, series=Service, anomalycolumns=Anomaly)"),
        new(KustoVisualizationKind.LadderChart, "Ladder chart", "Compare stepped values over an ordered axis.", "An ordered axis and numeric measures.", NumericSample, " with (xcolumn=Bucket, ycolumns=Value, series=Region)"),
        new(KustoVisualizationKind.PivotChart, "Pivot chart", "Compare grouped numeric category values.", "A category axis and numeric measures.", NumericSample, " with (xcolumn=Bucket, ycolumns=Value, series=Region)"),
        new(KustoVisualizationKind.TimePivot, "Time pivot", "Explore raw events with hierarchical slices and a linked timeline/table.", "A datetime event column; numeric measures are not required.", EventSample, " with (series=Service)"),
    ]);

    /// <summary>Finds the descriptor for an inline visualization.</summary>
    /// <param name="kind">The stable visualization kind.</param>
    /// <returns>The descriptor, or <see langword="null"/> for a non-inline destination.</returns>
    public static KustoVisualizationDescriptor? Find(KustoVisualizationKind kind)
    {
        return All.FirstOrDefault(descriptor => descriptor.Kind == kind);
    }

    /// <summary>Creates bounded provider-neutral chart generation guidance.</summary>
    /// <returns>The supported render names, roles and generation constraints.</returns>
    public static string CreateGuidance()
    {
        StringBuilder guidance = new("OKE visualization capabilities:\n");
        foreach (KustoVisualizationDescriptor descriptor in All)
        {
            guidance.Append(descriptor.RenderName).Append(": ")
                .Append(descriptor.Purpose).Append(" Requires: ")
                .AppendLine(descriptor.Requirements);
        }

        guidance.AppendLine("For a visualization query, return complete KQL ending in '| render <supported-name>'. Use explicit xcolumn, ycolumns and series roles when needed.");
        guidance.AppendLine("For time trends, summarize numeric measures by bin(datetimeColumn, interval); keep raw events for timepivot and use 'render timepivot with (series=Dimension)'.");
        guidance.AppendLine("Do not invent render properties or columns, silently discard detail, or infer a numeric measure for timepivot. Ask when the desired roles are ambiguous.");
        guidance.AppendLine("Localhost examples must avoid make-series and split(), which are not supported by the local NativeAOT engine. Prefer datatable examples without external tables.");
        return guidance.ToString();
    }
}
