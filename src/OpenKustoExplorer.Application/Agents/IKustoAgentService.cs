namespace OpenKustoExplorer.Application.Agents;

/// <summary>
/// Runs a bounded goal through host-owned agents and independently approved application tools.
/// </summary>
public interface IKustoAgentService
{
    /// <summary>
    /// Runs or explicitly resumes a goal within its immutable grant.
    /// </summary>
    /// <param name="request">The goal and approved provider/target/time/sharing scope.</param>
    /// <param name="approve">The host UI callback for one exact action; null denies actions requiring review.</param>
    /// <param name="progress">The optional user-visible activity sink.</param>
    /// <param name="clientTools">The optional approved local-context callback; never a command or credential executor.</param>
    /// <param name="cancellationToken">Cancels the run and its active requests.</param>
    /// <returns>The verified goal outcome, requested deliverables, retained evidence, and unapplied artifact proposals.</returns>
    public Task<KustoAgentRunResult> RunAsync(
        KustoAgentRunRequest request,
        Func<string, CancellationToken, Task<bool>>? approve = null,
        IProgress<KustoAgentActivity>? progress = null,
        Func<string, string, CancellationToken, Task<string>>? clientTools = null,
        CancellationToken cancellationToken = default);
}
