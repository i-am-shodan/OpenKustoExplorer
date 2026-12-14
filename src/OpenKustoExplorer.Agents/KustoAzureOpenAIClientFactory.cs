using System.ClientModel;
using System.ClientModel.Primitives;
using Azure.Core;
using OpenAI;
using OpenAI.Chat;

namespace OpenKustoExplorer.Agents;

/// <summary>Creates Azure versionless chat clients without the legacy companion SDK's private OpenAI dependencies.</summary>
public static class KustoAzureOpenAIClientFactory
{
    private const string Scope = "https://cognitiveservices.azure.com/.default";

    /// <summary>Creates a deployment-pinned client with a dedicated API key.</summary>
    /// <param name="endpoint">The configured Azure resource or versionless API endpoint.</param>
    /// <param name="deployment">The configured model deployment.</param>
    /// <param name="credential">The host-owned API key.</param>
    /// <param name="transport">An optional controlled transport for offline fixtures.</param>
    /// <returns>The standard SDK chat client.</returns>
    public static ChatClient Create(Uri endpoint, string deployment, ApiKeyCredential credential, PipelineTransport? transport = null)
        => new(deployment, credential, CreateOptions(endpoint, transport));

    /// <summary>Creates a deployment-pinned client with refreshing Microsoft Entra credentials.</summary>
    /// <param name="endpoint">The configured Azure resource or versionless API endpoint.</param>
    /// <param name="deployment">The configured model deployment.</param>
    /// <param name="credential">The host-owned Entra credential; never browser-supplied.</param>
    /// <param name="transport">An optional controlled transport for offline fixtures.</param>
    /// <returns>The standard SDK chat client and bearer-token policy.</returns>
#pragma warning disable OPENAI001
    public static ChatClient Create(Uri endpoint, string deployment, TokenCredential credential, PipelineTransport? transport = null)
        => new(deployment, new BearerTokenPolicy(credential, Scope), CreateOptions(endpoint, transport));
#pragma warning restore OPENAI001

    private static OpenAIClientOptions CreateOptions(Uri endpoint, PipelineTransport? transport)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(endpoint.UserInfo)
            || !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment))
        {
            throw new ArgumentException("Azure OpenAI requires an absolute HTTPS resource endpoint without credentials, query or fragment.", nameof(endpoint));
        }

        string path = endpoint.AbsolutePath.TrimEnd('/');
        string suffix = string.Join('/', "openai", "v1");
        UriBuilder builder = new(endpoint)
        {
            Path = path.EndsWith(string.Concat('/', suffix), StringComparison.OrdinalIgnoreCase) ? string.Concat(path, '/') : string.Join('/', path, suffix, string.Empty),
        };
        OpenAIClientOptions options = new() { Endpoint = builder.Uri };
        if (transport is not null)
        {
            options.Transport = transport;
        }

        return options;
    }
}
