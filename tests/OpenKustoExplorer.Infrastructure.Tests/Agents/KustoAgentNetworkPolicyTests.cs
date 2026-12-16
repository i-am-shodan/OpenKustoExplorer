using System.Net;
using OpenKustoExplorer.Agents;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>Verifies research and connector egress cannot reach special/private addresses by default.</summary>
public sealed class KustoAgentNetworkPolicyTests
{
    /// <summary>Verifies mapped, metadata, loopback, private and documentation addresses are not public.</summary>
    /// <param name="address">The destination address.</param>
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("10.0.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("100.64.0.1")]
    [InlineData("192.0.2.1")]
    [InlineData("168.63.129.16")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("2001:db8::1")]
    public void NonpublicDestinationsAreNotResearchTargets(string address)
        => Assert.False(KustoAgentNetworkPolicy.IsPublicAddress(IPAddress.Parse(address)));

    /// <summary>Verifies public research rejects write methods/credentials and rebinding before a socket connection.</summary>
    /// <returns>A task that completes after denied requests never reach a destination.</returns>
    [Fact]
    public async Task PublicResearchClientHasNoCredentialOrPrivateAddressEscape()
    {
        Uri endpoint = new("https://public.example/search?q=approved");
        KustoAgentNetworkPolicy policy = new(candidate => candidate == endpoint, (_, _) => Task.FromResult(new[] { IPAddress.Parse("127.0.0.1") }));
        using HttpClient client = policy.CreatePublicClient(endpoint);
        using HttpRequestMessage write = new(HttpMethod.Post, endpoint);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => client.SendAsync(write));
        using HttpRequestMessage credentials = new(HttpMethod.Get, endpoint);
        credentials.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "not-forwarded");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => client.SendAsync(credentials));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(endpoint));
        Assert.Throws<UnauthorizedAccessException>(() => policy.CreatePublicClient(new Uri("https://public.example:8443/search")));
    }

    /// <summary>Verifies only the exact host/operator destination is eligible before DNS or credentials.</summary>
    [Fact]
    public void EndpointAuthorizationCannotBeBroadenedByHostnameSubstrings()
    {
        Uri endpoint = new("https://intel.example/mcp");
        KustoAgentNetworkPolicy policy = new(candidate => candidate == endpoint);
        policy.ValidateEndpoint(endpoint);

        Assert.Throws<UnauthorizedAccessException>(() => policy.ValidateEndpoint(new Uri("https://intel.example.evil/mcp")));
        Assert.Throws<UnauthorizedAccessException>(() => policy.ValidateEndpoint(new Uri("https://intel.example/mcp?token=secret")));
        Assert.True(KustoAgentNetworkPolicy.IsPublicAddress(IPAddress.Parse("1.1.1.1")));
        Assert.True(KustoAgentNetworkPolicy.IsPublicAddress(IPAddress.Parse("2606:4700:4700::1111")));
    }
}
