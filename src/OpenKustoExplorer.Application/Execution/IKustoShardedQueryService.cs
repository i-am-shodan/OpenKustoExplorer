namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Executes typed ADX shards with bounded concurrency and deterministic combination.
/// </summary>
public interface IKustoShardedQueryService
{
    /// <summary>
    /// Executes and combines one sharded query.
    /// </summary>
    /// <param name="request">The validated shard plan and destination.</param>
    /// <param name="cancellationToken">Cancels outstanding shard requests.</param>
    /// <returns>The deterministic combined result and counts.</returns>
    public Task<KustoShardedQueryResult> ExecuteAsync(
        KustoShardedQueryRequest request,
        CancellationToken cancellationToken = default);
}
