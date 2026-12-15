using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Portable.Assistance;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Owns one authenticated owner's immutable extension definitions, review, enablement and revocation.
/// </summary>
public sealed class KustoAgentExtensionService : IKustoAgentExtensionService, IDisposable
{
    private readonly Func<CancellationToken, Task<string?>> load;
    private readonly Func<string, CancellationToken, Task> save;
    private readonly Func<KustoAgentMcpProfile, string?, CancellationToken, Task<KustoAgentMcpConnection>> connect;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, List<CancellationTokenSource>> active = new(StringComparer.Ordinal);
    private Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private bool loaded;
    private bool disposed;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentExtensionService"/> class.</summary>
    /// <param name="supportsLocalProcesses">The actual host capability, never browser-supplied.</param>
    /// <param name="load">Reads only this server-resolved owner's bounded stored catalogue.</param>
    /// <param name="save">Atomically persists only this server-resolved owner's catalogue.</param>
    /// <param name="connect">Host-owned exact endpoint, dedicated credential, and installed-executable policy.</param>
    public KustoAgentExtensionService(
        bool supportsLocalProcesses,
        Func<CancellationToken, Task<string?>> load,
        Func<string, CancellationToken, Task> save,
        Func<KustoAgentMcpProfile, string?, CancellationToken, Task<KustoAgentMcpConnection>> connect)
    {
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(connect);
        SupportsLocalProcesses = supportsLocalProcesses;
        this.load = load;
        this.save = save;
        this.connect = connect;
    }

    /// <inheritdoc />
    public bool SupportsLocalProcesses { get; }

