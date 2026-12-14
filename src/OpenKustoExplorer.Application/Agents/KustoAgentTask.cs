namespace OpenKustoExplorer.Application.Agents;

/// <summary>Retains a requested deliverable and its host-verified completion receipt, not execution authority.</summary>
/// <param name="Id">The stable step identifier within the goal.</param>
/// <param name="Description">The requested outcome, not private reasoning.</param>
/// <param name="Kind">The output required for completion.</param>
/// <param name="RequiresExecution">Whether the user requested empirical verification of this step.</param>
/// <param name="ArtifactId">The verified output receipt, or null while incomplete.</param>
public sealed record KustoAgentTask(
    string Id,
    string Description,
    KustoAgentTaskKind Kind,
    bool RequiresExecution = false,
    string? ArtifactId = null)
{
    /// <summary>Gets the host-verified completion state for display.</summary>
    public string Status => ArtifactId is null ? "Pending" : "Verified";
}
