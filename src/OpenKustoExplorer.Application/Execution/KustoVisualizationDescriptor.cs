namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Describes one inline visualization and its self-contained example.
/// </summary>
public sealed class KustoVisualizationDescriptor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoVisualizationDescriptor"/> class.
    /// </summary>
    /// <param name="kind">The stable visualization kind.</param>
    /// <param name="label">The display name.</param>
    /// <param name="purpose">The appropriate use of this visualization.</param>
    /// <param name="requirements">The required result column roles.</param>
    /// <param name="sample">The self-contained example data expression.</param>
    /// <param name="options">The optional render properties.</param>
    internal KustoVisualizationDescriptor(
        KustoVisualizationKind kind,
        string label,
        string purpose,
        string requirements,
        string sample,
        string options = "")
    {
        Kind = kind;
        Label = label;
        Purpose = purpose;
        Requirements = requirements;
        RenderName = kind.ToString().ToLowerInvariant();
        ExampleQuery = sample + "\n| render " + RenderName + options;
    }

    /// <summary>Gets the stable visualization kind.</summary>
    public KustoVisualizationKind Kind { get; }

    /// <summary>Gets the display name.</summary>
    public string Label { get; }

    /// <summary>Gets the appropriate use of this visualization.</summary>
    public string Purpose { get; }

    /// <summary>Gets the required result column roles.</summary>
    public string Requirements { get; }

    /// <summary>Gets the KQL render operator name.</summary>
    public string RenderName { get; }

    /// <summary>Gets the complete editable example, including its render clause.</summary>
    public string ExampleQuery { get; }
}
