using System.Text.Json.Nodes;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Application.Sessions;
using OpenKustoExplorer.Local;
using OpenKustoExplorer.Portable.Sessions;

namespace OpenKustoExplorer.Local.Tests;

/// <summary>
/// Verifies recorded investigations persisted as Localhost databases and query tables.
/// </summary>
public sealed class LocalhostKustoRecordedSessionStoreTests
{
    /// <summary>
    /// Verifies five successful queries create five durable tables while metadata and annotations survive reopen.
    /// </summary>
    /// <returns>A task that completes after the reopened investigation is inspected.</returns>
    [Fact]
    public async Task FiveQueriesCreateFiveTablesAndSurviveReopen()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-Recording-{Guid.NewGuid():N}");
        Guid sessionId;
        Guid markedExecutionId;
        try
        {
            using (FileKustoLocalDatabaseStore databaseStore = new(rootPath))
            using (KustoLocoLocalQueryService queryService = new(databaseStore))
            {
                KustoLocalWorkspaceService workspace = new(
                    databaseStore,
                    queryService,
                    new KustoLocoLocalDataImporter());
                using LocalhostKustoRecordedSessionStore recordingStore = await LocalhostKustoRecordedSessionStore
                    .CreateAsync(workspace);
                KustoRecordingPeriod period = await recordingStore.CreateSessionAsync(
                    "Case A",
                    DateTimeOffset.UtcNow);
                sessionId = period.SessionId;
                markedExecutionId = Guid.Empty;
                for (int sequence = 1; sequence <= 5; sequence++)
                {
                    Guid executionId = await recordingStore.BeginExecutionAsync(CreateExecutionStart(
                        period.Id,
                        sequence));
                    markedExecutionId = executionId;
                    await recordingStore.CompleteExecutionAsync(
                        executionId,
                        CreateSuccessfulCompletion(sequence));
                }

                Guid failedExecutionId = await recordingStore.BeginExecutionAsync(CreateExecutionStart(period.Id, 6));
                await recordingStore.CompleteExecutionAsync(
                    failedExecutionId,
                    new KustoRecordedExecutionCompletion(
                        KustoRecordedExecutionStatus.Failed,
                        DateTimeOffset.UtcNow,
                        null,
                        "Synthetic failure"));
                KustoRecordedValueCoordinate coordinate = new(markedExecutionId, 0, 0, 0);
                await recordingStore.AddMarkAsync(
                    sessionId,
                    KustoRecordedMarkKind.Cell,
                    coordinate,
                    DateTimeOffset.UtcNow);
                await recordingStore.SetEndpointAsync(
                    sessionId,
                    KustoChainEndpointRole.Start,
                    coordinate);
                await recordingStore.StopRecordingAsync(period.Id, DateTimeOffset.UtcNow);

                KustoLocalDatabaseInfo investigation = Assert.Single(await workspace.GetDatabasesAsync());
                Assert.Equal("Case A", investigation.Name);
                Assert.Equal(
                    ["Query_000001", "Query_000002", "Query_000003", "Query_000004", "Query_000005"],
                    investigation.Tables.Select(table => table.Name));
                KustoLocalTable metadata = Assert.IsType<KustoLocalTable>(await workspace.ReadTableAsync(
                    "__oke_recordings",
                    "__oke_recording_metadata"));
                AssertMetadataContainsNoResultRows(Assert.IsType<string>(metadata.Columns[0].Values[0]));
            }

            using FileKustoLocalDatabaseStore reopenedDatabaseStore = new(rootPath);
            using KustoLocoLocalQueryService reopenedQueryService = new(reopenedDatabaseStore);
            KustoLocalWorkspaceService reopenedWorkspace = new(
                reopenedDatabaseStore,
                reopenedQueryService,
                new KustoLocoLocalDataImporter());
            using LocalhostKustoRecordedSessionStore reopenedRecordingStore = await LocalhostKustoRecordedSessionStore
                .CreateAsync(reopenedWorkspace);

            KustoRecordedSession reopened = Assert.IsType<KustoRecordedSession>(
                await reopenedRecordingStore.GetSessionAsync(sessionId));
            KustoQueryResult tableResult = await reopenedWorkspace.ExecuteAsync(
                new KustoLocalQueryRequest("Case A", "Query_000005"));

            Assert.Equal(6, reopened.Executions.Count);
            Assert.Equal(KustoDataSourceKind.Localhost, reopened.Executions[0].Target.Kind);
            Assert.Single(reopened.Marks);
            Assert.Single(reopened.Endpoints);
            Assert.Equal("5", Assert.Single(Assert.Single(tableResult.Tables).Rows).Values[0]);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies durable query tables obey capture budgets before and after recording-store recovery.
    /// </summary>
    /// <param name="sourceRowCount">The number of rows returned by the original query.</param>
    /// <param name="valueLength">The string length used to exercise the payload budget.</param>
    /// <param name="retainedRowCount">The expected number of complete retained rows.</param>
    /// <param name="simulateLegacyPayload">Whether an old oversized typed payload is restored before reopening.</param>
    /// <returns>A task that completes after the bounded result is reopened.</returns>
    [Theory]
    [InlineData(600, 8, 500, false)]
    [InlineData(3, 250_000, 1, false)]
    [InlineData(600, 8, 500, true)]
    [InlineData(3, 250_000, 1, true)]
    public async Task CapturedTablePreservesRowAndByteBudgetsAfterReopen(
        int sourceRowCount,
        int valueLength,
        int retainedRowCount,
        bool simulateLegacyPayload)
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-RecordingLimits-{Guid.NewGuid():N}");
        DateTimeOffset startedAtUtc = new(2026, 10, 15, 0, 0, 0, TimeSpan.Zero);
        Guid sessionId;
        try
        {
            using (FileKustoLocalDatabaseStore databaseStore = new(rootPath))
            using (KustoLocoLocalQueryService queryService = new(databaseStore))
            {
                KustoLocalWorkspaceService workspace = new(databaseStore, queryService, new KustoLocoLocalDataImporter());
                using LocalhostKustoRecordedSessionStore recordingStore = await LocalhostKustoRecordedSessionStore
                    .CreateAsync(workspace);
                KustoRecordingPeriod period = await recordingStore.CreateSessionAsync("Bounded capture", startedAtUtc);
                sessionId = period.SessionId;
                Guid executionId = await recordingStore.BeginExecutionAsync(new KustoRecordedExecutionStart(
                    period.Id,
                    Guid.NewGuid(),
                    "Bounded query",
                    KustoDataSourceTarget.CreateLocalhost("Scratch"),
                    "Events | project Value",
                    startedAtUtc.AddSeconds(1),
                    [],
                    null));
                string value = new('x', valueLength);
                KustoQueryResult result = new(
                    [
                        new KustoResultTable(
                        "PrimaryResult",
                        [new KustoResultColumn("Value", "string")],
                        Enumerable.Range(0, sourceRowCount).Select(_ => new KustoResultRow([value]))),
                    ],
                    TimeSpan.FromSeconds(1));

                await recordingStore.CompleteExecutionAsync(
                    executionId,
                    new KustoRecordedExecutionCompletion(
                        KustoRecordedExecutionStatus.Succeeded,
                        startedAtUtc.AddSeconds(2),
                        result,
                        null));
                await recordingStore.StopRecordingAsync(period.Id, startedAtUtc.AddSeconds(3));

                KustoLocalTable persisted = Assert.IsType<KustoLocalTable>(await workspace.ReadTableAsync(
                    "Bounded capture",
                    "Query_000001"));
                Assert.Equal(retainedRowCount, persisted.RowCount);
                if (simulateLegacyPayload)
                {
                    await workspace.ReplaceTableAsync(new KustoLocalTable(
                        "Bounded capture",
                        "Query_000001",
                        [new KustoLocalColumn("Value", typeof(string), Enumerable.Repeat(value, sourceRowCount))]));
                }
            }

            using FileKustoLocalDatabaseStore reopenedDatabaseStore = new(rootPath);
            using KustoLocoLocalQueryService reopenedQueryService = new(reopenedDatabaseStore);
            KustoLocalWorkspaceService reopenedWorkspace = new(
                reopenedDatabaseStore,
                reopenedQueryService,
                new KustoLocoLocalDataImporter());
            using LocalhostKustoRecordedSessionStore reopenedRecordingStore = await LocalhostKustoRecordedSessionStore
                .CreateAsync(reopenedWorkspace);

            KustoRecordedSession reopened = Assert.IsType<KustoRecordedSession>(
                await reopenedRecordingStore.GetSessionAsync(sessionId));
            KustoQueryResult retained = Assert.IsType<KustoQueryResult>(Assert.Single(reopened.Executions).Result);
            Assert.Equal(retainedRowCount, Assert.Single(retained.Tables).Rows.Count);
            Assert.Equal(KustoQueryResultCompleteness.RecordLimitReached, retained.Completeness);
            KustoLocalTable reopenedTable = Assert.IsType<KustoLocalTable>(await reopenedWorkspace.ReadTableAsync(
                "Bounded capture",
                "Query_000001"));
            Assert.Equal(retainedRowCount, reopenedTable.RowCount);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies a duplicate completion is rejected without replacing or deleting an already committed capture.
    /// </summary>
    /// <returns>A task that completes after the original payload and metadata are checked.</returns>
    [Fact]
    public async Task DuplicateCompletionPreservesCommittedResultTable()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-RecordingDuplicate-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore databaseStore = new(rootPath);
            using KustoLocoLocalQueryService queryService = new(databaseStore);
            KustoLocalWorkspaceService workspace = new(databaseStore, queryService, new KustoLocoLocalDataImporter());
            using LocalhostKustoRecordedSessionStore recordingStore = await LocalhostKustoRecordedSessionStore
                .CreateAsync(workspace);
            KustoRecordingPeriod period = await recordingStore.CreateSessionAsync(
                "Duplicate completion",
                new DateTimeOffset(2026, 10, 15, 0, 0, 0, TimeSpan.Zero));
            Guid executionId = await recordingStore.BeginExecutionAsync(CreateExecutionStart(period.Id, 1));
            await recordingStore.CompleteExecutionAsync(executionId, CreateSuccessfulCompletion(1));

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                recordingStore.CompleteExecutionAsync(executionId, CreateSuccessfulCompletion(2)));

            Assert.Contains("not running", exception.Message, StringComparison.Ordinal);
            KustoLocalTable persisted = Assert.IsType<KustoLocalTable>(await workspace.ReadTableAsync(
                "Duplicate completion",
                "Query_000001"));
            Assert.Equal(1L, Assert.Single(persisted.Columns[0].Values));
            KustoRecordedSession session = Assert.IsType<KustoRecordedSession>(
                await recordingStore.GetSessionAsync(period.SessionId));
            KustoRecordedExecution execution = Assert.Single(session.Executions);
            Assert.Equal(KustoRecordedExecutionStatus.Succeeded, execution.Status);
            Assert.Equal("1", Assert.Single(Assert.Single(execution.Result!.Tables).Rows).Values[0]);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies public mutation paths cannot overwrite captures or claim future capture-table names.
    /// </summary>
    /// <param name="operation">The user-visible mutation path.</param>
    /// <param name="tableName">An existing or reserved future capture-table name.</param>
    /// <returns>A task that completes after the capture remains unchanged.</returns>
    [Theory]
    [InlineData("replace", "Query_000001")]
    [InlineData("write", "Query_000001")]
    [InlineData("import", "Query_000001")]
    [InlineData("replace", "Query_000002")]
    [InlineData("write", "Query_000002")]
    [InlineData("import", "Query_000002")]
    public async Task ManagedCaptureTablesRejectPublicOverwrite(string operation, string tableName)
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-RecordingOwnership-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore databaseStore = new(rootPath);
            using KustoLocoLocalQueryService queryService = new(databaseStore);
            KustoLocalWorkspaceService rawWorkspace = new(databaseStore, queryService, new KustoLocoLocalDataImporter());
            using LocalhostKustoRecordedSessionStore recordingStore = await LocalhostKustoRecordedSessionStore.CreateAsync(rawWorkspace);
            KustoRecordingPeriod period = await recordingStore.CreateSessionAsync(
                "Protected capture",
                new DateTimeOffset(2026, 10, 15, 0, 0, 0, TimeSpan.Zero));
            Guid executionId = await recordingStore.BeginExecutionAsync(CreateExecutionStart(period.Id, 1));
            await recordingStore.CompleteExecutionAsync(executionId, CreateSuccessfulCompletion(1));
            await recordingStore.StopRecordingAsync(period.Id, new DateTimeOffset(2026, 10, 15, 0, 0, 3, TimeSpan.Zero));
            RecordingAwareKustoLocalWorkspaceService workspace = new(
                rawWorkspace,
                _ => Task.FromResult<IKustoRecordedSessionArchiveStore>(recordingStore));
            KustoLocalTable replacement = new("Protected capture", tableName, [new KustoLocalColumn("Value", typeof(long), [99L])]);
            await using MemoryStream source = new("Value\n99\n"u8.ToArray());
            Func<Task> overwrite = operation switch
            {
                "replace" => () => workspace.ReplaceTableAsync(replacement),
                "write" => () => workspace.WriteTableAsync(replacement),
                "import" => () => workspace.ImportAsync(
                    source,
                    new KustoLocalImportRequest("Protected capture", tableName, KustoLocalDataFormat.Csv)),
                _ => throw new ArgumentOutOfRangeException(nameof(operation)),
            };

            await Assert.ThrowsAsync<InvalidOperationException>(overwrite);

            KustoLocalTable retained = Assert.IsType<KustoLocalTable>(await workspace.ReadTableAsync("Protected capture", "Query_000001"));
            Assert.Equal(1L, Assert.Single(retained.Columns[0].Values));
            Assert.Single(Assert.Single(await workspace.GetDatabasesAsync()).Tables);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies a Localhost database name collision blocks investigation creation without modifying the database.
    /// </summary>
    /// <returns>A task that completes after creation is rejected.</returns>
    [Fact]
    public async Task CreateSessionRejectsExistingLocalhostDatabaseName()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-RecordingCollision-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore databaseStore = new(rootPath);
            using KustoLocoLocalQueryService queryService = new(databaseStore);
            KustoLocalWorkspaceService workspace = new(
                databaseStore,
                queryService,
                new KustoLocoLocalDataImporter());
            await workspace.CreateDatabaseAsync("Case A");
            using LocalhostKustoRecordedSessionStore recordingStore = await LocalhostKustoRecordedSessionStore
                .CreateAsync(workspace);

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                recordingStore.CreateSessionAsync("case a", DateTimeOffset.UtcNow));

