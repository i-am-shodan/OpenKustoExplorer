namespace OpenKustoExplorer.Application.Agents;

/// <summary>Manages user-reviewed owner-scoped extensions; this API is never exposed to models.</summary>
public interface IKustoAgentExtensionService
{
    /// <summary>Gets a value indicating whether this host can start explicitly trusted installed local executables.</summary>
    public bool SupportsLocalProcesses { get; }

    /// <summary>Gets bounded secret-free extension metadata for the authenticated owner.</summary>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The owner-scoped catalogue.</returns>
    public Task<IReadOnlyList<KustoAgentExtensionInfo>> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Imports a disabled definition/package without connecting, enabling, or trusting it.</summary>
    /// <param name="kind">The exact mcp or skill kind.</param>
    /// <param name="definition">A bounded secret-free profile or explicit skill package JSON.</param>
    /// <param name="cancellationToken">Cancels import.</param>
    /// <returns>A task that completes after durable import.</returns>
    public Task ImportAsync(string kind, string definition, CancellationToken cancellationToken = default);

    /// <summary>Imports one user-selected immutable text package without enabling, trusting, or running it.</summary>
    /// <param name="package">The validated portable package selected by the user.</param>
    /// <param name="cancellationToken">Cancels import.</param>
    /// <returns>A task that completes after durable disabled import.</returns>
    public Task ImportSkillAsync(KustoAgentSkillPackage package, CancellationToken cancellationToken = default);

    /// <summary>Records separate explicit configuration/startup trust after exact definition review.</summary>
    /// <param name="id">The owner-scoped extension.</param>
    /// <param name="expectedHash">The exact configuration/package reviewed by the user.</param>
    /// <param name="cancellationToken">Cancels review.</param>
    /// <returns>A task that completes after durable trust capture.</returns>
    public Task TrustAsync(string id, string expectedHash, CancellationToken cancellationToken = default);

    /// <summary>Inspects trusted capabilities using host policy; stdio startup is explicitly trusted third-party code.</summary>
    /// <param name="id">The owner-scoped extension.</param>
    /// <param name="expectedHash">The exact trusted definition.</param>
    /// <param name="cancellationToken">Cancels discovery.</param>
    /// <returns>The bounded secret-free capability review text.</returns>
    public Task<string> InspectAsync(string id, string expectedHash, CancellationToken cancellationToken = default);

    /// <summary>Enables only trusted inspected contents, or immediately revokes an enabled definition.</summary>
    /// <param name="id">The owner-scoped extension.</param>
    /// <param name="expectedHash">The exact definition being reviewed.</param>
    /// <param name="enabled">Whether to enable the independently reviewed contents.</param>
    /// <param name="cancellationToken">Cancels persistence.</param>
    /// <returns>A task that completes after durable state update.</returns>
    public Task SetEnabledAsync(string id, string expectedHash, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>Removes and revokes one extension without affecting unrelated owners or runs.</summary>
    /// <param name="id">The owner-scoped extension.</param>
    /// <param name="expectedHash">The exact definition being removed.</param>
    /// <param name="cancellationToken">Cancels removal.</param>
    /// <returns>A task that completes after durable removal.</returns>
    public Task RemoveAsync(string id, string expectedHash, CancellationToken cancellationToken = default);

    /// <summary>Exports portable definition data without credentials, trust, enablement, or owner identifiers.</summary>
    /// <param name="id">The extension to export.</param>
    /// <param name="cancellationToken">Cancels export.</param>
    /// <returns>The bounded portable definition.</returns>
    public Task<string> ExportAsync(string id, CancellationToken cancellationToken = default);
}
