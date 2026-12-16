using Microsoft.Identity.Client;

namespace OpenKustoExplorer.Infrastructure.Execution;

/// <summary>
/// Provides the account and token operations used by desktop authentication.
/// </summary>
internal interface IKustoAuthenticationClient
{
    /// <summary>
    /// Gets accounts currently retained in the token cache.
    /// </summary>
    /// <returns>The cached accounts.</returns>
    public Task<IEnumerable<IAccount>> GetAccountsAsync();

    /// <summary>
    /// Acquires a token without user interaction.
    /// </summary>
    /// <param name="scopes">The requested scopes.</param>
    /// <param name="account">The cached account.</param>
    /// <param name="cancellationToken">A token that cancels acquisition.</param>
    /// <returns>The authentication result.</returns>
    public Task<AuthenticationResult> AcquireTokenSilentAsync(
        IReadOnlyList<string> scopes,
        IAccount account,
        CancellationToken cancellationToken);

    /// <summary>
    /// Acquires a token through the system browser.
    /// </summary>
    /// <param name="scopes">The requested scopes.</param>
    /// <param name="cancellationToken">A token that cancels acquisition.</param>
    /// <returns>The authentication result.</returns>
    public Task<AuthenticationResult> AcquireTokenInteractiveAsync(
        IReadOnlyList<string> scopes,
        CancellationToken cancellationToken);

    /// <summary>
    /// Removes an account from the token cache.
    /// </summary>
    /// <param name="account">The account to remove.</param>
    /// <returns>A task that completes after removal.</returns>
    public Task RemoveAsync(IAccount account);
}
