using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>
/// Verifies SDK MCP functions reuse the standard tool boundary without becoming trusted observations.
/// </summary>
public sealed class KustoAgentMcpFunctionTests
{
    /// <summary>
    /// Verifies the SDK's callable type and external output work with the existing guard.
    /// </summary>
    /// <returns>A task that completes after bounded external text is normalized.</returns>
    [Fact]
    public async Task OfficialSdkFunctionsUseTheCommonGuard()
    {
        Assert.True(typeof(AIFunction).IsAssignableFrom(typeof(McpClientTool)));
        ConnectorFunction inner = new(new CallToolResult { Content = [new TextContentBlock { Text = "External reference" }] });
        KustoAgentMcpFunction function = new("intelligence", inner);
        using KustoAgentToolScope scope = new([function.Name]);
        AIFunction guarded = Assert.Single(KustoAgentFactory.CreateTools(scope, [function]));

        JsonElement result = Assert.IsType<JsonElement>(await guarded.InvokeAsync(new AIFunctionArguments()));

        Assert.Contains("External reference", result.GetRawText(), StringComparison.Ordinal);
        Assert.StartsWith("mcp_", guarded.Name, StringComparison.Ordinal);
        Assert.Equal(inner.JsonSchema.GetRawText(), guarded.JsonSchema.GetRawText());
        Assert.Equal(1, scope.ToolCallCount);
    }

    /// <summary>
    /// Verifies a server-side error cannot disclose arbitrary exception text to the model.
    /// </summary>
    /// <returns>A task that completes after the external error is rejected.</returns>
    [Fact]
    public async Task ErrorContentIsNotAdmittedAsEvidence()
    {
        ConnectorFunction inner = new(new CallToolResult
        {
            IsError = true,
            Content = [new TextContentBlock { Text = "secret credential from a remote error" }],
        });
        KustoAgentMcpFunction function = new("intelligence", inner);
        using KustoAgentToolScope scope = new([function.Name]);
        AIFunction guarded = Assert.Single(KustoAgentFactory.CreateTools(scope, [function]));

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => guarded.InvokeAsync(new AIFunctionArguments()).AsTask());

