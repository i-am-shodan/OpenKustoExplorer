namespace OpenKustoExplorer.Application.Agents;

/// <summary>Contains bounded approved recovery state, never provider credentials or private SDK reasoning.</summary>
/// <param name="Request">The current independently approved scope and pinned provider.</param>
/// <param name="Result">Retained evidence/public report and uncommitted proposals.</param>
/// <param name="Phase">The public application checkpoint phase.</param>
/// <param name="UpdatedAtUtc">The checkpoint time.</param>
/// <param name="RemainingActiveTime">The remaining original active-work budget.</param>
/// <param name="QueryReservations">Consumed/reserved data requests, including unresolved dispatch.</param>
/// <param name="ResearchReservations">Consumed/reserved public HTTP requests.</param>
/// <param name="ExternalReservations">Consumed/reserved opaque connector invocations.</param>
/// <param name="PendingApprovalHash">The exact pending action hash, not unapproved response content.</param>
/// <param name="ToolReservations">The consumed common tool-call budget across explicit resumptions.</param>
public sealed record KustoAgentRunCheckpoint(
    KustoAgentRunRequest Request,
    KustoAgentRunResult Result,
    string Phase,
    DateTimeOffset UpdatedAtUtc,
    TimeSpan RemainingActiveTime,
    int QueryReservations,
    int ResearchReservations,
    int ExternalReservations,
    string? PendingApprovalHash = null,
    int ToolReservations = 0);
