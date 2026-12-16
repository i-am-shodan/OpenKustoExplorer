using System.Text.Json;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Kusto.Gateway.V1;
using OpenKustoExplorer.Portable.Assistance;

namespace OpenKustoExplorer.Browser;

/// <summary>Provides owner-scoped extension management over fixed authenticated BFF actions.</summary>
/// <param name="gateway">The authenticated same-origin BFF gateway.</param>
internal sealed class BrowserAgentExtensionService(KustoGatewayClient gateway) : IKustoAgentExtensionService
{
    /// <inheritdoc />
    public bool SupportsLocalProcesses => false;

    /// <inheritdoc />
    public async Task<IReadOnlyList<KustoAgentExtensionInfo>> GetAsync(CancellationToken cancellationToken = default)
        => KustoAgentExtensionJson.ReadCatalog(await gateway.ManageAgentExtensionsAsync("catalog", "{}"u8.ToArray(), cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public Task ImportAsync(string kind, string definition, CancellationToken cancellationToken = default)
        => gateway.ManageAgentExtensionsAsync("import", Arguments(kind: kind, definition: definition), cancellationToken);

    /// <inheritdoc />
    public Task ImportSkillAsync(KustoAgentSkillPackage package, CancellationToken cancellationToken = default)
        => ImportAsync("skill", KustoAgentExtensionJson.WriteSkill(package), cancellationToken);

    /// <inheritdoc />
    public Task TrustAsync(string id, string expectedHash, CancellationToken cancellationToken = default)
        => gateway.ManageAgentExtensionsAsync("trust", Arguments(id, expectedHash), cancellationToken);

    /// <inheritdoc />
    public async Task<string> InspectAsync(string id, string expectedHash, CancellationToken cancellationToken = default)
    {
        using JsonDocument review = JsonDocument.Parse(await gateway.ManageAgentExtensionsAsync("inspect", Arguments(id, expectedHash), cancellationToken).ConfigureAwait(false));
        return review.RootElement.GetString() ?? string.Empty;
    }

    /// <inheritdoc />
    public Task SetEnabledAsync(string id, string expectedHash, bool enabled, CancellationToken cancellationToken = default)
        => gateway.ManageAgentExtensionsAsync("enable", Arguments(id, expectedHash, enabled), cancellationToken);

    /// <inheritdoc />
    public Task RemoveAsync(string id, string expectedHash, CancellationToken cancellationToken = default)
        => gateway.ManageAgentExtensionsAsync("remove", Arguments(id, expectedHash), cancellationToken);

    /// <inheritdoc />
    public Task<string> ExportAsync(string id, CancellationToken cancellationToken = default)
        => gateway.ManageAgentExtensionsAsync("export", Arguments(id), cancellationToken);

    private static byte[] Arguments(string? id = null, string? hash = null, bool enabled = false, string? kind = null, string? definition = null)
    {
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            writer.WriteString("id", id);
            writer.WriteString("hash", hash);
            writer.WriteBoolean("enabled", enabled);
            writer.WriteString("kind", kind);
            writer.WriteString("definition", definition);
            writer.WriteEndObject();
        }

        return bytes.ToArray();
    }
}