            Assert.Contains("already exists", exception.Message, StringComparison.Ordinal);
            Assert.Equal("Case A", Assert.Single(await workspace.GetDatabasesAsync()).Name);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies an empty primary result creates a typed table while a success without a primary result does not.
    /// </summary>
    /// <returns>A task that completes after both executions are inspected.</returns>
    [Fact]
    public async Task EmptyPrimaryCreatesTableAndMissingPrimaryDoesNot()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-RecordingEmpty-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore databaseStore = new(rootPath);
            using KustoLocoLocalQueryService queryService = new(databaseStore);
            KustoLocalWorkspaceService workspace = new(
                databaseStore,
                queryService,
                new KustoLocoLocalDataImporter());
            using LocalhostKustoRecordedSessionStore recordingStore = await LocalhostKustoRecordedSessionStore
                .CreateAsync(workspace);
            KustoRecordingPeriod period = await recordingStore.CreateSessionAsync(
                "Empty results",
                DateTimeOffset.UtcNow);
            Guid emptyExecutionId = await recordingStore.BeginExecutionAsync(CreateExecutionStart(period.Id, 1));
            await recordingStore.CompleteExecutionAsync(
                emptyExecutionId,
                new KustoRecordedExecutionCompletion(
                    KustoRecordedExecutionStatus.Succeeded,
                    DateTimeOffset.UtcNow,
                    new KustoQueryResult(
                        [new KustoResultTable("PrimaryResult", [new KustoResultColumn("Value", "long")], [])],
                        TimeSpan.Zero),
                    null));
            Guid missingExecutionId = await recordingStore.BeginExecutionAsync(CreateExecutionStart(period.Id, 2));
            await recordingStore.CompleteExecutionAsync(
                missingExecutionId,
                new KustoRecordedExecutionCompletion(
                    KustoRecordedExecutionStatus.Succeeded,
                    DateTimeOffset.UtcNow,
                    new KustoQueryResult([], TimeSpan.Zero),
                    null));

