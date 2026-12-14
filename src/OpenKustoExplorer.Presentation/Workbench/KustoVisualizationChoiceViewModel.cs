using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>
/// Presents one manually selectable Kusto visualization type.
/// </summary>
public sealed class KustoVisualizationChoiceViewModel : ObservableObject
{
    private bool isSelected;
    private string? unavailableReason;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoVisualizationChoiceViewModel"/> class.
    /// </summary>
    /// <param name="kind">The visualization kind.</param>
    /// <param name="label">The concise display label.</param>
    /// <param name="selectAction">Renders the selected visualization.</param>
    private KustoVisualizationChoiceViewModel(
        KustoVisualizationKind kind,
        string label,
        Action<KustoVisualizationKind> selectAction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(selectAction);

        Kind = kind;
        Label = label;
        Descriptor = KustoVisualizationCatalog.Find(kind);
        SelectCommand = new RelayCommand(() => selectAction(Kind));
    }

    /// <summary>
    /// Gets the visualization kind.
    /// </summary>
    public KustoVisualizationKind Kind { get; }

    /// <summary>
    /// Gets the concise display label.
    /// </summary>
    public string Label { get; }

    /// <summary>Gets the shared inline chart descriptor, when this is not a graph destination.</summary>
    public KustoVisualizationDescriptor? Descriptor { get; }

    /// <summary>Gets the complete self-contained example query.</summary>
    public string ExampleQuery => Descriptor?.ExampleQuery ?? string.Empty;

    /// <summary>Gets a value indicating whether this gallery choice is selected.</summary>
    public bool IsSelected
    {
        get => isSelected;
        internal set => SetProperty(ref isSelected, value);
    }

    /// <summary>Gets the local schema incompatibility reason, if any.</summary>
    public string? UnavailableReason
    {
        get => unavailableReason;
        private set => SetProperty(ref unavailableReason, value);
    }

    /// <summary>
    /// Gets the command that renders this visualization.
    /// </summary>
    public IRelayCommand SelectCommand { get; }

    /// <summary>
    /// Creates the complete set of manually selectable Kusto visualizations.
    /// </summary>
    /// <param name="selectAction">Renders the selected visualization.</param>
    /// <param name="includeGraph">Whether the live investigation graph destination is available.</param>
    /// <returns>The shared visualization choices in display order.</returns>
    internal static ReadOnlyCollection<KustoVisualizationChoiceViewModel> CreateAll(
        Action<KustoVisualizationKind> selectAction,
        bool includeGraph = false)
    {
        ArgumentNullException.ThrowIfNull(selectAction);

        KustoVisualizationChoiceViewModel[] choices = KustoVisualizationCatalog.All
            .Select(descriptor => new KustoVisualizationChoiceViewModel(descriptor.Kind, descriptor.Label, selectAction))
            .ToArray();

        if (includeGraph)
        {
            choices = [.. choices, new(KustoVisualizationKind.Graph, "Graph", selectAction)];
        }

        return Array.AsReadOnly(choices);
    }

    /// <summary>Refreshes compatibility without rendering or executing any query.</summary>
    /// <param name="table">The current immutable result, if any.</param>
    internal void UpdateCompatibility(KustoResultTable? table)
    {
        UnavailableReason = table is null
            ? "No query result is loaded."
            : KustoVisualizationRoleResolver.GetUnavailableReason(table.Columns, new KustoVisualization(Kind));
    }
}
