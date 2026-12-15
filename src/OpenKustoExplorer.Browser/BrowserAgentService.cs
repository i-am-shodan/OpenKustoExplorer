using System.Text;
using System.Text.Json;
using AGUI.Abstractions;
using AGUI.Client;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Kusto.Gateway.V1;
using OpenKustoExplorer.Portable.Assistance;

namespace OpenKustoExplorer.Browser;

/// <summary>
/// Connects the shared Agent workspace to authenticated BFF execution and standard protocol events.
/// </summary>
/// <param name="gateway">The authenticated same-origin BFF gateway.</param>
internal sealed class BrowserAgentService(KustoGatewayClient gateway) : IKustoAgentService
{
    /// <inheritdoc />
    public async Task<KustoAgentRunResult> RunAsync(
        KustoAgentRunRequest request,
        Func<string, CancellationToken, Task<bool>>? approve = null,
        IProgress<KustoAgentActivity>? progress = null,
        Func<string, string, CancellationToken, Task<string>>? clientTools = null,
        CancellationToken cancellationToken = default)
    {
        if (request.ProviderKind != KustoAIProviderKind.AzureOpenAI)
        {
            throw new InvalidOperationException("The browser uses the Web host's managed AI provider.");
        }

        using HttpResponseMessage response = await gateway.StartAgentRunAsync(KustoAgentRunJson.WriteRequest(request), cancellationToken).ConfigureAwait(false);
        KustoAgentRunResult? result = null;
        Dictionary<string, StringBuilder> frontendCalls = new(StringComparer.Ordinal);
        await foreach (BaseEvent item in response.ReadAGUIEventStreamAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await RespondFrontendAsync(item, request, frontendCalls, clientTools, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            if (item is not CustomEvent { Value: JsonElement value } custom)
            {
                continue;
            }

            switch (custom.Name)
            {
                case "oke.activity":
                    KustoAgentActivity activity = ReadActivity(value, request.RunId);

                    if (activity.Phase == "Approval")
                    {
                        await RespondAsync(activity, approve, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        progress?.Report(activity);
                    }

                    break;
                case "oke.result":
                    byte[] bytes = Encoding.UTF8.GetBytes(value.GetRawText());
                    result = KustoAgentRunJson.ReadResult(bytes);
                    if (result.RunId != request.RunId)
                    {
                        throw new InvalidDataException("The Web host returned another run's result.");
                    }

                    break;
                case "oke.error":
                    throw new InvalidOperationException("The Web Agent run failed. Review retained work before resuming.");
                default:
                    break;
            }
        }

        return result ?? throw new InvalidDataException("The Web host returned no completed Agent result.");
    }

    private static KustoAgentActivity ReadActivity(JsonElement value, Guid runId)
    {
        KustoAgentActivity activity = new(
            value.GetProperty("runId").GetGuid(),
            value.GetProperty("phase").GetString() ?? string.Empty,
            value.GetProperty("message").GetString() ?? string.Empty,
            value.GetProperty("occurredAtUtc").GetDateTimeOffset());
        if (activity.RunId != runId || activity.Message.Length > 65_536)
        {
            throw new InvalidDataException("The Web host returned an invalid Agent activity.");
        }

        return activity;
    }

    private async Task<bool> RespondFrontendAsync(
        BaseEvent item,
        KustoAgentRunRequest request,
        Dictionary<string, StringBuilder> pending,
        Func<string, string, CancellationToken, Task<string>>? clientTools,
        CancellationToken cancellationToken)
    {
        if (item is ToolCallStartEvent start)
        {
            if (start.ToolCallName != "oke.context" || !Guid.TryParse(start.ToolCallId, out _) || pending.Count >= 8)
            {
                throw new InvalidDataException("The Web host requested an unsupported frontend tool.");
            }

            pending.Add(start.ToolCallId, new StringBuilder());
            return true;
        }

        if (item is ToolCallArgsEvent arguments)
        {
            if (!pending.TryGetValue(arguments.ToolCallId, out StringBuilder? buffer) || buffer.Length + arguments.Delta.Length > 128 * 1024)
            {
                throw new InvalidDataException("The frontend tool arguments exceed their limit or have no pending call.");
            }

            buffer.Append(arguments.Delta);
            return true;
        }

        if (item is not ToolCallEndEvent end)
        {
            return false;
        }

        if (!pending.Remove(end.ToolCallId, out StringBuilder? completed))
        {
            throw new InvalidDataException("The frontend tool call has no pending arguments.");
        }

        await ReplyContextAsync(request, end.ToolCallId, completed.ToString(), clientTools, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task ReplyContextAsync(
        KustoAgentRunRequest request,
        string callId,
        string arguments,
        Func<string, string, CancellationToken, Task<string>>? clientTools,
        CancellationToken cancellationToken)
    {
        using JsonDocument data = JsonDocument.Parse(arguments, new JsonDocumentOptions { MaxDepth = 4 });
        JsonElement root = data.RootElement;
        Guid actionId = root.GetProperty("actionId").GetGuid();
        string action = root.GetProperty("action").GetString() ?? string.Empty;
        if (root.GetProperty("runId").GetGuid() != request.RunId || actionId.ToString("D") != callId
            || !request.ClientCapabilities.Contains(action, StringComparer.Ordinal))
        {
            throw new InvalidDataException("The frontend call does not match this run's approved local capabilities.");
        }

        string result = "{\"error\":\"The captured local context is unavailable or was not approved.\"}";
        try
        {
            if (clientTools is not null)
            {
                result = await clientTools(action, root.GetProperty("parameters").GetString() ?? "{}", cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            result = "{\"error\":\"The local context action failed within the captured scope.\"}";
        }

        await gateway.RespondAgentContextAsync(request.RunId, actionId, result, cancellationToken).ConfigureAwait(false);
    }

    private async Task RespondAsync(
        KustoAgentActivity activity,
        Func<string, CancellationToken, Task<bool>>? approve,
        CancellationToken cancellationToken)
    {
        int separator = activity.Message.IndexOf('\n');
        if (separator < 1 || !Guid.TryParse(activity.Message[..separator], out Guid actionId))
        {
            throw new InvalidDataException("The Web host returned an invalid pending action.");
        }

        bool allowed = approve is not null && await approve(activity.Message[(separator + 1)..], cancellationToken).ConfigureAwait(false);
        await gateway.RespondAgentApprovalAsync(activity.RunId, actionId, allowed, cancellationToken).ConfigureAwait(false);
    }
}
