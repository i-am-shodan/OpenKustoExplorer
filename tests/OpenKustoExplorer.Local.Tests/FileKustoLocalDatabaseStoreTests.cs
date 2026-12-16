using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Local;

namespace OpenKustoExplorer.Local.Tests;

/// <summary>
/// Verifies durable Localhost database and table persistence.
/// </summary>
public sealed class FileKustoLocalDatabaseStoreTests
{
    /// <summary>
    /// Verifies typed values survive an atomic write, store reopen, and local query.
    /// </summary>
    /// <returns>A task that completes after the reopened table is queried.</returns>
    [Fact]
    public async Task WriteReopenAndQueryRoundTripsTypedTable()
    {
        string rootPath = CreateTemporaryDirectory();
        Guid identifier = Guid.NewGuid();
        DateTime timestamp = new(2026, 10, 15, 12, 34, 56, DateTimeKind.Utc);
        KustoLocalTable source = new(
            "Scratch/../Safe",
            "Events:*?",
            [
                new KustoLocalColumn("Enabled", typeof(bool), [true, false]),
                new KustoLocalColumn("Count", typeof(long), [7L, null]),
                new KustoLocalColumn("Ratio", typeof(double), [1.5, double.NaN]),
                new KustoLocalColumn("When", typeof(DateTime), [timestamp, timestamp.AddMinutes(1)]),
                new KustoLocalColumn("Identifier", typeof(Guid), [identifier, Guid.Empty]),
                new KustoLocalColumn("Elapsed", typeof(TimeSpan), [TimeSpan.FromSeconds(3), TimeSpan.Zero]),
                new KustoLocalColumn("Payload", typeof(JsonNode), [JsonNode.Parse("""{"x":1}"""), null]),
            ]);

        try
        {
            using (FileKustoLocalDatabaseStore store = new(rootPath))
            {
                await store.WriteTableAsync(source);
            }

            using FileKustoLocalDatabaseStore reopened = new(rootPath);
            KustoLocalDatabaseInfo database = Assert.Single(await reopened.GetDatabasesAsync());
            KustoLocalTableInfo tableInfo = Assert.Single(database.Tables);
            KustoLocalTable restored = Assert.IsType<KustoLocalTable>(
                await reopened.ReadTableAsync(source.DatabaseName, source.Name));
            using KustoLocoLocalQueryService queryService = new(reopened);
            KustoQueryResult result = await queryService.ExecuteAsync(new KustoLocalQueryRequest(
                source.DatabaseName,
                "['Events:*?'] | summarize Total=sum(Count)"));

            Assert.Equal(source.DatabaseName, database.Name);
            Assert.Equal(source.Name, tableInfo.Name);
            Assert.Equal(2, tableInfo.RowCount);
            Assert.Equal(source.Columns.Select(column => column.Name), restored.Columns.Select(column => column.Name));
            Assert.Equal(identifier, restored.Columns[4].Values[0]);
            Assert.Equal("""{"x":1}""", Assert.IsType<JsonObject>(restored.Columns[6].Values[0]).ToJsonString());
            Assert.Equal("7", Assert.Single(Assert.Single(result.Tables).Rows).Values[0]);
            Assert.False(Directory.Exists(Path.Combine(rootPath, "Scratch", "..", "Safe")));
        }
        finally
        {
            Directory.Delete(rootPath, true);
        }
    }

    /// <summary>
    /// Verifies table and database deletion update both catalog and payload state.
    /// </summary>
    /// <returns>A task that completes after both deletion paths are verified.</returns>
    [Fact]
    public async Task DeleteTableAndDatabaseAreIdempotent()
    {
        string rootPath = CreateTemporaryDirectory();
        try
        {
            using FileKustoLocalDatabaseStore store = new(rootPath);
            await store.WriteTableAsync(new KustoLocalTable(
                "Scratch",
                "Events",
                [new KustoLocalColumn("Value", typeof(long), [1L])]));

            await store.DeleteTableAsync("Scratch", "Events");
            await store.DeleteTableAsync("Scratch", "Events");
            Assert.Null(await store.ReadTableAsync("Scratch", "Events"));
            Assert.Empty(Assert.Single(await store.GetDatabasesAsync()).Tables);

            await store.DeleteDatabaseAsync("Scratch");
            await store.DeleteDatabaseAsync("Scratch");
            Assert.Empty(await store.GetDatabasesAsync());
        }
        finally
        {
            Directory.Delete(rootPath, true);
        }
    }