            KustoLocalDatabaseInfo investigation = Assert.Single(await workspace.GetDatabasesAsync());
            Assert.Equal("Query_000001", Assert.Single(investigation.Tables).Name);
            KustoLocalTable table = Assert.IsType<KustoLocalTable>(
                await workspace.ReadTableAsync("Empty results", "Query_000001"));
            Assert.Equal(0, table.RowCount);
            Assert.Equal(typeof(long), Assert.Single(table.Columns).DataType);
            Assert.Equal(2, (await recordingStore.GetSessionAsync(period.SessionId))?.Executions.Count);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies a failed metadata commit restores the previous visible investigation tables.
    /// </summary>
    /// <returns>A task that completes after rollback is inspected.</returns>
    [Fact]
    public async Task MetadataCommitFailureRestoresPreviousVisibleState()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-RecordingRollback-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore databaseStore = new(rootPath);
            using KustoLocoLocalQueryService queryService = new(databaseStore);
            KustoLocalWorkspaceService workspace = new(
                databaseStore,
                queryService,
                new KustoLocoLocalDataImporter());
            MetadataBuffer metadataBuffer = new();
            using KustoRecordedSessionMetadataStore metadataStore = await KustoRecordedSessionMetadataStore
                .CreateAsync(metadataBuffer);
            KustoRecordingPeriod period = await metadataStore.CreateSessionAsync(
                "Rollback case",
                DateTimeOffset.UtcNow);
            Guid firstExecutionId = await metadataStore.BeginExecutionAsync(CreateExecutionStart(period.Id, 1));
            await metadataStore.CompleteExecutionAsync(firstExecutionId, CreateSuccessfulCompletion(1));
            await metadataStore.StopRecordingAsync(period.Id, DateTimeOffset.UtcNow);
            await LocalhostRecordedSessionMetadataSynchronizer.SaveAsync(workspace, metadataBuffer.Json);
            string previousMetadata = Assert.IsType<string>(
                await LocalhostRecordedSessionMetadataSynchronizer.LoadAsync(workspace));
            KustoRecordingPeriod secondPeriod = await metadataStore.AppendSessionAsync(
                period.SessionId,
                DateTimeOffset.UtcNow);
            Guid secondExecutionId = await metadataStore.BeginExecutionAsync(CreateExecutionStart(secondPeriod.Id, 2));
            await metadataStore.CompleteExecutionAsync(secondExecutionId, CreateSuccessfulCompletion(2));
            await metadataStore.StopRecordingAsync(secondPeriod.Id, DateTimeOffset.UtcNow);
            FailNextMetadataWriteWorkspace failingWorkspace = new(workspace);
            failingWorkspace.Arm();

