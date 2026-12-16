namespace OpenKustoExplorer.Application.Agents;

/// <summary>Identifies the output required to complete a goal step.</summary>
public enum KustoAgentTaskKind
{
    /// <summary>A locally validated, reviewable KQL proposal.</summary>
    Query,

    /// <summary>An explanation that does not require new observations.</summary>
    Answer,

    /// <summary>Findings supported by actual query evidence and independent review.</summary>
    Findings,

    /// <summary>A staged dashboard backed by exact query previews.</summary>
    Dashboard,

    /// <summary>A staged observed graph proposal.</summary>
    Graph,
}