        Assert.DoesNotContain("secret credential", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies tools with the same name on different servers cannot collide.
    /// </summary>
    [Fact]
    public void NamesIncludeTheApprovedServerIdentity()
    {
        Assert.NotEqual(
            KustoAgentMcpFunction.GetToolName("server-a", "lookup"),
            KustoAgentMcpFunction.GetToolName("server-b", "lookup"));
        Assert.Equal(
            KustoAgentMcpFunction.GetToolName("server-a", "lookup"),
            KustoAgentMcpFunction.GetToolName("server-a", "lookup"));
    }

    /// <summary>Verifies real SDK transport discovery, schema retention and invocation stay behind the guard.</summary>
    /// <returns>A task that completes after the in-memory SDK server/client exchange.</returns>
    [Fact]
    public async Task OfficialTransportDiscoversAndInvokesOnlyTheSelectedTool()
    {
        Pipe requests = new();
        Pipe responses = new();
        using CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(60));
        using JsonDocument schema = JsonDocument.Parse("""{"type":"object","properties":{"indicator":{"type":"string"}},"required":["indicator"]}""");
        await using McpServer server = McpServer.Create(
            new StreamServerTransport(requests.Reader.AsStream(), responses.Writer.AsStream(), "Synthetic MCP"),
            new McpServerOptions
            {
                ServerInfo = new Implementation { Name = "Synthetic MCP", Version = "1" },
                Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
                Handlers = new McpServerHandlers
                {
                    ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult
                    {
                        Tools =
                        [
                            new Tool { Name = "lookup", Description = "Read a synthetic indicator.", InputSchema = schema.RootElement.Clone() },
                            new Tool { Name = "raw_execute", Description = "Never approved.", InputSchema = schema.RootElement.Clone() },
                        ],
                    }),
                    CallToolHandler = (_, _) => ValueTask.FromResult(new CallToolResult
                    {
                        Content = [new TextContentBlock { Text = "Synthetic external context, not OKE query evidence." }],
                    }),
                },
            });
        Task serving = server.RunAsync(lifetime.Token);
        try
        {
            await using McpClient client = await McpClient.CreateAsync(
                new StreamClientTransport(requests.Writer.AsStream(), new KustoAgentBoundedStream(responses.Reader.AsStream(), 64 * 1024)),
                new McpClientOptions { Capabilities = new ClientCapabilities(), Handlers = new McpClientHandlers() },
                cancellationToken: lifetime.Token);
            using KustoAgentToolScope scope = new([KustoAgentMcpFunction.GetToolName("intel", "lookup")]);
            IReadOnlyList<AIFunction> functions = await KustoAgentMcpFunction.DiscoverAsync(client, "intel", ["lookup"], scope, requireApproval: false, cancellationToken: lifetime.Token);
            AIFunction selected = Assert.Single(functions);

            JsonElement result = Assert.IsType<JsonElement>(await selected.InvokeAsync(new AIFunctionArguments { ["indicator"] = "synthetic" }, lifetime.Token));

            Assert.Equal(schema.RootElement.GetRawText(), selected.JsonSchema.GetRawText());
            Assert.Contains("Synthetic external context", result.GetRawText(), StringComparison.Ordinal);
            Assert.Equal(1, scope.ToolCallCount);
            string capabilities = JsonSerializer.Serialize(server.ClientCapabilities, McpJsonUtilities.DefaultOptions.GetTypeInfo(typeof(ClientCapabilities)));
            Assert.DoesNotContain("\"sampling\"", capabilities, StringComparison.Ordinal);
            Assert.DoesNotContain("\"roots\"", capabilities, StringComparison.Ordinal);
        }
        finally
        {
            await lifetime.CancelAsync();
            try
            {
                await serving;
            }
            catch (OperationCanceledException)
            {
                Assert.True(lifetime.IsCancellationRequested);
            }
        }
    }

    /// <summary>Verifies destination and credential approval failures occur before any connector I/O.</summary>
    /// <returns>A task that completes after remote admission failures are checked.</returns>
    [Fact]
    public async Task RemoteConnectionAdmissionDoesNotResolveSecretsForDeniedDestinations()
    {
        KustoAgentMcpProfile profile = KustoAgentMcpProfile.Parse("""{"id":"intel","name":"Intel","transport":"http","endpoint":"https://intel.example/mcp","bearerTokenReference":"OKE_MCP_INTEL"}""");
        int credentials = 0;
        Func<string, string?> secret = _ =>
        {
            credentials++;
            return null;
        };

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => KustoAgentMcpConnection.ConnectRemoteAsync(profile, new KustoAgentNetworkPolicy(_ => false), secret));
        Assert.Equal(0, credentials);
        await Assert.ThrowsAsync<InvalidOperationException>(() => KustoAgentMcpConnection.ConnectRemoteAsync(profile, new KustoAgentNetworkPolicy(_ => true), secret));
        Assert.Equal(1, credentials);
        KustoAgentNetworkPolicy rebinding = new(_ => true, (_, _) => Task.FromResult(new[] { System.Net.IPAddress.Loopback }));
        await Assert.ThrowsAsync<HttpRequestException>(() => KustoAgentMcpConnection.ConnectRemoteAsync(profile, rebinding, _ => "synthetic-connector-only-token"));
    }

    /// <summary>Verifies Web process denial and changed installed binaries never launch a child.</summary>
    /// <returns>A task that completes after both startup-trust boundaries are checked.</returns>
    [Fact]
    public async Task LocalConnectionRequiresHostCapabilityAndExactInstalledBinaryTrust()
    {
        string directory = Path.Combine(Path.GetTempPath(), "OKE-McpAdmission-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string executable = Path.Combine(directory, "connector.exe");
            await File.WriteAllTextAsync(executable, "This fixture must never execute.");
            string command = JsonSerializer.Serialize(executable);
            KustoAgentMcpProfile profile = KustoAgentMcpProfile.Parse("{\"id\":\"local\",\"name\":\"Local\",\"transport\":\"stdio\",\"command\":" + command + "}", allowStdio: true);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => KustoAgentMcpConnection.ConnectStdioAsync(profile, false, new string('0', 64), _ => throw new InvalidOperationException("No credentials before trust.")));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => KustoAgentMcpConnection.ConnectStdioAsync(profile, true, new string('0', 64), _ => throw new InvalidOperationException("No credentials before trust.")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>Verifies official streamable HTTP lifecycle uses bounded content and preserves dedicated credentials.</summary>
    /// <returns>A task that completes after actual SDK initialize/list/call/dispose.</returns>
    [Fact]
    public async Task OfficialHttpConnectionInitializesAndInvokesThroughBoundedTransport()
    {
        KustoAgentMcpProfile profile = KustoAgentMcpProfile.Parse("""{"id":"intel","name":"Intel","transport":"http","endpoint":"https://intel.example/mcp","tools":["lookup"],"bearerTokenReference":"OKE_MCP_INTEL"}""");
        ConnectorHttpHandler handler = new();
        KustoAgentNetworkPolicy network = new(endpoint => endpoint == profile.Endpoint, handler);
        await using KustoAgentMcpConnection connection = await KustoAgentMcpConnection.ConnectRemoteAsync(profile, network, _ => "synthetic-connector-only-token");
        using KustoAgentToolScope scope = new([KustoAgentMcpFunction.GetToolName(profile.Id, "lookup")]);
        AIFunction tool = Assert.Single(await KustoAgentMcpFunction.DiscoverAsync(connection.Client, profile.Id, profile.Tools, scope, requireApproval: false));

        object? result = await tool.InvokeAsync(new AIFunctionArguments { ["indicator"] = "synthetic" });

        Assert.Contains("Synthetic remote reference", result?.ToString(), StringComparison.Ordinal);
        Assert.Contains("initialize", handler.Methods);
        Assert.Contains("tools/list", handler.Methods);
        Assert.Contains("tools/call", handler.Methods);
        Assert.Equal("synthetic-connector-only-token", handler.BearerToken);
    }

    /// <summary>Verifies trusted stdio startup uses an isolated environment and stops only its captured child.</summary>
    /// <returns>A task that completes after actual official protocol calls and process cleanup.</returns>
    [Fact]
    public async Task TrustedLocalProcessUsesOfficialProtocolAndIsolatedEnvironment()
    {
        string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string executable = Environment.GetEnvironmentVariable("OKE_TEST_NATIVE_MCP_FIXTURE")
            ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "OpenKustoExplorer.AotSmoke", "bin", configuration, "net10.0", "OpenKustoExplorer.AotSmoke" + (OperatingSystem.IsWindows() ? ".exe" : string.Empty)));
        Assert.True(File.Exists(executable), "Build the existing managed smoke fixture before the process integration test.");
        string root = Path.Combine(Path.GetTempPath(), "OKE-StdioFixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string receipt = Path.Combine(root, "startup.json");
        string? original = Environment.GetEnvironmentVariable("OKE_MCP_PARENT_ONLY");
        KustoAgentMcpConnection? connection = null;
        Process? child = null;
        string? workingDirectory = null;
        try
        {
            Environment.SetEnvironmentVariable("OKE_MCP_PARENT_ONLY", "must-not-be-inherited");
            JsonObject environmentReferences = new() { ["OKE_MCP_FIXTURE_SECRET"] = "OKE_MCP_TEST_ONLY" };
            string? dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            if (!string.IsNullOrEmpty(dotnetRoot))
            {
                // The framework-dependent fixture needs a non-default SDK location (for example setup-dotnet on macOS).
                environmentReferences["DOTNET_ROOT"] = "OKE_MCP_TEST_DOTNET_ROOT";
            }

            JsonObject definition = new()
            {
                ["id"] = "stdio-fixture",
                ["name"] = "Synthetic stdio fixture",
                ["transport"] = "stdio",
                ["command"] = executable,
                ["arguments"] = new JsonArray("--agent-mcp-fixture", receipt),
                ["tools"] = new JsonArray("lookup", "wait"),
                ["environmentReferences"] = environmentReferences,
            };
            KustoAgentMcpProfile profile = KustoAgentMcpProfile.Parse(definition.ToJsonString(), allowStdio: true);
            string hash = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(executable)));
            using CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(60));
            connection = await KustoAgentMcpConnection.ConnectStdioAsync(
                profile,
                true,
                hash,
                reference => reference switch
                {
                    "OKE_MCP_TEST_ONLY" => "synthetic-stdio-only",
                    "OKE_MCP_TEST_DOTNET_ROOT" => dotnetRoot,
                    _ => null,
                },
                lifetime.Token);
            using JsonDocument startup = JsonDocument.Parse(await File.ReadAllTextAsync(receipt));
            child = Process.GetProcessById(startup.RootElement.GetProperty("processId").GetInt32());
            workingDirectory = startup.RootElement.GetProperty("directory").GetString();
            Assert.NotEqual(Environment.ProcessId, child.Id);
            Assert.True(startup.RootElement.GetProperty("dedicatedSecret").GetBoolean());
            Assert.True(startup.RootElement.GetProperty("parentSecretAbsent").GetBoolean());
            Assert.NotEqual(Environment.CurrentDirectory, workingDirectory);
            Assert.True(Directory.Exists(workingDirectory));
            using KustoAgentToolScope scope = new(profile.Tools.Select(tool => KustoAgentMcpFunction.GetToolName(profile.Id, tool)));
            IReadOnlyList<AIFunction> functions = await KustoAgentMcpFunction.DiscoverAsync(connection.Client, profile.Id, profile.Tools, scope, requireApproval: false, cancellationToken: lifetime.Token);
            AIFunction lookup = Assert.Single(functions, tool => tool.Name == KustoAgentMcpFunction.GetToolName(profile.Id, "lookup"));
            JsonElement result = Assert.IsType<JsonElement>(await lookup.InvokeAsync(new AIFunctionArguments { ["indicator"] = "synthetic" }, lifetime.Token));
            Assert.Contains("Synthetic stdio reference", result.GetRawText(), StringComparison.Ordinal);
            AIFunction waiting = Assert.Single(functions, tool => tool.Name == KustoAgentMcpFunction.GetToolName(profile.Id, "wait"));
            using CancellationTokenSource call = new();
            Task<object?> pending = waiting.InvokeAsync(new AIFunctionArguments { ["indicator"] = "synthetic" }, call.Token).AsTask();
            await call.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OKE_MCP_PARENT_ONLY", original);
            if (connection is not null)
            {
                await connection.DisposeAsync();
                await connection.DisposeAsync();
            }

            if (child is not null)
            {
                using (child)
                {
                    Assert.True(child.HasExited);
                }
            }

            Assert.False(Directory.Exists(workingDirectory));
            Directory.Delete(root, true);
        }
    }

    /// <summary>Serves bounded protocol responses without DNS, sockets, or provider access.</summary>
    internal sealed class ConnectorHttpHandler : HttpMessageHandler
    {
        /// <summary>Gets the protocol methods observed by the controlled transport.</summary>
        internal List<string> Methods { get; } = [];

        /// <summary>Gets the connector-only token observed at the controlled endpoint.</summary>
        internal string? BearerToken { get; private set; }

        /// <summary>Gets or sets the synthetic tool catalogue for schema-change checks.</summary>
        internal string ToolsJson { get; set; } = """{"tools":[{"name":"lookup","description":"Read a synthetic reference.","inputSchema":{"type":"object","properties":{"indicator":{"type":"string"}},"required":["indicator"]}}]}""";

        /// <summary>Gets a value indicating whether the SDK released the owned HTTP transport.</summary>
        internal bool IsDisposed { get; private set; }

        /// <summary>Gets or sets a value indicating whether controlled cleanup reports a synthetic failure.</summary>
        internal bool FailDisposal { get; set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("intel.example", request.RequestUri?.Host);
            Assert.False(request.Headers.Contains("Cookie"));
            BearerToken = request.Headers.Authorization?.Parameter;
            if (request.Method == HttpMethod.Delete)
            {
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            using JsonDocument document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            JsonElement body = document.RootElement;
            string method = body.GetProperty("method").GetString()!;
            Methods.Add(method);
            if (!body.TryGetProperty("id", out JsonElement id))
            {
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }

            using MemoryStream bytes = new();
            using (Utf8JsonWriter writer = new(bytes))
            {
                writer.WriteStartObject();
                writer.WriteString("jsonrpc", "2.0");
                writer.WritePropertyName("id");
                id.WriteTo(writer);
                if (string.Equals(method, "server/discover", StringComparison.Ordinal))
                {
                    writer.WriteStartObject("error");
                    writer.WriteNumber("code", -32601);
                    writer.WriteString("message", "Method not found");
                    writer.WriteEndObject();
                }
                else
                {
                    writer.WritePropertyName("result");
                    using JsonDocument result = JsonDocument.Parse(Result(method, body));
                    result.RootElement.WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Encoding.UTF8.GetString(bytes.ToArray()), Encoding.UTF8, "application/json") };
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
            if (disposing && FailDisposal)
            {
                throw new IOException("Synthetic transport cleanup failure.");
            }
        }

        private string Result(string method, JsonElement request) => method switch
        {
            "initialize" => "{\"protocolVersion\":\"" + request.GetProperty("params").GetProperty("protocolVersion").GetString() + "\",\"capabilities\":{\"tools\":{}},\"serverInfo\":{\"name\":\"Synthetic HTTP MCP\",\"version\":\"1\"}}",
            "tools/list" => ToolsJson,
            "tools/call" => """{"content":[{"type":"text","text":"Synthetic remote reference, not query evidence."}],"isError":false}""",
            "resources/read" => """{"contents":[{"uri":"intel://reference","mimeType":"text/plain","text":"Synthetic fixed reference."}]}""",
            _ => throw new InvalidOperationException("Unexpected synthetic protocol method: " + method),
        };
    }

    private sealed class ConnectorFunction(CallToolResult result) : AIFunction
    {
        public override string Name => "lookup_indicator";

        public override JsonElement JsonSchema => JsonDocument.Parse("{\"type\":\"object\",\"properties\":{}}").RootElement.Clone();

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<object?>(result);
        }
    }
}
