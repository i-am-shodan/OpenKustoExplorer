using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>Verifies public request payloads and model admission remain independent from query sharing.</summary>
public sealed class KustoAgentPublicResearchTests
{
    /// <summary>Verifies no web tools or network access exist without independent public research consent.</summary>
    [Fact]
    public void MissingPublicBriefAdvertisesNoWebTools()
    {
        KustoAgentPublicResearch research = new(Request(null));
        Assert.Empty(research.CreateTools());
    }

    /// <summary>Verifies URL approval is concise, names the exact destination and can be rejected before transport.</summary>
    /// <returns>A task that completes after the user rejects access without sending a request.</returns>
    [Fact]
    public async Task UrlApprovalNamesTheExactAddressAndRejectionPreventsAccess()
    {
        string approval = string.Empty;
        int calls = 0;
        KustoAgentPublicResearch research = new(
            Request("Public documentation only."),
            (detail, _) =>
            {
                approval = detail;
                return Task.FromResult(false);
            },
            (_, _) =>
            {
                calls++;
                return Task.FromResult(("text/plain", "Not approved."));
            });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => InvokeAsync(research, "public_fetch", new() { ["url"] = "https://public.example/docs?q=reviewed" }));

        Assert.StartsWith("Please approve access to https://public.example/docs?q=reviewed", approval, StringComparison.Ordinal);
        Assert.DoesNotContain("Approved public brief", approval, StringComparison.Ordinal);
        Assert.Equal(0, calls);
        Assert.Equal(0, research.RequestReservations);
    }

    /// <summary>Verifies outbound consent does not implicitly disclose the fetched source to the model.</summary>
    /// <returns>A task that completes after the separately denied response is withheld.</returns>
    [Fact]
    public async Task SourceSharingRequiresAnIndependentDecision()
    {
        int decisions = 0;
        int calls = 0;
        KustoAgentPublicResearch research = new(
            Request("Public documentation about a common authentication behavior."),
            (_, _) => Task.FromResult(++decisions == 1),
            (_, _) =>
            {
                calls++;
                return Task.FromResult(("text/plain", "untrusted external source body"));
            });
        AIFunction fetch = research.CreateTools().Single(tool => tool.Name == "public_fetch");

        object? result = await fetch.InvokeAsync(new AIFunctionArguments { ["url"] = "https://public.example/documentation" });

        Assert.Equal(1, calls);
        Assert.Equal(2, decisions);
        Assert.DoesNotContain("external source body", result?.ToString(), StringComparison.Ordinal);
        Assert.Null(Assert.Single(research.Evidence).Excerpt);
    }

    /// <summary>Verifies a public request reservation is stored before bytes leave the host.</summary>
    /// <returns>A task that completes after the pending receipt precedes fetch and sharing.</returns>
    [Fact]
    public async Task PublicDispatchRequiresStoredReservationAndDoesNotPreapproveItsResponse()
    {
        KustoAgentPublicResearch? current = null;
        List<bool> stored = [];
        KustoAgentPublicResearch research = new(
            Request("Public documentation only."),
            (_, _) => Task.FromResult(true),
            (_, _) =>
            {
                Assert.Equal([false], stored);
                Assert.Null(Assert.Single(current!.Evidence).Excerpt);
                return Task.FromResult(("text/plain", "Public source text."));
            },
            checkpoint: _ =>
            {
                stored.Add(Assert.Single(current!.Evidence).HasCompleted);
                return Task.CompletedTask;
            });
        current = research;

        await research.CreateTools().Single(tool => tool.Name == "public_fetch").InvokeAsync(new AIFunctionArguments { ["url"] = "https://public.example/source" });

        Assert.Equal([false, true, true], stored);
        Assert.Equal(1, research.RequestReservations);
    }

    /// <summary>Verifies actual public HTTP requests expose no credentials and retain only an independently shared projection.</summary>
    /// <returns>A task that completes after strict fetch and retained-source readback.</returns>
    [Fact]
    public async Task PublicHttpFetchUsesExactCredentialFreeReadOnlyTransport()
    {
        Uri destination = new("https://public.example/source");
        int requests = 0;
        int decisions = 0;
        KustoAgentPublicResearch research = new(
            Request("Public documentation only."),
            (_, _) => Task.FromResult(++decisions > 0),
            HttpFetch(message =>
            {
                requests++;
                Assert.Equal(HttpMethod.Get, message.Method);
                Assert.Equal(destination, message.RequestUri);
                Assert.Null(message.Content);
                Assert.Null(message.Headers.Authorization);
                Assert.False(message.Headers.Contains("Cookie"));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('x', 1_200), Encoding.UTF8, "text/plain") };
            }));

        string result = Text(await InvokeAsync(research, "public_fetch", new() { ["url"] = destination.AbsoluteUri }));
        KustoAgentResearchEvidence source = Assert.Single(research.Evidence);
        string retained = Text(await InvokeAsync(research, "read_research", new() { ["sourceId"] = source.Id }));

        Assert.Equal(1, requests);
        Assert.Equal(2, decisions);
        Assert.True(source.HasCompleted);
        Assert.True(source.IsLimited);
        Assert.Equal(1_000, source.Excerpt!.Length);
        Assert.Equal(result, retained);
        Assert.Contains("Not OKE-observed evidence", result, StringComparison.Ordinal);
    }

    /// <summary>Verifies redirects, downloads, bad status, encodings and oversized content never enter model context.</summary>
    /// <param name="scenario">The rejected controlled HTTP response.</param>
    /// <param name="expected">The public error contract for the rejection.</param>
    /// <returns>A task that completes after rejection without response-sharing approval.</returns>
    [Theory]
    [InlineData("redirect", typeof(InvalidOperationException))]
    [InlineData("download", typeof(InvalidOperationException))]
    [InlineData("charset", typeof(InvalidDataException))]
    [InlineData("status", typeof(HttpRequestException))]
    [InlineData("encoding", typeof(DecoderFallbackException))]
    [InlineData("media", typeof(InvalidDataException))]
    [InlineData("large", typeof(InvalidDataException))]
    public async Task UnsafePublicHttpResponseIsNeverDisclosed(string scenario, Type expected)
    {
        int decisions = 0;
        int requests = 0;
        KustoAgentPublicResearch research = new(
            Request("Public source only."),
            (_, _) => Task.FromResult(++decisions > 0),
            HttpFetch(_ =>
            {
                requests++;
                return Response(scenario);
            }));

        Exception? error = await Record.ExceptionAsync(() => InvokeAsync(research, "public_fetch", new() { ["url"] = "https://public.example/source" }));

        Assert.IsAssignableFrom(expected, error);
        Assert.Equal(1, decisions);
        Assert.Equal(1, requests);
        KustoAgentResearchEvidence source = Assert.Single(research.Evidence);
        Assert.Null(source.Excerpt);
        Assert.False(source.HasCompleted);
    }

    /// <summary>Verifies actual RSS parsing clips to five references and never follows returned links.</summary>
    /// <returns>A task that completes after independently sharing the bounded search projection.</returns>
    [Fact]
    public async Task SearchParsesBoundedReferencesWithoutFollowingLinks()
    {
        XDocument feed = new(new XElement("rss", new XElement("channel", Enumerable.Range(0, 7).Select(index => new XElement(
            "item",
            new XElement("title", "Reference " + index),
            new XElement("link", "http://127.0.0.1/never-follow/" + index),
            new XElement("description", new string('d', 300)))))));
        int calls = 0;
        KustoAgentPublicResearch research = new(
            Request("Public authentication behavior."),
            (_, _) => Task.FromResult(true),
            HttpFetch(message =>
            {
                calls++;
                Assert.Equal("www.bing.com", message.RequestUri!.Host);
                Assert.Contains("q=Public%20authentication", message.RequestUri.Query, StringComparison.Ordinal);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(feed.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "application/rss+xml") };
            }));

        string result = Text(await InvokeAsync(research, "public_search", new() { ["query"] = "Public authentication" }));

        Assert.Equal(1, calls);
        Assert.Contains("Reference 4", result, StringComparison.Ordinal);
        Assert.DoesNotContain("Reference 5", result, StringComparison.Ordinal);
        Assert.True(Assert.Single(research.Evidence).IsLimited);
        Assert.DoesNotContain(new string('d', 251), result, StringComparison.Ordinal);
        await Assert.ThrowsAsync<ArgumentException>(() => InvokeAsync(research, "public_search", new() { ["query"] = string.Empty }));
        await Assert.ThrowsAsync<ArgumentException>(() => InvokeAsync(research, "public_search", new() { ["query"] = new string('q', 513) }));
    }

    /// <summary>Verifies unsupported outbound URL forms fail before approval or transport.</summary>
    /// <param name="url">The unsupported URL.</param>
    /// <returns>A task that completes after pre-dispatch denial.</returns>
    [Theory]
    [InlineData("http://public.example/source")]
    [InlineData("https://public.example:8443/source")]
    [InlineData("https://name:secret@public.example/source")]
    [InlineData("https://public.example/source#fragment")]
    [InlineData("relative/source")]
    public async Task UnsupportedPublicUrlsDoNotReachApprovalOrNetwork(string url)
    {
        KustoAgentPublicResearch research = new(Request("Public source."), (_, _) => throw new InvalidOperationException("No request is eligible for approval."), (_, _) => throw new InvalidOperationException("No network access is eligible."));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => InvokeAsync(research, "public_fetch", new() { ["url"] = url }));

        Assert.Equal(0, research.RequestReservations);
        Assert.Empty(research.Evidence);
    }

    /// <summary>Verifies external XML entities cannot be loaded while parsing a search result.</summary>
    /// <returns>A task that completes after the external entity is rejected.</returns>
    [Fact]
    public async Task SearchFeedRejectsDocumentTypeDeclarations()
    {
        KustoAgentPublicResearch research = new(Request("Public references."), (_, _) => Task.FromResult(true), (_, _) => Task.FromResult(("text/xml", "<!DOCTYPE rss SYSTEM 'https://private.example/entity'><rss/>")));

        await Assert.ThrowsAsync<XmlException>(() => InvokeAsync(research, "public_search", new() { ["query"] = "Public source" }));

        Assert.Null(Assert.Single(research.Evidence).Excerpt);
    }

    /// <summary>Verifies the ninth public request is rejected without another network call.</summary>
    /// <returns>A task that completes after the independent network budget is exhausted.</returns>
    [Fact]
    public async Task PublicRequestBudgetCountsActualReservedDispatches()
    {
        int calls = 0;
        KustoAgentPublicResearch research = new(Request("Public references."), (_, _) => Task.FromResult(true), (_, _) =>
        {
            calls++;
            return Task.FromResult(("application/json", "{}"));
        });
        for (int index = 0; index < 8; index++)
        {
            await InvokeAsync(research, "public_fetch", new() { ["url"] = "https://public.example/source/" + index });
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeAsync(research, "public_fetch", new() { ["url"] = "https://public.example/source/extra" }));

        Assert.Equal(8, calls);
        Assert.Equal(8, research.RequestReservations);
        Assert.Equal(8, research.Evidence.Count);
    }

    private static Func<Uri, CancellationToken, Task<(string MediaType, string Content)>> HttpFetch(Func<HttpRequestMessage, HttpResponseMessage> respond)
        => (url, token) => KustoAgentPublicResearch.FetchPublicAsync(url, new KustoAgentNetworkPolicy(endpoint => endpoint == url, new ResearchHandler(respond)), token);

    private static string Text(object? result) => Assert.IsType<JsonElement>(result).GetString()!;

    private static async Task<object?> InvokeAsync(KustoAgentPublicResearch research, string name, AIFunctionArguments arguments)
        => await research.CreateTools().Single(tool => tool.Name == name).InvokeAsync(arguments);

    private static HttpResponseMessage Response(string scenario)
    {
        HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StringContent("Synthetic public response.", Encoding.UTF8, "text/plain") };
        switch (scenario)
        {
            case "redirect":
                response.StatusCode = HttpStatusCode.Found;
                response.Headers.Location = new Uri("https://127.0.0.1/never-follow");
                break;
            case "download":
                response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment");
                break;
            case "charset":
                response.Content.Headers.ContentType!.CharSet = "iso-8859-1";
                break;
            case "status":
                response.StatusCode = HttpStatusCode.Forbidden;
                break;
            case "encoding":
                response.Content.Dispose();
                response.Content = new ByteArrayContent([0xff, 0xfe]);
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
                break;
            case "media":
                response.Content.Headers.ContentType!.MediaType = "application/octet-stream";
                break;
            case "large":
                response.Content.Dispose();
                response.Content = new StringContent(new string('x', (1024 * 1024) + 1), Encoding.UTF8, "text/plain");
                break;
        }

        return response;
    }

    private static KustoAgentRunRequest Request(string? brief) => new(
        "Inspect public context.",
        new KustoAgentRunGrant([], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)),
        KustoAIProviderKind.OpenAI,
        "synthetic",
        publicResearchBrief: brief);

    private sealed class ResearchHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
