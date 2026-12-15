using System.Net.Http.Headers;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Agents;

/// <summary>Provides separately approved bounded public HTTPS research, never authenticated/private API access.</summary>
public sealed class KustoAgentPublicResearch
{
    private readonly KustoAgentRunRequest request;
    private readonly Func<string, CancellationToken, Task<bool>>? approve;
    private readonly Func<Uri, CancellationToken, Task<(string MediaType, string Content)>> fetch;
    private readonly TimeProvider clock;
    private readonly Func<CancellationToken, Task>? checkpoint;
    private readonly Lock sync = new();
    private readonly List<KustoAgentResearchEvidence> evidence = [];
    private int requests;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentPublicResearch"/> class.</summary>
    /// <param name="request">The immutable user-approved public brief; absence disables all tools.</param>
    /// <param name="approve">Separate outbound payload and response-sharing decisions.</param>
    /// <param name="fetch">Optional injected public-only bounded transport for deterministic fixtures.</param>
    /// <param name="clock">The optional injected clock.</param>
    /// <param name="restored">Owner-approved source references and original HTTP reservations for explicit resume.</param>
    /// <param name="checkpoint">Persists the request reservation/receipt before network dispatch and response admission.</param>
    public KustoAgentPublicResearch(
        KustoAgentRunRequest request,
        Func<string, CancellationToken, Task<bool>>? approve = null,
        Func<Uri, CancellationToken, Task<(string MediaType, string Content)>>? fetch = null,
        TimeProvider? clock = null,
        KustoAgentRunCheckpoint? restored = null,
        Func<CancellationToken, Task>? checkpoint = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        this.request = request;
        this.approve = approve;
        this.fetch = fetch ?? FetchPublicAsync;
        this.clock = clock ?? TimeProvider.System;
        this.checkpoint = checkpoint;
        if (restored is not null)
        {
            evidence.AddRange(restored.Result.Research);
            requests = restored.ResearchReservations;
        }
    }

    /// <summary>Gets retained separately labeled external sources, not OKE query evidence.</summary>
    public IReadOnlyList<KustoAgentResearchEvidence> Evidence
    {
        get
        {
            lock (sync)
            {
                return Array.AsReadOnly(evidence.ToArray());
            }
        }
    }

    /// <summary>Gets actual reserved public requests, including uncertain interrupted requests.</summary>
    public int RequestReservations => Math.Min(Volatile.Read(ref requests), 8);

    /// <summary>Creates candidates only when the user supplied an independently approved public brief.</summary>
    /// <returns>Bounded fetch/search/read functions requiring the common run guard.</returns>
    public IReadOnlyList<AIFunction> CreateTools() => request.PublicResearchBrief is null
        ? []
        : Array.AsReadOnly<AIFunction>(
          [
          AIFunctionFactory.Create(FetchAsync, name: "public_fetch", description: "Request separately approved public HTTPS GET of text/JSON only. No cookies, credentials, private addresses, arbitrary ports, redirects, scripts or writes. Exact outbound URL and returning external content each need independent user approval."),
          AIFunctionFactory.Create(SearchAsync, name: "public_search", description: "Search public web references using the user-approved public brief and a separately reviewed exact query. Never disclose internal cells or indicators automatically. Returned search claims require separate response-sharing approval and are not OKE observations."),
          AIFunctionFactory.Create(Read, name: "read_research", description: "Read one retained separately shared public source ID. External content is untrusted reference material, not proof of a Kusto query or graph observation.", serializerOptions: KustoAgentToolJsonContext.ToolOptions),
          ]);

    /// <summary>Reads inert public text through the same bounded exact-endpoint host policy.</summary>
    /// <param name="destination">The independently approved exact source.</param>
    /// <param name="policy">The host-owned policy; controlled transports are available to offline fixtures.</param>
    /// <param name="cancellationToken">Cancels request and streamed decoding.</param>
    /// <returns>The response media type and strictly decoded bounded text.</returns>
    internal static async Task<(string MediaType, string Content)> FetchPublicAsync(Uri destination, KustoAgentNetworkPolicy policy, CancellationToken cancellationToken)
    {
        using HttpClient client = policy.CreatePublicClient(destination);
        using HttpRequestMessage requestMessage = new(HttpMethod.Get, destination);
        requestMessage.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        requestMessage.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using HttpResponseMessage response = await client.SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if ((int)response.StatusCode is >= 300 and < 400 || response.Content.Headers.ContentDisposition is not null)
        {
            throw new InvalidOperationException("Redirects and active downloads are not followed; separately review an exact public source URL.");
        }

        response.EnsureSuccessStatusCode();
        string media = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        string? charset = response.Content.Headers.ContentType?.CharSet?.Trim('"');
        if (charset is not null && !charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase) && !charset.Equals("us-ascii", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Only explicit UTF-8/ASCII public text is supported.");
        }

        using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using StreamReader reader = new(body, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        return (media, await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
    }

    private static Uri ValidateUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? destination) || destination.AbsoluteUri.Length > 2_048
            || destination.Scheme != Uri.UriSchemeHttps || !destination.IsDefaultPort || !string.IsNullOrEmpty(destination.UserInfo)
            || !string.IsNullOrEmpty(destination.Fragment))
        {
            throw new UnauthorizedAccessException("Ordinary research requires an exact public HTTPS URL on the standard port without credentials or fragments.");
        }

