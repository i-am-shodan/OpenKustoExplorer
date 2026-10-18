using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Application.Sessions;
using OpenKustoExplorer.Portable.Sessions;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Persists recorded investigations as Localhost databases with queryable primary-result tables.
/// </summary>
public sealed class LocalhostKustoRecordedSessionStore : IKustoRecordedSessionArchiveStore, IDisposable
{
    private readonly KustoRecordedSessionMetadataStore metadataStore;
    private readonly SemaphoreSlim mutationGate = new(1, 1);
    private readonly IKustoLocalWorkspaceService workspace;
    private bool disposed;

    private LocalhostKustoRecordedSessionStore(
        IKustoLocalWorkspaceService workspace,
        KustoRecordedSessionMetadataStore metadataStore)
    {
        this.workspace = workspace;
        this.metadataStore = metadataStore;
    }

    /// <summary>
    /// Creates and recovers a Localhost-backed recording store.
    /// </summary>
    /// <param name="workspace">The durable Localhost workspace.</param>
    /// <param name="timeProvider">The optional application clock.</param>
    /// <param name="cancellationToken">Cancels initialization.</param>
    /// <returns>The initialized recording store.</returns>
    public static async Task<LocalhostKustoRecordedSessionStore> CreateAsync(
        IKustoLocalWorkspaceService workspace,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        LocalhostRecordedSessionMetadataPersistence metadataPersistence = new(workspace);
        string? metadataJson = await metadataPersistence.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (metadataJson is not null)
        {
            await LocalhostRecordedSessionMetadataSynchronizer
                .SaveAsync(workspace, metadataJson, cancellationToken)
                .ConfigureAwait(false);
        }

        KustoRecordedSessionMetadataStore loadedMetadataStore = await KustoRecordedSessionMetadataStore
            .CreateAsync(
                metadataPersistence,
                timeProvider,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return new LocalhostKustoRecordedSessionStore(workspace, loadedMetadataStore);
    }

    /// <inheritdoc />
    public async Task<KustoRecordingPeriod> CreateSessionAsync(
        string name,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        string databaseName = NormalizeDatabaseName(name);
        await mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureDatabaseNameAvailableAsync(databaseName, cancellationToken).ConfigureAwait(false);
            await workspace.CreateDatabaseAsync(databaseName, cancellationToken).ConfigureAwait(false);
            try
            {
                return await metadataStore
                    .CreateSessionAsync(databaseName, startedAtUtc, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                await workspace.DeleteDatabaseAsync(databaseName, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            mutationGate.Release();
        }
    }

    /// <inheritdoc />
    public Task<KustoRecordingPeriod> AppendSessionAsync(
        Guid sessionId,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken = default)
        => MutateAsync(() => metadataStore.AppendSessionAsync(sessionId, startedAtUtc, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task StopRecordingAsync(
        Guid periodId,
        DateTimeOffset stoppedAtUtc,
        CancellationToken cancellationToken = default)
        => MutateAsync(() => metadataStore.StopRecordingAsync(periodId, stoppedAtUtc, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task PauseRecordingAsync(
        Guid periodId,
        DateTimeOffset pausedAtUtc,
        IReadOnlyCollection<Guid> discardedExecutionIds,
        CancellationToken cancellationToken = default)
        => MutateAsync(
            () => metadataStore.PauseRecordingAsync(
                periodId,
                pausedAtUtc,
                discardedExecutionIds,
                cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    public Task<Guid> BeginExecutionAsync(
        KustoRecordedExecutionStart execution,
        CancellationToken cancellationToken = default)
        => MutateAsync(() => metadataStore.BeginExecutionAsync(execution, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public async Task CompleteExecutionAsync(
        Guid executionId,
        KustoRecordedExecutionCompletion completion,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(completion);
        await mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            KustoRecordedExecutionCompletion normalizedCompletion = await NormalizeCompletionAsync(
                completion,
                cancellationToken).ConfigureAwait(false);
            (KustoRecordedSession Session, KustoRecordedExecution Execution) owner = await FindExecutionAsync(
                executionId,
                cancellationToken).ConfigureAwait(false);
            if (owner.Execution.Status != KustoRecordedExecutionStatus.Running)
            {
                throw new InvalidOperationException("The recorded execution is not running.");
            }

            string? tableName = null;
            if (normalizedCompletion.Status == KustoRecordedExecutionStatus.Succeeded
                && normalizedCompletion.Result is { Tables.Count: > 0 })
            {
                tableName = GetResultTableName(owner.Execution.Sequence);
                await workspace.ReplaceTableAsync(
                    KustoResultLocalTableMapper.Create(
                        owner.Session.Summary.Name,
                        tableName,
                        normalizedCompletion.Result.Tables[0]),
                    cancellationToken).ConfigureAwait(false);
            }

            try
            {
                await metadataStore
                    .CompleteExecutionAsync(executionId, normalizedCompletion, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception completionException)
            {
                if (tableName is not null)
                {
                    await RemoveUncommittedResultTableAsync(
                        owner.Session.Summary.Name,
                        tableName,
                        completionException).ConfigureAwait(false);
                }

                throw;
            }
        }
        finally
        {
            mutationGate.Release();
        }
    }

    /// <inheritdoc />
    public Task<KustoRecordedMark> AddMarkAsync(
        Guid sessionId,
        KustoRecordedMarkKind kind,
        KustoRecordedValueCoordinate coordinate,
        DateTimeOffset createdAtUtc,
        CancellationToken cancellationToken = default)
        => MutateAsync(
            () => metadataStore.AddMarkAsync(
                sessionId,
                kind,
                coordinate,
                createdAtUtc,
                cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KustoRecordedMark>> AddMarksAsync(
        Guid sessionId,
        KustoRecordedMarkKind kind,
        IReadOnlyList<KustoRecordedValueCoordinate> coordinates,
        DateTimeOffset createdAtUtc,
        CancellationToken cancellationToken = default)
        => MutateAsync(
            () => metadataStore.AddMarksAsync(
                sessionId,
                kind,
                coordinates,
                createdAtUtc,
                cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    public Task RemoveMarkAsync(Guid markId, CancellationToken cancellationToken = default)
        => MutateAsync(() => metadataStore.RemoveMarkAsync(markId, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task SetEndpointAsync(
        Guid sessionId,
        KustoChainEndpointRole role,
        KustoRecordedValueCoordinate coordinate,
        CancellationToken cancellationToken = default)
        => MutateAsync(
            () => metadataStore.SetEndpointAsync(sessionId, role, coordinate, cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    public Task ClearEndpointAsync(
        Guid sessionId,
        KustoChainEndpointRole role,
        CancellationToken cancellationToken = default)
        => MutateAsync(
            () => metadataStore.ClearEndpointAsync(sessionId, role, cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KustoRecordedSessionSummary>> GetSessionsAsync(
        CancellationToken cancellationToken = default)
        => metadataStore.GetSessionsAsync(cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KustoRecordedInterest>> GetInterestsAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
        => metadataStore.GetInterestsAsync(sessionId, cancellationToken);

    /// <inheritdoc />
    public Task<KustoRecordedSession?> GetSessionAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
        => metadataStore.GetSessionAsync(sessionId, cancellationToken);

    /// <inheritdoc />
    public Task RenameExecutionAsync(
        Guid executionId,
        string displayName,
        CancellationToken cancellationToken = default)
        => MutateAsync(
            () => metadataStore.RenameExecutionAsync(executionId, displayName, cancellationToken),
            cancellationToken);

    /// <inheritdoc />
    public async Task DeleteExecutionAsync(
        Guid executionId,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            (KustoRecordedSession Session, KustoRecordedExecution Execution) owner = await FindExecutionAsync(
                executionId,
                cancellationToken).ConfigureAwait(false);
            await metadataStore.DeleteExecutionAsync(executionId, cancellationToken).ConfigureAwait(false);
            await workspace.DeleteTableAsync(
                owner.Session.Summary.Name,
                GetResultTableName(owner.Execution.Sequence),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            mutationGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task DeleteSessionAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            KustoRecordedSession session = await GetRequiredSessionAsync(sessionId, cancellationToken)
                .ConfigureAwait(false);
            await metadataStore.DeleteSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
            await workspace.DeleteDatabaseAsync(session.Summary.Name, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            mutationGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<KustoRecordedSessionSummary> ImportSessionCopyAsync(
        KustoRecordedSession source,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(source);
        await mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string importedName = await metadataStore
                .GetImportSessionCopyNameAsync(source.Summary.Name, cancellationToken)
                .ConfigureAwait(false);
            await EnsureDatabaseNameAvailableAsync(importedName, cancellationToken).ConfigureAwait(false);
            KustoRecordedSessionSummary? imported = null;
            try
            {
                await workspace.CreateDatabaseAsync(importedName, cancellationToken).ConfigureAwait(false);
                imported = await metadataStore
                    .ImportSessionCopyAsync(source, cancellationToken)
                    .ConfigureAwait(false);
                if (!string.Equals(imported.Name, importedName, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The imported investigation name changed during creation.");
                }

                KustoRecordedSession session = await GetRequiredSessionAsync(imported.Id, cancellationToken)
                    .ConfigureAwait(false);
                foreach (KustoRecordedExecution execution in session.Executions.Where(
                    execution => execution.Status == KustoRecordedExecutionStatus.Succeeded
                        && execution.Result is { Tables.Count: > 0 }))
                {
                    await workspace.ReplaceTableAsync(
                        KustoResultLocalTableMapper.Create(
                            imported.Name,
                            GetResultTableName(execution.Sequence),
                            execution.Result!.Tables[0]),
                        cancellationToken).ConfigureAwait(false);
                }

                return imported;
            }
            catch (Exception importException)
            {
                await CleanupFailedImportAsync(imported, importedName, importException).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            mutationGate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        metadataStore.Dispose();
        mutationGate.Dispose();
    }

    /// <summary>
    /// Gets the stable visible result table name for one execution sequence.
    /// </summary>
    /// <param name="sequence">The one-based investigation sequence.</param>
    /// <returns>The visible Localhost table name.</returns>
    internal static string GetResultTableName(long sequence) => $"Query_{sequence:D6}";

    private static string NormalizeDatabaseName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string normalized = name.Trim();
        if (normalized.StartsWith("__oke_", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Investigation names cannot use the reserved __oke_ prefix.", nameof(name));
        }

        return normalized;
    }

    private async Task<KustoRecordedExecutionCompletion> NormalizeCompletionAsync(
        KustoRecordedExecutionCompletion completion,
        CancellationToken cancellationToken)
    {
        if (completion.Result is not KustoQueryResult result)
        {
            return completion;
        }

        KustoQueryResult primaryResult = await metadataStore
            .LimitResultAsync(result, cancellationToken)
            .ConfigureAwait(false);
        return new KustoRecordedExecutionCompletion(
            completion.Status,
            completion.CompletedAtUtc,
            primaryResult,
            completion.ErrorMessage);
    }

    private async Task EnsureDatabaseNameAvailableAsync(
        string databaseName,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<KustoLocalDatabaseInfo> databases = await workspace
            .GetDatabasesAsync(cancellationToken)
            .ConfigureAwait(false);
        if (databases.Any(database => string.Equals(
                database.Name,
                databaseName,
                StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"A Localhost database named '{databaseName}' already exists.");
        }
    }

    private async Task CleanupFailedImportAsync(
        KustoRecordedSessionSummary? imported,
        string importedName,
        Exception importException)
    {
        List<Exception> failures = [importException];
        try
        {
            Guid? importedId = imported?.Id
                ?? (await metadataStore.GetSessionsAsync(CancellationToken.None).ConfigureAwait(false))
                    .FirstOrDefault(session => string.Equals(
                        session.Name,
                        importedName,
                        StringComparison.Ordinal))
                    ?.Id;
            if (importedId is Guid sessionId)
            {
                await metadataStore.DeleteSessionAsync(sessionId, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception cleanupException)
        {
            failures.Add(cleanupException);
        }

        try
        {
            await workspace.DeleteDatabaseAsync(importedName, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception cleanupException)
        {
            failures.Add(cleanupException);
        }

        if (failures.Count > 1)
        {
            throw new AggregateException(
                "Recorded-session import failed and its partial Localhost state could not be removed.",
                failures);
        }
    }

    private async Task<(KustoRecordedSession Session, KustoRecordedExecution Execution)> FindExecutionAsync(
        Guid executionId,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<KustoRecordedSessionSummary> sessions = await metadataStore
            .GetSessionsAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (KustoRecordedSessionSummary summary in sessions)
        {
            KustoRecordedSession? session = await metadataStore
                .GetSessionAsync(summary.Id, cancellationToken)
                .ConfigureAwait(false);
            KustoRecordedExecution? execution = session?.Executions.FirstOrDefault(
                candidate => candidate.Id == executionId);
            if (session is not null && execution is not null)
            {
                return (session, execution);
            }
        }

        throw new InvalidOperationException("The recorded execution does not exist.");
    }

    private async Task RemoveUncommittedResultTableAsync(
        string databaseName,
        string tableName,
        Exception completionException)
    {
        try
        {
            await workspace.DeleteTableAsync(
                databaseName,
                tableName,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception cleanupException)
        {
            throw new AggregateException(
                "Recording completion failed and its uncommitted result table could not be removed.",
                completionException,
                cleanupException);
        }
    }

    private async Task<KustoRecordedSession> GetRequiredSessionAsync(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        return await metadataStore.GetSessionAsync(sessionId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The recorded investigation does not exist.");
    }

    private async Task MutateAsync(Func<Task> mutation, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await mutation().ConfigureAwait(false);
        }
        finally
        {
            mutationGate.Release();
        }
    }

    private async Task<T> MutateAsync<T>(Func<Task<T>> mutation, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await mutation().ConfigureAwait(false);
        }
        finally
        {
            mutationGate.Release();
        }
    }
}
