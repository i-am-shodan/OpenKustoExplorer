namespace OpenKustoExplorer.Application.Agents;

/// <summary>Describes bounded owner-resolved run history without loading retained payloads.</summary>
/// <param name="RunId">The stable run identifier.</param>
/// <param name="Goal">The bounded public goal excerpt.</param>
/// <param name="Phase">The last public checkpoint phase.</param>
/// <param name="UpdatedAtUtc">The checkpoint time.</param>
/// <param name="QueryReservations">Consumed/reserved data requests.</param>
/// <param name="RemainingActiveTime">The remaining original active-work budget.</param>
public sealed record KustoAgentRunSummary(Guid RunId, string Goal, string Phase, DateTimeOffset UpdatedAtUtc, int QueryReservations, TimeSpan RemainingActiveTime);
