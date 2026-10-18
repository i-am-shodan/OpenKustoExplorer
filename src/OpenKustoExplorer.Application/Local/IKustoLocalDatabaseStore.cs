namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Persists databases and typed table snapshots for OKE's virtual Localhost cluster.
/// </summary>
public interface IKustoLocalDatabaseStore
{
    /// <summary>
    /// Lists the durable Localhost catalog.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels before catalog access.</param>
    /// <returns>The databases in case-sensitive name order.</returns>
    public Task<IReadOnlyList<KustoLocalDatabaseInfo>> GetDatabasesAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a database when it does not already exist.
    /// </summary>
    /// <param name="databaseName">The case-sensitive database name.</param>
    /// <param name="cancellationToken">A token that cancels before catalog mutation.</param>
    /// <returns>A task that completes after the catalog is durable.</returns>
    public Task CreateDatabaseAsync(string databaseName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a database and all of its tables.
    /// </summary>
    /// <param name="databaseName">The case-sensitive database name.</param>
    /// <param name="cancellationToken">A token that cancels before catalog mutation.</param>
    /// <returns>A task that completes after the catalog no longer exposes the database.</returns>
    public Task DeleteDatabaseAsync(string databaseName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically replaces one durable table, creating its database when required.
    /// </summary>
    /// <param name="table">The immutable typed table snapshot.</param>
    /// <param name="cancellationToken">A token that cancels before table mutation.</param>
    /// <returns>A task that completes after the payload and catalog are durable.</returns>
    public Task WriteTableAsync(KustoLocalTable table, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads one durable table, or <see langword="null"/> when it does not exist.
    /// </summary>
    /// <param name="databaseName">The case-sensitive database name.</param>
    /// <param name="tableName">The case-sensitive table name.</param>
    /// <param name="cancellationToken">A token that cancels before table access.</param>
    /// <returns>The typed table snapshot, or <see langword="null"/> when absent or unreadable.</returns>
    public Task<KustoLocalTable?> ReadTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes one table when it exists.
    /// </summary>
    /// <param name="databaseName">The case-sensitive database name.</param>
    /// <param name="tableName">The case-sensitive table name.</param>
    /// <param name="cancellationToken">A token that cancels before table mutation.</param>
    /// <returns>A task that completes after the catalog no longer exposes the table.</returns>
    public Task DeleteTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default);
}
