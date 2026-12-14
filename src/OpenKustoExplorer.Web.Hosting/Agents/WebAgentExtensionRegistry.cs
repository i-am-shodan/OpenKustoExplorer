using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Web.Hosting.Agents;

/// <summary>Resolves extension storage, connector destinations and credentials only from authenticated owner/host policy.</summary>
internal sealed class WebAgentExtensionRegistry : IDisposable
{
    private readonly IConfiguration configuration;
    private readonly ConcurrentDictionary<string, KustoAgentExtensionService> owners = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, KustoAgentRunJournal> journals = new(StringComparer.Ordinal);
    private readonly string root;

    /// <summary>Initializes a new instance of the <see cref="WebAgentExtensionRegistry"/> class.</summary>
    /// <param name="configuration">Host/operator configuration, never browser-owned policy.</param>
    public WebAgentExtensionRegistry(IConfiguration configuration)
    {
        this.configuration = configuration;
        root = Path.GetFullPath(configuration["OpenKustoExplorer:LocalRoot"] ?? Environment.GetEnvironmentVariable("OPENKUSTO_LOCAL_ROOT")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenKustoExplorer", "web-local-workspaces"));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (KustoAgentExtensionService owner in owners.Values)
        {
            owner.Dispose();
        }

        owners.Clear();
        foreach (KustoAgentRunJournal journal in journals.Values)
        {
            journal.Dispose();
        }

        journals.Clear();
    }

    /// <summary>Gets the exact server-resolved owner's extension catalogue without sharing clients or caches.</summary>
    /// <param name="owner">The authenticated tenant-qualified identity.</param>
    /// <returns>The isolated owner service.</returns>
    internal KustoAgentExtensionService Get(string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        if (owners.Count >= 128 && !owners.ContainsKey(owner))
        {
            throw new InvalidOperationException("The host's active owner catalogue limit was reached.");
        }

        return owners.GetOrAdd(owner, Create);
    }

    /// <summary>Gets the exact authenticated owner's opt-in bounded run journal.</summary>
    /// <param name="owner">The server-resolved tenant-qualified identity.</param>
    /// <returns>The isolated journal, never a browser-owned storage path.</returns>
    internal KustoAgentRunJournal GetJournal(string owner)
    {
        _ = Get(owner);
        return journals.GetOrAdd(owner, identity => new KustoAgentRunJournal(Path.Combine(root, OwnerKey(identity), "agent-runs")));
    }

    private static string OwnerKey(string owner) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(owner)));

    private KustoAgentExtensionService Create(string owner)
    {
        string key = OwnerKey(owner);
        KustoAgentFileStore store = new(Path.Combine(root, key, "agent-extensions.json"));
        return new KustoAgentExtensionService(false, store.LoadAsync, store.SaveAsync, (profile, _, token) => ConnectAsync(owner, profile, token));
    }

    private Task<KustoAgentMcpConnection> ConnectAsync(string owner, KustoAgentMcpProfile profile, CancellationToken cancellationToken)
    {
        IConfigurationSection policy = configuration.GetSection("Agent:Connectors:" + profile.Id);
        string[] allowedOwners = policy.GetSection("Owners").GetChildren().Select(value => value.Value ?? string.Empty).ToArray();
        string? allowedEndpoint = policy["Endpoint"];
        string[] allowedTools = policy.GetSection("ReadOnlyTools").GetChildren().Select(value => value.Value ?? string.Empty).ToArray();
        string[] allowedResources = policy.GetSection("Resources").GetChildren().Select(value => value.Value ?? string.Empty).ToArray();
        if (profile.Transport != "http" || !allowedOwners.Contains(owner, StringComparer.Ordinal)
            || !Uri.TryCreate(allowedEndpoint, UriKind.Absolute, out Uri? endpoint) || endpoint != profile.Endpoint
            || profile.BearerTokenReference != policy["BearerTokenReference"]
            || profile.Tools.Any(tool => !allowedTools.Contains(tool, StringComparer.Ordinal))
            || profile.Resources.Any(resource => !allowedResources.Contains(resource, StringComparer.Ordinal)))
        {
            throw new UnauthorizedAccessException("The Web operator has not permitted this exact connector destination, owner and credential reference.");
        }

        IPAddress[] addresses = policy.GetSection("PrivateAddresses").GetChildren().Select(value => IPAddress.Parse(value.Value!)).ToArray();
        KustoAgentNetworkPolicy network = new(candidate => candidate == endpoint);
        return KustoAgentMcpConnection.ConnectRemoteAsync(
            profile,
            network,
            reference => reference == policy["BearerTokenReference"] ? Environment.GetEnvironmentVariable(reference) : null,
            addresses,
            cancellationToken);
    }
}
