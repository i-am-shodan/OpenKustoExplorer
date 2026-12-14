namespace OpenKustoExplorer.Application.Agents;

/// <summary>Retains an observed-query graph proposal without copying the user's live graph into host history.</summary>
/// <param name="Id">The deterministic normalized ingestion/proposal identifier.</param>
/// <param name="EvidenceId">The actual retained OKE query evidence backing the proposal.</param>
/// <param name="Mapping">The explicitly reviewed bounded source/target/type-column mapping.</param>
/// <param name="GraphId">The original named graph, not a later active graph.</param>
/// <param name="GenerationId">The original generation reviewed before investigation.</param>
/// <param name="IngestionRevision">The original append-only observation revision.</param>
public sealed record KustoAgentGraphProposal(Guid Id, Guid EvidenceId, string Mapping, Guid GraphId, Guid GenerationId, long IngestionRevision);
