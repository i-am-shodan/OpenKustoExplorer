namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Executes the supported mixed Localhost/ADX KQL subset.
/// </summary>
public interface IKustoFederatedQueryService
{
    /// <summary>
    /// Gets whether a query requires qualified Localhost rewriting or supported federated execution.
    /// </summary>
    /// <param name="queryText">The complete KQL query.</param>
    /// <param name="localDatabaseName">The selected Localhost database context.</param>
    /// <returns><see langword="true"/> when planned local execution is required; otherwise, <see langword="false"/>.</returns>
    public bool IsFederatedQuery(string queryText, string localDatabaseName);

    /// <summary>
    /// Plans, stages, executes, and cleans up one federated query.
    /// </summary>
    /// <param name="queryText">The complete mixed KQL query.</param>
    /// <param name="localDatabaseName">The selected Localhost database context.</param>
    /// <param name="cancellationToken">Cancels remote and local execution.</param>
    /// <returns>The final local relational result.</returns>
    public Task<KustoQueryResult> ExecuteAsync(
        string queryText,
        string localDatabaseName,
        CancellationToken cancellationToken = default);
}
