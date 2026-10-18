using System.Net;
using Microsoft.Identity.Client;
using OpenKustoExplorer.Infrastructure.Execution;
using OpenKustoExplorer.Kusto.Authentication;
using OpenKustoExplorer.Kusto.Execution;

namespace OpenKustoExplorer.Infrastructure.Tests.Execution;

/// <summary>
/// Verifies desktop token acquisition, serialization, cancellation, and sign-out.
/// </summary>
public sealed class KustoAuthenticationLifecycleTests
{
    private const string MetadataJson = """
        {"AzureAD":{"LoginEndpoint":"https://login.microsoftonline.com",
        "KustoClientAppId":"db662dc1-0cfe-4e1c-a843-19a68e65be58",
        "KustoClientRedirectUri":"http://localhost",
        "KustoServiceResourceId":"https://kusto.kusto.windows.net/"}}
        """;

    /// <summary>
    /// Verifies cached tokens use the normalized cluster scope without prompting.
    /// </summary>
    /// <returns>A task that completes after authentication.</returns>
    [Fact]
    public async Task CachedTokenDoesNotPrompt()
    {
        TestAuthenticationClient client = new();
        AuthenticationResult? completed = null;
        using KustoAuthenticationSession session = new(Metadata(), client, result => completed = result);

        Assert.Equal("test-token", await session.GetAccessTokenAsync(CancellationToken.None));
        Assert.Equal(1, client.SilentCalls);
        Assert.Equal(0, client.InteractiveCalls);
        Assert.Equal(["https://kusto.kusto.windows.net/.default"], client.Scopes);
        Assert.Same(client.Account, completed!.Account);
    }

    /// <summary>
    /// Verifies an expired or insufficient cached token prompts exactly once.
    /// </summary>
    /// <returns>A task that completes after authentication.</returns>
    [Fact]
    public async Task SilentRefreshRequiringInteractionFallsBack()
    {
        TestAuthenticationClient client = new()
        {
            Silent = _ => throw new MsalUiRequiredException("interaction_required", "Consent required"),
        };
        using KustoAuthenticationSession session = new(Metadata(), client, _ => { });

        Assert.Equal("test-token", await session.GetAccessTokenAsync(CancellationToken.None));
        Assert.Equal(1, client.SilentCalls);
        Assert.Equal(1, client.InteractiveCalls);
    }

    /// <summary>
    /// Verifies unexpected silent failures propagate and release the acquisition gate.
    /// </summary>
    /// <returns>A task that completes after recovery.</returns>
    [Fact]
    public async Task SilentFailureDoesNotPromptAndAllowsRetry()
    {
        TestAuthenticationClient client = new()
        {
            Silent = _ => throw new MsalServiceException("temporarily_unavailable", "Unavailable"),
        };
        int completed = 0;
        using KustoAuthenticationSession session = new(Metadata(), client, _ => completed++);

        await Assert.ThrowsAsync<MsalServiceException>(() => session.GetAccessTokenAsync(CancellationToken.None));
        Assert.Equal(0, client.InteractiveCalls);
        Assert.Equal(0, completed);
        client.Silent = null;
        Assert.Equal("test-token", await session.GetAccessTokenAsync(CancellationToken.None));
        Assert.Equal(1, completed);
    }

