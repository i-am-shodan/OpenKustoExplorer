using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Namespaces an SDK MCP function and normalizes its external output before the common tool guard.
/// </summary>
public sealed class KustoAgentMcpFunction : DelegatingAIFunction
{
    private readonly string serverId;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentMcpFunction"/> class.
    /// </summary>
    /// <param name="serverId">The independently approved server profile identifier.</param>
    /// <param name="function">The function discovered through the official MCP client.</param>
    public KustoAgentMcpFunction(string serverId, AIFunction function)
        : base(function)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        this.serverId = serverId;
        Name = GetToolName(serverId, function.Name);
    }

    /// <inheritdoc />
    public override string Name { get; }

    /// <inheritdoc />
    public override string Description => $"External connector {serverId}/{InnerFunction.Name}. {InnerFunction.Description}";

    /// <summary>
    /// Computes a provider-compatible stable name without allowing a server to shadow built-in tools.
    /// </summary>
    /// <param name="serverId">The approved server profile identifier.</param>
    /// <param name="toolName">The exact tool name on that server.</param>
    /// <returns>A deterministic namespaced identifier.</returns>
    public static string GetToolName(string serverId, string toolName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{serverId}\n{toolName}"));
        return $"mcp_{Convert.ToHexStringLower(hash)[..32]}";
    }

    /// <summary>
    /// Discovers a bounded, explicitly selected set of external functions and applies the run guard.
    /// </summary>
    /// <param name="client">The host-owned, endpoint-validated, owner-isolated MCP client.</param>
    /// <param name="serverId">The approved server profile identifier.</param>
    /// <param name="allowedToolNames">The exact original server tools approved by the host.</param>
    /// <param name="scope">The run grant containing their namespaced identifiers.</param>
    /// <param name="requireApproval">Whether calls require separate manual approval; defaults to true.</param>
    /// <param name="cancellationToken">Cancels discovery.</param>
    /// <returns>The guarded selected tools, never the raw SDK client functions.</returns>
    public static async Task<IReadOnlyList<AIFunction>> DiscoverAsync(
        McpClient client,
        string serverId,
        IEnumerable<string> allowedToolNames,
        KustoAgentToolScope scope,
        bool requireApproval = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        ArgumentNullException.ThrowIfNull(allowedToolNames);
        HashSet<string> allowed = new(allowedToolNames, StringComparer.Ordinal);
        IList<McpClientTool> discovered = await client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        if (discovered.Count > 256)
        {
            throw new InvalidOperationException("The MCP server's tool catalogue exceeds the supported limit.");
        }

        List<AIFunction> selected = [];
        foreach (McpClientTool tool in discovered.Where(tool => allowed.Contains(tool.Name)))
        {
            if (tool.JsonSchema.GetRawText().Length > 32_768 || tool.Description?.Length > 4_096)
            {
                throw new InvalidOperationException("The MCP tool's metadata exceeds the supported limit.");
            }

            AIFunction function = new KustoAgentMcpFunction(serverId, tool);
            selected.Add(requireApproval ? new ApprovalRequiredAIFunction(function) : function);
        }

        return KustoAgentFactory.CreateTools(scope, selected);
    }

    /// <inheritdoc />
    protected override async ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments,
        CancellationToken cancellationToken)
    {
        object? result = InnerFunction is McpClientTool tool
            ? await tool.CallAsync(arguments, cancellationToken: cancellationToken).ConfigureAwait(false)
            : await base.InvokeCoreAsync(arguments, cancellationToken).ConfigureAwait(false);
        if (result is not CallToolResult external)
        {
            return result;
        }

        if (external.IsError == true || external.Content.Any(content => content is not TextContentBlock))
        {
            throw new InvalidOperationException("The external connector returned an error or unsupported content.");
        }

        return JsonSerializer.SerializeToElement(
            external,
            McpJsonUtilities.DefaultOptions.GetTypeInfo(typeof(CallToolResult)));
    }
}
