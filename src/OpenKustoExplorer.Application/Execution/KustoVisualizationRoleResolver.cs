namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Resolves and validates result-column roles without depending on a renderer or AI provider.
/// </summary>
public static class KustoVisualizationRoleResolver
{
    /// <summary>Resolves the inferred or explicitly requested column roles.</summary>
    /// <param name="columns">The original result schema.</param>
    /// <param name="visualization">The requested render instructions.</param>
    /// <returns>The logical axis, measure, dimension and anomaly column indexes.</returns>
    public static (int XColumnIndex, int[] YColumnIndexes, int[] SeriesColumnIndexes, int[] AnomalyColumnIndexes) Resolve(
        IReadOnlyList<KustoResultColumn> columns,
        KustoVisualization visualization)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(visualization);
        int xColumn = ResolveAxis(columns, visualization);
        bool partition = visualization.Kind is KustoVisualizationKind.PieChart or KustoVisualizationKind.TreeMap;
        int[] anomalies = ResolveNames(columns, visualization.AnomalyColumns);
        int[] measures = ResolveMeasures(columns, visualization, xColumn, anomalies, partition);
        int[] dimensions = ResolveDimensions(columns, visualization, xColumn, measures, anomalies, partition);
        return (xColumn, measures, dimensions, anomalies);
    }

    /// <summary>Checks schema compatibility and explicit column references.</summary>
    /// <param name="columns">The original result schema.</param>
    /// <param name="visualization">The requested render instructions.</param>
    /// <returns>A concise incompatibility reason, or <see langword="null"/> when the schema is compatible.</returns>
    public static string? GetUnavailableReason(IReadOnlyList<KustoResultColumn> columns, KustoVisualization visualization)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(visualization);
        string? invalidOptions = GetInvalidOptionsReason(visualization);
        if (invalidOptions is not null)
        {
            return invalidOptions;
        }

        if (visualization.Kind == KustoVisualizationKind.Table)
        {
            return null;
        }

        if (KustoVisualizationCatalog.Find(visualization.Kind) is null)
        {
            return "Choose an inline chart type.";
        }

        string? missing = FindMissingColumn(columns, visualization);
        if (missing is not null)
        {
            return $"Column '{missing}' is not present in this result.";
        }

        if (columns.Count == 0 || visualization.Kind == KustoVisualizationKind.Card)
        {
            return columns.Count == 0 ? "The result contains no columns." : null;
        }

        return GetResolvedRoleReason(columns, visualization);
    }

    /// <summary>Checks whether a column contains timestamps.</summary>
    /// <param name="column">The result column.</param>
    /// <returns>Whether the column is a datetime.</returns>
    public static bool IsDateTime(KustoResultColumn column) => column.TypeName.Contains("datetime", StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks whether a column is a scalar grouping dimension.</summary>
    /// <param name="column">The result column.</param>
    /// <returns>Whether the column is a string, Boolean or GUID.</returns>
    public static bool IsDimension(KustoResultColumn column) => column.TypeName.Contains("string", StringComparison.OrdinalIgnoreCase)
        || column.TypeName.Contains("bool", StringComparison.OrdinalIgnoreCase) || column.TypeName.Contains("guid", StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks whether a column contains numeric measures.</summary>
    /// <param name="column">The result column.</param>
    /// <returns>Whether the column uses a numeric Kusto type.</returns>
    public static bool IsNumeric(KustoResultColumn column)
    {
        string typeName = column.TypeName;
        return typeName.Contains("byte", StringComparison.OrdinalIgnoreCase)
            || typeName.Contains("decimal", StringComparison.OrdinalIgnoreCase)
            || typeName.Contains("double", StringComparison.OrdinalIgnoreCase)
            || typeName.Contains("float", StringComparison.OrdinalIgnoreCase)
            || typeName.Contains("int", StringComparison.OrdinalIgnoreCase)
            || typeName.Contains("long", StringComparison.OrdinalIgnoreCase)
            || typeName.Contains("real", StringComparison.OrdinalIgnoreCase)
            || typeName.Contains("single", StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetResolvedRoleReason(IReadOnlyList<KustoResultColumn> columns, KustoVisualization visualization)
    {
        (int xColumn, int[] measures, _, _) = Resolve(columns, visualization);
        if (xColumn < 0)
        {
            return "This visualization requires a datetime x-axis column.";
        }

        if (visualization.Kind is KustoVisualizationKind.TimeChart or KustoVisualizationKind.AnomalyChart or KustoVisualizationKind.TimePivot
            && !IsDateTime(columns[xColumn]))
        {
            return "The selected time axis must be a datetime column.";
        }

        if (visualization.Kind != KustoVisualizationKind.TimePivot
            && (measures.Length == 0 || measures.Any(index => index < 0 || !IsNumeric(columns[index]))))
        {
            return "This visualization requires a numeric value column.";
        }

        return null;
    }

    private static string? GetInvalidOptionsReason(KustoVisualization visualization)
    {
        if ((visualization.YMinimum is double minimum && !double.IsFinite(minimum))
            || (visualization.YMaximum is double maximum && !double.IsFinite(maximum)))
        {
            return "Axis bounds must be finite numbers.";
        }

        if (visualization.YMinimum is double lower && visualization.YMaximum is double upper && lower >= upper)
        {
            return "The axis maximum must be greater than its minimum.";
        }

        if (visualization.KindOption is string option
            && option.ToLowerInvariant() is not ("default" or "unstacked" or "stacked" or "stacked100"))
        {
            return "This chart kind option is not supported.";
        }

        return null;
    }

    private static string? FindMissingColumn(IReadOnlyList<KustoResultColumn> columns, KustoVisualization visualization)
    {
        IEnumerable<string> names = visualization.YColumns.Concat(visualization.SeriesColumns).Concat(visualization.AnomalyColumns);
        if (visualization.XColumn is string explicitAxis)
        {
            names = names.Prepend(explicitAxis);
        }

        return names.FirstOrDefault(name => FindColumn(columns, name) < 0);
    }

    private static int ResolveAxis(IReadOnlyList<KustoResultColumn> columns, KustoVisualization visualization)
    {
        int index = FindColumn(columns, visualization.XColumn);
        bool requiresTime = visualization.Kind is KustoVisualizationKind.TimeChart
            or KustoVisualizationKind.AnomalyChart or KustoVisualizationKind.TimePivot;
        if (index < 0 && requiresTime)
        {
            index = visualization.Kind == KustoVisualizationKind.TimePivot ? FindEventTimeColumn(columns) : FindColumn(columns, IsDateTime);
        }

        if (index < 0 && visualization.Kind is KustoVisualizationKind.LineChart or KustoVisualizationKind.AreaChart
            or KustoVisualizationKind.ScatterChart or KustoVisualizationKind.StackedAreaChart)
        {
            index = FindColumn(columns, column => IsDateTime(column) || IsNumeric(column));
        }

        return index < 0 && columns.Count > 0 && !requiresTime ? 0 : index;
    }

    private static int[] ResolveMeasures(
        IReadOnlyList<KustoResultColumn> columns,
        KustoVisualization visualization,
        int axis,
        int[] anomalies,
        bool partition)
    {
        int[] measures = ResolveNames(columns, visualization.YColumns);
        if (measures.Length == 0)
        {
            measures = columns.Select((column, index) => (Column: column, Index: index))
                .Where(item => item.Index != axis && !anomalies.Contains(item.Index) && IsNumeric(item.Column))
                .Select(item => item.Index).ToArray();
        }

        if (measures.Length == 0 && visualization.Kind == KustoVisualizationKind.TimePivot)
        {
            measures = [-1];
        }

        return partition && measures.Length > 1 ? [measures[0]] : measures;
    }

    private static int[] ResolveDimensions(
        IReadOnlyList<KustoResultColumn> columns,
        KustoVisualization visualization,
        int axis,
        int[] measures,
        int[] anomalies,
        bool partition)
    {
        int[] dimensions = ResolveNames(columns, visualization.SeriesColumns);
        if (dimensions.Length == 0 && !partition)
        {
            dimensions = columns.Select((column, index) => (Column: column, Index: index))
                .Where(item => item.Index != axis && !measures.Contains(item.Index) && !anomalies.Contains(item.Index) && IsDimension(item.Column))
                .Select(item => item.Index).ToArray();
        }

        return dimensions;
    }

    private static int FindEventTimeColumn(IReadOnlyList<KustoResultColumn> columns)
    {
        foreach (string name in new[] { "StartTime", "FirstConnection", "Timestamp", "TimeGenerated" })
        {
            int index = FindColumn(columns, name);
            if (index >= 0 && IsDateTime(columns[index]))
            {
                return index;
            }
        }

        return FindColumn(columns, IsDateTime);
    }

    private static int[] ResolveNames(IReadOnlyList<KustoResultColumn> columns, IReadOnlyList<string> names) => names
        .Select(name => FindColumn(columns, name)).Where(index => index >= 0).Distinct().ToArray();

    private static int FindColumn(IReadOnlyList<KustoResultColumn> columns, string? name) => FindColumn(
        columns,
        column => string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase));

    private static int FindColumn(IReadOnlyList<KustoResultColumn> columns, Func<KustoResultColumn, bool> predicate)
    {
        for (int index = 0; index < columns.Count; index++)
        {
            if (predicate(columns[index]))
            {
                return index;
            }
        }

        return -1;
    }
}
