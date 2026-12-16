using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Portable.Assistance;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>Verifies owner-scoped import/review/enablement does not grant authority through portable content.</summary>
public sealed class KustoAgentExtensionServiceTests
{
    /// <summary>Verifies the full reviewed skill lifecycle survives storage while exported content carries no trust.</summary>
    /// <returns>A task that completes after revision invalidation and stale-update denial.</returns>
    [Fact]
    public async Task SkillImportRequiresTrustInspectionAndEnablementWithExactHashes()
    {
        string? storage = null;
        int connectors = 0;
        using KustoAgentExtensionService service = new(
            false,
            _ => Task.FromResult(storage),
            (json, _) =>
            {
                storage = json;
                return Task.CompletedTask;
            },
            (_, _, _) =>
            {
                connectors++;
                throw new InvalidOperationException("Importing skills never starts a connector.");
            });
        KustoAgentSkillPackage package = Package("Use bounded approved tools.");
        await service.ImportAsync("skill", KustoAgentExtensionJson.WriteSkill(package));
        KustoAgentExtensionInfo imported = Assert.Single(await service.GetAsync());
        Assert.False(imported.IsEnabled);
        Assert.False(imported.IsTrusted);
        Assert.False(imported.IsReviewed);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SetEnabledAsync(imported.Id, imported.ContentHash, true));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.InspectAsync(imported.Id, imported.ContentHash));

        await service.TrustAsync(imported.Id, imported.ContentHash);
        string review = await service.InspectAsync(imported.Id, imported.ContentHash);
        Assert.Contains("Use bounded approved tools", review, StringComparison.Ordinal);
        await service.SetEnabledAsync(imported.Id, imported.ContentHash, true);
        string exported = await service.ExportAsync(imported.Id);

        using KustoAgentExtensionService restored = new(false, _ => Task.FromResult(storage), (_, _) => Task.CompletedTask, (_, _, _) => throw new InvalidOperationException("No implicit connection."));
        Assert.True(Assert.Single(await restored.GetAsync()).IsEnabled);
        Assert.Equal(package.ContentHash, KustoAgentExtensionJson.ReadSkill(exported).ContentHash);
        Assert.DoesNotContain("trusted", exported, StringComparison.Ordinal);
        await service.ImportAsync("skill", KustoAgentExtensionJson.WriteSkill(Package("Changed reviewed instructions.")));
        KustoAgentExtensionInfo changed = Assert.Single(await service.GetAsync());
        Assert.False(changed.IsTrusted);
        Assert.False(changed.IsEnabled);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.TrustAsync(changed.Id, imported.ContentHash));
        Assert.Equal(0, connectors);
    }

    /// <summary>Verifies only enabled exact selections become run packages and owner revocation cancels the lease.</summary>
    /// <returns>A task that completes after a live selected skill lease is revoked.</returns>
    [Fact]
    public async Task SelectedSkillLeaseIsPinnedAndRevokedWhenDisabled()
    {
        string? storage = null;
        using KustoAgentExtensionService service = new(
            false,
            _ => Task.FromResult(storage),
            (json, _) =>
            {
                storage = json;
                return Task.CompletedTask;
            },
            (_, _, _) => throw new InvalidOperationException("No connector startup."));
        KustoAgentSkillPackage package = Package("Inspect full retained cells.");
        await service.ImportAsync("skill", KustoAgentExtensionJson.WriteSkill(package));
        KustoAgentExtensionInfo entry = Assert.Single(await service.GetAsync());
        await service.TrustAsync(entry.Id, entry.ContentHash);
        await service.InspectAsync(entry.Id, entry.ContentHash);
        await service.SetEnabledAsync(entry.Id, entry.ContentHash, true);
        KustoAgentRunRequest request = new(
            "Inspect JSON.",
            new KustoAgentRunGrant([], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)),
            OpenKustoExplorer.Application.Assistance.KustoAIProviderKind.AzureOpenAI,
            "model",
            extensions: [new(entry.Id, entry.ContentHash)]);
        await using KustoAgentRunExtensions lease = await service.OpenRunAsync(request);
        Assert.Equal(package.ContentHash, Assert.Single(lease.Skills).ContentHash);
        Assert.Empty(lease.Tools);

        await service.SetEnabledAsync(entry.Id, entry.ContentHash, false);

        Assert.True(lease.RevocationToken.IsCancellationRequested);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.OpenRunAsync(request));
    }

    /// <summary>Verifies Web process denial and failed persistence cannot enable or import a live definition.</summary>
    /// <returns>A task that completes after no catalogue mutation is committed.</returns>
    [Fact]
    public async Task WebCommandsAndFailedWritesCannotAcquireAuthority()
    {
        using KustoAgentExtensionService service = new(false, _ => Task.FromResult<string?>(null), (_, _) => throw new IOException("Synthetic store failure."), (_, _, _) => throw new InvalidOperationException("No connection."));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ImportAsync("mcp", """{"id":"local","name":"Local","transport":"stdio","command":"server.exe"}"""));
        await Assert.ThrowsAsync<IOException>(() => service.ImportAsync("skill", KustoAgentExtensionJson.WriteSkill(Package("Read-only instructions."))));
        Assert.Empty(await service.GetAsync());
    }

    /// <summary>Verifies reviewed remote tools and fixed resources retain independent approvals, receipts and live revocation.</summary>
    /// <returns>A task that completes after both real SDK dispatch paths and revocation.</returns>
    [Fact]
    public async Task ReviewedRemoteLeaseInvokesOnlySelectedToolsAndResources()
    {
        string? storage = null;
        List<KustoAgentMcpFunctionTests.ConnectorHttpHandler> transports = [];
        using KustoAgentExtensionService service = new(
            false,
            _ => Task.FromResult(storage),
            (json, _) =>
            {
                storage = json;
                return Task.CompletedTask;
            },
            (profile, _, token) =>
            {
                KustoAgentMcpFunctionTests.ConnectorHttpHandler transport = new();
                transports.Add(transport);
                return KustoAgentMcpConnection.ConnectRemoteAsync(profile, new KustoAgentNetworkPolicy(endpoint => endpoint == profile.Endpoint, transport), _ => null, cancellationToken: token);
            });
        await service.ImportAsync("mcp", """{"id":"intel","name":"Intel","transport":"http","endpoint":"https://intel.example/mcp","tools":["lookup"],"resources":["intel://reference"]}""");
        KustoAgentExtensionInfo entry = Assert.Single(await service.GetAsync());
        await service.TrustAsync(entry.Id, entry.ContentHash);
        string review = await service.InspectAsync(entry.Id, entry.ContentHash);
        Assert.Contains("lookup", review, StringComparison.Ordinal);
        Assert.True(Assert.Single(transports).IsDisposed);
        await service.SetEnabledAsync(entry.Id, entry.ContentHash, true);
        List<string> approvals = [];
        await using KustoAgentRunExtensions lease = await service.OpenRunAsync(
            Request(entry),
            (details, _) =>
            {
                approvals.Add(details);
                return Task.FromResult(true);
            });
        AIFunction tool = Assert.Single(lease.Tools, candidate => candidate.Name == KustoAgentMcpFunction.GetToolName("intel", "lookup"));
        AIFunction resource = Assert.Single(lease.Tools, candidate => candidate.Name == KustoAgentMcpFunction.GetToolName("intel", "resource:intel://reference"));

        Assert.Contains("Synthetic remote reference", (await tool.InvokeAsync(new AIFunctionArguments { ["indicator"] = "synthetic" }))?.ToString(), StringComparison.Ordinal);
        Assert.Contains("Synthetic fixed reference", (await resource.InvokeAsync(new AIFunctionArguments()))?.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, lease.CallReservations);
        Assert.Equal(2, lease.Receipts.Count);
        Assert.All(lease.Receipts, receipt => Assert.True(receipt.HasCompleted));
        Assert.Equal(6, approvals.Count);
        Assert.DoesNotContain("trusted", await service.ExportAsync(entry.Id), StringComparison.Ordinal);

        await service.SetEnabledAsync(entry.Id, entry.ContentHash, false);
        Assert.True(lease.RevocationToken.IsCancellationRequested);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.InvokeAsync(new AIFunctionArguments { ["indicator"] = "synthetic" }).AsTask());
        Assert.Equal(1, transports[1].Methods.Count(method => method == "tools/call"));
    }

    /// <summary>Verifies fresh SDK discovery cannot use a schema that differs from the reviewed connector.</summary>
    /// <returns>A task that completes after the rejected connection is disposed without a tool call.</returns>
    [Fact]
    public async Task ChangedRemoteSchemaRejectsRunAndReleasesConnection()
    {
        List<KustoAgentMcpFunctionTests.ConnectorHttpHandler> transports = [];
        using KustoAgentExtensionService service = new(
            false,
            _ => Task.FromResult<string?>(null),
            (_, _) => Task.CompletedTask,
            (profile, _, token) =>
            {
                KustoAgentMcpFunctionTests.ConnectorHttpHandler transport = new();
                if (transports.Count > 0)
                {
                    transport.ToolsJson = """{"tools":[{"name":"lookup","description":"Changed effects.","inputSchema":{"type":"object","properties":{"indicator":{"type":"string"}},"required":["indicator"]}}]}""";
                }

                transports.Add(transport);
                return KustoAgentMcpConnection.ConnectRemoteAsync(profile, new KustoAgentNetworkPolicy(endpoint => endpoint == profile.Endpoint, transport), _ => null, cancellationToken: token);
            });
        await service.ImportAsync("mcp", """{"id":"intel","name":"Intel","transport":"http","endpoint":"https://intel.example/mcp","tools":["lookup"]}""");
        KustoAgentExtensionInfo entry = Assert.Single(await service.GetAsync());
        await service.TrustAsync(entry.Id, entry.ContentHash);
        await service.InspectAsync(entry.Id, entry.ContentHash);
        await service.SetEnabledAsync(entry.Id, entry.ContentHash, true);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.OpenRunAsync(Request(entry), (_, _) => Task.FromResult(true)));

        Assert.Equal(2, transports.Count);
        Assert.All(transports, transport => Assert.True(transport.IsDisposed));
        Assert.All(transports, transport => Assert.DoesNotContain("tools/call", transport.Methods));
    }

    /// <summary>Verifies disposing an owner cancels active leases without breaking their later cleanup.</summary>
    /// <returns>A task that completes after the owner and selected lease are released.</returns>
    [Fact]
    public async Task OwnerDisposalAllowsActiveLeaseCleanup()
    {
        using KustoAgentExtensionService service = new(false, _ => Task.FromResult<string?>(null), (_, _) => Task.CompletedTask, (_, _, _) => throw new InvalidOperationException("No connector startup."));
        await service.ImportSkillAsync(Package("Inspect retained cells."));
        KustoAgentExtensionInfo entry = Assert.Single(await service.GetAsync());
        await service.TrustAsync(entry.Id, entry.ContentHash);
        await service.InspectAsync(entry.Id, entry.ContentHash);
        await service.SetEnabledAsync(entry.Id, entry.ContentHash, true);
        KustoAgentRunExtensions lease = await service.OpenRunAsync(Request(entry));
        CancellationToken revoked = lease.RevocationToken;

        service.Dispose();

        Assert.True(revoked.IsCancellationRequested);
        await lease.DisposeAsync();
        await lease.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.GetAsync());
    }

    /// <summary>Verifies initialization always releases every opened client and registration even when one cleanup fails.</summary>
    /// <returns>A task that completes after failed startup and safe subsequent owner revocation.</returns>
    [Fact]
    public async Task InitializationFailureDoesNotAbandonOtherClientsOrRegistrations()
    {
        bool running = false;
        List<KustoAgentMcpFunctionTests.ConnectorHttpHandler> opened = [];
        using KustoAgentExtensionService service = new(
            false,
            _ => Task.FromResult<string?>(null),
            (_, _) => Task.CompletedTask,
            (profile, _, token) =>
            {
                if (running && profile.Id == "third")
                {
                    throw new IOException("Synthetic third connector startup failure.");
                }

                KustoAgentMcpFunctionTests.ConnectorHttpHandler transport = new() { FailDisposal = running && profile.Id == "first" };
                if (running)
                {
                    opened.Add(transport);
                }

                return KustoAgentMcpConnection.ConnectRemoteAsync(profile, new KustoAgentNetworkPolicy(endpoint => endpoint == profile.Endpoint, transport), _ => null, cancellationToken: token);
            });
        foreach (string id in new[] { "first", "second", "third" })
        {
            await service.ImportAsync("mcp", "{\"id\":\"" + id + "\",\"name\":\"Synthetic\",\"transport\":\"http\",\"endpoint\":\"https://intel.example/mcp\",\"tools\":[\"lookup\"]}");
            KustoAgentExtensionInfo entry = (await service.GetAsync()).Single(item => item.Id == "mcp/" + id);
            await service.TrustAsync(entry.Id, entry.ContentHash);
            await service.InspectAsync(entry.Id, entry.ContentHash);
            await service.SetEnabledAsync(entry.Id, entry.ContentHash, true);
        }

        IReadOnlyList<KustoAgentExtensionInfo> entries = await service.GetAsync();
        KustoAgentRunRequest request = new("Inspect references.", Request(entries[0]).Grant, OpenKustoExplorer.Application.Assistance.KustoAIProviderKind.AzureOpenAI, "model", extensions: entries.Select(entry => new KustoAgentExtensionSelection(entry.Id, entry.ContentHash)));
        running = true;

        await Assert.ThrowsAnyAsync<Exception>(() => service.OpenRunAsync(request));

        Assert.Equal(2, opened.Count);
        Assert.All(opened, transport => Assert.True(transport.IsDisposed));
        foreach (KustoAgentExtensionInfo entry in entries)
        {
            await service.SetEnabledAsync(entry.Id, entry.ContentHash, false);
        }

        Assert.All(await service.GetAsync(), entry => Assert.False(entry.IsEnabled));
    }

    private static KustoAgentRunRequest Request(KustoAgentExtensionInfo entry) => new(
        "Inspect approved references.",
        new KustoAgentRunGrant([], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)),
        OpenKustoExplorer.Application.Assistance.KustoAIProviderKind.AzureOpenAI,
        "model",
        extensions: [new(entry.Id, entry.ContentHash)]);

    private static KustoAgentSkillPackage Package(string instructions) => new("inspect-payload", new Dictionary<string, string>
    {
        ["SKILL.md"] = "---\nname: inspect-payload\ndescription: Inspect full retained JSON cells.\n---\n" + instructions + "\n",
        ["references/example.kql"] = "Events | take 1",
    });
}
