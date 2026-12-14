using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>
/// Retains one exact executed query and its bounded result, separately from manual recording.
/// </summary>
/// <param name="Id">The immutable evidence identifier.</param>
/// <param name="Target">The original explicit database target.</param>
/// <param name="QueryText">The exact prepared executable query.</param>
/// <param name="StartedAtUtc">The query start time.</param>
/// <param name="Result">The bounded materialized result, or null for a failed request.</param>
/// <param name="Error">A credential-free failure description.</param>
/// <param name="Outcome">The explicit backend/dispatch outcome, including unresolved interruption.</param>
public sealed record KustoAgentQueryEvidence(
    Guid Id,
    KustoDataSourceTarget Target,
    string QueryText,
    DateTimeOffset StartedAtUtc,
    KustoQueryResult? Result,
    string? Error,
    KustoAgentQueryOutcome Outcome = KustoAgentQueryOutcome.Completed);
