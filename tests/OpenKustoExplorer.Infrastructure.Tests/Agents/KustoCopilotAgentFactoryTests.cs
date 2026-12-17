using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using GitHub.Copilot;
using GitHub.Copilot.Rpc;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Infrastructure.Assistance;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>
/// Verifies the official Copilot adapter receives explicit, bounded host capabilities only.
/// </summary>
#pragma warning disable GHCP001
public sealed class KustoCopilotAgentFactoryTests
{
    /// <summary>
    /// Verifies session cloning retains the security controls required for adapter create/resume.
    /// </summary>
    [Fact]
    public void SessionConfigurationDisablesImplicitRuntimeCapabilities()
    {
        AIFunction tool = AIFunctionFactory.Create(() => "evidence", name: "read_evidence");
        using KustoAgentToolScope scope = new([tool.Name]);

        SessionConfig configuration = KustoCopilotAgentFactory.CreateSessionConfig(
            "synthetic-model",
            "Use only approved evidence.",
            scope,
            [tool]).Clone();

        Assert.Equal([tool.Name], configuration.AvailableTools);
        Assert.IsType<KustoAgentToolGuard>(Assert.Single(configuration.Tools!));
        Assert.Empty(configuration.McpServers!);
        Assert.False(configuration.EnableConfigDiscovery);
        Assert.False(configuration.EnableFileHooks);
        Assert.False(configuration.EnableHostGitOperations);
        Assert.False(configuration.EnableOnDemandInstructionDiscovery);
        Assert.False(configuration.EnableSessionStore);
        Assert.False(configuration.EnableSessionTelemetry);
        Assert.False(configuration.EnableExperimentalMode);
        Assert.False(configuration.EnableSkills);
        Assert.True(configuration.SkipEmbeddingRetrieval);
        Assert.Equal(EmbeddingCacheStorageMode.InMemory, configuration.EmbeddingCacheStorage);
        Assert.False(configuration.Memory!.Enabled);
        Assert.False(configuration.LargeOutput!.Enabled);
        Assert.False(configuration.ToolSearch!.Enabled);
        Assert.Equal(RemoteSessionMode.Off, configuration.RemoteSession);
        Assert.True(configuration.CustomAgentsLocalOnly);
        Assert.False(configuration.CoauthorEnabled);
        Assert.False(configuration.ManageScheduleEnabled);
        Assert.Equal(SystemMessageMode.Replace, configuration.SystemMessage!.Mode);
        Assert.False(configuration.InfiniteSessions!.Enabled);
        Assert.True(configuration.SkipCustomInstructions);
    }