            await Assert.ThrowsAsync<IOException>(() =>
                LocalhostRecordedSessionMetadataSynchronizer.SaveAsync(failingWorkspace, metadataBuffer.Json));

            KustoLocalDatabaseInfo investigation = Assert.Single(await workspace.GetDatabasesAsync());
            Assert.Equal("Rollback case", investigation.Name);
            Assert.Equal("Query_000001", Assert.Single(investigation.Tables).Name);
            Assert.Equal(
                previousMetadata,
                await LocalhostRecordedSessionMetadataSynchronizer.LoadAsync(workspace));
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies a failed completion metadata commit removes its uncommitted visible result table.
    /// </summary>
    /// <returns>A task that completes after compensation is inspected.</returns>
    [Fact]
    public async Task CompletionMetadataFailureRemovesUncommittedResultTable()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-RecordingCompletion-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore databaseStore = new(rootPath);
            using KustoLocoLocalQueryService queryService = new(databaseStore);
            KustoLocalWorkspaceService workspace = new(
                databaseStore,
                queryService,
                new KustoLocoLocalDataImporter());
            FailNextMetadataWriteWorkspace failingWorkspace = new(workspace);
            using LocalhostKustoRecordedSessionStore recordingStore = await LocalhostKustoRecordedSessionStore
                .CreateAsync(failingWorkspace);
            KustoRecordingPeriod period = await recordingStore.CreateSessionAsync(
                "Completion rollback",
                DateTimeOffset.UtcNow);
            Guid executionId = await recordingStore.BeginExecutionAsync(CreateExecutionStart(period.Id, 1));
            failingWorkspace.Arm();

