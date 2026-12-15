using Microsoft.Identity.Client;
using OpenKustoExplorer.Kusto.Authentication;

namespace OpenKustoExplorer.Infrastructure.Execution;

/// <summary>
/// Adapts MSAL fluent builders to the desktop authentication operations.
/// </summary>
/// <param name="application">The configured MSAL public client application.</param>
internal sealed class MsalKustoAuthenticationClient(IPublicClientApplication application) : IKustoAuthenticationClient
{
    /// <inheritdoc />
    public Task<IEnumerable<IAccount>> GetAccountsAsync() => application.GetAccountsAsync();

    /// <inheritdoc />
    public Task<AuthenticationResult> AcquireTokenSilentAsync(
        IReadOnlyList<string> scopes,
        IAccount account,
        CancellationToken cancellationToken)
    {
        return application.AcquireTokenSilent(scopes, account).ExecuteAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<AuthenticationResult> AcquireTokenInteractiveAsync(
        IReadOnlyList<string> scopes,
        CancellationToken cancellationToken)
    {
        return application.AcquireTokenInteractive(scopes)
            .WithUseEmbeddedWebView(false)
            .ExecuteAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task RemoveAsync(IAccount account) => application.RemoveAsync(account);

    /// <summary>
    /// Creates a client using the cluster-advertised public-client settings.
    /// </summary>
    /// <param name="metadata">The authentication settings.</param>
    /// <returns>The MSAL adapter.</returns>
    internal static IKustoAuthenticationClient Create(KustoAuthenticationMetadata metadata)
    {
        return new MsalKustoAuthenticationClient(PublicClientApplicationBuilder
            .Create(metadata.ClientId)
            .WithAuthority(metadata.AuthorityBaseUrl, "organizations", true)
            .WithRedirectUri(metadata.RedirectUri)
            .Build());
    }
}
