namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Describes one typed value-list shard dimension.
/// </summary>
public sealed class KustoShardDimension
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoShardDimension"/> class.
    /// </summary>
    /// <param name="parameterName">The declared query parameter name.</param>
    /// <param name="typeName">The declared scalar type.</param>
    /// <param name="values">The Kusto literal values in deterministic shard order.</param>
    public KustoShardDimension(string parameterName, string typeName, IEnumerable<string> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parameterName);
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        ArgumentNullException.ThrowIfNull(values);
        string[] valueArray = values.ToArray();
        if (valueArray.Length == 0 || valueArray.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("A shard dimension requires at least one non-empty literal value.", nameof(values));
        }

        ParameterName = parameterName;
        TypeName = typeName;
        Values = Array.AsReadOnly(valueArray);
    }

    /// <summary>
    /// Gets the declared query parameter name.
    /// </summary>
    public string ParameterName { get; }

    /// <summary>
    /// Gets the declared scalar type.
    /// </summary>
    public string TypeName { get; }

    /// <summary>
    /// Gets the Kusto literal values in deterministic shard order.
    /// </summary>
    public IReadOnlyList<string> Values { get; }
}
