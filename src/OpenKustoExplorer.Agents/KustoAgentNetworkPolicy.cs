using System.Collections.Frozen;
using System.Net;
using System.Net.Sockets;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Builds credential-isolated clients pinned to an approved HTTPS endpoint and validated connection-time addresses.
/// </summary>
public sealed class KustoAgentNetworkPolicy
{
    private static readonly IPNetwork[] ForbiddenIpv4 =
    [
        IPNetwork.Parse("0.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"), IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.168.0.0/16"), IPNetwork.Parse("192.0.0.0/24"), IPNetwork.Parse("192.0.2.0/24"),
        IPNetwork.Parse("192.88.99.0/24"), IPNetwork.Parse("198.18.0.0/15"), IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"), IPNetwork.Parse("168.63.129.16/32"), IPNetwork.Parse("224.0.0.0/3"),
    ];

    private static readonly IPNetwork GlobalIpv6 = IPNetwork.Parse("2000::/3");
    private static readonly IPNetwork[] ForbiddenIpv6 = [IPNetwork.Parse("2001:db8::/32"), IPNetwork.Parse("2002::/16"), IPNetwork.Parse("2001::/32")];
    private static readonly IPNetwork[] PrivateNetworks = [IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("172.16.0.0/12"), IPNetwork.Parse("192.168.0.0/16"), IPNetwork.Parse("fc00::/7")];
    private readonly Func<Uri, bool> authorizeEndpoint;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> resolve;
    private readonly HttpMessageHandler? transport;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentNetworkPolicy"/> class.</summary>
    /// <param name="authorizeEndpoint">Host/operator-owned exact endpoint authorization, never model authority.</param>
    /// <param name="resolve">The optional injected DNS resolver.</param>
    public KustoAgentNetworkPolicy(Func<Uri, bool> authorizeEndpoint, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        ArgumentNullException.ThrowIfNull(authorizeEndpoint);
        this.authorizeEndpoint = authorizeEndpoint;
        this.resolve = resolve ?? Dns.GetHostAddressesAsync;
    }

    /// <summary>Initializes a new instance of the <see cref="KustoAgentNetworkPolicy"/> class for an in-process controlled host transport.</summary>
    /// <param name="authorizeEndpoint">The exact trusted host endpoint authorization.</param>
    /// <param name="transport">The controlled transport; public socket clients always use connection-time DNS validation.</param>
    internal KustoAgentNetworkPolicy(Func<Uri, bool> authorizeEndpoint, HttpMessageHandler transport)
        : this(authorizeEndpoint)
    {
        ArgumentNullException.ThrowIfNull(transport);
        this.transport = transport;
    }

    /// <summary>Recognizes conservative global unicast addresses, excluding private and special-purpose destinations.</summary>
    /// <param name="address">The resolved destination.</param>
    /// <returns>Whether an ordinary public research connection may use the address.</returns>
    public static bool IsPublicAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        IPAddress normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (normalized.AddressFamily == AddressFamily.InterNetwork)
        {
            return !ForbiddenIpv4.Any(network => network.Contains(normalized));
        }

