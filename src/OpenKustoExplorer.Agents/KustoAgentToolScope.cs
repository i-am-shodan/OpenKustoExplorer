using System.Collections.Frozen;
using Microsoft.Extensions.AI;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Holds a host-approved tool allowlist and a shared invocation budget for one agent run.
/// </summary>
public sealed class KustoAgentToolScope : IDisposable
{
    private readonly FrozenSet<string> approvedToolNames;
    private readonly CancellationTokenSource revocationSource = new();
    private int toolCallCount;
    private bool isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentToolScope"/> class.
    /// </summary>
    /// <param name="approvedToolNames">The exact tool names independently approved by the host.</param>
    /// <param name="maximumToolCalls">The maximum number of admitted calls shared by all agents.</param>
    /// <param name="maximumOutputCharacters">The maximum serialized output characters per call.</param>
    public KustoAgentToolScope(
        IEnumerable<string> approvedToolNames,
        int maximumToolCalls = 50,
        int maximumOutputCharacters = 20_000)
    {
        ArgumentNullException.ThrowIfNull(approvedToolNames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumToolCalls);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumOutputCharacters);
        this.approvedToolNames = approvedToolNames.ToFrozenSet(StringComparer.Ordinal);
        if (this.approvedToolNames.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Approved tool names cannot be empty.", nameof(approvedToolNames));
        }

        MaximumToolCalls = maximumToolCalls;
        MaximumOutputCharacters = maximumOutputCharacters;
    }

    /// <summary>
    /// Gets the maximum number of admitted tool calls for this run.
    /// </summary>
    public int MaximumToolCalls { get; }

    /// <summary>
    /// Gets the maximum serialized output characters per tool call.
    /// </summary>
    public int MaximumOutputCharacters { get; }

    /// <summary>
    /// Gets the number of admitted calls, including calls that subsequently failed.
    /// </summary>
    public int ToolCallCount => Volatile.Read(ref toolCallCount);

    /// <summary>
    /// Gets the token canceled when the host revokes the run's tool approval.
    /// </summary>
    internal CancellationToken RevocationToken => revocationSource.Token;

    /// <summary>Gets the optional host-owned active-work accounting callback, not tool authority.</summary>
    internal Func<string, IDisposable?>? BeginWork { get; init; }

    /// <summary>Gets pending user steering at a guarded action boundary.</summary>
    internal Func<CancellationToken, Task<string>>? ReadSteering { get; init; }

    /// <summary>Gets the public tool-start notification callback.</summary>
    internal Action<string, AIFunctionArguments>? ToolStarted { get; init; }

    /// <summary>
    /// Revokes future tool calls and requests cancellation of admitted calls.
    /// </summary>
    /// <returns>A task that completes after cancellation callbacks finish.</returns>
    public Task RevokeAsync()
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        return revocationSource.CancelAsync();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!isDisposed)
        {
            revocationSource.Cancel();
            revocationSource.Dispose();
            isDisposed = true;
        }
    }

    /// <summary>
    /// Checks whether a function may be advertised without reserving an invocation.
    /// </summary>
    /// <param name="toolName">The exact function name.</param>
    /// <returns>Whether the current host grant includes the function.</returns>
    public bool IsApproved(string toolName)
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        return !revocationSource.IsCancellationRequested && approvedToolNames.Contains(toolName);
    }

    /// <summary>
    /// Checks current host approval and atomically reserves one tool invocation.
    /// </summary>
    /// <param name="toolName">The exact function name to admit.</param>
    internal void Admit(string toolName)
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        if (revocationSource.IsCancellationRequested || !approvedToolNames.Contains(toolName))
        {
            throw new UnauthorizedAccessException("The agent tool is not approved for this run.");
        }

        while (true)
        {
            int previousCount = Volatile.Read(ref toolCallCount);
            if (previousCount >= MaximumToolCalls)
            {
                throw new InvalidOperationException("The agent run's tool invocation budget is exhausted.");
            }

            if (Interlocked.CompareExchange(ref toolCallCount, previousCount + 1, previousCount) == previousCount)
            {
                return;
            }
        }
    }
}