    /// <summary>
    /// Verifies deleting a loaded database cannot leave its old tables queryable.
    /// </summary>
    /// <param name="recreateDatabase">Whether the deleted database name is reused before querying.</param>
    /// <returns>A task that completes after the cached and durable states are checked.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkspaceDeleteDatabaseInvalidatesLoadedTables(bool recreateDatabase)
    {
        string rootPath = CreateTemporaryDirectory();
        try
        {
            using FileKustoLocalDatabaseStore store = new(rootPath);
            using KustoLocoLocalQueryService queryService = new(store);
            KustoLocalWorkspaceService workspace = new(store, queryService, new KustoLocoLocalDataImporter());
            await workspace.ReplaceTableAsync(new KustoLocalTable(
                "Scratch",
                "Events",
                [new KustoLocalColumn("Value", typeof(long), [1L])]));
            await workspace.ReplaceTableAsync(new KustoLocalTable(
                "Other",
                "Events",
                [new KustoLocalColumn("Value", typeof(long), [2L])]));
            KustoLocalQueryRequest request = new("Scratch", "Events");
            Assert.Single(Assert.Single((await workspace.ExecuteAsync(request)).Tables).Rows);

            await workspace.DeleteDatabaseAsync("Scratch");
            if (recreateDatabase)
            {
                await workspace.CreateDatabaseAsync("Scratch");
            }

            await Assert.ThrowsAsync<KustoLocalQueryException>(() => workspace.ExecuteAsync(request));
            KustoQueryResult other = await workspace.ExecuteAsync(new KustoLocalQueryRequest("Other", "Events"));
            Assert.Equal("2", Assert.Single(Assert.Single(other.Tables).Rows).Values[0]);

            await workspace.ReplaceTableAsync(new KustoLocalTable(
                "Scratch",
                "Events",
                [new KustoLocalColumn("Value", typeof(long), [3L])]));
            KustoQueryResult replacement = await workspace.ExecuteAsync(request);
            Assert.Equal("3", Assert.Single(Assert.Single(replacement.Tables).Rows).Values[0]);
        }
        finally
        {
            Directory.Delete(rootPath, true);
        }
    }

    /// <summary>
    /// Verifies cancellation after a durable replacement cannot leave an old cached table.
    /// </summary>
    /// <returns>A task that completes after both representations contain the committed value.</returns>
    [Fact]
    public async Task WorkspaceReplacementUpdatesCacheAfterCommitCancellation()
    {
        string rootPath = CreateTemporaryDirectory();
        try
        {
            using FileKustoLocalDatabaseStore fileStore = new(rootPath);
            ObservedDatabaseStore store = new(fileStore);
            using KustoLocoLocalQueryService queryService = new(store);
            using CancellationTokenSource cancellation = new();
            KustoLocalWorkspaceService workspace = new(store, queryService, new KustoLocoLocalDataImporter());
            await workspace.ReplaceTableAsync(CreateTable(1L));
            store.AfterTableWriteAsync = () =>
            {
                cancellation.Cancel();
                return Task.CompletedTask;
            };

            await workspace.ReplaceTableAsync(CreateTable(3L), cancellation.Token);

            KustoQueryResult result = await workspace.ExecuteAsync(new KustoLocalQueryRequest("Scratch", "Events"));
            Assert.Equal("3", Assert.Single(Assert.Single(result.Tables).Rows).Values[0]);
            KustoLocalTable persisted = Assert.IsType<KustoLocalTable>(await store.ReadTableAsync("Scratch", "Events"));
            Assert.Equal(3L, Assert.Single(Assert.Single(persisted.Columns).Values));
        }
        finally
        {
            Directory.Delete(rootPath, true);
        }
    }

