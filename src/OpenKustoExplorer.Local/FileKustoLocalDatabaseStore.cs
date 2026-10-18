using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenKustoExplorer.Application.Local;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Persists Localhost databases as an atomic catalog and typed table payloads.
/// </summary>
public sealed class FileKustoLocalDatabaseStore : IKustoLocalDatabaseStore, IDisposable
{
    private const int CurrentVersion = 2;
    private readonly string catalogPath;
    private readonly string rootPath;
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private Catalog catalog;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileKustoLocalDatabaseStore"/> class.
    /// </summary>
    public FileKustoLocalDatabaseStore()
        : this(GetDefaultRootPath())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="FileKustoLocalDatabaseStore"/> class.
    /// </summary>
    /// <param name="rootPath">The absolute workspace root.</param>
    public FileKustoLocalDatabaseStore(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        this.rootPath = Path.GetFullPath(rootPath);
        catalogPath = Path.Combine(this.rootPath, "catalog.json");
        catalog = LocalAtomicFileStore.ReadOrDefault(catalogPath, ReadCatalog, static () => new Catalog([]));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<KustoLocalDatabaseInfo>> GetDatabasesAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return catalog.Databases
                .OrderBy(database => database.Name, StringComparer.Ordinal)
                .Select(CreateDatabaseInfo)
                .ToArray();
        }
        finally
        {
            writeGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task CreateDatabaseAsync(
        string databaseName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        await MutateAsync(
            () =>
            {
                if (FindDatabase(databaseName) is null)
                {
                    catalog.Databases.Add(new DatabaseEntry(databaseName, DateTimeOffset.UtcNow, []));
                    WriteCatalog();
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteDatabaseAsync(
        string databaseName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        await MutateAsync(
            () =>
            {
                DatabaseEntry? database = FindDatabase(databaseName);
                if (database is null)
                {
                    return;
                }

                catalog.Databases.Remove(database);
                WriteCatalog();
                string databasePath = GetDatabasePath(databaseName);
                if (Directory.Exists(databasePath))
                {
                    TryCleanup(() => Directory.Delete(databasePath, true));
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task WriteTableAsync(
        KustoLocalTable table,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(table);
        await MutateAsync(
            () =>
            {
                DatabaseEntry database = FindDatabase(table.DatabaseName)
                    ?? CreateDatabase(table.DatabaseName);
                TableEntry? existing = database.Tables.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, table.Name, StringComparison.Ordinal));
                DateTimeOffset modifiedAtUtc = DateTimeOffset.UtcNow;
                TableEntry replacement = new(
                    table.Name,
                    table.RowCount,
                    modifiedAtUtc,
                    table.Columns.Select(column => new ColumnEntry(
                        column.Name,
                        KustoLocalTypeNames.GetName(column.DataType))).ToList(),
                    Guid.NewGuid());
                string tablePath = GetTablePath(table.DatabaseName, replacement);
                try
                {
                    LocalAtomicFileStore.Write(tablePath, stream => KustoLocalTableJson.Write(stream, table));
                    if (existing is null)
                    {
                        database.Tables.Add(replacement);
                    }
                    else
                    {
                        int index = database.Tables.IndexOf(existing);
                        database.Tables[index] = replacement;
                    }

                    WriteCatalog();
                }
                catch
                {
                    TryCleanup(() => File.Delete(tablePath));
                    throw;
                }

                if (existing is not null)
                {
                    string obsoletePath = GetTablePath(table.DatabaseName, existing);
                    TryCleanup(() => File.Delete(obsoletePath));
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<KustoLocalTable?> ReadTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ObjectDisposedException.ThrowIf(disposed, this);
        await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            DatabaseEntry? database = FindDatabase(databaseName);
            TableEntry? table = database?.Tables.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, tableName, StringComparison.Ordinal));
            if (table is null)
            {
                return null;
            }

            string tablePath = GetTablePath(databaseName, table);
            return LocalAtomicFileStore.ReadOrDefault<KustoLocalTable?>(
                tablePath,
                KustoLocalTableJson.Read,
                static () => null);
        }
        finally
        {
            writeGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task DeleteTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        await MutateAsync(
            () =>
            {
                DatabaseEntry? database = FindDatabase(databaseName);
                TableEntry? table = database?.Tables.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, tableName, StringComparison.Ordinal));
                if (table is null)
                {
                    return;
                }

                database!.Tables.Remove(table);
                WriteCatalog();
                string tablePath = GetTablePath(databaseName, table);
                TryCleanup(() => File.Delete(tablePath));
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!disposed)
        {
            disposed = true;
            writeGate.Dispose();
        }
    }

    private static KustoLocalDatabaseInfo CreateDatabaseInfo(DatabaseEntry database)
    {
        return new KustoLocalDatabaseInfo(
            database.Name,
            database.CreatedAtUtc,
            database.Tables
                .OrderBy(table => table.Name, StringComparer.Ordinal)
                .Select(table => new KustoLocalTableInfo(
                    table.Name,
                    table.RowCount,
                    table.LastModifiedAtUtc,
                    table.Columns.Select(column => new KustoLocalColumnInfo(column.Name, column.TypeName)))));
    }

    private static string ComputeStorageKey(string name)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string GetDefaultRootPath()
    {
        string localApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localApplicationData, "OpenKustoExplorer", "local-workspaces");
    }

    private static Catalog ReadCatalog(Stream stream)
    {
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement root = document.RootElement;
        int version = root.GetProperty("version").GetInt32();
        if (version is not (1 or CurrentVersion))
        {
            throw new InvalidDataException($"Unsupported local catalog version '{version}'.");
        }

        List<DatabaseEntry> databases = [];
        foreach (JsonElement databaseElement in root.GetProperty("databases").EnumerateArray())
        {
            List<TableEntry> tables = [];
            foreach (JsonElement tableElement in databaseElement.GetProperty("tables").EnumerateArray())
            {
                List<ColumnEntry> columns = tableElement
                    .GetProperty("columns")
                    .EnumerateArray()
                    .Select(column => new ColumnEntry(
                        GetRequiredString(column, "name"),
                        GetRequiredString(column, "type")))
                    .ToList();
                Guid? payloadId = tableElement.TryGetProperty("payloadId", out JsonElement payloadIdElement)
                    ? payloadIdElement.GetGuid()
                    : null;
                tables.Add(new TableEntry(
                    GetRequiredString(tableElement, "name"),
                    tableElement.GetProperty("rowCount").GetInt32(),
                    tableElement.GetProperty("lastModifiedAtUtc").GetDateTimeOffset(),
                    columns,
                    payloadId));
            }

            databases.Add(new DatabaseEntry(
                GetRequiredString(databaseElement, "name"),
                databaseElement.GetProperty("createdAtUtc").GetDateTimeOffset(),
                tables));
        }

        return new Catalog(databases);
    }

    private static string GetRequiredString(JsonElement element, string propertyName)
    {
        string? value = element.GetProperty(propertyName).GetString();
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException($"The required property '{propertyName}' is missing.")
            : value;
    }

    private static void TryCleanup(Action cleanup)
    {
        try
        {
            cleanup();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Obsolete Localhost payload cleanup failed: {0}", exception.Message);
        }
    }

    private DatabaseEntry CreateDatabase(string databaseName)
    {
        DatabaseEntry database = new(databaseName, DateTimeOffset.UtcNow, []);
        catalog.Databases.Add(database);
        return database;
    }

    private DatabaseEntry? FindDatabase(string databaseName)
    {
        return catalog.Databases.FirstOrDefault(database =>
            string.Equals(database.Name, databaseName, StringComparison.Ordinal));
    }

    private string GetDatabasePath(string databaseName)
    {
        return Path.Combine(rootPath, "data", ComputeStorageKey(databaseName));
    }

    private string GetTablePath(string databaseName, TableEntry table)
    {
        string payloadSuffix = table.PayloadId is Guid payloadId ? $".{payloadId:N}" : string.Empty;
        return Path.Combine(GetDatabasePath(databaseName), $"{ComputeStorageKey(table.Name)}{payloadSuffix}.json");
    }

    private async Task MutateAsync(Action action, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        Catalog committedCatalog = catalog;
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            catalog = new Catalog(committedCatalog.Databases
                .Select(database => database with { Tables = [.. database.Tables] })
                .ToList());
            action();
        }
        catch
        {
            catalog = committedCatalog;
            throw;
        }
        finally
        {
            writeGate.Release();
        }
    }

    private void WriteCatalog()
    {
        LocalAtomicFileStore.Write(catalogPath, stream =>
        {
            using Utf8JsonWriter writer = new(stream);
            writer.WriteStartObject();
            writer.WriteNumber("version", CurrentVersion);
            writer.WriteStartArray("databases");
            foreach (DatabaseEntry database in catalog.Databases.OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("name", database.Name);
                writer.WriteString("createdAtUtc", database.CreatedAtUtc);
                writer.WriteStartArray("tables");
                foreach (TableEntry table in database.Tables.OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", table.Name);
                    if (table.PayloadId is Guid payloadId)
                    {
                        writer.WriteString("payloadId", payloadId);
                    }

                    writer.WriteNumber("rowCount", table.RowCount);
                    writer.WriteString("lastModifiedAtUtc", table.LastModifiedAtUtc);
                    writer.WriteStartArray("columns");
                    foreach (ColumnEntry column in table.Columns)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("name", column.Name);
                        writer.WriteString("type", column.TypeName);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    private sealed record Catalog(List<DatabaseEntry> Databases);

    private sealed record DatabaseEntry(
        string Name,
        DateTimeOffset CreatedAtUtc,
        List<TableEntry> Tables);

    private sealed record TableEntry(
        string Name,
        int RowCount,
        DateTimeOffset LastModifiedAtUtc,
        List<ColumnEntry> Columns,
        Guid? PayloadId);

    private sealed record ColumnEntry(string Name, string TypeName);
}
