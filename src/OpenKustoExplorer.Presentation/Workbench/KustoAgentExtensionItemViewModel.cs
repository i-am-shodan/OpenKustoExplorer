using CommunityToolkit.Mvvm.ComponentModel;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>Owns a separate explicit per-run selection over immutable owner extension metadata.</summary>
public sealed class KustoAgentExtensionItemViewModel : ObservableObject
{
    private bool isSelectedForRun;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentExtensionItemViewModel"/> class.</summary>
    /// <param name="info">The current owner-resolved metadata.</param>
    public KustoAgentExtensionItemViewModel(KustoAgentExtensionInfo info) => Info = info;

    /// <summary>Gets the immutable current owner metadata.</summary>
    public KustoAgentExtensionInfo Info { get; }

    /// <summary>Gets a value indicating whether this is a skill rather than an external connector.</summary>
    public bool IsSkill => Info.Id.StartsWith("skill/", StringComparison.Ordinal);

    /// <summary>Gets or sets a value indicating whether this exact enabled version is selected for the next run.</summary>
    public bool IsSelectedForRun { get => isSelectedForRun; set => SetProperty(ref isSelectedForRun, value); }
}
