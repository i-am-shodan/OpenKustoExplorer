namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Supplies one strongly declared KQL query parameter value.
/// </summary>
public sealed class KustoQueryParameter
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoQueryParameter"/> class.
    /// </summary>
    /// <param name="name">The declared KQL parameter name.</param>
    /// <param name="typeName">The canonical declared scalar type.</param>
    /// <param name="value">The Kusto literal text supplied through request properties.</param>
    public KustoQueryParameter(string name, string typeName, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        ArgumentNullException.ThrowIfNull(value);
        if (!(char.IsLetter(name[0]) || name[0] == '_')
            || name.Skip(1).Any(character => !(char.IsLetterOrDigit(character) || character == '_')))
        {
            throw new ArgumentException("The query parameter name must be a KQL identifier.", nameof(name));
        }

        Name = name;
        TypeName = typeName;
        Value = value;
    }

    /// <summary>
    /// Gets the declared KQL parameter name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the canonical declared scalar type.
    /// </summary>
    public string TypeName { get; }

    /// <summary>
    /// Gets the Kusto literal text supplied through request properties.
    /// </summary>
    public string Value { get; }
}
