using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Application.Sessions;
using OpenKustoExplorer.Local;

namespace OpenKustoExplorer.Web.Kusto;

#pragma warning disable SA1202

/// <summary>
/// Owns one durable Localhost workspace per authenticated Web account.
/// </summary>
internal sealed class WebLocalhostWorkspaceRegistry : IDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<WorkspaceLease>> workspaces = new(StringComparer.Ordinal);
    private readonly string rootPath;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebLocalhostWorkspaceRegistry"/> class.
    /// </summary>
    /// <param name="configuration">The host configuration containing the optional durable root.</param>
    public WebLocalhostWorkspaceRegistry(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        rootPath = Path.GetFullPath(
            configuration["OpenKustoExplorer:LocalRoot"]
                ?? Environment.GetEnvironmentVariable("OPENKUSTO_LOCAL_ROOT")
                ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "OpenKustoExplorer",
                    "web-local-workspaces"));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        foreach (Lazy<WorkspaceLease> workspace in workspaces.Values)
        {
            if (workspace.IsValueCreated)
            {
                ((IDisposable)workspace.Value).Dispose();
            }
        }

        workspaces.Clear();
    }

    /// <summary>
    /// Gets or creates the durable workspace owned by one authenticated account.
    /// </summary>
    /// <param name="ownerId">The stable tenant-qualified account identifier.</param>
    /// <returns>The owner-isolated workspace service.</returns>
    internal IKustoLocalWorkspaceService GetWorkspace(string ownerId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        return GetOrCreateWorkspace(ownerId).Service;
    }

    /// <summary>
    /// Gets or creates the durable recorded-session store owned by one authenticated account.
    /// </summary>
    /// <param name="ownerId">The stable tenant-qualified account identifier.</param>
    /// <param name="cancellationToken">Cancels store initialization.</param>
    /// <returns>The owner-scoped Localhost recording store.</returns>
    internal Task<IKustoRecordedSessionArchiveStore> GetRecordedSessionStoreAsync(
        string ownerId,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        return GetOrCreateWorkspace(ownerId)
            .GetRecordedSessionStoreAsync(cancellationToken);
    }

    private static string ComputeOwnerKey(string ownerId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(ownerId));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private WorkspaceLease CreateWorkspace(string ownerId)
    {
        string workspacePath = Path.Combine(rootPath, ComputeOwnerKey(ownerId));
        FileKustoLocalDatabaseStore store = new(workspacePath);
        KustoLocoLocalQueryService queryService = new(store);
        KustoLocalWorkspaceService service = new(store, queryService, new KustoLocoLocalDataImporter());
        return new WorkspaceLease(store, queryService, service);
    }

    private WorkspaceLease GetOrCreateWorkspace(string ownerId)
    {
        return workspaces.GetOrAdd(
            ownerId,
            owner => new Lazy<WorkspaceLease>(() => CreateWorkspace(owner), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    private sealed class WorkspaceLease : IDisposable
    {
        private readonly SemaphoreSlim recordingStoreGate = new(1, 1);
        private readonly FileKustoLocalDatabaseStore store;
        private readonly KustoLocoLocalQueryService queryService;
        private readonly IKustoLocalWorkspaceService workspace;
        private LocalhostKustoRecordedSessionStore? recordedSessionStore;

        internal WorkspaceLease(
            FileKustoLocalDatabaseStore store,
            KustoLocoLocalQueryService queryService,
            IKustoLocalWorkspaceService service)
        {
            this.store = store;
            this.queryService = queryService;
            workspace = service;
            Service = new RecordingAwareKustoLocalWorkspaceService(service, GetRecordedSessionStoreAsync);
        }

        internal IKustoLocalWorkspaceService Service { get; }

        internal async Task<IKustoRecordedSessionArchiveStore> GetRecordedSessionStoreAsync(
            CancellationToken cancellationToken)
        {
            if (recordedSessionStore is not null)
            {
                return recordedSessionStore;
            }

            await recordingStoreGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                recordedSessionStore ??= await LocalhostKustoRecordedSessionStore
                    .CreateAsync(workspace, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                return recordedSessionStore;
            }
            finally
            {
                recordingStoreGate.Release();
            }
        }

        void IDisposable.Dispose()
        {
            recordedSessionStore?.Dispose();
            recordingStoreGate.Dispose();
            queryService.Dispose();
            store.Dispose();
        }
    }
}

#pragma warning restore SA1202
