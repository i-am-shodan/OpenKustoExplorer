using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Portable.Assistance;
using OpenKustoExplorer.Web.Hosting.Agents;

namespace OpenKustoExplorer.Web.Kusto;

#pragma warning disable MA0048

/// <content>Maps owner-only opt-in checkpoint history without accepting client-owned execution state.</content>
internal static partial class KustoGatewayEndpoints
{
    private static void MapAgentHistory(RouteGroupBuilder routes)
    {
        routes.MapPost("/api/v1/agent/history/{action}", ManageAgentHistoryAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
    }

    private static async Task<IResult> ManageAgentHistoryAsync(
        [Microsoft.AspNetCore.Mvc.FromRoute] string action,
        HttpContext context,
        IAntiforgery antiforgery)
    {
        try
        {
            await ValidateAgentAntiforgeryAsync(context, antiforgery).ConfigureAwait(false);
            using JsonDocument request = JsonDocument.Parse(await ReadAgentBodyAsync(context.Request, 1024, context.RequestAborted).ConfigureAwait(false));
            if (request.RootElement.EnumerateObject().Any(property => property.Name != "runId"))
            {
                throw new InvalidDataException("Owner, storage and executable recovery state are not accepted.");
            }

            KustoAgentRunJournal journal = context.RequestServices.GetRequiredService<WebAgentExtensionRegistry>().GetJournal(GetAccountId(context.User));
            context.Response.Headers.CacheControl = "no-store";
            if (action == "catalog")
            {
                return Results.Text(KustoAgentHistoryJson.Write(await journal.GetAsync(context.RequestAborted).ConfigureAwait(false)), "application/json", Encoding.UTF8);
            }

            Guid runId = request.RootElement.GetProperty("runId").GetGuid();
            if (action == "delete")
            {
                await journal.DeleteAsync(runId, context.RequestAborted).ConfigureAwait(false);
                return Results.NoContent();
            }

            if (action != "load")
            {
                throw new InvalidDataException("The run-history action is not supported.");
            }

            KustoAgentRunCheckpoint? checkpoint = await journal.LoadAsync(runId, context.RequestAborted).ConfigureAwait(false);
            return checkpoint is null
                ? CreateError("run_not_found", "No retained run exists for the current owner.", StatusCodes.Status404NotFound)
                : Results.Bytes(KustoAgentCheckpointJson.Write(checkpoint), "application/json");
        }
        catch (AntiforgeryValidationException)
        {
            return CreateError("invalid_antiforgery_token", "A valid same-origin action token is required.", StatusCodes.Status400BadRequest);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException or InvalidOperationException or KeyNotFoundException or IOException or FormatException)
        {
            return CreateError("invalid_run_history", "The retained run is unavailable, active, or invalid for this owner.", StatusCodes.Status400BadRequest);
        }
    }
}
#pragma warning restore MA0048
