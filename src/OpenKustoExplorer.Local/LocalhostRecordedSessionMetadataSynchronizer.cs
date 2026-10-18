using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Application.Sessions;
using OpenKustoExplorer.Portable.Sessions;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Validates recording metadata and synchronizes its visible Localhost databases and tables.
/// </summary>
public static class LocalhostRecordedSessionMetadataSynchronizer
{
    /// <summary>
    /// Loads the owner-scoped recording metadata document.
    /// </summary>
    /// <param name="workspace">The owner-scoped Localhost workspace.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The metadata JSON, or <see langword="null"/>.</returns>
    public static Task<string?> LoadAsync(
        IKustoLocalWorkspaceService workspace,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        return new LocalhostRecordedSessionMetadataPersistence(workspace).LoadAsync(cancellationToken);
    }

    /// <summary>
    /// Synchronizes one complete recording metadata document and commits it after visible tables.
    /// </summary>
    /// <param name="workspace">The owner-scoped Localhost workspace.</param>
    /// <param name="metadataJson">The complete portable metadata document.</param>
    /// <param name="cancellationToken">Cancels synchronization.</param>
    /// <returns>A task that completes after metadata commits.</returns>
    public static async Task SaveAsync(
        IKustoLocalWorkspaceService workspace,
        string metadataJson,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(metadataJson);
        KustoRecordedSession[] previousSessions = await ReadSessionsAsync(
            await LoadAsync(workspace, cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);
        MetadataBuffer validatedMetadata = new(metadataJson);
        using KustoRecordedSessionMetadataStore validatedStore = await KustoRecordedSessionMetadataStore
            .CreateAsync(validatedMetadata, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        KustoRecordedSession[] sessions = await ReadSessionsAsync(validatedStore, cancellationToken)
            .ConfigureAwait(false);
        await ValidateNewDatabaseNamesAsync(
            workspace,
            previousSessions,
            sessions,
            cancellationToken).ConfigureAwait(false);
        try
        {
            await SynchronizeSessionsAsync(workspace, sessions, cancellationToken).ConfigureAwait(false);
            await DeleteRemovedSessionsAsync(
                workspace,
                previousSessions,
                sessions,
                cancellationToken).ConfigureAwait(false);
            await new LocalhostRecordedSessionMetadataPersistence(workspace)
                .SaveAsync(validatedMetadata.Json, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception synchronizationException)
        {
            try
            {
                await SynchronizeSessionsAsync(
                    workspace,
                    previousSessions,
                    CancellationToken.None).ConfigureAwait(false);
                await DeleteRemovedSessionsAsync(
                    workspace,
                    sessions,
                    previousSessions,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception rollbackException)
            {
                throw new AggregateException(
                    "Recorded-investigation synchronization failed and visible Localhost data could not be restored.",
                    synchronizationException,
                    rollbackException);
            }

            throw;
        }
    }

    private static async Task DeleteRemovedSessionsAsync(
        IKustoLocalWorkspaceService workspace,
        IEnumerable<KustoRecordedSession> deletionCandidates,
        IEnumerable<KustoRecordedSession> retainedSessions,
        CancellationToken cancellationToken)
    {
        HashSet<string> retainedDatabaseNames = new(
            retainedSessions.Select(session => session.Summary.Name),
            StringComparer.OrdinalIgnoreCase);
        foreach (KustoRecordedSession removed in deletionCandidates.Where(
            session => !retainedDatabaseNames.Contains(session.Summary.Name)))
        {
            await workspace.DeleteDatabaseAsync(removed.Summary.Name, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task SynchronizeSessionsAsync(
        IKustoLocalWorkspaceService workspace,
        IEnumerable<KustoRecordedSession> sessions,
        CancellationToken cancellationToken)
    {
        foreach (KustoRecordedSession session in sessions)
        {
            await SynchronizeSessionAsync(workspace, session, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<KustoRecordedSession[]> ReadSessionsAsync(
        KustoRecordedSessionMetadataStore store,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<KustoRecordedSessionSummary> summaries = await store
            .GetSessionsAsync(cancellationToken)
            .ConfigureAwait(false);
        List<KustoRecordedSession> sessions = new(summaries.Count);
        foreach (KustoRecordedSessionSummary summary in summaries)
        {
            sessions.Add(await store.GetSessionAsync(summary.Id, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("The recording metadata contains a missing investigation."));
        }

        return sessions.ToArray();
    }

    private static async Task<KustoRecordedSession[]> ReadSessionsAsync(
        string? metadataJson,
        CancellationToken cancellationToken)
    {
        if (metadataJson is null)
        {
            return [];
        }

        using KustoRecordedSessionMetadataStore store = await KustoRecordedSessionMetadataStore
            .CreateAsync(new MetadataBuffer(metadataJson), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return await ReadSessionsAsync(store, cancellationToken).ConfigureAwait(false);
    }

    private static async Task SynchronizeSessionAsync(
        IKustoLocalWorkspaceService workspace,
        KustoRecordedSession session,
        CancellationToken cancellationToken)
    {
        await workspace.CreateDatabaseAsync(session.Summary.Name, cancellationToken).ConfigureAwait(false);
        HashSet<string> expectedTables = new(StringComparer.Ordinal);
        foreach (KustoRecordedExecution execution in session.Executions.Where(
            execution => execution.Status == KustoRecordedExecutionStatus.Succeeded
                && execution.Result is { Tables.Count: > 0 }))
        {
            string tableName = LocalhostKustoRecordedSessionStore.GetResultTableName(execution.Sequence);
            expectedTables.Add(tableName);
            await workspace.ReplaceTableAsync(
                KustoResultLocalTableMapper.Create(
                    session.Summary.Name,
                    tableName,
                    execution.Result!.Tables[0]),
                cancellationToken).ConfigureAwait(false);
        }

        KustoLocalDatabaseInfo database = (await workspace.GetDatabasesAsync(cancellationToken)
            .ConfigureAwait(false)).Single(candidate => string.Equals(
                candidate.Name,
                session.Summary.Name,
                StringComparison.Ordinal));
        foreach (KustoLocalTableInfo table in database.Tables.Where(table =>
            table.Name.StartsWith("Query_", StringComparison.Ordinal)
            && !expectedTables.Contains(table.Name)))
        {
            await workspace.DeleteTableAsync(
                database.Name,
                table.Name,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ValidateNewDatabaseNamesAsync(
        IKustoLocalWorkspaceService workspace,
        IEnumerable<KustoRecordedSession> previousSessions,
        IEnumerable<KustoRecordedSession> sessions,
        CancellationToken cancellationToken)
    {
        HashSet<string> previousNames = new(
            previousSessions.Select(session => session.Summary.Name),
            StringComparer.OrdinalIgnoreCase);
        HashSet<string> existingNames = new(
            (await workspace.GetDatabasesAsync(cancellationToken).ConfigureAwait(false))
                .Select(database => database.Name),
            StringComparer.OrdinalIgnoreCase);
        KustoRecordedSession? collision = sessions.FirstOrDefault(session =>
            !previousNames.Contains(session.Summary.Name)
            && existingNames.Contains(session.Summary.Name));
        if (collision is not null)
        {
            throw new InvalidOperationException(
                $"A Localhost database named '{collision.Summary.Name}' already exists.");
        }
    }

    private sealed class MetadataBuffer : IKustoRecordedSessionMetadataPersistence
    {
        internal MetadataBuffer(string json)
        {
            Json = json;
        }

        internal string Json { get; private set; }

        Task<string?> IKustoRecordedSessionMetadataPersistence.LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<string?>(Json);
        }

        Task IKustoRecordedSessionMetadataPersistence.SaveAsync(
            string metadataJson,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Json = metadataJson;
            return Task.CompletedTask;
        }
    }
}
