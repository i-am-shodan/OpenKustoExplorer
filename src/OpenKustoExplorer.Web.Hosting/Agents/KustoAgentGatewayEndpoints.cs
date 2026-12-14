using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using AGUI.Abstractions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Kusto.Execution;
using OpenKustoExplorer.Portable.Assistance;
using OpenKustoExplorer.Web.Assistance;
using OpenKustoExplorer.Web.Hosting.Agents;

namespace OpenKustoExplorer.Web.Kusto;

#pragma warning disable MA0048

/// <summary>
/// Adds bounded Agent streaming and owner-bound approval actions to the existing authenticated gateway.
/// </summary>
internal static partial class KustoGatewayEndpoints
{
    private static void MapAgentGateway(RouteGroupBuilder routes)
    {
        MapAgentExtensions(routes);
        MapAgentHistory(routes);
        routes.MapPost("/api/v1/agent/run", ExecuteAgentAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost("/api/v1/agent/{runId:guid}/approval/{actionId:guid}", RespondAgentApprovalAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost("/api/v1/agent/{runId:guid}/context/{actionId:guid}", RespondAgentContextAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
    }

    private static async Task<IResult> ExecuteAgentAsync(HttpContext context, IAntiforgery antiforgery)
    {
        try
        {
            await ValidateAgentAntiforgeryAsync(context, antiforgery).ConfigureAwait(false);
            byte[] bytes = await ReadAgentBodyAsync(context.Request, KustoAgentRunJson.MaximumRequestBytes, context.RequestAborted).ConfigureAwait(false);
            KustoAgentRunRequest request = KustoAgentRunJson.ReadRequest(bytes);
            if (request.ProviderKind != KustoAIProviderKind.AzureOpenAI)
            {
                return CreateError("invalid_provider", "The Web host controls the agent provider.", StatusCodes.Status400BadRequest);
            }

            if (context.RequestServices.GetService<IWebCopilotService>() is not IWebAgentClientFactory factory)
            {
                return CreateError("agent_unavailable", "This host has not configured agent execution.", StatusCodes.Status503ServiceUnavailable);
            }

            _ = factory.GetAgentClient(request.Model);
            string owner = GetAccountId(context.User);
            return Results.Stream(
                stream => StreamAgentAsync(stream, context, request, owner, factory),
                "text/event-stream");
        }
        catch (AntiforgeryValidationException)
        {
            return CreateError("invalid_antiforgery_token", "A valid same-origin action token is required.", StatusCodes.Status400BadRequest);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return CreateError("invalid_agent_request", "The agent request or grant is invalid.", StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> RespondAgentApprovalAsync(
        [Microsoft.AspNetCore.Mvc.FromRoute] Guid runId,
        [Microsoft.AspNetCore.Mvc.FromRoute] Guid actionId,
        HttpContext context,
        IAntiforgery antiforgery,
        [Microsoft.AspNetCore.Mvc.FromServices] WebAgentApprovalRegistry approvals)
    {
        try
        {
            await ValidateAgentAntiforgeryAsync(context, antiforgery).ConfigureAwait(false);
            byte[] bytes = await ReadAgentBodyAsync(context.Request, 1024, context.RequestAborted).ConfigureAwait(false);
            using JsonDocument response = JsonDocument.Parse(bytes);
            return approvals.Respond(GetAccountId(context.User), runId, actionId, response.RootElement.GetProperty("approved").GetBoolean())
                ? Results.NoContent()
                : CreateError("approval_not_found", "No matching pending action exists for this owner and run.", StatusCodes.Status404NotFound);
        }
        catch (Exception error) when (error is AntiforgeryValidationException or JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            return CreateError("invalid_approval", "The approval response is invalid.", StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> RespondAgentContextAsync(
        [Microsoft.AspNetCore.Mvc.FromRoute] Guid runId,
        [Microsoft.AspNetCore.Mvc.FromRoute] Guid actionId,
        HttpContext context,
        IAntiforgery antiforgery,
        [Microsoft.AspNetCore.Mvc.FromServices] WebAgentApprovalRegistry approvals)
    {
        try
        {
            await ValidateAgentAntiforgeryAsync(context, antiforgery).ConfigureAwait(false);
            byte[] bytes = await ReadAgentBodyAsync(context.Request, 128 * 1024, context.RequestAborted).ConfigureAwait(false);
            using JsonDocument response = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 4 });
            string result = response.RootElement.GetProperty("result").GetString() ?? string.Empty;
            return approvals.RespondContext(GetAccountId(context.User), runId, actionId, result)
                ? Results.NoContent()
                : CreateError("context_not_found", "No matching context action exists for this owner and run.", StatusCodes.Status404NotFound);
        }
        catch (Exception error) when (error is AntiforgeryValidationException or JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            return CreateError("invalid_context", "The local-context response is invalid.", StatusCodes.Status400BadRequest);
        }
    }

    private static async Task StreamAgentAsync(
        Stream stream,
        HttpContext context,
        KustoAgentRunRequest request,
        string owner,
        IWebAgentClientFactory factory)
    {
        KustoOperationRegistry operations = context.RequestServices.GetRequiredService<KustoOperationRegistry>();
        using KustoOperationRegistry.OperationLease operation = operations.Begin(request.RunId, owner, context.RequestAborted);
        CancellationToken token = operation.CancellationToken;
        WebAgentApprovalRegistry approvals = context.RequestServices.GetRequiredService<WebAgentApprovalRegistry>();
        IKustoLocalWorkspaceService local = context.RequestServices.GetRequiredService<WebLocalhostWorkspaceRegistry>().GetWorkspace(owner);
        KustoExecutionService adx = context.RequestServices.GetRequiredService<KustoExecutionService>();
        Channel<KustoAgentActivity> activity = Channel.CreateBounded<KustoAgentActivity>(new BoundedChannelOptions(512)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        ChannelProgress progress = new(activity.Writer);
        KustoAgentService service = new(
            (run, role, instructions, scope, tools, _) => Task.FromResult<Microsoft.Agents.AI.AIAgent>(
                KustoAgentFactory.CreateChatAgent(factory.GetAgentClient(run.Model), role, instructions, scope, tools)),
            (target, cancellationToken) => LoadAgentSchemaAsync(target, local, adx, cancellationToken),
            (target, query, cancellationToken) => target.Kind == KustoDataSourceKind.Localhost
                ? local.ExecuteAsync(new KustoLocalQueryRequest(target.DatabaseName, query), cancellationToken)
                : adx.ExecuteAsync(new KustoQueryRequest(target.ClusterUri!, target.DatabaseName, query), cancellationToken),
            skills: KustoAgentBuiltInSkills.Packages,
            extensionService: context.RequestServices.GetRequiredService<WebAgentExtensionRegistry>().Get(owner),
            discover: adx.GetDatabasesAsync,
            journal: context.RequestServices.GetRequiredService<WebAgentExtensionRegistry>().GetJournal(owner));
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["X-Accel-Buffering"] = "no";
        Task<KustoAgentRunResult> runTask = service.RunAsync(
            request,
            (details, cancellationToken) => approvals.RequestAsync(
                owner,
                request.RunId,
                details,
                (actionId, text) => progress.Report(new KustoAgentActivity(request.RunId, "Approval", $"{actionId}\n{text}", DateTimeOffset.UtcNow)),
                cancellationToken),
            progress,
            (action, parameters, cancellationToken) => approvals.RequestContextAsync(
                owner,
                request.RunId,
                actionId => progress.Report(new KustoAgentActivity(request.RunId, "Context", Encoding.UTF8.GetString(CreateAgentContextJson(request.RunId, actionId, action, parameters)), DateTimeOffset.UtcNow)),
                cancellationToken),
            cancellationToken: token);
        _ = CompleteAgentActivityAsync(runTask, activity.Writer);
        try
        {
            await WriteAgentEventAsync(stream, new RunStartedEvent { ThreadId = request.RunId.ToString(), RunId = request.RunId.ToString() }, token).ConfigureAwait(false);
            await foreach (KustoAgentActivity item in activity.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                await WriteAgentActivityAsync(stream, item, token).ConfigureAwait(false);
            }

            KustoAgentRunResult result = await runTask.ConfigureAwait(false);
            using JsonDocument resultValue = JsonDocument.Parse(KustoAgentRunJson.WriteResult(result));
            await WriteAgentEventAsync(stream, new CustomEvent { Name = "oke.result", Value = resultValue.RootElement.Clone() }, token).ConfigureAwait(false);
            await WriteAgentEventAsync(stream, new RunFinishedEvent { ThreadId = request.RunId.ToString(), RunId = request.RunId.ToString() }, token).ConfigureAwait(false);
        }
        catch (Exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            using JsonDocument value = JsonDocument.Parse("{\"message\":\"The agent run could not complete. Retained work requires explicit review.\"}");
            await WriteAgentEventAsync(stream, new CustomEvent { Name = "oke.error", Value = value.RootElement.Clone() }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            operations.TryCancel(request.RunId, owner);
            await CompleteAgentActivityAsync(runTask, activity.Writer).ConfigureAwait(false);
        }
    }

    private static async Task WriteAgentActivityAsync(Stream stream, KustoAgentActivity activity, CancellationToken cancellationToken)
    {
        if (activity.Phase == "Context")
        {
            using JsonDocument arguments = JsonDocument.Parse(activity.Message);
            string callId = arguments.RootElement.GetProperty("actionId").GetGuid().ToString("D");
            await WriteAgentEventAsync(stream, new ToolCallStartEvent { ToolCallId = callId, ToolCallName = "oke.context" }, cancellationToken).ConfigureAwait(false);
            await WriteAgentEventAsync(stream, new ToolCallArgsEvent { ToolCallId = callId, Delta = activity.Message }, cancellationToken).ConfigureAwait(false);
            await WriteAgentEventAsync(stream, new ToolCallEndEvent { ToolCallId = callId }, cancellationToken).ConfigureAwait(false);
            return;
        }

        using JsonDocument value = JsonDocument.Parse(CreateAgentActivityJson(activity));
        await WriteAgentEventAsync(stream, new CustomEvent { Name = "oke.activity", Value = value.RootElement.Clone() }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<KustoDatabaseSchema> LoadAgentSchemaAsync(
        KustoDataSourceTarget target,
        IKustoLocalWorkspaceService local,
        KustoExecutionService adx,
        CancellationToken cancellationToken)
    {
        return target.Kind == KustoDataSourceKind.Localhost
            ? KustoLocalSchemaProjection.Create((await local.GetDatabasesAsync(cancellationToken).ConfigureAwait(false)).Single(database => database.Name == target.DatabaseName))
            : await adx.GetDatabaseSchemaAsync(target.ClusterUri!, target.DatabaseName, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CompleteAgentActivityAsync(Task<KustoAgentRunResult> run, ChannelWriter<KustoAgentActivity> writer)
    {
        try
        {
            await run.ConfigureAwait(false);
        }
        catch (Exception)
        {
            writer.TryComplete();
            return;
        }

        writer.TryComplete();
    }

    private static byte[] CreateAgentContextJson(Guid runId, Guid actionId, string action, string parameters)
    {
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            writer.WriteString("runId", runId);
            writer.WriteString("actionId", actionId);
            writer.WriteString("action", action);
            writer.WriteString("parameters", parameters);
            writer.WriteEndObject();
        }

        return bytes.ToArray();
    }

    private static byte[] CreateAgentActivityJson(KustoAgentActivity activity)
    {
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            writer.WriteString("runId", activity.RunId);
            writer.WriteString("phase", activity.Phase);
            writer.WriteString("message", activity.Message);
            writer.WriteString("occurredAtUtc", activity.OccurredAtUtc);
            writer.WriteEndObject();
        }

        return bytes.ToArray();
    }

    private static async Task WriteAgentEventAsync(Stream stream, BaseEvent agentEvent, CancellationToken cancellationToken)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(agentEvent, AGUIJsonSerializerContext.Default.BaseEvent);
        await stream.WriteAsync("data: "u8.ToArray(), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(json, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync("\n\n"u8.ToArray(), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ValidateAgentAntiforgeryAsync(HttpContext context, IAntiforgery antiforgery)
    {
        if (context.Features.Get<IAntiforgeryValidationFeature>() is { IsValid: false })
        {
            throw new AntiforgeryValidationException("The request failed same-origin action validation.");
        }

        await antiforgery.ValidateRequestAsync(context).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReadAgentBodyAsync(HttpRequest request, int limit, CancellationToken cancellationToken)
    {
        using MemoryStream bytes = new();
        byte[] buffer = new byte[16_384];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (bytes.Length + read > limit)
            {
                throw new InvalidDataException("The agent request exceeds its payload limit.");
            }

            await bytes.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return bytes.ToArray();
    }

    private sealed class ChannelProgress(ChannelWriter<KustoAgentActivity> writer) : IProgress<KustoAgentActivity>
    {
        public void Report(KustoAgentActivity value) => writer.TryWrite(value);
    }
}
#pragma warning restore MA0048
