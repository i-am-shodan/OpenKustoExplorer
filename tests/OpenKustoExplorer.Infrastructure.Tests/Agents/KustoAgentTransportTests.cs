using System.Net;
using System.Text;
using AGUI.Client;
using Microsoft.Extensions.AI;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>
/// Exercises the official UI transport over host-owned authenticated HTTP without live endpoints.
/// </summary>
public sealed class KustoAgentTransportTests
{
    /// <summary>
    /// Verifies the SDK transports model output without replacing the application's request headers.
    /// </summary>
    /// <returns>A task that completes after the synthetic event stream is consumed.</returns>
    [Fact]
    public async Task StandardUiClientPreservesHostHeadersAndStreamsText()
    {
        using CapturingHandler handler = new();
        using HttpClient httpClient = new(handler);
        httpClient.DefaultRequestHeaders.Add("X-OKE-Antiforgery", "synthetic-antiforgery-value");
        using AGUIChatClient client = new(new(httpClient, "https://synthetic.example/agent"));
        List<ChatResponseUpdate> updates = [];

        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
            [new ChatMessage(ChatRole.User, "Inspect synthetic evidence.")]))
        {
            updates.Add(update);
        }

        Assert.True(handler.HostHeaderPreserved);
        Assert.Contains("Inspect synthetic evidence.", handler.RequestBody, StringComparison.Ordinal);
        Assert.Contains(
            updates.SelectMany(update => update.Contents).OfType<TextContent>(),
            content => content.Text.Contains("Evidence E1", StringComparison.Ordinal));
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public bool HostHeaderPreserved { get; private set; }

        public string RequestBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            HostHeaderPreserved = request.Headers.Contains("X-OKE-Antiforgery");
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            const string events = """
                data: {"type":"RUN_STARTED","threadId":"thread-1","runId":"run-1"}

                data: {"type":"TEXT_MESSAGE_START","messageId":"message-1","role":"assistant"}

                data: {"type":"TEXT_MESSAGE_CONTENT","messageId":"message-1","delta":"Evidence E1 is retained."}

                data: {"type":"TEXT_MESSAGE_END","messageId":"message-1"}

                data: {"type":"RUN_FINISHED","threadId":"thread-1","runId":"run-1"}


                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(events, Encoding.UTF8, "text/event-stream"),
            };
        }
    }
}
