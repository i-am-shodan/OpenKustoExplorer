using GitHub.Copilot;
using GitHub.Copilot.Rpc;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;

#pragma warning disable GHCP001

namespace OpenKustoExplorer.Infrastructure.Assistance;

/// <summary>
/// Composes the desktop Copilot adapter without granting CLI, filesystem, or native MCP tools.
/// </summary>
internal static class KustoCopilotAgentFactory
{
    /// <summary>
    /// Creates a Copilot agent using the same guarded functions as chat-client agents.
    /// </summary>
    /// <param name="client">The authenticated host-owned Copilot client.</param>
    /// <param name="name">The role name.</param>
    /// <param name="model">The selected model.</param>
    /// <param name="instructions">The approved role instructions.</param>
    /// <param name="scope">The run's independently approved scope.</param>
    /// <param name="tools">The candidate host functions.</param>
    /// <returns>The SDK agent; ownership of the client remains with its host.</returns>
    internal static ChatClientAgent Create(
        CopilotClient client,
        string name,
        string model,
        string instructions,
        KustoAgentToolScope scope,
        IEnumerable<AIFunction>? tools = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return KustoAgentFactory.CreateChatAgent(
            new KustoCopilotChatClient(client, (options) => CreateSessionConfig(model, instructions, scope, options?.Tools?.OfType<AIFunction>())),
            name,
            instructions,
            scope,
            tools);
    }

    /// <summary>
    /// Builds a deny-by-default configuration that the SDK adapter carries into its sessions.
    /// </summary>
    /// <param name="model">The selected model.</param>
    /// <param name="instructions">The approved role instructions.</param>
    /// <param name="scope">The run's independently approved scope.</param>
    /// <param name="tools">The candidate host functions.</param>
    /// <returns>The isolated Copilot session configuration.</returns>
    internal static SessionConfig CreateSessionConfig(
        string model,
        string instructions,
        KustoAgentToolScope scope,
        IEnumerable<AIFunction>? tools = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        IReadOnlyList<AIFunction> guarded = KustoAgentFactory.CreateTools(scope, tools);
        return new SessionConfig
        {
            AvailableTools = guarded.Select(function => function.Name).ToArray(),
            ClientName = "Open Kusto Explorer Agent",
            EnableConfigDiscovery = false,
            EnableFileHooks = false,
            EnableHostGitOperations = false,
            EnableOnDemandInstructionDiscovery = false,
            EnableSessionStore = false,
            EnableSessionTelemetry = false,
            EnableExperimentalMode = false,
            EnableSkills = false,
            SkipEmbeddingRetrieval = true,
            EmbeddingCacheStorage = EmbeddingCacheStorageMode.InMemory,
            Memory = new MemoryConfiguration { Enabled = false },
            LargeOutput = new LargeToolOutputConfig { Enabled = false },
            ToolSearch = new ToolSearchConfig { Enabled = false },
            RemoteSession = RemoteSessionMode.Off,
            CustomAgentsLocalOnly = true,
            CoauthorEnabled = false,
            ManageScheduleEnabled = false,
            InfiniteSessions = new InfiniteSessionConfig { Enabled = false },
            McpServers = new Dictionary<string, McpServerConfig>(StringComparer.Ordinal),
            Model = model,
            OnPermissionRequest = (request, _) => Task.FromResult(
                IsIndependentlyApproved(request, scope, guarded)
                    ? PermissionDecision.ApproveOnce()
                    : PermissionDecision.Reject("Only independently approved OKE agent tools are available.")),
            SkipCustomInstructions = true,
            SystemMessage = new SystemMessageConfig { Content = instructions, Mode = SystemMessageMode.Replace },
            Tools = guarded.Cast<AIFunctionDeclaration>().ToArray(),
        };
    }

    private static bool IsIndependentlyApproved(PermissionRequest request, KustoAgentToolScope scope, IReadOnlyList<AIFunction> guarded) =>
        request is PermissionRequestCustomTool custom
        && scope.IsApproved(custom.ToolName)
        && guarded.Any(function => string.Equals(function.Name, custom.ToolName, StringComparison.Ordinal)
            && function.GetService<ApprovalRequiredAIFunction>() is null);
}
#pragma warning restore GHCP001