    /// <summary>
    /// Verifies cancellation after durable deletion cannot leave cached deleted data accessible.
    /// </summary>
    /// <returns>A task that completes after cache invalidation.</returns>
    [Fact]
    public async Task WorkspaceDeletionInvalidatesCacheAfterCommitCancellation()
    {
        string rootPath = CreateTemporaryDirectory();
        try
        {
            using FileKustoLocalDatabaseStore fileStore = new(rootPath);
            using CancellationTokenSource cancellation = new();
            ObservedDatabaseStore store = new(fileStore)
            {
                AfterDatabaseDeleteAsync = () =>
                {
                    cancellation.Cancel();
                    return Task.CompletedTask;
                },
            };
            using KustoLocoLocalQueryService queryService = new(store);
            KustoLocalWorkspaceService workspace = new(store, queryService, new KustoLocoLocalDataImporter());
            await workspace.ReplaceTableAsync(CreateTable(1L));

            await workspace.DeleteDatabaseAsync("Scratch", cancellation.Token);

            Assert.Empty(await store.GetDatabasesAsync());
            await Assert.ThrowsAsync<KustoLocalQueryException>(() => workspace.ExecuteAsync(
                new KustoLocalQueryRequest("Scratch", "Events")));
        }
        finally
        {
            Directory.Delete(rootPath, true);
        }
    }

    /// <summary>
    /// Verifies replacement waits for deletion and cannot be erased by late cache invalidation.
    /// </summary>
    /// <returns>A task that completes after both mutations finish in order.</returns>
    [Fact]
    public async Task WorkspaceReplacementWaitsForDatabaseDeletion()
    {
        string rootPath = CreateTemporaryDirectory();
        try
        {
            using FileKustoLocalDatabaseStore fileStore = new(rootPath);
            TaskCompletionSource deletionCommitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource continueDeletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ObservedDatabaseStore store = new(fileStore)
            {
                AfterDatabaseDeleteAsync = async () =>
                {
                    deletionCommitted.SetResult();
                    await continueDeletion.Task;
                },
            };
            using KustoLocoLocalQueryService queryService = new(store);
            KustoLocalWorkspaceService workspace = new(store, queryService, new KustoLocoLocalDataImporter());
            await workspace.ReplaceTableAsync(CreateTable(1L));

            Task deletion = workspace.DeleteDatabaseAsync("Scratch");
            await deletionCommitted.Task;
            Task replacement = workspace.ReplaceTableAsync(CreateTable(3L));
            bool replacementWaited = !replacement.IsCompleted;
            continueDeletion.SetResult();
            await Task.WhenAll(deletion, replacement);

            Assert.True(replacementWaited);
            KustoQueryResult result = await workspace.ExecuteAsync(new KustoLocalQueryRequest("Scratch", "Events"));
            Assert.Equal("3", Assert.Single(Assert.Single(result.Tables).Rows).Values[0]);
            KustoLocalTable persisted = Assert.IsType<KustoLocalTable>(await store.ReadTableAsync("Scratch", "Events"));
            Assert.Equal(3L, Assert.Single(Assert.Single(persisted.Columns).Values));
        }
        finally
        {
            Directory.Delete(rootPath, true);
        }
    }

