using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Adapts reviewed SDK skills to the run's guarded instruction and resource tools, without scripts.
/// </summary>
public sealed class KustoAgentSkillsProvider : AIContextProvider, IDisposable
{
    private readonly AgentSkillsProvider provider;
    private readonly KustoAgentToolScope scope;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentSkillsProvider"/> class.
    /// </summary>
    /// <param name="provider">The owner-isolated provider of reviewed, version-pinned skills; ownership transfers.</param>
    /// <param name="scope">The host-approved run scope.</param>
    public KustoAgentSkillsProvider(AgentSkillsProvider provider, KustoAgentToolScope scope)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(scope);
        this.provider = provider;
        this.scope = scope;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        provider.Dispose();
    }

#pragma warning disable MAAI001
    /// <summary>Prepares framework-generated context/tools for adapters without native context-provider options.</summary>
    /// <param name="agent">The actual named role adapter; no session or model call is created.</param>
    /// <param name="cancellationToken">Cancels approved package loading.</param>
    /// <returns>The same bounded script-free context used by chat-client roles.</returns>
    public ValueTask<AIContext> PrepareAsync(AIAgent agent, CancellationToken cancellationToken = default)
        => InvokingAsync(new InvokingContext(agent, null, new AIContext()), cancellationToken);
#pragma warning restore MAAI001

    /// <inheritdoc />
    protected override async ValueTask<AIContext> ProvideAIContextAsync(
        InvokingContext context,
        CancellationToken cancellationToken = default)
    {
        if (!scope.IsApproved(AgentSkillsProvider.LoadSkillToolName))
        {
            return new AIContext();
        }

        AIContext supplied = await provider.InvokingAsync(context, cancellationToken).ConfigureAwait(false);
        if (supplied.Instructions?.Length > scope.MaximumOutputCharacters)
        {
            throw new InvalidOperationException("The skill catalogue exceeds the approved context limit.");
        }

        IEnumerable<AIFunction> safeTools = (supplied.Tools ?? []).OfType<AIFunction>()
            .Where(function => string.Equals(function.Name, AgentSkillsProvider.LoadSkillToolName, StringComparison.Ordinal)
                || string.Equals(function.Name, AgentSkillsProvider.ReadSkillResourceToolName, StringComparison.Ordinal))
            .Select(function => new StaticResourceFunction(function));
        return new AIContext
        {
            Instructions = supplied.Instructions,
            Tools = KustoAgentFactory.CreateTools(scope, safeTools).Cast<AITool>().ToArray(),
        };
    }

    private sealed class StaticResourceFunction(AIFunction function) : DelegatingAIFunction(function)
    {
        private static readonly ResourceServices Services = new();

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            arguments.Services = Services;
            return base.InvokeCoreAsync(arguments, cancellationToken);
        }
    }

    private sealed class ResourceServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
