using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Mutates and queries isolated local Kusto databases.
/// </summary>
public interface IKustoLocalQueryService
{
    /// <summary>
    /// Removes one database from durable storage and its active query context.
    /// </summary>
    /// <param name="databaseName">The case-sensitive local database name.</param>
    /// <param name="cancellationToken">A token that cancels before durable deletion begins.</param>
    /// <returns>A task that completes after the database's tables are no longer queryable.</returns>
    public Task DeleteDatabaseAsync(
        string databaseName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes one table from the active local query context.
    /// </summary>
    /// <param name="databaseName">The case-sensitive local database name.</param>
    /// <param name="tableName">The case-sensitive table name.</param>
    /// <param name="cancellationToken">A token that cancels before mutation begins.</param>
    /// <returns>A task that completes after the table is no longer queryable.</returns>
    public Task DeleteTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces one table in its owning local database.
    /// </summary>
    /// <param name="table">The immutable table snapshot.</param>
    /// <param name="cancellationToken">A token that cancels before mutation begins.</param>
    /// <returns>A task that completes after the table is queryable.</returns>
    public Task ReplaceTableAsync(
        KustoLocalTable table,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes one query against an isolated local database.
    /// </summary>
    /// <param name="request">The local database and KQL query.</param>
    /// <param name="cancellationToken">A token observed before and after local evaluation.</param>
    /// <returns>The materialized query result.</returns>
    public Task<KustoQueryResult> ExecuteAsync(
        KustoLocalQueryRequest request,
        CancellationToken cancellationToken = default);
}
