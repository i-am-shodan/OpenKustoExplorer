namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Describes one durable local Kusto table.
/// </summary>
public sealed class KustoLocalTableInfo
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocalTableInfo"/> class.
    /// </summary>
    /// <param name="name">The case-sensitive table name.</param>
    /// <param name="rowCount">The persisted row count.</param>
    /// <param name="lastModifiedAtUtc">The last successful atomic update.</param>
    /// <param name="columns">The columns in schema order.</param>
    public KustoLocalTableInfo(
        string name,
        int rowCount,
        DateTimeOffset lastModifiedAtUtc,
        IEnumerable<KustoLocalColumnInfo> columns)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(rowCount);
        ArgumentNullException.ThrowIfNull(columns);
        Name = name;
        RowCount = rowCount;
        LastModifiedAtUtc = lastModifiedAtUtc;
        Columns = Array.AsReadOnly(columns.ToArray());
    }

    /// <summary>
    /// Gets the case-sensitive table name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the persisted row count.
    /// </summary>
    public int RowCount { get; }

    /// <summary>
    /// Gets the last successful atomic update.
    /// </summary>
    public DateTimeOffset LastModifiedAtUtc { get; }

    /// <summary>
    /// Gets the columns in schema order.
    /// </summary>
    public IReadOnlyList<KustoLocalColumnInfo> Columns { get; }
}
