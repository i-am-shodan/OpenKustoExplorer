using CommunityToolkit.Mvvm.ComponentModel;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>Owns explicit per-run selection of an open tab without reading its results.</summary>
public sealed class KustoAgentTabScopeViewModel : ObservableObject
{
    private bool isSelected;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentTabScopeViewModel"/> class.</summary>
    /// <param name="id">The stable source tab identifier.</param>
    /// <param name="title">The analyst-facing tab title.</param>
    public KustoAgentTabScopeViewModel(Guid id, string title)
    {
        Id = id;
        Title = title;
    }

    /// <summary>Gets the stable source tab identifier.</summary>
    public Guid Id { get; }

    /// <summary>Gets the tab title.</summary>
    public string Title { get; }

    /// <summary>Gets or sets a value indicating whether this tab is explicitly attached to the run.</summary>
    public bool IsSelected { get => isSelected; set => SetProperty(ref isSelected, value); }
}
