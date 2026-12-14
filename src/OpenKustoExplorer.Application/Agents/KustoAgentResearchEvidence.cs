namespace OpenKustoExplorer.Application.Agents;

/// <summary>Labels an approved public request and its separately shared bounded source excerpt.</summary>
/// <param name="Id">The stable external-source reference.</param>
/// <param name="Url">The exact independently approved public HTTPS request.</param>
/// <param name="RetrievedAtUtc">The source retrieval time.</param>
/// <param name="Excerpt">The bounded external content, or null when response sharing was denied.</param>
/// <param name="IsLimited">Whether the retained projection omits source content.</param>
/// <param name="HasCompleted">Whether a complete transport receipt exists; false is unresolved, never permission to repeat.</param>
public sealed record KustoAgentResearchEvidence(Guid Id, Uri Url, DateTimeOffset RetrievedAtUtc, string? Excerpt, bool IsLimited, bool HasCompleted = true);