        return normalized.AddressFamily == AddressFamily.InterNetworkV6 && normalized.ScopeId == 0
            && GlobalIpv6.Contains(normalized) && !ForbiddenIpv6.Any(network => network.Contains(normalized));
    }

    /// <summary>Creates a run-owned client with no ambient cookies, credentials, proxy, or automatic redirects.</summary>
    /// <param name="endpoint">The exact independently approved destination.</param>
    /// <param name="approvedPrivateAddresses">Operator-approved exact private MCP addresses, never research permissions.</param>
    /// <returns>A caller-owned bounded client retaining ordinary TLS verification and SNI.</returns>
    public HttpClient CreateClient(Uri endpoint, IEnumerable<IPAddress>? approvedPrivateAddresses = null)
    {
        ValidateEndpoint(endpoint);
        return CreateClientCore(endpoint, approvedPrivateAddresses, publicReadOnly: false);
    }

    /// <summary>Creates a credential-free exact public HTTPS GET/HEAD client; approved URL queries are not credentials.</summary>
    /// <param name="endpoint">The exact user-reviewed research URL.</param>
    /// <returns>The caller-owned public-only read client, with no private-address exceptions.</returns>
    public HttpClient CreatePublicClient(Uri endpoint)
    {
        ValidateEndpointCore(endpoint, allowQuery: true);
        if (!endpoint.IsDefaultPort)
        {
            throw new UnauthorizedAccessException("Public research uses only the standard HTTPS port.");
        }

        return CreateClientCore(endpoint, null, publicReadOnly: true);
    }

    /// <summary>Validates a complete exact connector destination before any connection or credential lookup.</summary>
    /// <param name="endpoint">The proposed HTTPS endpoint.</param>
    public void ValidateEndpoint(Uri endpoint) => ValidateEndpointCore(endpoint, allowQuery: false);

    private static bool IsExplicitPrivate(IPAddress address, FrozenSet<IPAddress> approved)
    {
        return approved.Contains(address)
            && (address.AddressFamily != AddressFamily.InterNetworkV6 || address.ScopeId == 0)
            && PrivateNetworks.Any(network => network.Contains(address));
    }

    private HttpClient CreateClientCore(Uri endpoint, IEnumerable<IPAddress>? approvedPrivateAddresses, bool publicReadOnly)
    {
        FrozenSet<IPAddress> privateAddresses = (approvedPrivateAddresses ?? []).Select(address => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToFrozenSet();
        HttpMessageHandler handler = transport ?? CreateSocketTransport(endpoint, privateAddresses);
        return new HttpClient(new EndpointHandler(handler, endpoint, publicReadOnly), disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = 1024 * 1024,
        };
    }

    private SocketsHttpHandler CreateSocketTransport(Uri endpoint, FrozenSet<IPAddress> privateAddresses)
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            MaxConnectionsPerServer = 2,
            ConnectCallback = (context, cancellationToken) => ConnectAsync(context, endpoint, privateAddresses, cancellationToken),
        };
    }

    private void ValidateEndpointCore(Uri endpoint, bool allowQuery)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(endpoint.UserInfo)
            || (!allowQuery && !string.IsNullOrEmpty(endpoint.Query)) || !string.IsNullOrEmpty(endpoint.Fragment) || !authorizeEndpoint(endpoint))
        {
            throw new UnauthorizedAccessException("The external HTTPS destination is outside the exact host-approved endpoint policy.");
        }
    }

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, Uri endpoint, FrozenSet<IPAddress> approvedPrivate, CancellationToken cancellationToken)
    {
        if (!string.Equals(context.DnsEndPoint.Host, endpoint.IdnHost, StringComparison.OrdinalIgnoreCase) || context.DnsEndPoint.Port != endpoint.Port)
        {
            throw new UnauthorizedAccessException("The transport attempted another endpoint.");
        }

        IPAddress[] addresses = await resolve(endpoint.IdnHost, cancellationToken).ConfigureAwait(false);
        IPAddress[] normalized = addresses.Select(address => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToArray();
        if (normalized.Length == 0 || normalized.Any(address => !IsPublicAddress(address) && !IsExplicitPrivate(address, approvedPrivate)))
        {
            throw new UnauthorizedAccessException("The external endpoint resolved to a forbidden or unapproved private address.");
        }

        Socket socket = new(normalized[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(normalized[0], endpoint.Port), cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private sealed class EndpointHandler(HttpMessageHandler inner, Uri endpoint, bool publicReadOnly) : DelegatingHandler(inner)
    {
        private int requests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri != endpoint || request.Headers.Contains("Cookie")
                || (publicReadOnly && ((request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
                    || request.Headers.Authorization is not null || request.Headers.ProxyAuthorization is not null || request.Content is not null)))
            {
                throw new UnauthorizedAccessException("The connector attempted a redirect or unapproved destination.");
            }

            if (Interlocked.Increment(ref requests) > 100)
            {
                throw new InvalidOperationException("The external transport request budget was reached.");
            }

            HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            response.Content = new BoundedContent(response.Content);
            return response;
        }
    }

    private sealed class BoundedContent : HttpContent
    {
        private readonly HttpContent source;

        internal BoundedContent(HttpContent source)
        {
            this.source = source;
            foreach (KeyValuePair<string, IEnumerable<string>> header in source.Headers.Where(header => !string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase)))
            {
                Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        protected override async Task<Stream> CreateContentReadStreamAsync() => new KustoAgentBoundedStream(await source.ReadAsStreamAsync().ConfigureAwait(false), 1024 * 1024);

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) => new KustoAgentBoundedStream(await source.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), 1024 * 1024);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            using Stream bounded = await CreateContentReadStreamAsync().ConfigureAwait(false);
            await bounded.CopyToAsync(stream).ConfigureAwait(false);
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            using Stream bounded = await CreateContentReadStreamAsync(cancellationToken).ConfigureAwait(false);
            await bounded.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                source.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
