using System.ClientModel;
using Azure.Identity;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Domain.Schema;

namespace OpenKustoExplorer.Infrastructure.Assistance;

/// <summary>
/// Pins desktop provider configuration per run without sharing credentials or a global chat turn gate.
/// </summary>
public sealed class KustoDesktopAgentService : IKustoAgentService
{
    private readonly IKustoAIProviderConfiguration configuration;
    private readonly GitHubCopilotKustoService copilot;
    private readonly Func<KustoDataSourceTarget, CancellationToken, Task<KustoDatabaseSchema>> loadSchema;
    private readonly Func<KustoDataSourceTarget, string, CancellationToken, Task<KustoQueryResult>> execute;
    private readonly KustoAgentExtensionService? extensionService;
    private readonly Func<Uri, CancellationToken, Task<IReadOnlyList<KustoDatabaseInfo>>>? discover;
    private readonly KustoAgentRunJournal? journal;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoDesktopAgentService"/> class.
    /// </summary>
    /// <param name="configuration">The non-secret host provider settings.</param>
    /// <param name="copilot">The existing host-owned lazy Copilot adapter.</param>
    /// <param name="loadSchema">The host's authenticated target/schema router.</param>
    /// <param name="execute">The host's authenticated ADX/Localhost execution router.</param>
    /// <param name="extensionService">The optional local user's reviewed extension catalogue.</param>
    /// <param name="discover">The optional existing authenticated database metadata loader.</param>
    /// <param name="journal">The optional local user's opt-in bounded run journal.</param>
    public KustoDesktopAgentService(
        IKustoAIProviderConfiguration configuration,
        GitHubCopilotKustoService copilot,
        Func<KustoDataSourceTarget, CancellationToken, Task<KustoDatabaseSchema>> loadSchema,
        Func<KustoDataSourceTarget, string, CancellationToken, Task<KustoQueryResult>> execute,
        KustoAgentExtensionService? extensionService = null,
        Func<Uri, CancellationToken, Task<IReadOnlyList<KustoDatabaseInfo>>>? discover = null,
        KustoAgentRunJournal? journal = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(copilot);
        ArgumentNullException.ThrowIfNull(loadSchema);
        ArgumentNullException.ThrowIfNull(execute);
        this.configuration = configuration;
        this.copilot = copilot;
        this.loadSchema = loadSchema;
        this.execute = execute;
        this.extensionService = extensionService;
        this.discover = discover;
        this.journal = journal;
    }

    /// <inheritdoc />
    public async Task<KustoAgentRunResult> RunAsync(
        KustoAgentRunRequest request,
        Func<string, CancellationToken, Task<bool>>? approve = null,
        IProgress<KustoAgentActivity>? progress = null,
        Func<string, string, CancellationToken, Task<string>>? clientTools = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (configuration.ProviderKind != request.ProviderKind)
        {
            throw new InvalidOperationException("The AI provider changed after this run was approved. Review the run configuration again.");
        }

        using IChatClient? chatClient = request.ProviderKind == KustoAIProviderKind.GitHubCopilot
            ? null
            : CreateChatClient(request);
        KustoAgentService service = new(
            (run, role, instructions, scope, tools, token) => chatClient is null
                ? copilot.CreateAgentAsync(role, run.Model, instructions, scope, tools, token)
                : Task.FromResult<AIAgent>(KustoAgentFactory.CreateChatAgent(chatClient, role, instructions, scope, tools)),
            loadSchema,
            execute,
            skills: KustoAgentBuiltInSkills.Packages,
            extensionService: extensionService,
            discover: discover,
            journal: journal);
        return await service.RunAsync(request, approve, progress, clientTools, cancellationToken).ConfigureAwait(false);
    }

    private static Uri RequireEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("https" or "http"))
        {
            throw new InvalidOperationException("Configure a valid AI endpoint in application settings.");
        }

        return uri;
    }

    private static string ReadSecret(string variable)
    {
        return Environment.GetEnvironmentVariable(variable)
            ?? throw new InvalidOperationException("The configured AI credential environment variable is not set.");
    }

    private IChatClient CreateChatClient(KustoAgentRunRequest request)
    {
        if (request.ProviderKind == KustoAIProviderKind.AzureOpenAI)
        {
            Uri endpoint = RequireEndpoint(configuration.AzureOpenAIEndpoint);
            OpenAI.Chat.ChatClient client = configuration.AzureOpenAIAuthenticationKind switch
            {
                KustoAzureOpenAIAuthenticationKind.MicrosoftEntraId => KustoAzureOpenAIClientFactory.Create(endpoint, request.Model, new DefaultAzureCredential()),
                KustoAzureOpenAIAuthenticationKind.ApiKey => KustoAzureOpenAIClientFactory.Create(endpoint, request.Model, new ApiKeyCredential(ReadSecret(configuration.AzureOpenAIApiKeyEnvironmentVariable))),
                _ => throw new InvalidOperationException("Select a supported Azure OpenAI authentication method."),
            };
            return client.AsIChatClient();
        }

        if (request.ProviderKind != KustoAIProviderKind.OpenAI)
        {
            throw new InvalidOperationException("Select a supported agent provider.");
        }

        OpenAIClientOptions options = new();
        if (!string.IsNullOrWhiteSpace(configuration.OpenAIEndpoint))
        {
            options.Endpoint = RequireEndpoint(configuration.OpenAIEndpoint);
        }

        return new OpenAI.Chat.ChatClient(request.Model, new ApiKeyCredential(ReadSecret(configuration.OpenAIApiKeyEnvironmentVariable)), options).AsIChatClient();
    }
}