            await Assert.ThrowsAsync<IOException>(() => recordingStore.CompleteExecutionAsync(
                executionId,
                CreateSuccessfulCompletion(1)));

            Assert.Empty(Assert.Single(await workspace.GetDatabasesAsync()).Tables);
            KustoRecordedSession session = Assert.IsType<KustoRecordedSession>(
                await recordingStore.GetSessionAsync(period.SessionId));
            Assert.Equal(KustoRecordedExecutionStatus.Running, Assert.Single(session.Executions).Status);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies reopening removes a result table left behind when execution-table deletion fails.
    /// </summary>
    /// <returns>A task that completes after orphan cleanup is inspected.</returns>
    [Fact]
    public async Task ReopenRemovesOrphanAfterExecutionTableDeleteFailure()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-RecordingOrphan-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore databaseStore = new(rootPath);
            using KustoLocoLocalQueryService queryService = new(databaseStore);
            KustoLocalWorkspaceService workspace = new(
                databaseStore,
                queryService,
                new KustoLocoLocalDataImporter());
            FailNextQueryTableDeleteWorkspace failingWorkspace = new(workspace);
            Guid sessionId;
            using (LocalhostKustoRecordedSessionStore recordingStore = await LocalhostKustoRecordedSessionStore
                .CreateAsync(failingWorkspace))
            {
                KustoRecordingPeriod period = await recordingStore.CreateSessionAsync(
                    "Orphan cleanup",
                    DateTimeOffset.UtcNow);
                sessionId = period.SessionId;
                Guid executionId = await recordingStore.BeginExecutionAsync(CreateExecutionStart(period.Id, 1));
                await recordingStore.CompleteExecutionAsync(executionId, CreateSuccessfulCompletion(1));
                await recordingStore.StopRecordingAsync(period.Id, DateTimeOffset.UtcNow);

                await Assert.ThrowsAsync<IOException>(() => recordingStore.DeleteExecutionAsync(executionId));
                KustoLocalDatabaseInfo database = Assert.Single(await workspace.GetDatabasesAsync());
                Assert.Equal("Query_000001", Assert.Single(database.Tables).Name);
            }

