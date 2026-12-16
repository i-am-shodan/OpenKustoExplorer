namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Summarizes one completed sharded query and its deterministic combined result.
/// </summary>
public sealed class KustoShardedQueryResult
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoShardedQueryResult"/> class.
    /// </summary>
    /// <param name="shardCount">The executed shard count.</param>
    /// <param name="rowCount">The combined primary-table row count.</param>
    /// <param name="result">The deterministic combined result.</param>
    public KustoShardedQueryResult(int shardCount, int rowCount, KustoQueryResult result)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(shardCount);
        ArgumentOutOfRangeException.ThrowIfNegative(rowCount);
        ArgumentNullException.ThrowIfNull(result);
        ShardCount = shardCount;
        RowCount = rowCount;
        Result = result;
    }

    /// <summary>Gets the executed shard count.</summary>
    public int ShardCount { get; }

    /// <summary>Gets the combined primary-table row count.</summary>
    public int RowCount { get; }

    /// <summary>Gets the deterministic strict-schema combined result.</summary>
    public KustoQueryResult Result { get; }
}