    /// <summary>
    /// Verifies a failed catalog commit preserves the last committed catalog and payload.
    /// </summary>
    /// <param name="operation">The mutation whose catalog commit is forced to fail.</param>
    /// <returns>A task that completes after the live and reopened stores are checked.</returns>
    [Theory]
    [InlineData("replace")]
    [InlineData("insert")]
    [InlineData("create-database")]
    [InlineData("write-new-database")]
    [InlineData("delete-table")]
    [InlineData("delete-database")]
    public async Task FailedCatalogCommitPreservesCommittedState(string operation)
    {
        string rootPath = CreateTemporaryDirectory();
        try
        {
            using FileKustoLocalDatabaseStore store = new(rootPath);
            await store.WriteTableAsync(CreateTable(1L));
            string catalogPath = Path.Combine(rootPath, "catalog.json");
            byte[] committedCatalog = await File.ReadAllBytesAsync(catalogPath);
            File.Delete(catalogPath);
            Directory.CreateDirectory(catalogPath);
            try
            {
                Func<Task> mutation = operation switch
                {
                    "replace" => () => store.WriteTableAsync(new KustoLocalTable(
                        "Scratch", "Events", [new KustoLocalColumn("Value", typeof(long), [3L, 4L])])),
                    "insert" => () => store.WriteTableAsync(new KustoLocalTable(
                        "Scratch", "NewEvents", [new KustoLocalColumn("Value", typeof(long), [3L])])),
                    "create-database" => () => store.CreateDatabaseAsync("NewDatabase"),
                    "write-new-database" => () => store.WriteTableAsync(new KustoLocalTable(
                        "NewDatabase", "Events", [new KustoLocalColumn("Value", typeof(long), [3L])])),
                    "delete-table" => () => store.DeleteTableAsync("Scratch", "Events"),
                    "delete-database" => () => store.DeleteDatabaseAsync("Scratch"),
                    _ => throw new ArgumentOutOfRangeException(nameof(operation)),
                };

                Exception? exception = await Record.ExceptionAsync(mutation);
                Assert.True(exception is IOException or UnauthorizedAccessException);
            }
            finally
            {
                Directory.Delete(catalogPath);
                await File.WriteAllBytesAsync(catalogPath, committedCatalog);
            }

            KustoLocalDatabaseInfo database = Assert.Single(await store.GetDatabasesAsync());
            Assert.Equal("Scratch", database.Name);
            KustoLocalTableInfo tableInfo = Assert.Single(database.Tables);
            Assert.Equal("Events", tableInfo.Name);
            Assert.Equal(1, tableInfo.RowCount);
            KustoLocalTable table = Assert.IsType<KustoLocalTable>(await store.ReadTableAsync("Scratch", "Events"));
            Assert.Equal(1L, Assert.Single(Assert.Single(table.Columns).Values));

            using FileKustoLocalDatabaseStore reopened = new(rootPath);
            KustoLocalDatabaseInfo reopenedDatabase = Assert.Single(await reopened.GetDatabasesAsync());
            Assert.Equal(1, Assert.Single(reopenedDatabase.Tables).RowCount);
            KustoLocalTable reopenedTable = Assert.IsType<KustoLocalTable>(await reopened.ReadTableAsync("Scratch", "Events"));
            Assert.Equal(1L, Assert.Single(Assert.Single(reopenedTable.Columns).Values));
        }
        finally
        {
            Directory.Delete(rootPath, true);
        }
    }

    /// <summary>
    /// Verifies version-one catalogs are readable and upgraded on the next successful mutation.
    /// </summary>
    /// <returns>A task that completes after a legacy payload is replaced and reopened.</returns>
    [Fact]
    public async Task VersionOneCatalogUpgradesWithoutLosingItsPayload()
    {
        string rootPath = CreateTemporaryDirectory();
        try
        {
            using (FileKustoLocalDatabaseStore store = new(rootPath))
            {
                await store.WriteTableAsync(CreateTable(1L));
            }

            string catalogPath = Path.Combine(rootPath, "catalog.json");
            JsonObject catalog = JsonNode.Parse(await File.ReadAllTextAsync(catalogPath))!.AsObject();
            catalog["version"] = 1;
            catalog["databases"]![0]!["tables"]![0]!.AsObject().Remove("payloadId");
            string payloadPath = Assert.Single(Directory.GetFiles(Path.Combine(rootPath, "data"), "*.json", SearchOption.AllDirectories));
            string tableKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("Events")));
            string legacyPayloadPath = Path.Combine(Path.GetDirectoryName(payloadPath)!, $"{tableKey}.json");
            File.Move(payloadPath, legacyPayloadPath);
            await File.WriteAllTextAsync(catalogPath, catalog.ToJsonString());

            using (FileKustoLocalDatabaseStore legacy = new(rootPath))
            {
                KustoLocalTable original = Assert.IsType<KustoLocalTable>(await legacy.ReadTableAsync("Scratch", "Events"));
                Assert.Equal(1L, Assert.Single(Assert.Single(original.Columns).Values));
                await legacy.WriteTableAsync(CreateTable(3L));
            }