            using LocalhostKustoRecordedSessionStore reopened = await LocalhostKustoRecordedSessionStore
                .CreateAsync(workspace);
            Assert.Empty(Assert.Single(await workspace.GetDatabasesAsync()).Tables);
            Assert.Empty((await reopened.GetSessionAsync(sessionId))!.Executions);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies malformed hidden metadata is reset durably instead of blocking Localhost startup.
    /// </summary>
    /// <returns>A task that completes after the repaired metadata is inspected.</returns>
    [Fact]
    public async Task MalformedHiddenMetadataIsResetOnStartup()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-RecordingInvalid-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore databaseStore = new(rootPath);
            using KustoLocoLocalQueryService queryService = new(databaseStore);
            KustoLocalWorkspaceService workspace = new(
                databaseStore,
                queryService,
                new KustoLocoLocalDataImporter());
            await workspace.CreateDatabaseAsync("__oke_recordings");
            await workspace.ReplaceTableAsync(new KustoLocalTable(
                "__oke_recordings",
                "__oke_recording_metadata",
                [new KustoLocalColumn("Json", typeof(string), ["{invalid"])]));

            using LocalhostKustoRecordedSessionStore recordingStore = await LocalhostKustoRecordedSessionStore
                .CreateAsync(workspace);

            Assert.Empty(await recordingStore.GetSessionsAsync());
            KustoLocalTable metadata = Assert.IsType<KustoLocalTable>(await workspace.ReadTableAsync(
                "__oke_recordings",
                "__oke_recording_metadata"));
            string repairedJson = Assert.IsType<string>(metadata.Columns[0].Values[0]);
            Assert.Contains("\"version\":1", repairedJson, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies a missing referenced result table fails closed instead of being recreated without rows.
    /// </summary>
    /// <returns>A task that completes after startup is rejected.</returns>
    [Fact]
    public async Task MissingReferencedResultTableFailsStartupWithoutRecreatingData()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-RecordingMissing-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore databaseStore = new(rootPath);
            using KustoLocoLocalQueryService queryService = new(databaseStore);
            KustoLocalWorkspaceService workspace = new(
                databaseStore,
                queryService,
                new KustoLocoLocalDataImporter());
            using (LocalhostKustoRecordedSessionStore recordingStore = await LocalhostKustoRecordedSessionStore
                .CreateAsync(workspace))
            {
                KustoRecordingPeriod period = await recordingStore.CreateSessionAsync(
                    "Missing result",
                    DateTimeOffset.UtcNow);
                Guid executionId = await recordingStore.BeginExecutionAsync(CreateExecutionStart(period.Id, 1));
                await recordingStore.CompleteExecutionAsync(executionId, CreateSuccessfulCompletion(1));
                await recordingStore.StopRecordingAsync(period.Id, DateTimeOffset.UtcNow);
            }

            await workspace.DeleteTableAsync("Missing result", "Query_000001");

            IOException exception = await Assert.ThrowsAnyAsync<IOException>(() =>
                LocalhostKustoRecordedSessionStore.CreateAsync(workspace));

            Assert.Contains("is missing", exception.Message, StringComparison.Ordinal);
            Assert.Null(await workspace.ReadTableAsync("Missing result", "Query_000001"));
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    private static KustoRecordedExecutionStart CreateExecutionStart(Guid periodId, int sequence)
    {
        return new KustoRecordedExecutionStart(
            periodId,
            Guid.NewGuid(),
            $"Query {sequence}",
            KustoDataSourceTarget.CreateLocalhost("Scratch"),
            $"print Value={sequence}",
            DateTimeOffset.UtcNow,
            [],
            null);
    }

    private static void AssertMetadataContainsNoResultRows(string metadataJson)
    {
        JsonObject root = Assert.IsType<JsonObject>(JsonNode.Parse(metadataJson));
        JsonArray sessions = Assert.IsType<JsonArray>(root["sessions"]);
        foreach (JsonNode? sessionNode in sessions)
        {
            JsonObject session = Assert.IsType<JsonObject>(sessionNode);
            JsonArray executions = Assert.IsType<JsonArray>(session["executions"]);
            foreach (JsonNode? executionNode in executions)
            {
                JsonObject execution = Assert.IsType<JsonObject>(executionNode);
                if (execution["result"] is not JsonObject result)
                {
                    continue;
                }

                foreach (JsonNode? tableNode in Assert.IsType<JsonArray>(result["tables"]))
                {
                    JsonObject table = Assert.IsType<JsonObject>(tableNode);
                    Assert.Empty(Assert.IsType<JsonArray>(table["rows"]));
                }
            }
        }
    }

    private static KustoRecordedExecutionCompletion CreateSuccessfulCompletion(int value)
    {
        KustoResultTable primary = new(
            "PrimaryResult",
            [new KustoResultColumn("Value", "long")],
            [new KustoResultRow([value.ToString(System.Globalization.CultureInfo.InvariantCulture)])]);
        KustoResultTable secondary = new(
            "SecondaryResult",
            [new KustoResultColumn("Ignored", "string")],
            [new KustoResultRow(["ignored"])]);
        return new KustoRecordedExecutionCompletion(
            KustoRecordedExecutionStatus.Succeeded,
            DateTimeOffset.UtcNow,
            new KustoQueryResult([primary, secondary], TimeSpan.FromMilliseconds(1)),
            null);
    }

    private sealed class MetadataBuffer : IKustoRecordedSessionMetadataPersistence
    {
        private string? json;

        internal string Json => json ?? throw new InvalidOperationException("No recording metadata has been saved.");

        public Task<string?> LoadAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(json);
        }

        public Task SaveAsync(string metadataJson, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            json = metadataJson;
            return Task.CompletedTask;
        }
    }

