namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Contains one immutable typed column supplied to a local Kusto table.
/// </summary>
public sealed class KustoLocalColumn
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocalColumn"/> class.
    /// </summary>
    /// <param name="name">The Kusto column name.</param>
    /// <param name="dataType">The CLR type representing the Kusto scalar type.</param>
    /// <param name="values">The column values in row order.</param>
    public KustoLocalColumn(string name, Type dataType, IEnumerable<object?> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(dataType);
        ArgumentNullException.ThrowIfNull(values);

        Name = name;
        DataType = dataType;
        Values = Array.AsReadOnly(values.ToArray());
    }

    /// <summary>
    /// Gets the Kusto column name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the CLR type representing the Kusto scalar type.
    /// </summary>
    public Type DataType { get; }

    /// <summary>
    /// Gets the column values in row order.
    /// </summary>
    public IReadOnlyList<object?> Values { get; }
}
