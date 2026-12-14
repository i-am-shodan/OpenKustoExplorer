using Microsoft.Identity.Client;

namespace OpenKustoExplorer.Infrastructure.Execution;

/// <summary>
/// Serializes desktop authentication and bounds unsuccessful browser sign-ins across clusters.
/// </summary>
internal sealed class KustoAuthenticationGate : IDisposable
{
    private const int MaximumInteractiveAttempts = 3;
    private readonly SemaphoreSlim tokenGate = new(1, 1);
    private readonly AsyncLocal<UserQueryAuthenticationScope?> userQueryScope = new();
    private int unsuccessfulInteractiveAttempts;

    /// <summary>
    /// Allows one fresh browser sign-in within the current user query's asynchronous execution.
    /// </summary>
    /// <returns>A scope that restores the previous authentication context when disposed.</returns>
    public IDisposable BeginUserInitiatedQuery()
    {
        UserQueryAuthenticationScope scope = new(this, userQueryScope.Value);
        userQueryScope.Value = scope;
        return scope;
    }

    /// <summary>
    /// Gets a silent token before considering a bounded browser sign-in attempt.
    /// </summary>
    /// <param name="acquireSilentToken">Acquires an existing token without interaction.</param>
    /// <param name="acquireInteractiveToken">Acquires a token through the system browser.</param>
    /// <param name="cancellationToken">A token that cancels authentication.</param>
    /// <returns>The authentication result.</returns>
    public async Task<AuthenticationResult> GetAccessTokenAsync(
        Func<CancellationToken, Task<AuthenticationResult?>> acquireSilentToken,
        Func<CancellationToken, Task<AuthenticationResult>> acquireInteractiveToken,
        CancellationToken cancellationToken)
    {
        await tokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            AuthenticationResult? result = await acquireSilentToken(cancellationToken).ConfigureAwait(false);

            if (result is not null)
            {
                return result;
            }

            cancellationToken.ThrowIfCancellationRequested();

            bool isUserInitiatedAttempt = userQueryScope.Value?.TryUseInteractiveAttempt() == true;

            if (unsuccessfulInteractiveAttempts >= MaximumInteractiveAttempts && !isUserInitiatedAttempt)
            {
                throw new MsalUiRequiredException(
                    "background_authentication_paused",
                    "Background sign-in is paused after three unsuccessful attempts. Run a query to sign in again.");
            }

            unsuccessfulInteractiveAttempts = Math.Min(unsuccessfulInteractiveAttempts + 1, MaximumInteractiveAttempts);
            result = await acquireInteractiveToken(cancellationToken).ConfigureAwait(false);
            unsuccessfulInteractiveAttempts = 0;
            return result;
        }
        finally
        {
            tokenGate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        tokenGate.Dispose();
    }

    private sealed class UserQueryAuthenticationScope(
        KustoAuthenticationGate owner,
        UserQueryAuthenticationScope? previousScope) : IDisposable
    {
        private int interactiveAttemptAvailable = 1;
        private int isDisposed;

        public bool TryUseInteractiveAttempt()
        {
            return Interlocked.Exchange(ref interactiveAttemptAvailable, 0) == 1;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref isDisposed, 1) == 0)
            {
                Interlocked.Exchange(ref interactiveAttemptAvailable, 0);
                owner.userQueryScope.Value = previousScope;
            }
        }
    }
}
