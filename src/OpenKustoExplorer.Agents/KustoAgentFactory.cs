using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Composes SDK chat agents with only independently approved, guarded functions.
/// </summary>
public static class KustoAgentFactory
{
    /// <summary>
    /// Creates a session-isolated SDK agent without granting tools from its instructions.
    /// </summary>
    /// <param name="chatClient">The host-owned provider client, without another invocation loop.</param>
    /// <param name="name">The role's stable name.</param>
    /// <param name="instructions">The host-provided role instructions.</param>
    /// <param name="scope">The host-approved scope shared by this run's agents.</param>
    /// <param name="tools">The candidate host functions, or no functions.</param>
    /// <param name="contextProvider">An optional host-approved, guarded context provider.</param>
    /// <returns>An SDK agent whose advertised functions all pass the shared guard.</returns>
    public static ChatClientAgent CreateChatAgent(
        IChatClient chatClient,
        string name,
        string instructions,
        KustoAgentToolScope scope,
        IEnumerable<AIFunction>? tools = null,
        AIContextProvider? contextProvider = null)
    {
        ArgumentNullException.ThrowIfNull(chatClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(instructions);
        return new ChatClientAgent(
            chatClient,
            new ChatClientAgentOptions
            {
                Name = name,
                ChatOptions = new ChatOptions
                {
                    Instructions = instructions,
                    Tools = CreateTools(scope, tools).Cast<AITool>().ToList(),
                },
                AIContextProviders = contextProvider is null ? [] : [contextProvider],
            });
    }

    /// <summary>
    /// Creates the same approved, guarded function list for every provider adapter.
    /// </summary>
    /// <param name="scope">The host-approved run scope.</param>
    /// <param name="tools">The candidate host functions.</param>
    /// <returns>The functions allowed to be advertised to the selected provider.</returns>
    public static IReadOnlyList<AIFunction> CreateTools(
        KustoAgentToolScope scope,
        IEnumerable<AIFunction>? tools = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        List<AIFunction> guardedTools = [];
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (AIFunction function in tools ?? [])
        {
            if (function is null || !names.Add(function.Name))
            {
                throw new ArgumentException("Agent functions must be nonnull and have unique names.", nameof(tools));
            }

            if (scope.IsApproved(function.Name))
            {
                guardedTools.Add(function is KustoAgentToolGuard existing && existing.UsesScope(scope)
                    ? existing
                    : new KustoAgentToolGuard(function, scope));
            }
        }

        return guardedTools.AsReadOnly();
    }
}
