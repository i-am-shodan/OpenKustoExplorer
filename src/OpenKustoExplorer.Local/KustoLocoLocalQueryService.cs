using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Provides isolated in-process Kusto-Loco query contexts for local databases.
/// </summary>
public sealed class KustoLocoLocalQueryService : IKustoLocalQueryService, IDisposable
{
    private readonly Dictionary<string, KustoLocoLocalQueryEngine> engines = new(StringComparer.Ordinal);
    private readonly HashSet<string> loadedDatabases = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim loadGate = new(1, 1);
    private readonly IKustoLocalDatabaseStore? store;
    private readonly Lock synchronizationRoot = new();
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocoLocalQueryService"/> class without durable storage.
    /// </summary>
    public KustoLocoLocalQueryService()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocoLocalQueryService"/> class backed by durable storage.
    /// </summary>
    /// <param name="store">The durable Localhost database store.</param>
    public KustoLocoLocalQueryService(IKustoLocalDatabaseStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.store = store;
    }

    /// <inheritdoc />
    public async Task ReplaceTableAsync(
        KustoLocalTable table,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        await loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await LoadDatabaseCoreAsync(table.DatabaseName, cancellationToken).ConfigureAwait(false);
            if (store is not null)
            {
                await store.WriteTableAsync(table, cancellationToken).ConfigureAwait(false);
            }

            KustoLocoLocalQueryEngine engine = GetOrCreateEngine(table.DatabaseName);
            await engine.ReplaceTableAsync(table.Name, table.Columns, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            loadGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task DeleteDatabaseAsync(
        string databaseName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ObjectDisposedException.ThrowIf(disposed, this);
        await loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (store is not null)
            {
                await store.DeleteDatabaseAsync(databaseName, cancellationToken).ConfigureAwait(false);
            }

            KustoLocoLocalQueryEngine? engine;
            lock (synchronizationRoot)
            {
                engines.TryGetValue(databaseName, out engine);
            }

            if (engine is not null)
            {
                await engine.ResetAsync(CancellationToken.None).ConfigureAwait(false);
            }

            lock (synchronizationRoot)
            {
                loadedDatabases.Remove(databaseName);
            }
        }
        finally
        {
            loadGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task DeleteTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        await loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await LoadDatabaseCoreAsync(databaseName, cancellationToken).ConfigureAwait(false);
            KustoLocoLocalQueryEngine engine = GetOrCreateEngine(databaseName);
            await engine.DeleteTableAsync(tableName, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            loadGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<KustoQueryResult> ExecuteAsync(
        KustoLocalQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureDatabaseLoadedAsync(request.DatabaseName, cancellationToken).ConfigureAwait(false);
        KustoLocoLocalQueryEngine engine = GetOrCreateEngine(request.DatabaseName);
        return await engine.ExecuteAsync(request.QueryText, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (synchronizationRoot)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            foreach (KustoLocoLocalQueryEngine engine in engines.Values)
            {
                engine.Dispose();
            }

            engines.Clear();
            loadedDatabases.Clear();
        }

        loadGate.Dispose();
    }

    private async Task EnsureDatabaseLoadedAsync(
        string databaseName,
        CancellationToken cancellationToken)
    {
        if (store is null || IsDatabaseLoaded(databaseName))
        {
            return;
        }

        await loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await LoadDatabaseCoreAsync(databaseName, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            loadGate.Release();
        }
    }

    private async Task LoadDatabaseCoreAsync(string databaseName, CancellationToken cancellationToken)
    {
        if (store is null || IsDatabaseLoaded(databaseName))
        {
            return;
        }

        KustoLocalDatabaseInfo? database = (await store
            .GetDatabasesAsync(cancellationToken)
            .ConfigureAwait(false))
            .FirstOrDefault(candidate => string.Equals(
                candidate.Name,
                databaseName,
                StringComparison.Ordinal));
        KustoLocoLocalQueryEngine engine = GetOrCreateEngine(databaseName);
        if (database is not null)
        {
            foreach (KustoLocalTableInfo tableInfo in database.Tables)
            {
                await LoadTableAsync(engine, databaseName, tableInfo.Name, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        lock (synchronizationRoot)
        {
            loadedDatabases.Add(databaseName);
        }
    }

    private async Task LoadTableAsync(
        KustoLocoLocalQueryEngine engine,
        string databaseName,
        string tableName,
        CancellationToken cancellationToken)
    {
        KustoLocalTable? table = await store!
            .ReadTableAsync(databaseName, tableName, cancellationToken)
            .ConfigureAwait(false);
        if (table is not null)
        {
            await engine
                .ReplaceTableAsync(table.Name, table.Columns, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private KustoLocoLocalQueryEngine GetOrCreateEngine(string databaseName)
    {
        lock (synchronizationRoot)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!engines.TryGetValue(databaseName, out KustoLocoLocalQueryEngine? engine))
            {
                engine = new KustoLocoLocalQueryEngine();
                engines.Add(databaseName, engine);
            }

            return engine;
        }
    }

    private bool IsDatabaseLoaded(string databaseName)
    {
        lock (synchronizationRoot)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return loadedDatabases.Contains(databaseName);
        }
    }
}
