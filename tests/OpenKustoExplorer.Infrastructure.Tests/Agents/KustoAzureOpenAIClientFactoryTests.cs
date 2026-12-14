using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using OpenAI.Chat;
using OpenKustoExplorer.Agents;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>Verifies stable Azure v1 SDK routing and credential boundaries without live service access.</summary>
public sealed class KustoAzureOpenAIClientFactoryTests
{
    /// <summary>Verifies resource, proxy and already-versioned endpoints use exactly one v1 API path.</summary>
    /// <param name="endpoint">The user-configured Azure endpoint.</param>
    /// <param name="expectedPath">The exact expected SDK request path.</param>
    /// <returns>A task that completes after actual typed SDK request serialization.</returns>
    [Theory]
    [InlineData("https://azure.example", "/openai/v1/chat/completions")]
    [InlineData("https://azure.example/", "/openai/v1/chat/completions")]
    [InlineData("https://azure.example/openai/v1/", "/openai/v1/chat/completions")]
    [InlineData("https://azure.example/proxy", "/proxy/openai/v1/chat/completions")]
    public async Task AzureEndpointsPreserveExactVersionlessRouting(string endpoint, string expectedPath)
    {
        using HttpClient http = new(new CompletionHandler(expectedPath));
        ChatClient client = KustoAzureOpenAIClientFactory.Create(new Uri(endpoint), "reviewed-deployment", new ApiKeyCredential("synthetic-key-only"), new HttpClientPipelineTransport(http));

        ClientResult<ChatCompletion> response = await client.CompleteChatAsync([new UserChatMessage("Synthetic request.")], new ChatCompletionOptions { MaxOutputTokenCount = 32 });

        Assert.Equal("Synthetic response.", response.Value.Content[0].Text);
    }

    /// <summary>Verifies credentials cannot be sent to insecure or ambiguous endpoint forms.</summary>
    /// <param name="endpoint">The unsupported configured endpoint.</param>
    [Theory]
    [InlineData("http://azure.example")]
    [InlineData("https://name:secret@azure.example")]
    [InlineData("https://azure.example/?token=unapproved")]
    [InlineData("https://azure.example/#fragment")]
    [InlineData("relative")]
    public void UnsafeAzureEndpointFormsAreRejectedBeforeTransport(string endpoint)
    {
        Assert.Throws<ArgumentException>(() => KustoAzureOpenAIClientFactory.Create(new Uri(endpoint, UriKind.RelativeOrAbsolute), "deployment", new ApiKeyCredential("synthetic-key-only")));
    }

    private sealed class CompletionHandler(string expectedPath) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("azure.example", request.RequestUri!.Host);
            Assert.Equal(expectedPath, request.RequestUri.AbsolutePath);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("synthetic-key-only", request.Headers.Authorization?.Parameter);
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal("reviewed-deployment", body.RootElement.GetProperty("model").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"synthetic","object":"chat.completion","created":0,"model":"reviewed-deployment","choices":[{"index":0,"message":{"role":"assistant","content":"Synthetic response."},"finish_reason":"stop"}]}""", Encoding.UTF8, "application/json"),
            };
        }
    }
}
