namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Describes one bounded multi-request ADX query and optional Localhost destination.
/// </summary>
public sealed class KustoShardedQueryRequest
{
    /// <summary>Gets the maximum number of requests in one sharded execution.</summary>
    public const int MaximumShardCount = 10_000;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoShardedQueryRequest"/> class.
    /// </summary>
    /// <param name="query">The base ADX query and fixed parameters.</param>
    /// <param name="timeDimension">The optional half-open time dimension.</param>
    /// <param name="valueDimensions">Typed value-list dimensions.</param>
    /// <param name="maximumConcurrency">The maximum simultaneous ADX requests.</param>
    /// <param name="maximumRetryCount">The maximum transient retries per shard, from zero through ten.</param>
    /// <param name="destinationDatabaseName">The optional Localhost destination database.</param>
    /// <param name="destinationTableName">The optional Localhost destination table.</param>
    public KustoShardedQueryRequest(
        KustoQueryRequest query,
        KustoTimeShardDimension? timeDimension,
        IEnumerable<KustoShardDimension>? valueDimensions = null,
        int maximumConcurrency = 4,
        int maximumRetryCount = 2,
        string? destinationDatabaseName = null,
        string? destinationTableName = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumConcurrency, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumConcurrency, 32);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumRetryCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumRetryCount, 10);
        bool hasDestinationDatabase = !string.IsNullOrWhiteSpace(destinationDatabaseName);
        bool hasDestinationTable = !string.IsNullOrWhiteSpace(destinationTableName);
        if (hasDestinationDatabase != hasDestinationTable)
        {
            throw new ArgumentException(
                "A shard destination requires both database and table names.",
                nameof(destinationDatabaseName));
        }

        KustoShardDimension[] dimensions = valueDimensions?.ToArray() ?? [];
        if (timeDimension is null && dimensions.Length == 0)
        {
            throw new ArgumentException("At least one shard dimension is required.", nameof(valueDimensions));
        }

        ValidateParameterNames(query, timeDimension, dimensions);
        ShardCount = CalculateShardCount(timeDimension, dimensions);
        Query = query;
        TimeDimension = timeDimension;
        ValueDimensions = Array.AsReadOnly(dimensions);
        MaximumConcurrency = maximumConcurrency;
        MaximumRetryCount = maximumRetryCount;
        DestinationDatabaseName = destinationDatabaseName;
        DestinationTableName = destinationTableName;
    }

    /// <summary>Gets the base ADX query and fixed parameters.</summary>
    public KustoQueryRequest Query { get; }

    /// <summary>Gets the optional half-open time dimension.</summary>
    public KustoTimeShardDimension? TimeDimension { get; }

    /// <summary>Gets typed value-list dimensions.</summary>
    public IReadOnlyList<KustoShardDimension> ValueDimensions { get; }

    /// <summary>Gets the maximum simultaneous ADX requests.</summary>
    public int MaximumConcurrency { get; }

    /// <summary>Gets the maximum transient retries per shard.</summary>
    public int MaximumRetryCount { get; }

    /// <summary>Gets the optional Localhost destination database.</summary>
    public string? DestinationDatabaseName { get; }

    /// <summary>Gets the optional Localhost destination table.</summary>
    public string? DestinationTableName { get; }

    /// <summary>Gets the deterministic Cartesian shard count.</summary>
    public int ShardCount { get; }

    private static int CalculateShardCount(
        KustoTimeShardDimension? timeDimension,
        IReadOnlyList<KustoShardDimension> dimensions)
    {
        long count = timeDimension is null
            ? 1
            : ((timeDimension.EndUtc - timeDimension.StartUtc).Ticks
                + timeDimension.Interval.Ticks - 1) / timeDimension.Interval.Ticks;
        foreach (KustoShardDimension dimension in dimensions)
        {
            count *= dimension.Values.Count;
            if (count > MaximumShardCount)
            {
                throw new ArgumentException(
                    $"The sharded query exceeds the {MaximumShardCount:N0} shard limit.",
                    nameof(dimensions));
            }
        }

        if (count > MaximumShardCount)
        {
            throw new ArgumentException(
                $"The sharded query exceeds the {MaximumShardCount:N0} shard limit.",
                nameof(timeDimension));
        }

        return (int)count;
    }

    private static void ValidateParameterNames(
        KustoQueryRequest query,
        KustoTimeShardDimension? timeDimension,
        IEnumerable<KustoShardDimension> dimensions)
    {
        HashSet<string> names = new(query.Parameters.Select(parameter => parameter.Name), StringComparer.Ordinal);
        if (timeDimension is not null
            && (!names.Add(timeDimension.StartParameterName) || !names.Add(timeDimension.EndParameterName)))
        {
            throw new ArgumentException("Shard parameter names must be unique.", nameof(timeDimension));
        }

        if (dimensions.Any(dimension => !names.Add(dimension.ParameterName)))
        {
            throw new ArgumentException("Shard parameter names must be unique.", nameof(dimensions));
        }
    }
}
