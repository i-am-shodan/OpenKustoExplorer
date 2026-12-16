namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Parses and validates the supported mixed Localhost/ADX KQL subset.
/// </summary>
public interface IKustoFederatedQueryPlanner
{
    /// <summary>
    /// Attempts to create a side-effect-free federation plan.
    /// </summary>
    /// <param name="queryText">The complete KQL query.</param>
    /// <param name="localDatabaseName">The selected Localhost database context.</param>
    /// <param name="plan">The validated plan, or <see langword="null"/> when the query needs no provider rewrite.</param>
    /// <returns><see langword="true"/> when the query requires planned local execution; otherwise, <see langword="false"/>.</returns>
    public bool TryPlan(
        string queryText,
        string localDatabaseName,
        out KustoFederatedQueryPlan? plan);

    /// <summary>
    /// Creates a side-effect-free federation plan.
    /// </summary>
    /// <param name="queryText">The complete mixed KQL query.</param>
    /// <param name="localDatabaseName">The selected Localhost database context.</param>
    /// <returns>The validated remote legs and rewritten local query.</returns>
    public KustoFederatedQueryPlan Plan(string queryText, string localDatabaseName);
}
