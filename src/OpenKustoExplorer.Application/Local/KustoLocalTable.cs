namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Contains one immutable local database table snapshot.
/// </summary>
public sealed class KustoLocalTable
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocalTable"/> class.
    /// </summary>
    /// <param name="databaseName">The case-sensitive local database name.</param>
    /// <param name="name">The case-sensitive table name.</param>
    /// <param name="columns">The typed columns in schema order.</param>
    public KustoLocalTable(
        string databaseName,
        string name,
        IEnumerable<KustoLocalColumn> columns)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(columns);
        KustoLocalColumn[] columnArray = columns.ToArray();
        int rowCount = columnArray.Length == 0 ? 0 : columnArray[0].Values.Count;

        if (columnArray.Any(column => column.Values.Count != rowCount))
        {
            throw new ArgumentException("Every local table column must contain the same number of values.", nameof(columns));
        }

        DatabaseName = databaseName;
        Name = name;
        Columns = Array.AsReadOnly(columnArray);
        RowCount = rowCount;
    }

    /// <summary>
    /// Gets the case-sensitive local database name.
    /// </summary>
    public string DatabaseName { get; }

    /// <summary>
    /// Gets the case-sensitive table name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the typed columns in schema order.
    /// </summary>
    public IReadOnlyList<KustoLocalColumn> Columns { get; }

    /// <summary>
    /// Gets the number of rows in the table.
    /// </summary>
    public int RowCount { get; }
}
