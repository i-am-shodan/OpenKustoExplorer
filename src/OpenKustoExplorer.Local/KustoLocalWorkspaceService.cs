using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Composes the in-process Localhost importer, durable store, and query engine.
/// </summary>
public sealed class KustoLocalWorkspaceService : IKustoLocalWorkspaceService
{
    private readonly IKustoLocalDataImporter importer;
    private readonly IKustoLocalQueryService queryService;
    private readonly IKustoLocalDatabaseStore store;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocalWorkspaceService"/> class.
    /// </summary>
    /// <param name="store">The durable database store.</param>
    /// <param name="queryService">The local KQL engine.</param>
    /// <param name="importer">The tabular stream importer.</param>
    public KustoLocalWorkspaceService(
        IKustoLocalDatabaseStore store,
        IKustoLocalQueryService queryService,
        IKustoLocalDataImporter importer)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(queryService);
        ArgumentNullException.ThrowIfNull(importer);
        this.store = store;
        this.queryService = queryService;
        this.importer = importer;
    }

    /// <inheritdoc />
    public Task CreateDatabaseAsync(string databaseName, CancellationToken cancellationToken = default)
        => store.CreateDatabaseAsync(databaseName, cancellationToken);

    /// <inheritdoc />
    public Task DeleteDatabaseAsync(string databaseName, CancellationToken cancellationToken = default)
        => queryService.DeleteDatabaseAsync(databaseName, cancellationToken);

    /// <inheritdoc />
    public Task DeleteTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default)
        => DeleteTableCoreAsync(databaseName, tableName, cancellationToken);

    /// <inheritdoc />
    public Task<KustoQueryResult> ExecuteAsync(
        KustoLocalQueryRequest request,
        CancellationToken cancellationToken = default)
        => queryService.ExecuteAsync(request, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KustoLocalDatabaseInfo>> GetDatabasesAsync(
        CancellationToken cancellationToken = default)
        => GetVisibleDatabasesAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<KustoLocalTableInfo> ImportAsync(
        Stream source,
        KustoLocalImportRequest request,
        CancellationToken cancellationToken = default)
    {
        KustoLocalTable table = await importer.ImportAsync(source, request, cancellationToken).ConfigureAwait(false);
        await queryService.ReplaceTableAsync(table, cancellationToken).ConfigureAwait(false);
        KustoLocalDatabaseInfo database = (await store.GetDatabasesAsync(cancellationToken).ConfigureAwait(false))
            .First(item => string.Equals(item.Name, request.DatabaseName, StringComparison.Ordinal));
        return database.Tables.First(item => string.Equals(item.Name, request.TableName, StringComparison.Ordinal));
    }

    /// <inheritdoc />
    public Task<KustoLocalTable?> ReadTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default)
        => store.ReadTableAsync(databaseName, tableName, cancellationToken);

    /// <inheritdoc />
    public Task ReplaceTableAsync(KustoLocalTable table, CancellationToken cancellationToken = default)
        => queryService.ReplaceTableAsync(table, cancellationToken);

    /// <inheritdoc />
    public Task WriteTableAsync(KustoLocalTable table, CancellationToken cancellationToken = default)
        => store.WriteTableAsync(table, cancellationToken);

    private async Task DeleteTableCoreAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken)
    {
        KustoLocalTable? snapshot = await store
            .ReadTableAsync(databaseName, tableName, cancellationToken)
            .ConfigureAwait(false);
        await store.DeleteTableAsync(databaseName, tableName, cancellationToken).ConfigureAwait(false);
        try
        {
            await queryService.DeleteTableAsync(databaseName, tableName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception deletionException) when (snapshot is not null)
        {
            try
            {
                await store.WriteTableAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
                await queryService.ReplaceTableAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception rollbackException)
            {
                throw new AggregateException(
                    "Localhost table deletion failed and could not be rolled back.",
                    deletionException,
                    rollbackException);
            }

            throw;
        }
    }

    private async Task<IReadOnlyList<KustoLocalDatabaseInfo>> GetVisibleDatabasesAsync(
        CancellationToken cancellationToken)
    {
        IReadOnlyList<KustoLocalDatabaseInfo> databases = await store
            .GetDatabasesAsync(cancellationToken)
            .ConfigureAwait(false);
        return databases
            .Where(database => !database.Name.StartsWith("__oke_", StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }
}
