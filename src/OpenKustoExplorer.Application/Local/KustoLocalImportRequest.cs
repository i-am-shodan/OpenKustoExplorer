namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Describes one delimited stream import into a local Kusto table.
/// </summary>
public sealed class KustoLocalImportRequest
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocalImportRequest"/> class.
    /// </summary>
    /// <param name="databaseName">The destination local database.</param>
    /// <param name="tableName">The destination local table.</param>
    /// <param name="format">The delimited source format.</param>
    /// <param name="hasHeader">Whether the first row contains column names.</param>
    /// <param name="inferColumnTypes">Whether scalar column types are inferred from text.</param>
    /// <param name="trimCells">Whether surrounding whitespace is trimmed.</param>
    /// <param name="separator">An optional delimiter override.</param>
    public KustoLocalImportRequest(
        string databaseName,
        string tableName,
        KustoLocalDataFormat format,
        bool hasHeader = true,
        bool inferColumnTypes = true,
        bool trimCells = true,
        string? separator = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        if (!Enum.IsDefined(format))
        {
            throw new ArgumentOutOfRangeException(nameof(format));
        }

        if (separator is not null && separator.Length == 0)
        {
            throw new ArgumentException("The delimiter override cannot be empty.", nameof(separator));
        }

        DatabaseName = databaseName;
        TableName = tableName;
        Format = format;
        HasHeader = hasHeader;
        InferColumnTypes = inferColumnTypes;
        TrimCells = trimCells;
        Separator = separator;
    }

    /// <summary>
    /// Gets the destination local database.
    /// </summary>
    public string DatabaseName { get; }

    /// <summary>
    /// Gets the destination local table.
    /// </summary>
    public string TableName { get; }

    /// <summary>
    /// Gets the delimited source format.
    /// </summary>
    public KustoLocalDataFormat Format { get; }

    /// <summary>
    /// Gets a value indicating whether the first row contains column names.
    /// </summary>
    public bool HasHeader { get; }

    /// <summary>
    /// Gets a value indicating whether scalar column types are inferred from text.
    /// </summary>
    public bool InferColumnTypes { get; }

    /// <summary>
    /// Gets a value indicating whether surrounding whitespace is trimmed.
    /// </summary>
    public bool TrimCells { get; }

    /// <summary>
    /// Gets the optional delimiter override.
    /// </summary>
    public string? Separator { get; }
}
