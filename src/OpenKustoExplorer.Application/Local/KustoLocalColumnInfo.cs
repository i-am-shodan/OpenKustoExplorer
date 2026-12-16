namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Describes one persisted local Kusto column without exposing a runtime <see cref="Type"/> over host boundaries.
/// </summary>
public sealed class KustoLocalColumnInfo
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocalColumnInfo"/> class.
    /// </summary>
    /// <param name="name">The column name.</param>
    /// <param name="typeName">The canonical Kusto scalar type name.</param>
    public KustoLocalColumnInfo(string name, string typeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        Name = name;
        TypeName = typeName;
    }

    /// <summary>
    /// Gets the column name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the canonical Kusto scalar type name.
    /// </summary>
    public string TypeName { get; }
}
