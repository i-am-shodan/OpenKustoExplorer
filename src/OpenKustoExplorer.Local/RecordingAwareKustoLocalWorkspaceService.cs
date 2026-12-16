using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Application.Sessions;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Coordinates user-visible Localhost mutations with recorded-investigation ownership.
/// </summary>
public sealed class RecordingAwareKustoLocalWorkspaceService : IKustoLocalWorkspaceService
{
    private readonly Func<CancellationToken, Task<IKustoRecordedSessionArchiveStore>> getRecordingStoreAsync;
    private readonly IKustoLocalWorkspaceService workspace;

    /// <summary>
    /// Initializes a new instance of the <see cref="RecordingAwareKustoLocalWorkspaceService"/> class.
    /// </summary>
    /// <param name="workspace">The raw workspace used internally by the recording store.</param>
    /// <param name="getRecordingStoreAsync">Resolves the recording store belonging to this workspace.</param>
    public RecordingAwareKustoLocalWorkspaceService(
        IKustoLocalWorkspaceService workspace,
        Func<CancellationToken, Task<IKustoRecordedSessionArchiveStore>> getRecordingStoreAsync)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(getRecordingStoreAsync);
        this.workspace = workspace;
        this.getRecordingStoreAsync = getRecordingStoreAsync;
    }

    /// <inheritdoc />
    public Task CreateDatabaseAsync(string databaseName, CancellationToken cancellationToken = default)
    {
        ValidatePublicDatabaseName(databaseName);
        return workspace.CreateDatabaseAsync(databaseName, cancellationToken);
    }

    /// <inheritdoc />
    public async Task DeleteDatabaseAsync(string databaseName, CancellationToken cancellationToken = default)
    {
        ValidatePublicDatabaseName(databaseName);
        IKustoRecordedSessionArchiveStore store = await getRecordingStoreAsync(cancellationToken).ConfigureAwait(false);
        KustoRecordedSession? session = await FindSessionAsync(store, databaseName, cancellationToken).ConfigureAwait(false);
        if (session is not null)
        {
            EnsureStopped(session);
            await store.DeleteSessionAsync(session.Summary.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        await workspace.DeleteDatabaseAsync(databaseName, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ValidatePublicDatabaseName(databaseName);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        IKustoRecordedSessionArchiveStore store = await getRecordingStoreAsync(cancellationToken).ConfigureAwait(false);
        KustoRecordedSession? session = await FindSessionAsync(store, databaseName, cancellationToken).ConfigureAwait(false);
        KustoRecordedExecution? execution = session?.Executions.FirstOrDefault(candidate =>
            string.Equals(LocalhostKustoRecordedSessionStore.GetResultTableName(candidate.Sequence), tableName, StringComparison.Ordinal));
        if (session is not null && execution is not null)
        {
            EnsureStopped(session);
            await store.DeleteExecutionAsync(execution.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        await workspace.DeleteTableAsync(databaseName, tableName, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<KustoQueryResult> ExecuteAsync(KustoLocalQueryRequest request, CancellationToken cancellationToken = default)
        => workspace.ExecuteAsync(request, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KustoLocalDatabaseInfo>> GetDatabasesAsync(CancellationToken cancellationToken = default)
        => workspace.GetDatabasesAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<KustoLocalTableInfo> ImportAsync(
        Stream source,
        KustoLocalImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureWritableTableAsync(request.DatabaseName, request.TableName, cancellationToken).ConfigureAwait(false);
        return await workspace.ImportAsync(source, request, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<KustoLocalTable?> ReadTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default)
        => workspace.ReadTableAsync(databaseName, tableName, cancellationToken);

    /// <inheritdoc />
    public async Task ReplaceTableAsync(KustoLocalTable table, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        await EnsureWritableTableAsync(table.DatabaseName, table.Name, cancellationToken).ConfigureAwait(false);
        await workspace.ReplaceTableAsync(table, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task WriteTableAsync(KustoLocalTable table, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        await EnsureWritableTableAsync(table.DatabaseName, table.Name, cancellationToken).ConfigureAwait(false);
        await workspace.WriteTableAsync(table, cancellationToken).ConfigureAwait(false);
    }

    private static void EnsureStopped(KustoRecordedSession session)
    {
        if (session.Periods.Any(period => period.StoppedAtUtc is null))
        {
            throw new InvalidOperationException("Stop recording before deleting investigation data.");
        }
    }

    private static async Task<KustoRecordedSession?> FindSessionAsync(
        IKustoRecordedSessionArchiveStore store,
        string databaseName,
        CancellationToken cancellationToken)
    {
        KustoRecordedSessionSummary? summary = (await store.GetSessionsAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(candidate => string.Equals(candidate.Name, databaseName, StringComparison.Ordinal));
        return summary is null
            ? null
            : await store.GetSessionAsync(summary.Id, cancellationToken).ConfigureAwait(false);
    }

    private static void ValidatePublicDatabaseName(string databaseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        if (databaseName.StartsWith("__oke_", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Internal Localhost databases cannot be changed through Explorer.");
        }
    }

    private async Task EnsureWritableTableAsync(string databaseName, string tableName, CancellationToken cancellationToken)
    {
        ValidatePublicDatabaseName(databaseName);
        IKustoRecordedSessionArchiveStore store = await getRecordingStoreAsync(cancellationToken).ConfigureAwait(false);
        KustoRecordedSession? session = await FindSessionAsync(store, databaseName, cancellationToken).ConfigureAwait(false);
        if (session is not null && tableName.StartsWith("Query_", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Recorded result tables cannot be overwritten. Delete the recorded query first.");
        }
    }
}