    private sealed class FailNextMetadataWriteWorkspace(IKustoLocalWorkspaceService inner)
        : IKustoLocalWorkspaceService
    {
        private bool shouldFail;

        public void Arm() => shouldFail = true;

        public Task<IReadOnlyList<KustoLocalDatabaseInfo>> GetDatabasesAsync(
            CancellationToken cancellationToken = default) => inner.GetDatabasesAsync(cancellationToken);

        public Task CreateDatabaseAsync(
            string databaseName,
            CancellationToken cancellationToken = default) => inner.CreateDatabaseAsync(databaseName, cancellationToken);

        public Task DeleteDatabaseAsync(
            string databaseName,
            CancellationToken cancellationToken = default) => inner.DeleteDatabaseAsync(databaseName, cancellationToken);

        public Task WriteTableAsync(
            KustoLocalTable table,
            CancellationToken cancellationToken = default) => inner.WriteTableAsync(table, cancellationToken);

        public Task<KustoLocalTable?> ReadTableAsync(
            string databaseName,
            string tableName,
            CancellationToken cancellationToken = default) => inner.ReadTableAsync(
                databaseName,
                tableName,
                cancellationToken);

        public Task DeleteTableAsync(
            string databaseName,
            string tableName,
            CancellationToken cancellationToken = default) => inner.DeleteTableAsync(
                databaseName,
                tableName,
                cancellationToken);

        public Task ReplaceTableAsync(
            KustoLocalTable table,
            CancellationToken cancellationToken = default)
        {
            if (shouldFail
                && string.Equals(table.DatabaseName, "__oke_recordings", StringComparison.Ordinal)
                && string.Equals(table.Name, "__oke_recording_metadata", StringComparison.Ordinal))
            {
                shouldFail = false;
                throw new IOException("Synthetic metadata write failure.");
            }

            return inner.ReplaceTableAsync(table, cancellationToken);
        }

        public Task<KustoQueryResult> ExecuteAsync(
            KustoLocalQueryRequest request,
            CancellationToken cancellationToken = default) => inner.ExecuteAsync(request, cancellationToken);

        public Task<KustoLocalTableInfo> ImportAsync(
            Stream source,
            KustoLocalImportRequest request,
            CancellationToken cancellationToken = default) => inner.ImportAsync(source, request, cancellationToken);
    }

