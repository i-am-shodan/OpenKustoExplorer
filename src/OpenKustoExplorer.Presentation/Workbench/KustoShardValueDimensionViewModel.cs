using CommunityToolkit.Mvvm.ComponentModel;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Language;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>
/// Edits one discovered typed value-list shard dimension.
/// </summary>
public sealed class KustoShardValueDimensionViewModel : ObservableObject
{
    private bool isEnabled;
    private string valuesText = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoShardValueDimensionViewModel"/> class.
    /// </summary>
    /// <param name="parameter">The declared query parameter.</param>
    /// <param name="isEnabled">Whether this dimension initially participates in sharding.</param>
    public KustoShardValueDimensionViewModel(
        KustoDeclaredQueryParameter parameter,
        bool isEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        Name = parameter.Name;
        TypeName = parameter.TypeName;
        this.isEnabled = isEnabled;
    }

    /// <summary>Gets the declared parameter name.</summary>
    public string Name { get; }

    /// <summary>Gets the declared scalar type.</summary>
    public string TypeName { get; }

    /// <summary>Gets or sets a value indicating whether this dimension participates in sharding.</summary>
    public bool IsEnabled
    {
        get => isEnabled;
        set => SetProperty(ref isEnabled, value);
    }

    /// <summary>Gets or sets one Kusto literal per line.</summary>
    public string ValuesText
    {
        get => valuesText;
        set => SetProperty(ref valuesText, value ?? string.Empty);
    }

    /// <summary>
    /// Creates the validated typed value dimension.
    /// </summary>
    /// <returns>The typed shard dimension.</returns>
    internal KustoShardDimension CreateDimension()
    {
        string[] values = ValuesText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new KustoShardDimension(Name, TypeName, values);
    }
}