            using FileKustoLocalDatabaseStore reopened = new(rootPath);
            KustoLocalTable replaced = Assert.IsType<KustoLocalTable>(await reopened.ReadTableAsync("Scratch", "Events"));
            Assert.Equal(3L, Assert.Single(Assert.Single(replaced.Columns).Values));
            Assert.False(File.Exists(legacyPayloadPath));
            JsonObject upgraded = JsonNode.Parse(await File.ReadAllTextAsync(catalogPath))!.AsObject();
            Assert.Equal(2, upgraded["version"]!.GetValue<int>());
        }
        finally
        {
            Directory.Delete(rootPath, true);
        }
    }

    /// <summary>
    /// Verifies obsolete payload cleanup cannot turn a committed mutation into a failed operation.
    /// </summary>
    /// <param name="operation">The mutation performed while its previous payload is open.</param>
    /// <returns>A task that completes after live and reopened state are checked.</returns>
    [Theory]
    [InlineData("replace")]
    [InlineData("delete-table")]
    [InlineData("delete-database")]
    public async Task ObsoletePayloadCleanupDoesNotUndoCommit(string operation)
    {
        string rootPath = CreateTemporaryDirectory();
        try
        {
            using FileKustoLocalDatabaseStore store = new(rootPath);
            await store.WriteTableAsync(CreateTable(1L));
            string payloadPath = Assert.Single(Directory.GetFiles(Path.Combine(rootPath, "data"), "*.json", SearchOption.AllDirectories));
            using (FileStream retainedReader = new(payloadPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Task mutation = operation switch
                {
                    "replace" => store.WriteTableAsync(CreateTable(3L)),
                    "delete-table" => store.DeleteTableAsync("Scratch", "Events"),
                    "delete-database" => store.DeleteDatabaseAsync("Scratch"),
                    _ => throw new ArgumentOutOfRangeException(nameof(operation)),
                };
                await mutation;
            }

            using FileKustoLocalDatabaseStore reopened = new(rootPath);
            KustoLocalTable? live = await store.ReadTableAsync("Scratch", "Events");
            KustoLocalTable? persisted = await reopened.ReadTableAsync("Scratch", "Events");
            if (operation == "replace")
            {
                Assert.Equal(3L, Assert.Single(Assert.Single(Assert.IsType<KustoLocalTable>(live).Columns).Values));
                Assert.Equal(3L, Assert.Single(Assert.Single(Assert.IsType<KustoLocalTable>(persisted).Columns).Values));
            }
            else
            {
                Assert.Null(live);
                Assert.Null(persisted);
            }
        }
        finally
        {
            Directory.Delete(rootPath, true);
        }
    }

    private static KustoLocalTable CreateTable(long value)
    {
        return new KustoLocalTable("Scratch", "Events", [new KustoLocalColumn("Value", typeof(long), [value])]);
    }

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-Local-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class ObservedDatabaseStore(IKustoLocalDatabaseStore inner) : IKustoLocalDatabaseStore
    {
        internal Func<Task>? AfterDatabaseDeleteAsync { get; init; }

        internal Func<Task>? AfterTableWriteAsync { get; set; }

        public Task<IReadOnlyList<KustoLocalDatabaseInfo>> GetDatabasesAsync(CancellationToken cancellationToken = default)
            => inner.GetDatabasesAsync(cancellationToken);

        public Task CreateDatabaseAsync(string databaseName, CancellationToken cancellationToken = default)
            => inner.CreateDatabaseAsync(databaseName, cancellationToken);

        public async Task DeleteDatabaseAsync(string databaseName, CancellationToken cancellationToken = default)
        {
            await inner.DeleteDatabaseAsync(databaseName, cancellationToken);
            if (AfterDatabaseDeleteAsync is not null)
            {
                await AfterDatabaseDeleteAsync();
            }
        }

        public async Task WriteTableAsync(KustoLocalTable table, CancellationToken cancellationToken = default)
        {
            await inner.WriteTableAsync(table, cancellationToken);
            if (AfterTableWriteAsync is not null)
            {
                await AfterTableWriteAsync();
            }
        }

        public Task<KustoLocalTable?> ReadTableAsync(
            string databaseName,
            string tableName,
            CancellationToken cancellationToken = default)
            => inner.ReadTableAsync(databaseName, tableName, cancellationToken);

        public Task DeleteTableAsync(string databaseName, string tableName, CancellationToken cancellationToken = default)
            => inner.DeleteTableAsync(databaseName, tableName, cancellationToken);
    }
}
