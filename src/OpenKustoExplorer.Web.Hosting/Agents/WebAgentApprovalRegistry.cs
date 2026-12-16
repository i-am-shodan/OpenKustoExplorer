using System.Collections.Concurrent;

namespace OpenKustoExplorer.Web.Hosting.Agents;

/// <summary>
/// Binds one-use approval responses to authenticated owners, originating runs and exact server actions.
/// </summary>
internal sealed class WebAgentApprovalRegistry
{
    private readonly ConcurrentDictionary<Guid, PendingApproval> pending = new();
    private readonly ConcurrentDictionary<Guid, PendingContext> contexts = new();

    /// <summary>Requests one exact action and removes it on response, disconnect, or cancellation.</summary>
    /// <param name="owner">The server-resolved authenticated owner.</param>
    /// <param name="runId">The active originating run.</param>
    /// <param name="details">The exact action text.</param>
    /// <param name="announce">Publishes the action identifier and review text.</param>
    /// <param name="cancellationToken">Cancels the originating request.</param>
    /// <returns>The one-use independent user decision.</returns>
    internal async Task<bool> RequestAsync(
        string owner,
        Guid runId,
        string details,
        Action<Guid, string> announce,
        CancellationToken cancellationToken)
    {
        if (details.Length > 65_536 || pending.Count + contexts.Count >= 256)
        {
            throw new InvalidOperationException("The pending approval limit was reached.");
        }

        Guid actionId = Guid.NewGuid();
        TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[actionId] = new PendingApproval(owner, runId, completion);
        try
        {
            announce(actionId, details);
            return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            pending.TryRemove(actionId, out _);
        }
    }

    /// <summary>Completes an exact pending action only once and for its authenticated owner/run.</summary>
    /// <param name="owner">The server-resolved authenticated owner.</param>
    /// <param name="runId">The run identifier.</param>
    /// <param name="actionId">The unguessable pending action identifier.</param>
    /// <param name="approved">The user's decision.</param>
    /// <returns>Whether an outstanding matching action accepted this response.</returns>
    internal bool Respond(string owner, Guid runId, Guid actionId, bool approved)
    {
        return pending.TryGetValue(actionId, out PendingApproval? action)
            && string.Equals(action.Owner, owner, StringComparison.Ordinal)
            && action.RunId == runId
            && action.Completion.TrySetResult(approved);
    }

    /// <summary>Requests one approved browser-local context projection, never execution authority.</summary>
    /// <param name="owner">The server-resolved authenticated owner.</param>
    /// <param name="runId">The active originating run.</param>
    /// <param name="announce">Publishes the fixed frontend tool call with its server-issued identifier.</param>
    /// <param name="cancellationToken">Cancels the originating request and pending reply.</param>
    /// <returns>The bounded untrusted client data.</returns>
    internal async Task<string> RequestContextAsync(
        string owner,
        Guid runId,
        Action<Guid> announce,
        CancellationToken cancellationToken)
    {
        if (pending.Count + contexts.Count >= 256)
        {
            throw new InvalidOperationException("The pending context limit was reached.");
        }

        Guid actionId = Guid.NewGuid();
        TaskCompletionSource<string> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        contexts[actionId] = new PendingContext(owner, runId, completion);
        try
        {
            announce(actionId);
            return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            contexts.TryRemove(actionId, out _);
        }
    }

    /// <summary>Accepts one context response only for the matching authenticated owner/run/action.</summary>
    /// <param name="owner">The server-resolved authenticated owner.</param>
    /// <param name="runId">The originating run.</param>
    /// <param name="actionId">The server-issued fixed frontend tool call identifier.</param>
    /// <param name="value">Bounded untrusted client context, not a tool or grant definition.</param>
    /// <returns>Whether the outstanding action accepted the reply once.</returns>
    internal bool RespondContext(string owner, Guid runId, Guid actionId, string value)
    {
        return value.Length <= 16_384
            && contexts.TryGetValue(actionId, out PendingContext? action)
            && string.Equals(action.Owner, owner, StringComparison.Ordinal)
            && action.RunId == runId
            && action.Completion.TrySetResult(value);
    }

    private sealed record PendingApproval(string Owner, Guid RunId, TaskCompletionSource<bool> Completion);

    private sealed record PendingContext(string Owner, Guid RunId, TaskCompletionSource<string> Completion);
}
