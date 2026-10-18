namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Provides catalog, query, mutation, and direct stream import operations for one Localhost workspace.
/// </summary>
public interface IKustoLocalWorkspaceService : IKustoLocalQueryService, IKustoLocalDatabaseStore
{
    /// <summary>
    /// Removes one database from both the query context and durable workspace.
    /// </summary>
    /// <param name="databaseName">The case-sensitive local database name.</param>
    /// <param name="cancellationToken">Cancels before durable deletion begins.</param>
    /// <returns>A task that completes after both representations are removed.</returns>
    public new Task DeleteDatabaseAsync(
        string databaseName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes one table from both the query context and durable workspace.
    /// </summary>
    /// <param name="databaseName">The case-sensitive local database name.</param>
    /// <param name="tableName">The case-sensitive table name.</param>
    /// <param name="cancellationToken">Cancels before mutation begins.</param>
    /// <returns>A task that completes after both representations are removed.</returns>
    public new Task DeleteTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Imports a stream directly into a durable local table.
    /// </summary>
    /// <param name="source">The readable source stream.</param>
    /// <param name="request">The destination and format options.</param>
    /// <param name="cancellationToken">Cancels parsing and persistence.</param>
    /// <returns>The durable table metadata.</returns>
    public Task<KustoLocalTableInfo> ImportAsync(
        Stream source,
        KustoLocalImportRequest request,
        CancellationToken cancellationToken = default);
}
