namespace OpenKustoExplorer.Application.Language;

/// <summary>
/// Describes a reviewable conversion from a relative-time query to typed half-open shard parameters.
/// </summary>
public sealed class KustoTimeShardRewrite
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoTimeShardRewrite"/> class.
    /// </summary>
    /// <param name="queryText">The complete rewritten query block.</param>
    /// <param name="startParameterName">The generated inclusive-start parameter name.</param>
    /// <param name="endParameterName">The generated exclusive-end parameter name.</param>
    /// <param name="lookback">The relative range discovered from the original query.</param>
    /// <param name="timestampExpression">The source timestamp expression being bounded.</param>
    public KustoTimeShardRewrite(
        string queryText,
        string startParameterName,
        string endParameterName,
        TimeSpan lookback,
        string timestampExpression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        ArgumentException.ThrowIfNullOrWhiteSpace(startParameterName);
        ArgumentException.ThrowIfNullOrWhiteSpace(endParameterName);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lookback, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(timestampExpression);
        QueryText = queryText;
        StartParameterName = startParameterName;
        EndParameterName = endParameterName;
        Lookback = lookback;
        TimestampExpression = timestampExpression;
    }

    /// <summary>Gets the complete rewritten query block.</summary>
    public string QueryText { get; }

    /// <summary>Gets the generated inclusive-start parameter name.</summary>
    public string StartParameterName { get; }

    /// <summary>Gets the generated exclusive-end parameter name.</summary>
    public string EndParameterName { get; }

    /// <summary>Gets the relative range discovered from the original query.</summary>
    public TimeSpan Lookback { get; }

    /// <summary>Gets the source timestamp expression being bounded.</summary>
    public string TimestampExpression { get; }
}
