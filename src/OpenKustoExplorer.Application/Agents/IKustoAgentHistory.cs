namespace OpenKustoExplorer.Application.Agents;

/// <summary>Reads/deletes explicitly retained owner run state; history operations are never model tools.</summary>
public interface IKustoAgentHistory
{
    /// <summary>Gets bounded run summaries for the current host-resolved owner.</summary>
    /// <param name="cancellationToken">Cancels listing.</param>
    /// <returns>The newest retained run summaries.</returns>
    public Task<IReadOnlyList<KustoAgentRunSummary>> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Loads approved retained evidence and marks interrupted pending dispatch as unknown.</summary>
    /// <param name="runId">The exact owner-scoped run.</param>
    /// <param name="cancellationToken">Cancels loading.</param>
    /// <returns>The bounded checkpoint, or null when unavailable.</returns>
    public Task<KustoAgentRunCheckpoint?> LoadAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>Deletes retained run data without replaying or canceling unrelated work.</summary>
    /// <param name="runId">The exact owner-scoped run.</param>
    /// <param name="cancellationToken">Cancels deletion.</param>
    /// <returns>A task that completes after the explicit deletion.</returns>
    public Task DeleteAsync(Guid runId, CancellationToken cancellationToken = default);
}