    /// <summary>Verifies the actual pinned SDK adapter preserves security settings on create and explicit SDK resume.</summary>
    /// <returns>A task that completes after both real transport requests and session cleanup.</returns>
    [Fact]
    public async Task OfficialAdapterCreateAndResumePreserveHardenedWireConfiguration()
    {
        using CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(60));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using CopilotClient client = new(new CopilotClientOptions { Connection = RuntimeConnection.ForUri("127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture)) });
        Task connecting = client.StartAsync(lifetime.Token);
        using TcpClient connection = await listener.AcceptTcpClientAsync(lifetime.Token);
        using IDisposable transport = CreateSdkTestTransport(connection.GetStream());
        List<JsonElement> configurations = [];
        List<JsonElement> updates = [];
        Register(transport, "connect", _ => Json("""{"protocolVersion":3}"""));
        Register(transport, "session.create", request => CaptureSession(request, configurations));
        Register(transport, "session.resume", request => CaptureSession(request, configurations));
        Register(transport, "session.options.update", request =>
        {
            updates.Add(request.Clone());
            return Json("{}");
        });
        Register(transport, "session.detach", _ => Json("""{"success":true}"""));
        Register(transport, "session.send", _ => throw new InvalidOperationException("Synthetic transport boundary; no model call is made."));
        transport.GetType().GetMethod("StartListening")!.Invoke(transport, null);
        await connecting;
        AIFunction tool = AIFunctionFactory.Create(() => "retained evidence", name: "read_evidence");
        using KustoAgentToolScope scope = new([tool.Name]);
        await using Microsoft.Agents.AI.GitHub.Copilot.GitHubCopilotAgent agent = new(client, KustoCopilotAgentFactory.CreateSessionConfig("synthetic-model", "Use only approved retained evidence.", scope, [tool]), name: "Investigator");
        AgentSession session = await agent.CreateSessionAsync(lifetime.Token);
        await Assert.ThrowsAsync<IOException>(() => agent.RunAsync("Inspect synthetic evidence.", session, cancellationToken: lifetime.Token));
        JsonElement checkpoint = await agent.SerializeSessionAsync(session, cancellationToken: lifetime.Token);
        AgentSession resumed = await agent.DeserializeSessionAsync(checkpoint, cancellationToken: lifetime.Token);

        await Assert.ThrowsAsync<IOException>(() => agent.RunAsync("Continue only from retained evidence.", resumed, cancellationToken: lifetime.Token));

        Assert.Equal(2, configurations.Count);
        foreach (JsonElement configuration in configurations)
        {
            Assert.Equal([tool.Name], configuration.GetProperty("availableTools").EnumerateArray().Select(item => item.GetString()));
            Assert.Empty(configuration.GetProperty("mcpServers").EnumerateObject());
            Assert.False(configuration.GetProperty("enableConfigDiscovery").GetBoolean());
            Assert.False(configuration.GetProperty("enableSessionStore").GetBoolean());
            Assert.False(configuration.GetProperty("enableSkills").GetBoolean());
            Assert.False(configuration.GetProperty("enableSessionTelemetry").GetBoolean());
            Assert.False(configuration.GetProperty("memory").GetProperty("enabled").GetBoolean());
            Assert.True(configuration.GetProperty("skipEmbeddingRetrieval").GetBoolean());
            Assert.Equal("replace", configuration.GetProperty("systemMessage").GetProperty("mode").GetString());
            Assert.Equal("synthetic-model", configuration.GetProperty("model").GetString());
        }

        Assert.Equal(configurations[0].GetProperty("sessionId").GetString(), configurations[1].GetProperty("sessionId").GetString());
        Assert.Equal(2, updates.Count);
        Assert.All(updates, update => Assert.True(update.GetProperty("skipCustomInstructions").GetBoolean()));
        await client.StopAsync();
    }

    /// <summary>Verifies the SDK-backed Agent turn receives real SDK events and returns the bounded assistant response.</summary>
    /// <returns>A task that completes after successful inference, detach and framework response projection.</returns>
    [Fact]
    public async Task SdkBackedTurnReturnsActualAssistantEvents()
    {
        using CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(60));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using CopilotClient client = new(new CopilotClientOptions { Connection = RuntimeConnection.ForUri("127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture)) });
        Task connecting = client.StartAsync(lifetime.Token);
        using TcpClient connection = await listener.AcceptTcpClientAsync(lifetime.Token);
        using IDisposable transport = CreateSdkTestTransport(connection.GetStream());
        List<JsonElement> configurations = [];
        TaskCompletionSource toolCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Register(transport, "connect", _ => Json("""{"protocolVersion":3}"""));
        Register(transport, "session.create", request => CaptureSession(request, configurations));
        Register(transport, "session.options.update", _ => Json("{}"));
        Register(transport, "session.detach", _ => Json("""{"success":true}"""));
        Register(transport, "session.tools.handlePendingToolCall", request =>
        {
            Assert.Equal("synthetic-tool", request.GetProperty("requestId").GetString());
            Assert.Contains("retained primary evidence", request.GetProperty("result").GetProperty("textResultForLlm").GetString(), StringComparison.Ordinal);
            toolCompleted.TrySetResult();
            return Json("{}");
        });
        RegisterAsync(transport, "session.send", async request =>
        {
            string id = request.GetProperty("sessionId").GetString()!;
            Assert.Contains("Inspect synthetic evidence", request.GetProperty("prompt").GetString(), StringComparison.Ordinal);
            await SendEventAsync(transport, id, "external_tool.requested", new JsonObject { ["sessionId"] = id, ["requestId"] = "synthetic-tool", ["toolCallId"] = "synthetic-call", ["toolName"] = "read_evidence", ["arguments"] = new JsonObject() }, lifetime.Token);
            await toolCompleted.Task.WaitAsync(lifetime.Token);
            await SendEventAsync(transport, id, "assistant.message", new JsonObject { ["messageId"] = "synthetic-response", ["content"] = "Reviewed synthetic Copilot evidence." }, lifetime.Token);
            await SendEventAsync(transport, id, "session.idle", new JsonObject { ["mode"] = "interactive" }, lifetime.Token);
            return Json("""{"messageId":"synthetic-request"}""");
        });
        transport.GetType().GetMethod("StartListening")!.Invoke(transport, null);
        await connecting;
        int calls = 0;
        AIFunction tool = AIFunctionFactory.Create(
            () =>
            {
                calls++;
                return "retained primary evidence";
            },
            name: "read_evidence");
        using KustoAgentToolScope scope = new([tool.Name]);
        ChatClientAgent agent = KustoCopilotAgentFactory.Create(client, "Investigator", "synthetic-model", "Use only approved retained evidence.", scope, [tool]);

        AgentResponse response = await agent.RunAsync("Inspect synthetic evidence.", cancellationToken: lifetime.Token);

        Assert.Equal("Reviewed synthetic Copilot evidence.", response.Text);
        Assert.Equal(1, calls);
        Assert.Equal(1, scope.ToolCallCount);
        Assert.Single(configurations);
        await client.StopAsync();
    }

    /// <summary>Verifies cancellation aborts the actual run-owned SDK turn rather than only detaching its event reader.</summary>
    /// <returns>A task that completes after provider cancellation is acknowledged through the real transport.</returns>
    [Fact]
    public async Task CancellationAbortsTheActualCopilotTurn()
    {
        using CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(60));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        await using CopilotClient client = new(new CopilotClientOptions { Connection = RuntimeConnection.ForUri("127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture)) });
        Task connecting = client.StartAsync(lifetime.Token);
        using TcpClient connection = await listener.AcceptTcpClientAsync(lifetime.Token);
        using IDisposable transport = CreateSdkTestTransport(connection.GetStream());
        List<JsonElement> configurations = [];
        TaskCompletionSource sent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int aborts = 0;
        Register(transport, "connect", _ => Json("""{"protocolVersion":3}"""));
        Register(transport, "session.create", request => CaptureSession(request, configurations));
        Register(transport, "session.options.update", _ => Json("{}"));
        Register(transport, "session.detach", _ => Json("""{"success":true}"""));
        Register(transport, "session.abort", _ =>
        {
            Interlocked.Increment(ref aborts);
            return Json("{}");
        });
        Register(transport, "session.send", _ =>
        {
            sent.TrySetResult();
            return Json("""{"messageId":"synthetic-pending-turn"}""");
        });
        transport.GetType().GetMethod("StartListening")!.Invoke(transport, null);
        await connecting;
        using KustoAgentToolScope scope = new([]);
        ChatClientAgent agent = KustoCopilotAgentFactory.Create(client, "Investigator", "synthetic-model", "Use only approved retained evidence.", scope);
        using CancellationTokenSource turn = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        Task<AgentResponse> running = agent.RunAsync("Inspect synthetic evidence.", cancellationToken: turn.Token);
        await sent.Task.WaitAsync(lifetime.Token);

        await turn.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        Assert.Equal(1, Volatile.Read(ref aborts));
        await client.StopAsync();
    }

    /// <summary>
    /// Verifies permission decisions recheck revocation and never approve raw MCP or unknown tools.
    /// </summary>
    /// <returns>A task that completes after all permission decisions are checked.</returns>
    [Fact]
    public async Task PermissionDecisionsRecheckTheRunScope()
    {
        AIFunction tool = AIFunctionFactory.Create(() => "evidence", name: "read_evidence");
        using KustoAgentToolScope scope = new([tool.Name, "unregistered"]);
        SessionConfig configuration = KustoCopilotAgentFactory.CreateSessionConfig("model", "instructions", scope, [tool]);
        PermissionRequestCustomTool request = new()
        {
            Kind = "custom-tool",
            ToolCallId = "call-1",
            ToolName = tool.Name,
            ToolDescription = "Read bounded evidence",
        };

        PermissionDecision approved = await configuration.OnPermissionRequest!(request, null!);
        Assert.Equal(PermissionDecision.ApproveOnce().Kind, approved.Kind);
        request.ToolName = "unregistered";
        PermissionDecision unknown = await configuration.OnPermissionRequest(request, null!);
        Assert.Equal(PermissionDecision.Reject("test").Kind, unknown.Kind);
        PermissionRequestMcp mcpRequest = new()
        {
            Kind = "mcp",
            ToolCallId = "mcp-call",
            ToolName = tool.Name,
            ToolTitle = "Read evidence",
            ServerName = "untrusted-server",
            ReadOnly = true,
        };
        PermissionDecision rawMcp = await configuration.OnPermissionRequest(mcpRequest, null!);
        Assert.Equal(PermissionDecision.Reject("test").Kind, rawMcp.Kind);
        request.ToolName = tool.Name;
        await scope.RevokeAsync();
        PermissionDecision revoked = await configuration.OnPermissionRequest(request, null!);
        Assert.Equal(PermissionDecision.Reject("test").Kind, revoked.Kind);
    }

    /// <summary>
    /// Verifies a run allowlist does not silently authorize a manual-approval function.
    /// </summary>
    /// <returns>A task that completes after the permission request is rejected.</returns>
    [Fact]
    public async Task ManualApprovalCannotBeInferredFromToolNames()
    {
        AIFunction tool = AIFunctionFactory.Create(() => "evidence", name: "read_evidence");
        using KustoAgentToolScope scope = new([tool.Name]);
        SessionConfig configuration = KustoCopilotAgentFactory.CreateSessionConfig(
            "model",
            "instructions",
            scope,
            [new ApprovalRequiredAIFunction(tool)]);

        PermissionRequestCustomTool request = new()
        {
            Kind = "custom-tool",
            ToolCallId = "manual-call",
            ToolName = tool.Name,
            ToolDescription = "Requires explicit approval",
        };
        PermissionDecision decision = await configuration.OnPermissionRequest!(request, null!);

        Assert.Equal(PermissionDecision.Reject("test").Kind, decision.Kind);
    }

    private static JsonElement Json(string value)
    {
        using JsonDocument document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    private static JsonElement CaptureSession(JsonElement request, List<JsonElement> configurations)
    {
        configurations.Add(request.Clone());
        return Json(new JsonObject { ["sessionId"] = request.GetProperty("sessionId").GetString(), ["workspacePath"] = null }.ToJsonString());
    }

    private static IDisposable CreateSdkTestTransport(Stream stream)
    {
        Type type = typeof(CopilotClient).Assembly.GetType("GitHub.Copilot.JsonRpc", throwOnError: true)!;
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
        return (IDisposable)Activator.CreateInstance(type, stream, stream, options, null)!;
    }

    private static void Register(IDisposable transport, string method, Func<JsonElement, JsonElement> handler)
        => transport.GetType().GetMethod("SetLocalRpcMethod", BindingFlags.Instance | BindingFlags.Public)!.Invoke(transport, [method, handler, true]);

    private static void RegisterAsync(IDisposable transport, string method, Func<JsonElement, ValueTask<JsonElement>> handler)
        => transport.GetType().GetMethod("SetLocalRpcMethod", BindingFlags.Instance | BindingFlags.Public)!.Invoke(transport, [method, handler, true]);

    private static async Task SendEventAsync(IDisposable transport, string sessionId, string kind, JsonObject data, CancellationToken cancellationToken)
    {
        JsonElement value = Json(new JsonObject
        {
            ["id"] = Guid.NewGuid(),
            ["type"] = kind,
            ["timestamp"] = DateTimeOffset.UtcNow,
            ["parentId"] = null,
            ["data"] = data,
        }.ToJsonString());
        MethodInfo invoke = transport.GetType().GetMethod("InvokeAsync")!.MakeGenericMethod(typeof(JsonElement));
        await (Task<JsonElement>)invoke.Invoke(transport, ["session.event", new object[] { sessionId, value }, cancellationToken, null])!;
    }
}
#pragma warning restore GHCP001
