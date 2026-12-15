using System.Text;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Kusto.Gateway.V1;
using OpenKustoExplorer.Portable.Assistance;

namespace OpenKustoExplorer.Browser;

/// <summary>Loads only the authenticated owner's opt-in public checkpoints through fixed BFF actions.</summary>
/// <param name="gateway">The authenticated same-origin BFF gateway.</param>
internal sealed class BrowserAgentHistory(KustoGatewayClient gateway) : IKustoAgentHistory
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<KustoAgentRunSummary>> GetAsync(CancellationToken cancellationToken = default)
        => KustoAgentHistoryJson.Read(await gateway.ManageAgentHistoryAsync("catalog", "{}"u8.ToArray(), cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public async Task<KustoAgentRunCheckpoint?> LoadAsync(Guid runId, CancellationToken cancellationToken = default)
        => KustoAgentCheckpointJson.Read(Encoding.UTF8.GetBytes(await gateway.ManageAgentHistoryAsync("load", Arguments(runId), cancellationToken).ConfigureAwait(false)));

    /// <inheritdoc />
    public Task DeleteAsync(Guid runId, CancellationToken cancellationToken = default)
        => gateway.ManageAgentHistoryAsync("delete", Arguments(runId), cancellationToken);

    private static byte[] Arguments(Guid runId) => Encoding.UTF8.GetBytes($"{{\"runId\":\"{runId:D}\"}}");
}
