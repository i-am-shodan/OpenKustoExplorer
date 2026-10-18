namespace OpenKustoExplorer.Application.Language;

/// <summary>
/// Describes one typed parameter declared by a KQL query block.
/// </summary>
public sealed class KustoDeclaredQueryParameter
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoDeclaredQueryParameter"/> class.
    /// </summary>
    /// <param name="name">The declared parameter name.</param>
    /// <param name="typeName">The canonical scalar type name.</param>
    public KustoDeclaredQueryParameter(string name, string typeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(typeName);
        Name = name;
        TypeName = typeName;
    }

    /// <summary>Gets the declared parameter name.</summary>
    public string Name { get; }

    /// <summary>Gets the canonical scalar type name.</summary>
    public string TypeName { get; }
}