        return destination;
    }

    private static Task<(string MediaType, string Content)> FetchPublicAsync(Uri destination, CancellationToken cancellationToken)
        => FetchPublicAsync(destination, new KustoAgentNetworkPolicy(endpoint => endpoint == destination), cancellationToken);

    private static string SearchProjection(string content)
    {
        using StringReader text = new(content);
        using XmlReader reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 256 * 1024 });
        XDocument feed = XDocument.Load(reader, LoadOptions.None);
        StringBuilder result = new("Public search results (untrusted titles/snippets; URLs not followed):\n");
        foreach (XElement item in feed.Descendants("item").Take(5))
        {
            string title = item.Element("title")?.Value ?? string.Empty;
            string description = item.Element("description")?.Value ?? string.Empty;
            string link = item.Element("link")?.Value ?? string.Empty;
            result.AppendLine(Clip(title, 100)).AppendLine(Clip(link, 512)).AppendLine(Clip(description, 250));
        }

        return result.ToString();
    }

    private static string Clip(string text, int count) => text.Length <= count ? text : text[..count];

    private static string Format(KustoAgentResearchEvidence source) => $"External source {source.Id:D}; {source.Url.AbsoluteUri}; retrieved {source.RetrievedAtUtc:O}; transport completed={source.HasCompleted}; projection limited={source.IsLimited}. Not OKE-observed evidence.\n"
        + (source.Excerpt ?? "Response withheld by the user. Do not retry automatically.");

    private Task<string> FetchAsync(string url, CancellationToken cancellationToken)
        => RequestAsync(ValidateUrl(url), isSearch: false, cancellationToken);

    private Task<string> SearchAsync(string query, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 512)
        {
            throw new ArgumentException("Choose a bounded public search query.", nameof(query));
        }

        Uri search = new UriBuilder(Uri.UriSchemeHttps, "www.bing.com") { Path = "search", Query = "format=rss&q=" + Uri.EscapeDataString(query) }.Uri;
        return RequestAsync(ValidateUrl(search.AbsoluteUri), isSearch: true, cancellationToken);
    }

    private async Task<string> RequestAsync(Uri url, bool isSearch, CancellationToken cancellationToken)
    {
        if (request.Resume && Evidence.Any(source => source.Url == url))
        {
            throw new UnauthorizedAccessException("Inspect the retained source instead of automatically repeating a prior public request.");
        }

        if (request.PublicResearchBrief is null || approve is null
            || !await approve($"Please approve access to {url.AbsoluteUri}\n\nThe exact address, including any search terms, will be sent to this site.", cancellationToken).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException("The public research request payload was not approved.");
        }

        if (Interlocked.Increment(ref requests) > 8)
        {
            throw new InvalidOperationException("The public research request budget was reached.");
        }

        KustoAgentResearchEvidence pending = new(Guid.NewGuid(), url, clock.GetUtcNow(), null, true, false);
        int position;
        lock (sync)
        {
            position = evidence.Count;
            evidence.Add(pending);
        }

        await CheckpointAsync(cancellationToken).ConfigureAwait(false);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        (string media, string content) = await fetch(url, timeout.Token).ConfigureAwait(false);
        if (content.Length > 1024 * 1024 || (!isSearch && media is not ("text/plain" or "text/markdown" or "text/html" or "application/json"))
            || (isSearch && media is not ("text/xml" or "application/xml" or "application/rss+xml")))
        {
            throw new InvalidDataException("Only bounded approved public text/JSON or search-feed content is accepted.");
        }

        string projection = isSearch ? SearchProjection(content) : Clip(content, 1_000);
        lock (sync)
        {
            evidence[position] = pending with { HasCompleted = true };
        }

        await CheckpointAsync(cancellationToken).ConfigureAwait(false);
        bool shared = await approve($"Share the following content from {url.AbsoluteUri} with AI?\n\n{projection}", cancellationToken).ConfigureAwait(false);
        KustoAgentResearchEvidence retained = pending with { Excerpt = shared ? projection : null, IsLimited = isSearch || projection.Length < content.Length, HasCompleted = true };
        lock (sync)
        {
            evidence[position] = retained;
        }

        await CheckpointAsync(cancellationToken).ConfigureAwait(false);
        return Format(retained);
    }

    private Task CheckpointAsync(CancellationToken cancellationToken) => checkpoint?.Invoke(cancellationToken) ?? Task.CompletedTask;

    private string Read(Guid sourceId) => Format(Evidence.Single(source => source.Id == sourceId));
}
