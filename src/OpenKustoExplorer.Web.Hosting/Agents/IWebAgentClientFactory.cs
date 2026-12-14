using Microsoft.Extensions.AI;

namespace OpenKustoExplorer.Web.Hosting.Agents;

/// <summary>
/// Supplies the host-managed provider client without exposing credentials or provider choice to Browser.
/// </summary>
public interface IWebAgentClientFactory
{
    /// <summary>Gets the configured host model after validating the requested deployment.</summary>
    /// <param name="model">The model identifier approved for the run.</param>
    /// <returns>The host-owned raw client; callers must not dispose it.</returns>
    public IChatClient GetAgentClient(string model);
}
