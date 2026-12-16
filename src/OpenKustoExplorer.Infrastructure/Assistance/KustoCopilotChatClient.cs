using System.Runtime.CompilerServices;
using System.Text;
using GitHub.Copilot;
using Microsoft.Extensions.AI;

namespace OpenKustoExplorer.Infrastructure.Assistance;

/// <summary>Adapts run-owned Copilot SDK turns while explicitly aborting work before canceled sessions detach.</summary>
/// <param name="client">The authenticated host-owned Copilot client.</param>
/// <param name="configure">Creates the hardened session configuration for each turn's options.</param>
internal sealed class KustoCopilotChatClient(CopilotClient client, Func<ChatOptions?, SessionConfig> configure) : IChatClient
{
    /// <inheritdoc />
    public void Dispose()
    {
    }

    /// <inheritdoc />
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        string prompt = CreatePrompt(messages);
        SessionConfig configuration = configure(options);
        configuration.Streaming = false;
        await using CopilotSession session = await client.CreateSessionAsync(configuration, cancellationToken).ConfigureAwait(false);
        try
        {
            AssistantMessageEvent? response = await session.SendAndWaitAsync(new MessageOptions { Prompt = prompt }, TimeSpan.FromMinutes(30), cancellationToken).ConfigureAwait(false);
            string text = response?.Data.Content ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text) || text.Length > 65_536)
            {
                throw new InvalidOperationException("The Copilot Agent response is empty or exceeds its limit.");
            }

            return new ChatResponse(new ChatMessage(ChatRole.Assistant, text));
        }
        catch
        {
            await AbortAsync(session).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ChatResponse response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        foreach (ChatResponseUpdate update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    private static string CreatePrompt(IEnumerable<ChatMessage> messages)
    {
        StringBuilder prompt = new();
        foreach (ChatMessage message in messages)
        {
            if (prompt.Length + message.Text.Length > 256 * 1024)
            {
                throw new InvalidOperationException("The approved Copilot Agent context exceeds its input limit.");
            }

            prompt.Append(message.Role).Append(":\n").AppendLine(message.Text);
        }

        return prompt.ToString();
    }

    private static async Task AbortAsync(CopilotSession session)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        try
        {
            await session.AbortAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
        {
            System.Diagnostics.Trace.TraceWarning("A run-owned Copilot Agent turn could not acknowledge abort before detach.");
        }
    }
}
