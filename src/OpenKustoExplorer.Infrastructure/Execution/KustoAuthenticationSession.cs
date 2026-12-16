using Microsoft.Identity.Client;
using OpenKustoExplorer.Kusto.Authentication;

namespace OpenKustoExplorer.Infrastructure.Execution;

/// <summary>
/// Reuses an MSAL public client and its in-memory token cache for one Kusto cluster.
/// </summary>
internal sealed class KustoAuthenticationSession : IDisposable
{
    private readonly IKustoAuthenticationClient publicClientApplication;
    private readonly Action<AuthenticationResult> authenticationCompleted;
    private readonly KustoAuthenticationGate authenticationGate;
    private readonly bool ownsAuthenticationGate;
    private readonly string[] scopes;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAuthenticationSession"/> class.
    /// </summary>
    /// <param name="metadata">The cluster-advertised authentication settings.</param>
    /// <param name="publicClientApplication">The process-lifetime shared authentication client.</param>
    /// <param name="authenticationCompleted">Records the successfully authenticated account.</param>
    /// <param name="authenticationGate">The shared desktop authentication retry gate.</param>
    public KustoAuthenticationSession(
        KustoAuthenticationMetadata metadata,
        IKustoAuthenticationClient publicClientApplication,
        Action<AuthenticationResult> authenticationCompleted,
        KustoAuthenticationGate? authenticationGate = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(publicClientApplication);
        ArgumentNullException.ThrowIfNull(authenticationCompleted);

        this.publicClientApplication = publicClientApplication;
        this.authenticationCompleted = authenticationCompleted;
        this.authenticationGate = authenticationGate ?? new KustoAuthenticationGate();
        ownsAuthenticationGate = authenticationGate is null;
        scopes = [$"{metadata.ServiceResourceId.TrimEnd('/')}/.default"];
    }

    /// <summary>
    /// Gets a cached access token or starts system-browser authentication when interaction is required.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels authentication.</param>
    /// <returns>A bearer access token for the Kusto service.</returns>
    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        AuthenticationResult result = await authenticationGate.GetAccessTokenAsync(
            TryAcquireTokenSilentlyAsync,
            token => publicClientApplication.AcquireTokenInteractiveAsync(scopes, token),
            cancellationToken).ConfigureAwait(false);
        authenticationCompleted(result);
        return result.AccessToken;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (ownsAuthenticationGate)
        {
            authenticationGate.Dispose();
        }
    }

    private async Task<AuthenticationResult?> TryAcquireTokenSilentlyAsync(CancellationToken cancellationToken)
    {
        IEnumerable<IAccount> accounts = await publicClientApplication.GetAccountsAsync().ConfigureAwait(false);
        IAccount? account = accounts.FirstOrDefault();
        AuthenticationResult? result = null;

        if (account is not null)
        {
            try
            {
                result = await publicClientApplication
                    .AcquireTokenSilentAsync(scopes, account, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (MsalUiRequiredException)
            {
                // Interactive authentication below refreshes an expired or insufficient session.
            }
        }

        return result;
    }
}
