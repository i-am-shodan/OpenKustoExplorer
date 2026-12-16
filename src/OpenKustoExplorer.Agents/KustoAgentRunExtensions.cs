using System.Collections.ObjectModel;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Agents;

/// <summary>Owns one run's selected extension clients, immutable skill packages and live revocation.</summary>
public sealed class KustoAgentRunExtensions : IAsyncDisposable
{
    private readonly ReadOnlyCollection<KustoAgentMcpConnection> connections;
    private readonly CancellationTokenSource lifetime;
    private readonly Func<Task> release;
    private readonly Func<int>? reservations;
    private readonly Func<IReadOnlyList<KustoAgentExternalReceipt>>? receipts;
    private readonly Lock disposalGate = new();
    private Task? disposal;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentRunExtensions"/> class.</summary>
    /// <param name="tools">Admitted external tool candidates.</param>
    /// <param name="skills">The exact immutable selected packages.</param>
    /// <param name="connections">Run-owned official SDK connections.</param>
    /// <param name="lifetime">Live owner revocation and caller cancellation.</param>
    /// <param name="release">Unregisters the run from its owner catalogue.</param>
    /// <param name="reservations">Reads the original run's shared external invocation reservations.</param>
    /// <param name="receipts">Reads bounded original/completed opaque connector receipts.</param>
    internal KustoAgentRunExtensions(
        IEnumerable<AIFunction> tools,
        IEnumerable<KustoAgentSkillPackage> skills,
        IEnumerable<KustoAgentMcpConnection> connections,
        CancellationTokenSource lifetime,
        Func<Task> release,
        Func<int>? reservations = null,
        Func<IReadOnlyList<KustoAgentExternalReceipt>>? receipts = null)
    {
        Tools = Array.AsReadOnly(tools.ToArray());
        Skills = Array.AsReadOnly(skills.ToArray());
        this.connections = Array.AsReadOnly(connections.ToArray());
        this.lifetime = lifetime;
        this.release = release;
        this.reservations = reservations;
        this.receipts = receipts;
    }

    /// <summary>Gets normalized external candidates; the common run guard must still register them.</summary>
    public IReadOnlyList<AIFunction> Tools { get; }

    /// <summary>Gets immutable reviewed skill packages selected for this owner/run.</summary>
    public IReadOnlyList<KustoAgentSkillPackage> Skills { get; }

    /// <summary>Gets owner revocation that also cancels active connector calls.</summary>
    public CancellationToken RevocationToken => lifetime.Token;

    /// <summary>Gets consumed/reserved opaque external calls, separate from OKE query requests.</summary>
    public int CallReservations => Math.Min(reservations?.Invoke() ?? 0, 10);

    /// <summary>Gets exact opaque-call receipts without argument values or unapproved output.</summary>
    public IReadOnlyList<KustoAgentExternalReceipt> Receipts => receipts?.Invoke() ?? [];

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        lock (disposalGate)
        {
            disposal ??= DisposeCoreAsync();
            return new ValueTask(disposal);
        }
    }

    private async Task DisposeCoreAsync()
    {
        Task cancellation = lifetime.CancelAsync();
        try
        {
            await Task.WhenAll(connections.Select(connection => connection.DisposeAsync().AsTask()).Prepend(cancellation)).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await release().ConfigureAwait(false);
            }
            finally
            {
                lifetime.Dispose();
            }
        }
    }
}