    /// <summary>
    /// Verifies cancellation of an interactive prompt does not strand the acquisition gate.
    /// </summary>
    /// <returns>A task that completes after a successful retry.</returns>
    [Fact]
    public async Task CanceledPromptAllowsRetry()
    {
        TestAuthenticationClient client = new() { HasAccount = false };
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Interactive = async cancellationToken =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return Result(client.Account);
        };
        int completed = 0;
        using KustoAuthenticationSession session = new(Metadata(), client, _ => completed++);
        using CancellationTokenSource cancellation = new();
        Task<string> acquisition = session.GetAccessTokenAsync(cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => acquisition);
        Assert.Equal(0, completed);
        client.Interactive = null;
        Assert.Equal("test-token", await session.GetAccessTokenAsync(CancellationToken.None));
        Assert.Equal(1, completed);
    }

    /// <summary>
    /// Verifies queued requests cannot create overlapping prompts and can be canceled independently.
    /// </summary>
    /// <returns>A task that completes after both requests settle.</returns>
    [Fact]
    public async Task ConcurrentRequestsAreSerializedAndQueuedCancellationIsIsolated()
    {
        TestAuthenticationClient client = new() { HasAccount = false };
        TaskCompletionSource<AuthenticationResult> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Interactive = cancellationToken => response.Task.WaitAsync(cancellationToken);
        using KustoAuthenticationSession session = new(Metadata(), client, _ => { });
        Task<string> first = session.GetAccessTokenAsync(CancellationToken.None);
        using CancellationTokenSource cancellation = new();
        Task<string> queued = session.GetAccessTokenAsync(cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        Assert.Equal(1, client.InteractiveCalls);
        response.SetResult(Result(client.Account));
        Assert.Equal("test-token", await first.WaitAsync(TimeSpan.FromSeconds(5)));
        client.Interactive = null;
        Assert.Equal("test-token", await session.GetAccessTokenAsync(CancellationToken.None));
    }

    /// <summary>
    /// Verifies pre-canceled requests do not enumerate cached accounts or prompt.
    /// </summary>
    /// <returns>A task that completes after cancellation is observed.</returns>
    [Fact]
    public async Task PreCanceledRequestDoesNotTouchAuthentication()
    {
        TestAuthenticationClient client = new();
        using KustoAuthenticationSession session = new(Metadata(), client, _ => { });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.GetAccessTokenAsync(new CancellationToken(true)));
        Assert.Equal(0, client.AccountReads);
    }

    /// <summary>
    /// Verifies sign-out removes the cached account and subsequent work must authenticate again.
    /// </summary>
    /// <returns>A task that completes after reauthentication.</returns>
    [Fact]
    public async Task SignOutRemovesAccountAndRequiresAuthenticationAgain()
    {
        TestAuthenticationClient client = new() { HasAccount = false };
        using KustoQueryService service = new(new HttpClient(new MetadataHandler()), _ => client);
        IKustoAccessTokenProvider provider = service;
        Uri cluster = new("https://test.kusto.windows.net");
        int changes = 0;
        service.SignedInUsersChanged += (_, _) => changes++;
        await provider.GetAccessTokenAsync(cluster);

        await service.SignOutAsync(client.Account.HomeAccountId.Identifier);

        Assert.Equal(1, client.RemoveCalls);
        Assert.Empty(await service.GetSignedInUsersAsync());
        Assert.Equal(2, changes);
        await provider.GetAccessTokenAsync(cluster);
        Assert.Equal(2, client.InteractiveCalls);
        Assert.Equal(3, changes);
    }

    /// <summary>
    /// Verifies a cached application is shared across cluster sessions and sign-out removes it once.
    /// </summary>
    /// <returns>A task that completes after sign-out.</returns>
    [Fact]
    public async Task ClusterSessionsShareApplicationAndSignOutOnce()
    {
        TestAuthenticationClient client = new();
        int created = 0;
        using KustoQueryService service = new(new HttpClient(new MetadataHandler()), _ =>
        {
            created++;
            return client;
        });
        IKustoAccessTokenProvider provider = service;
        await provider.GetAccessTokenAsync(new Uri("https://first.kusto.windows.net"));
        await provider.GetAccessTokenAsync(new Uri("https://second.kusto.windows.net"));

        await service.SignOutAsync(client.Account.HomeAccountId.Identifier);

        Assert.Equal(1, created);
        Assert.Equal(1, client.RemoveCalls);
    }

    private static KustoAuthenticationMetadata Metadata() => KustoAuthenticationMetadata.Parse(MetadataJson);

    private static AuthenticationResult Result(IAccount account)
    {
        return new AuthenticationResult(
            "test-token",
            false,
            "user",
            DateTimeOffset.UtcNow.AddHours(1),
            DateTimeOffset.UtcNow.AddHours(1),
            "tenant",
            account,
            "eyJhbGciOiJub25lIn0.eyJuYW1lIjoiVGVzdCBVc2VyIn0.",
            [],
            Guid.Empty);
    }

    private sealed class TestAccount : IAccount
    {
        public string Username => "user@example.test";

        public string Environment => "login.microsoftonline.com";

        public AccountId HomeAccountId { get; } = new("user.tenant", "user", "tenant");
    }

    private sealed class TestAuthenticationClient : IKustoAuthenticationClient
    {
        internal TestAccount Account { get; } = new();

        internal bool HasAccount { get; set; } = true;

        internal int AccountReads { get; private set; }

        internal int SilentCalls { get; private set; }

        internal int InteractiveCalls { get; private set; }

        internal int RemoveCalls { get; private set; }

        internal IReadOnlyList<string> Scopes { get; private set; } = [];

        internal Func<CancellationToken, Task<AuthenticationResult>>? Silent { get; set; }

        internal Func<CancellationToken, Task<AuthenticationResult>>? Interactive { get; set; }

        public Task<IEnumerable<IAccount>> GetAccountsAsync()
        {
            AccountReads++;
            return Task.FromResult<IEnumerable<IAccount>>(HasAccount ? [Account] : []);
        }

        public Task<AuthenticationResult> AcquireTokenSilentAsync(
            IReadOnlyList<string> scopes, IAccount account, CancellationToken cancellationToken)
        {
            Assert.Same(Account, account);
            SilentCalls++;
            Scopes = scopes;
            return Silent?.Invoke(cancellationToken) ?? Task.FromResult(Result(Account));
        }

        public async Task<AuthenticationResult> AcquireTokenInteractiveAsync(
            IReadOnlyList<string> scopes, CancellationToken cancellationToken)
        {
            InteractiveCalls++;
            Scopes = scopes;
            AuthenticationResult result = Interactive is null
                ? Result(Account)
                : await Interactive(cancellationToken);
            HasAccount = true;
            return result;
        }

        public Task RemoveAsync(IAccount account)
        {
            Assert.Same(Account, account);
            RemoveCalls++;
            HasAccount = false;
            return Task.CompletedTask;
        }
    }

    private sealed class MetadataHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/v1/rest/auth/metadata", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(MetadataJson),
            });
        }
    }
}