    private sealed class FailNextQueryTableDeleteWorkspace(IKustoLocalWorkspaceService inner)
        : IKustoLocalWorkspaceService
    {
        private bool shouldFail = true;

        public Task<IReadOnlyList<KustoLocalDatabaseInfo>> GetDatabasesAsync(
            CancellationToken cancellationToken = default) => inner.GetDatabasesAsync(cancellationToken);

        public Task CreateDatabaseAsync(
            string databaseName,
            CancellationToken cancellationToken = default) => inner.CreateDatabaseAsync(databaseName, cancellationToken);

        public Task DeleteDatabaseAsync(
            string databaseName,
            CancellationToken cancellationToken = default) => inner.DeleteDatabaseAsync(databaseName, cancellationToken);

        public Task WriteTableAsync(
            KustoLocalTable table,
            CancellationToken cancellationToken = default) => inner.WriteTableAsync(table, cancellationToken);

        public Task<KustoLocalTable?> ReadTableAsync(
            string databaseName,
            string tableName,
            CancellationToken cancellationToken = default) => inner.ReadTableAsync(
                databaseName,
                tableName,
                cancellationToken);

        public Task DeleteTableAsync(
            string databaseName,
            string tableName,
            CancellationToken cancellationToken = default)
        {
            if (shouldFail && tableName.StartsWith("Query_", StringComparison.Ordinal))
            {
                shouldFail = false;
                throw new IOException("Synthetic query-table deletion failure.");
            }

            return inner.DeleteTableAsync(databaseName, tableName, cancellationToken);
        }

        public Task ReplaceTableAsync(
            KustoLocalTable table,
            CancellationToken cancellationToken = default) => inner.ReplaceTableAsync(table, cancellationToken);

        public Task<KustoQueryResult> ExecuteAsync(
            KustoLocalQueryRequest request,
            CancellationToken cancellationToken = default) => inner.ExecuteAsync(request, cancellationToken);

        public Task<KustoLocalTableInfo> ImportAsync(
            Stream source,
            KustoLocalImportRequest request,
            CancellationToken cancellationToken = default) => inner.ImportAsync(source, request, cancellationToken);
    }
}
