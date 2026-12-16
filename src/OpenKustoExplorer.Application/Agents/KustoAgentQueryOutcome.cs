namespace OpenKustoExplorer.Application.Agents;

/// <summary>Distinguishes completed evidence from uncertain dispatch or interrupted requests.</summary>
public enum KustoAgentQueryOutcome
{
    /// <summary>The write-before-dispatch receipt exists; no complete backend receipt is available yet.</summary>
    Pending,

    /// <summary>The backend returned the retained result, including explicit completeness limits.</summary>
    Completed,

    /// <summary>The request returned a sanitized failure.</summary>
    Failed,

    /// <summary>The local request was canceled; remote completion is not implied or rolled back.</summary>
    Canceled,

    /// <summary>A prior pending request has an unresolved outcome and cannot be blindly replayed.</summary>
    Unknown,
}
