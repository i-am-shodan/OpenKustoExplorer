using OpenKustoExplorer.Graph;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>Owns an isolated bounded graph projection and explicitly reviewed additive proposals.</summary>
public interface IKustoAgentGraphWorkspace : IDisposable
{
    /// <summary>Gets the named graph and observation revision captured before investigation.</summary>
    public GraphStateSummary BaseState { get; }

    /// <summary>Gets a value indicating whether the initial graph projection omitted source content.</summary>
    public bool IsSeedLimited { get; }

    /// <summary>Gets the uncommitted observed-query batches, excluding the initial source projection.</summary>
    public IReadOnlyList<GraphImportBatch> Drafts { get; }

    /// <summary>Reads or stages fixed graph context without mutating a live graph.</summary>
    /// <param name="action">The exact approved graph action.</param>
    /// <param name="parameters">The bounded explicit JSON arguments.</param>
    /// <param name="cancellationToken">Cancels local graph work.</param>
    /// <returns>A bounded untrusted context projection.</returns>
    public Task<string> InvokeAsync(string action, string parameters, CancellationToken cancellationToken = default);

    /// <summary>Rebuilds one retained verified proposal against its unchanged reviewed base or a matching prior publication receipt.</summary>
    /// <param name="proposal">The retained mapping and exact graph content pin.</param>
    /// <param name="evidence">The retained observed source query, not model-supplied rows.</param>
    /// <param name="cancellationToken">Cancels local draft reconstruction.</param>
    /// <returns>A task that completes after run-local restoration, never publication.</returns>
    public Task RestoreDraftAsync(KustoAgentGraphProposal proposal, KustoAgentQueryEvidence evidence, CancellationToken cancellationToken = default);

    /// <summary>Publishes one proposal only after independent user review of its exact content.</summary>
    /// <param name="ingestionId">The stable reviewed proposal identifier.</param>
    /// <param name="cancellationToken">Cancels and rolls back publication.</param>
    /// <returns>A task that completes after durable atomic application or a matching prior receipt.</returns>
    public Task PublishAsync(Guid ingestionId, CancellationToken cancellationToken = default);
}
