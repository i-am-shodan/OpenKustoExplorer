using CommunityToolkit.Mvvm.Input;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>
/// Presents one visible event group without materializing its raw result cells or time bins.
/// </summary>
public sealed class KustoTimePivotRowViewModel
{
    /// <summary>Initializes a new instance of the <see cref="KustoTimePivotRowViewModel"/> class.</summary>
    /// <param name="key">The unambiguous group path.</param>
    /// <param name="label">The group label.</param>
    /// <param name="depth">The nesting depth.</param>
    /// <param name="eventIndexes">The matching event indexes.</param>
    /// <param name="hasChildren">Whether another slice level is available.</param>
    /// <param name="isExpanded">Whether child groups are visible.</param>
    /// <param name="toggle">The expansion callback.</param>
    /// <param name="select">The group selection callback.</param>
    internal KustoTimePivotRowViewModel(
        string key,
        string label,
        int depth,
        int[] eventIndexes,
        bool hasChildren,
        bool isExpanded,
        Action<KustoTimePivotRowViewModel> toggle,
        Action<KustoTimePivotRowViewModel> select)
    {
        Key = key;
        Label = label;
        Depth = depth;
        EventIndexes = eventIndexes;
        HasChildren = hasChildren;
        IsExpanded = isExpanded;
        ToggleCommand = new RelayCommand(() => toggle(this), () => HasChildren);
        SelectCommand = new RelayCommand(() => select(this));
    }

    /// <summary>Gets the group label.</summary>
    public string Label { get; }

    /// <summary>Gets the nesting depth.</summary>
    public int Depth { get; }

    /// <summary>Gets the bounded indentation for the group header.</summary>
    public double Indentation => Math.Min(Depth, 8) * 10;

    /// <summary>Gets the number of matching events.</summary>
    public int EventCount => EventIndexes.Length;

    /// <summary>Gets a value indicating whether this row has a further slice level.</summary>
    public bool HasChildren { get; }

    /// <summary>Gets a value indicating whether child groups are visible.</summary>
    public bool IsExpanded { get; }

    /// <summary>Gets the command that expands or collapses this group.</summary>
    public IRelayCommand ToggleCommand { get; }

    /// <summary>Gets the command that selects the original rows in this group.</summary>
    public IRelayCommand SelectCommand { get; }

    /// <summary>Gets the complete group context for accessibility.</summary>
    public string AutomationText => $"{Label}, {EventCount:N0} events, level {Depth + 1}";

    /// <summary>Gets the stable group path.</summary>
    internal string Key { get; }

    /// <summary>Gets indexes into the current event projection.</summary>
    internal int[] EventIndexes { get; }
}
