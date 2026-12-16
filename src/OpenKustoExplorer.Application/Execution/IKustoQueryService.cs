namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Executes KQL requests against a Kusto cluster.
/// </summary>
public interface IKustoQueryService
{
    /// <summary>
    /// Allows one fresh browser sign-in attempt for an explicitly user-run query.
    /// </summary>
    /// <returns>An execution-local scope, or null when authentication is managed outside this service.</returns>
    public IDisposable? BeginUserInitiatedQuery() => null;

    /// <summary>
    /// Executes one query and materializes its tabular results.
    /// </summary>
    /// <param name="request">The immutable query request.</param>
    /// <param name="cancellationToken">A token that cancels authentication or execution.</param>
    /// <returns>The materialized result tables and execution duration.</returns>
    public Task<KustoQueryResult> ExecuteAsync(
        KustoQueryRequest request,
        CancellationToken cancellationToken = default);
}
