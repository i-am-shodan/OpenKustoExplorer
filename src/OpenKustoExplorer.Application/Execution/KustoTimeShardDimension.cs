namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Describes half-open UTC time shards bound through declared datetime parameters.
/// </summary>
public sealed class KustoTimeShardDimension
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoTimeShardDimension"/> class.
    /// </summary>
    /// <param name="startParameterName">The declared inclusive-start parameter name.</param>
    /// <param name="endParameterName">The declared exclusive-end parameter name.</param>
    /// <param name="startUtc">The inclusive overall start.</param>
    /// <param name="endUtc">The exclusive overall end.</param>
    /// <param name="interval">The maximum duration of each shard.</param>
    public KustoTimeShardDimension(
        string startParameterName,
        string endParameterName,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        TimeSpan interval)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(startParameterName);
        ArgumentException.ThrowIfNullOrWhiteSpace(endParameterName);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(endUtc, startUtc);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        StartParameterName = startParameterName;
        EndParameterName = endParameterName;
        StartUtc = startUtc.ToUniversalTime();
        EndUtc = endUtc.ToUniversalTime();
        Interval = interval;
    }

    /// <summary>Gets the inclusive shard-start parameter name.</summary>
    public string StartParameterName { get; }

    /// <summary>Gets the exclusive shard-end parameter name.</summary>
    public string EndParameterName { get; }

    /// <summary>Gets the inclusive overall UTC start.</summary>
    public DateTimeOffset StartUtc { get; }

    /// <summary>Gets the exclusive overall UTC end.</summary>
    public DateTimeOffset EndUtc { get; }

    /// <summary>Gets the maximum duration of each shard.</summary>
    public TimeSpan Interval { get; }
}
