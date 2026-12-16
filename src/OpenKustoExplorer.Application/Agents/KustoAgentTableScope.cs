using OpenKustoExplorer.Application.Connections;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>
/// Identifies a table and its explicitly approved event-time column within a run target.
/// </summary>
public sealed class KustoAgentTableScope
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentTableScope"/> class.
    /// </summary>
    /// <param name="target">The approved database.</param>
    /// <param name="tableName">The exact table name.</param>
    /// <param name="timestampColumn">The exact datetime column used to enforce time scope.</param>
    public KustoAgentTableScope(KustoDataSourceTarget target, string tableName, string timestampColumn)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(timestampColumn);
        Target = target;
        TableName = tableName;
        TimestampColumn = timestampColumn;
    }

    /// <summary>Gets the approved database.</summary>
    public KustoDataSourceTarget Target { get; }

    /// <summary>Gets the exact table name.</summary>
    public string TableName { get; }

    /// <summary>Gets the approved datetime column.</summary>
    public string TimestampColumn { get; }
}
