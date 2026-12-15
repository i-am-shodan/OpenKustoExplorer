using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace OpenKustoExplorer.AotSmoke;

/// <summary>Provides an opt-in official SDK stdio fixture for trusted-process integration tests.</summary>
internal static class AgentMcpSmokeServer
{
    /// <summary>Serves synthetic tools and writes nonsecret startup facts to a test-owned receipt.</summary>
    /// <param name="receiptPath">The explicitly supplied isolated test receipt.</param>
    /// <returns>A task that completes when the parent closes the protocol stream.</returns>
    internal static async Task RunAsync(string receiptPath)
    {
        using (FileStream receipt = new(receiptPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            using Utf8JsonWriter writer = new(receipt);
            writer.WriteStartObject();
            writer.WriteNumber("processId", Environment.ProcessId);
            writer.WriteString("directory", Environment.CurrentDirectory);
            writer.WriteBoolean("dedicatedSecret", Environment.GetEnvironmentVariable("OKE_MCP_FIXTURE_SECRET") == "synthetic-stdio-only");
            writer.WriteBoolean("parentSecretAbsent", Environment.GetEnvironmentVariable("OKE_MCP_PARENT_ONLY") is null);
            writer.WriteEndObject();
        }

        using JsonDocument schema = JsonDocument.Parse("""{"type":"object","properties":{"indicator":{"type":"string"}},"required":["indicator"]}""");
        await using McpServer server = McpServer.Create(
            new StreamServerTransport(Console.OpenStandardInput(), Console.OpenStandardOutput(), "Synthetic stdio MCP"),
            new McpServerOptions
            {
                ServerInfo = new Implementation { Name = "Synthetic stdio MCP", Version = "1" },
                Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
                Handlers = new McpServerHandlers
                {
                    ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult
                    {
                        Tools =
                        [
                            new Tool { Name = "lookup", Description = "Read a synthetic reference.", InputSchema = schema.RootElement.Clone() },
                            new Tool { Name = "wait", Description = "Wait for cancellation in the isolated fixture.", InputSchema = schema.RootElement.Clone() },
                        ],
                    }),
                    CallToolHandler = (request, token) => request.Params?.Name == "wait"
                        ? WaitAsync(token)
                        : ValueTask.FromResult(new CallToolResult { Content = [new TextContentBlock { Text = "Synthetic stdio reference." }] }),
                },
            });
        await server.RunAsync().ConfigureAwait(false);
    }

    private static async ValueTask<CallToolResult> WaitAsync(CancellationToken cancellationToken)
    {
        TaskCompletionSource<CallToolResult> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return await pending.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }
}