    /// <inheritdoc />
    public async Task<IReadOnlyList<KustoAgentExtensionInfo>> GetAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            return Array.AsReadOnly(entries.Values.OrderBy(entry => entry.Id, StringComparer.Ordinal).Select(entry =>
                new KustoAgentExtensionInfo(entry.Id, entry.Name, entry.Hash, entry.Enabled, entry.Trusted, entry.Reviewed, entry.Detail)).ToArray());
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task ImportAsync(string kind, string definition, CancellationToken cancellationToken = default)
    {
        Entry imported = ParseDefinition(kind, definition);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            if (entries.Count >= 16 && !entries.ContainsKey(imported.Id))
            {
                throw new InvalidOperationException("The owner extension catalogue is full.");
            }

            Revoke(imported.Id);
            Dictionary<string, Entry> next = new(entries, StringComparer.Ordinal) { [imported.Id] = imported };
            await CommitAsync(next, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public Task ImportSkillAsync(KustoAgentSkillPackage package, CancellationToken cancellationToken = default)
        => ImportAsync("skill", KustoAgentExtensionJson.WriteSkill(package), cancellationToken);

    /// <inheritdoc />
    public async Task TrustAsync(string id, string expectedHash, CancellationToken cancellationToken = default)
    {
        Entry entry = await ReadEntryAsync(id, expectedHash, cancellationToken).ConfigureAwait(false);
        string? executableHash = entry.Profile?.Transport == "stdio" ? await HashExecutableAsync(entry.Profile.Command!, cancellationToken).ConfigureAwait(false) : null;
        await UpdateAsync(id, expectedHash, current => current with { Trusted = true, ExecutableHash = executableHash }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<string> InspectAsync(string id, string expectedHash, CancellationToken cancellationToken = default)
    {
        Entry entry = await ReadEntryAsync(id, expectedHash, cancellationToken).ConfigureAwait(false);
        if (!entry.Trusted)
        {
            throw new UnauthorizedAccessException("Review and trust the exact definition/startup before inspection.");
        }

        string detail;
        FrozenDictionary<string, string> hashes;
        if (entry.Package is KustoAgentSkillPackage package)
        {
            using KustoAgentSkillSource source = new([package]);
            ChatClientAgent metadata = new(new MetadataClient(), new ChatClientAgentOptions { Name = "SkillPackageReview" });
            IList<AgentSkill> parsed = await source.GetSkillsAsync(new AgentSkillsSourceContext(metadata, null), cancellationToken).ConfigureAwait(false);
            detail = $"Skill {parsed[0].Frontmatter.Name}\n{parsed[0].Frontmatter.Description}\nHash {entry.Hash}\nNo scripts or permission grants.\n\n" + package.Files["SKILL.md"];
            hashes = FrozenDictionary<string, string>.Empty;
        }
        else
        {
            await using KustoAgentMcpConnection connection = await connect(entry.Profile!, entry.ExecutableHash, cancellationToken).ConfigureAwait(false);
            IList<McpClientTool> discovered = await connection.Client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            McpClientTool[] selected = SelectTools(entry.Profile!, discovered);
            hashes = selected.ToFrozenDictionary(tool => tool.Name, HashTool, StringComparer.Ordinal);
            detail = DescribeTools(entry.Profile!, selected, entry.ExecutableHash);
        }

        if (detail.Length > 65_536)
        {
            throw new InvalidOperationException("The extension review exceeds its disclosure limit.");
        }

        await UpdateAsync(id, expectedHash, current => current with { Reviewed = true, Enabled = false, ToolHashes = hashes, Detail = detail }, cancellationToken).ConfigureAwait(false);
        return detail;
    }

    /// <inheritdoc />
    public Task SetEnabledAsync(string id, string expectedHash, bool enabled, CancellationToken cancellationToken = default)
        => UpdateAsync(
            id,
            expectedHash,
            entry => enabled && (!entry.Trusted || !entry.Reviewed)
                ? throw new UnauthorizedAccessException("Enablement requires separate trust and current capability review.")
                : entry with { Enabled = enabled },
            cancellationToken);

    /// <inheritdoc />
    public async Task RemoveAsync(string id, string expectedHash, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            _ = RequireEntry(id, expectedHash);
            Revoke(id);
            Dictionary<string, Entry> next = new(entries, StringComparer.Ordinal);
            next.Remove(id);
            await CommitAsync(next, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<string> ExportAsync(string id, CancellationToken cancellationToken = default)
        => (await ReadEntryAsync(id, null, cancellationToken).ConfigureAwait(false)).Definition;

    /// <summary>Creates run-owned clients only for exact enabled reviewed definitions selected by this owner.</summary>
    /// <param name="request">The immutable run and independently selected extension hashes.</param>
    /// <param name="approve">The independent payload/execution/response decision callback.</param>
    /// <param name="initialReservations">Previously consumed/reserved calls when explicitly resuming.</param>
    /// <param name="priorReceipts">Original opaque-call receipts; uncertain calls are never automatically replayed.</param>
    /// <param name="checkpoint">Durably persists dispatch reservations before invoking an external tool.</param>
    /// <param name="cancellationToken">Cancels initialization and active extension work.</param>
    /// <returns>The run-owned candidates and immutable skills.</returns>
    public async Task<KustoAgentRunExtensions> OpenRunAsync(
        KustoAgentRunRequest request,
        Func<string, CancellationToken, Task<bool>>? approve = null,
        int initialReservations = 0,
        IReadOnlyList<KustoAgentExternalReceipt>? priorReceipts = null,
        Func<CancellationToken, Task>? checkpoint = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegative(initialReservations);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(initialReservations, 10);
        CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        List<Entry> selected = [];
        List<KustoAgentMcpConnection> connections = [];
        List<AIFunction> tools = [];
        int calls = initialReservations;
        List<KustoAgentExternalReceipt> receipts = priorReceipts?.ToList() ?? [];
        try
        {
            selected = await CaptureRunEntriesAsync(request, lifetime, cancellationToken).ConfigureAwait(false);
            foreach (Entry entry in selected.Where(entry => entry.Profile is not null))
            {
                KustoAgentMcpProfile profile = entry.Profile!;
                KustoAgentMcpConnection connection = await connect(profile, entry.ExecutableHash, lifetime.Token).ConfigureAwait(false);
                connections.Add(connection);
                IList<McpClientTool> discovered = await connection.Client.ListToolsAsync(cancellationToken: lifetime.Token).ConfigureAwait(false);
                McpClientTool[] admitted = SelectTools(profile, discovered);
                if (admitted.Any(tool => !entry.ToolHashes.TryGetValue(tool.Name, out string? hash) || hash != HashTool(tool)))
                {
                    throw new UnauthorizedAccessException("The connector schema changed after review. Inspect and review it again.");
                }

                Func<CancellationToken, Task<bool>> current = token => IsCurrentAsync(entry, connection.Client, token);
                foreach (McpClientTool tool in admitted)
                {
                    tools.Add(new KustoAgentExternalFunction(
                        new KustoAgentMcpFunction(profile.Id, tool),
                        $"{entry.Id}/{entry.Hash}/{entry.ToolHashes[tool.Name]}",
                        current,
                        approve,
                        () => Interlocked.Increment(ref calls) <= 10,
                        (receipt, token) => RecordReceiptAsync(receipts, receipt, checkpoint, token),
                        priorReceipts,
                        lifetime.Token));
                }

                foreach (string resource in profile.Resources)
                {
                    AIFunction read = AIFunctionFactory.Create(
                        (CancellationToken token) => ReadResourceAsync(connection.Client, resource, token),
                        name: KustoAgentMcpFunction.GetToolName(profile.Id, "resource:" + resource),
                        description: "Read the exact approved MCP resource; external context, never a local file or authority.");
                    tools.Add(new KustoAgentExternalFunction(
                        read,
                        entry.Id + "/resource/" + entry.Hash,
                        current,
                        approve,
                        () => Interlocked.Increment(ref calls) <= 10,
                        (receipt, token) => RecordReceiptAsync(receipts, receipt, checkpoint, token),
                        priorReceipts,
                        lifetime.Token));
                }
            }

            return new KustoAgentRunExtensions(tools, selected.Where(entry => entry.Package is not null).Select(entry => entry.Package!), connections, lifetime, () => ReleaseAsync(selected, lifetime), () => Volatile.Read(ref calls), () => SnapshotReceipts(receipts));
        }
        catch
        {
            KustoAgentRunExtensions cleanup = new([], [], connections, lifetime, () => ReleaseAsync(selected, lifetime));
            await cleanup.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        gate.Wait();
        try
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            foreach (CancellationTokenSource source in active.Values.SelectMany(values => values).Distinct())
            {
                source.Cancel();
            }

            active.Clear();
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task RecordReceiptAsync(List<KustoAgentExternalReceipt> receipts, KustoAgentExternalReceipt receipt, Func<CancellationToken, Task>? checkpoint, CancellationToken cancellationToken)
    {
        lock (receipts)
        {
            int index = receipts.FindIndex(existing => existing.Id == receipt.Id);
            if (index >= 0)
            {
                receipts[index] = receipt;
            }
            else
            {
                if (receipts.Count >= 10)
                {
                    throw new InvalidOperationException("The external receipt budget was reached.");
                }

                receipts.Add(receipt);
            }
        }

        if (checkpoint is not null)
        {
            await checkpoint(cancellationToken).ConfigureAwait(false);
        }
    }

    private static ReadOnlyCollection<KustoAgentExternalReceipt> SnapshotReceipts(List<KustoAgentExternalReceipt> receipts)
    {
        lock (receipts)
        {
            return Array.AsReadOnly(receipts.ToArray());
        }
    }

    private static async Task<string> ReadResourceAsync(McpClient client, string resource, CancellationToken cancellationToken)
    {
        ReadResourceResult result = await client.ReadResourceAsync(resource, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.Contents.Any(content => content is not TextResourceContents))
        {
            throw new InvalidOperationException("Only bounded text MCP resources are supported.");
        }

        string text = string.Join("\n", result.Contents.OfType<TextResourceContents>().Select(content => content.Text));
        return text.Length <= 16_384 ? text : throw new InvalidOperationException("The external resource exceeds its disclosure limit.");
    }

    private static string HashTool(McpClientTool tool) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(tool.Name + "\n" + tool.Description + "\n" + tool.JsonSchema.GetRawText())));

    private static McpClientTool[] SelectTools(KustoAgentMcpProfile profile, IList<McpClientTool> discovered)
    {
        if (discovered.Count > 256)
        {
            throw new InvalidOperationException("The connector capability catalogue exceeds its limit.");
        }

        McpClientTool[] selected = discovered.Where(tool => profile.Tools.Contains(tool.Name, StringComparer.Ordinal)).ToArray();
        if (selected.Length != profile.Tools.Count || selected.Any(tool => tool.Description?.Length > 4_096 || tool.JsonSchema.GetRawText().Length > 32_768))
        {
            throw new InvalidOperationException("The selected connector tool definitions are missing, changed or too large.");
        }

        return selected;
    }

    private static string DescribeTools(KustoAgentMcpProfile profile, McpClientTool[] tools, string? executableHash)
    {
        StringBuilder text = new($"Connector {profile.Name}\nDefinition {profile.ContentHash}\nExecutable {executableHash ?? "not applicable"}\n\n");
        text.AppendLine("Review selected tool effects independently. Server annotations are not permission or proof of read-only behavior. Unknown/mutating tools are not eligible for the initial investigation scope. Each invocation still needs separate payload, execution and response-sharing approval.");
        foreach (McpClientTool tool in tools)
        {
            _ = new KustoAgentExternalFunction(new KustoAgentMcpFunction(profile.Id, tool), profile.Id, _ => Task.FromResult(false));
            text.Append(tool.Name).Append(" / ").Append(HashTool(tool)).AppendLine();
            text.AppendLine(tool.Description).AppendLine(tool.JsonSchema.GetRawText());
        }

        return text.ToString();
    }

    private static async Task<string> HashExecutableAsync(string path, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new UnauthorizedAccessException("Choose an installed non-link executable before reviewing startup trust.");
        }

        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > 128 * 1024 * 1024)
        {
            throw new InvalidOperationException("The executable exceeds its review limit.");
        }

        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private Entry ParseDefinition(string kind, string definition)
    {
        if (kind == "mcp")
        {
            KustoAgentMcpProfile profile = KustoAgentMcpProfile.Parse(definition, SupportsLocalProcesses);
            return new Entry("mcp/" + profile.Id, profile.Name, profile.ContentHash, profile.DefinitionJson, profile, null, false, false, false, null, FrozenDictionary<string, string>.Empty, profile.DefinitionJson);
        }

        if (kind == "skill")
        {
            KustoAgentSkillPackage package = KustoAgentExtensionJson.ReadSkill(definition);
            return new Entry("skill/" + package.Id, package.Id, package.ContentHash, KustoAgentExtensionJson.WriteSkill(package), null, package, false, false, false, null, FrozenDictionary<string, string>.Empty, package.Files["SKILL.md"]);
        }

        throw new ArgumentException("Only mcp and skill definitions can be imported.", nameof(kind));
    }

    private async Task<List<Entry>> CaptureRunEntriesAsync(KustoAgentRunRequest request, CancellationTokenSource lifetime, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            List<Entry> selected = [];
            foreach (KustoAgentExtensionSelection selection in request.Extensions)
            {
                Entry entry = RequireEntry(selection.Id, selection.ContentHash);
                if (!entry.Enabled || !entry.Trusted || !entry.Reviewed)
                {
                    throw new UnauthorizedAccessException("The selected extension is no longer enabled and reviewed.");
                }

                selected.Add(entry);
            }

            foreach (string id in selected.Select(entry => entry.Id))
            {
                if (!active.TryGetValue(id, out List<CancellationTokenSource>? sources))
                {
                    sources = [];
                    active.Add(id, sources);
                }

                sources.Add(lifetime);
            }

            return selected;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<bool> IsCurrentAsync(Entry pinned, McpClient client, CancellationToken cancellationToken)
    {
        Entry current = await ReadEntryAsync(pinned.Id, pinned.Hash, cancellationToken).ConfigureAwait(false);
        if (!current.Enabled || !current.Trusted || !current.Reviewed)
        {
            return false;
        }

        IList<McpClientTool> discovered = await client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        McpClientTool[] selected = SelectTools(pinned.Profile!, discovered);
        return selected.All(tool => pinned.ToolHashes.TryGetValue(tool.Name, out string? hash) && hash == HashTool(tool));
    }

    private async Task ReleaseAsync(List<Entry> selected, CancellationTokenSource lifetime)
    {
        await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            foreach (Entry entry in selected)
            {
                if (active.TryGetValue(entry.Id, out List<CancellationTokenSource>? sources))
                {
                    sources.Remove(lifetime);
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<Entry> ReadEntryAsync(string id, string? expectedHash, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            return RequireEntry(id, expectedHash);
        }
        finally
        {
            gate.Release();
        }
    }

    private Entry RequireEntry(string id, string? expectedHash)
    {
        if (!entries.TryGetValue(id, out Entry? entry) || (expectedHash is not null && entry.Hash != expectedHash))
        {
            throw new UnauthorizedAccessException("The owner extension is missing or changed; review its current definition again.");
        }

        return entry;
    }

    private async Task UpdateAsync(string id, string expectedHash, Func<Entry, Entry> update, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            Entry current = RequireEntry(id, expectedHash);
            Revoke(id);
            Dictionary<string, Entry> next = new(entries, StringComparer.Ordinal) { [id] = update(current) };
            await CommitAsync(next, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private void Revoke(string id)
    {
        if (active.Remove(id, out List<CancellationTokenSource>? sources))
        {
            foreach (CancellationTokenSource source in sources)
            {
                source.Cancel();
            }
        }
    }

    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (loaded)
        {
            return;
        }

        string? json = await load(cancellationToken).ConfigureAwait(false);
        Dictionary<string, Entry> restored = new(StringComparer.Ordinal);
        if (json is not null)
        {
            if (json.Length > 32 * 1024 * 1024)
            {
                throw new InvalidDataException("The owner extension catalogue exceeds its limit.");
            }

            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 24 });
            if (document.RootElement.GetProperty("version").GetInt32() != 1 || document.RootElement.GetProperty("entries").GetArrayLength() > 16)
            {
                throw new InvalidDataException("The extension catalogue version or entry count is unsupported.");
            }

            foreach (JsonElement item in document.RootElement.GetProperty("entries").EnumerateArray())
            {
                Entry entry = ParseDefinition(item.GetProperty("kind").GetString()!, item.GetProperty("definition").GetString()!);
                bool matches = item.GetProperty("hash").GetString() == entry.Hash;
                restored.Add(entry.Id, entry with
                {
                    Trusted = matches && item.GetProperty("trusted").GetBoolean(),
                    Reviewed = matches && item.GetProperty("reviewed").GetBoolean(),
                    Enabled = matches && item.GetProperty("trusted").GetBoolean() && item.GetProperty("reviewed").GetBoolean() && item.GetProperty("enabled").GetBoolean(),
                    ExecutableHash = item.GetProperty("executableHash").GetString(),
                    ToolHashes = item.GetProperty("tools").EnumerateObject().ToFrozenDictionary(property => property.Name, property => property.Value.GetString()!, StringComparer.Ordinal),
                    Detail = item.GetProperty("detail").GetString()!,
                });
            }
        }

        entries = restored;
        loaded = true;
    }

    private async Task CommitAsync(Dictionary<string, Entry> next, CancellationToken cancellationToken)
    {
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteStartArray("entries");
            foreach (Entry entry in next.Values)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", entry.Profile is null ? "skill" : "mcp");
                writer.WriteString("definition", entry.Definition);
                writer.WriteString("hash", entry.Hash);
                writer.WriteBoolean("trusted", entry.Trusted);
                writer.WriteBoolean("reviewed", entry.Reviewed);
                writer.WriteBoolean("enabled", entry.Enabled);
                writer.WriteString("executableHash", entry.ExecutableHash);
                writer.WriteString("detail", entry.Detail);
                writer.WriteStartObject("tools");
                foreach (KeyValuePair<string, string> tool in entry.ToolHashes)
                {
                    writer.WriteString(tool.Key, tool.Value);
                }

                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        if (bytes.Length > 32 * 1024 * 1024)
        {
            throw new InvalidOperationException("The extension catalogue exceeds its storage budget.");
        }

        await save(Encoding.UTF8.GetString(bytes.ToArray()), cancellationToken).ConfigureAwait(false);
        entries = next;
    }

    private sealed record Entry(
        string Id,
        string Name,
        string Hash,
        string Definition,
        KustoAgentMcpProfile? Profile,
        KustoAgentSkillPackage? Package,
        bool Trusted,
        bool Reviewed,
        bool Enabled,
        string? ExecutableHash,
        FrozenDictionary<string, string> ToolHashes,
        string Detail);

    private sealed class MetadataClient : IChatClient
    {
        public void Dispose()
        {
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Skill metadata inspection never invokes a model.");

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Skill metadata inspection never invokes a model.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
    }
}
