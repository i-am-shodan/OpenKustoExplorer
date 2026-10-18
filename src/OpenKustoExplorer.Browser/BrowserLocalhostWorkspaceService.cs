using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Kusto.Gateway.V1;

namespace OpenKustoExplorer.Browser;

/// <summary>
/// Proxies the shared Localhost workspace contract through the same-origin Web gateway.
/// </summary>
internal sealed class BrowserLocalhostWorkspaceService : IKustoLocalWorkspaceService, IKustoShardedQueryService
{
    private readonly KustoGatewayClient gatewayClient;
    private readonly Lock synchronizationRoot = new();
    private IReadOnlyList<KustoLocalDatabaseInfo> databases;

    private BrowserLocalhostWorkspaceService(
        KustoGatewayClient gatewayClient,
        IReadOnlyList<KustoLocalDatabaseInfo> databases)
    {
        this.gatewayClient = gatewayClient;
        this.databases = databases;
    }

    /// <inheritdoc />
    public async Task CreateDatabaseAsync(
        string databaseName,
        CancellationToken cancellationToken = default)
    {
        if (GetCachedDatabases().Any(database => string.Equals(
            database.Name,
            databaseName,
            StringComparison.Ordinal)))
        {
            return;
        }

        SetCachedDatabases(await gatewayClient
            .CreateLocalDatabaseAsync(databaseName, cancellationToken)
            .ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task DeleteDatabaseAsync(
        string databaseName,
        CancellationToken cancellationToken = default)
    {
        SetCachedDatabases(await gatewayClient
            .DeleteLocalDatabaseAsync(databaseName, cancellationToken)
            .ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task DeleteTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        SetCachedDatabases(await gatewayClient
            .DeleteLocalTableAsync(databaseName, tableName, cancellationToken)
            .ConfigureAwait(false));
    }

    /// <inheritdoc />
    public Task<KustoQueryResult> ExecuteAsync(
        KustoLocalQueryRequest request,
        CancellationToken cancellationToken = default)
        => gatewayClient.ExecuteLocalAsync(request, cancellationToken);

    /// <inheritdoc />
    public async Task<KustoShardedQueryResult> ExecuteAsync(
        KustoShardedQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        KustoShardedQueryResult result = await gatewayClient
            .ExecuteAsync(request, cancellationToken)
            .ConfigureAwait(false);
        if (request.DestinationDatabaseName is not null)
        {
            SetCachedDatabases(await gatewayClient
                .GetLocalDatabasesAsync(cancellationToken)
                .ConfigureAwait(false));
        }

        return result;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<KustoLocalDatabaseInfo>> GetDatabasesAsync(
        CancellationToken cancellationToken = default)
        => Task.FromResult(GetCachedDatabases());

    /// <inheritdoc />
    public async Task<KustoLocalTableInfo> ImportAsync(
        Stream source,
        KustoLocalImportRequest request,
        CancellationToken cancellationToken = default)
    {
        KustoLocalTableInfo table = await gatewayClient
            .ImportLocalAsync(source, request, cancellationToken)
            .ConfigureAwait(false);
        SetCachedDatabases(await gatewayClient.GetLocalDatabasesAsync(cancellationToken).ConfigureAwait(false));
        return table;
    }

    /// <inheritdoc />
    public Task<KustoLocalTable?> ReadTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Browser Localhost table payload reads are server-owned.");

    /// <inheritdoc />
    public Task ReplaceTableAsync(KustoLocalTable table, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Browser Localhost table payload writes are server-owned.");

    /// <inheritdoc />
    public Task WriteTableAsync(KustoLocalTable table, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Browser Localhost table payload writes are server-owned.");

    /// <summary>
    /// Creates and preloads the authenticated user's Localhost catalog before Avalonia starts.
    /// </summary>
    /// <param name="gatewayClient">The authenticated same-origin gateway client.</param>
    /// <param name="cancellationToken">Cancels catalog preload.</param>
    /// <returns>The initialized Browser workspace adapter.</returns>
    internal static async Task<BrowserLocalhostWorkspaceService> CreateAsync(
        KustoGatewayClient gatewayClient,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(gatewayClient);
        IReadOnlyList<KustoLocalDatabaseInfo> initialDatabases = await gatewayClient
            .GetLocalDatabasesAsync(cancellationToken)
            .ConfigureAwait(false);
        return new BrowserLocalhostWorkspaceService(gatewayClient, initialDatabases);
    }

    /// <summary>
    /// Refreshes the preloaded synchronous catalog from the owner-scoped gateway.
    /// </summary>
    /// <param name="cancellationToken">Cancels the gateway request.</param>
    /// <returns>A task that completes after the cache is replaced.</returns>
    internal async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        SetCachedDatabases(await gatewayClient
            .GetLocalDatabasesAsync(cancellationToken)
            .ConfigureAwait(false));
    }

    private IReadOnlyList<KustoLocalDatabaseInfo> GetCachedDatabases()
    {
        lock (synchronizationRoot)
        {
            return databases;
        }
    }

    private void SetCachedDatabases(IReadOnlyList<KustoLocalDatabaseInfo> value)
    {
        lock (synchronizationRoot)
        {
            databases = value;
        }
    }
}
