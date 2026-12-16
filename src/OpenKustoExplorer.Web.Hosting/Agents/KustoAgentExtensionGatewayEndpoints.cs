using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Portable.Assistance;
using OpenKustoExplorer.Web.Hosting.Agents;

namespace OpenKustoExplorer.Web.Kusto;

#pragma warning disable MA0048

/// <summary>Maps explicit owner-only extension management; no management endpoint is a model tool.</summary>
internal static partial class KustoGatewayEndpoints
{
    private static void MapAgentExtensions(RouteGroupBuilder routes)
    {
        routes.MapPost("/api/v1/agent/extensions/{action}", ManageAgentExtensionsAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
    }

    private static async Task<IResult> ManageAgentExtensionsAsync(
        [Microsoft.AspNetCore.Mvc.FromRoute] string action,
        HttpContext context,
        IAntiforgery antiforgery)
    {
        try
        {
            await ValidateAgentAntiforgeryAsync(context, antiforgery).ConfigureAwait(false);
            byte[] body = await ReadAgentBodyAsync(context.Request, 8 * 1024 * 1024, context.RequestAborted).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            if (document.RootElement.EnumerateObject().Any(property => property.Name is not ("id" or "hash" or "kind" or "definition" or "enabled")))
            {
                throw new ArgumentException("Owner, storage, credential and unsupported fields are not accepted.", nameof(context));
            }

            KustoAgentExtensionService service = context.RequestServices.GetRequiredService<WebAgentExtensionRegistry>().Get(GetAccountId(context.User));
            string? result = await ApplyAgentExtensionActionAsync(service, action, document.RootElement, context.RequestAborted).ConfigureAwait(false);
            context.Response.Headers.CacheControl = "no-store";
            return result is null ? Results.NoContent() : Results.Text(result, "application/json", Encoding.UTF8);
        }
        catch (AntiforgeryValidationException)
        {
            return CreateError("invalid_antiforgery_token", "A valid same-origin action token is required.", StatusCodes.Status400BadRequest);
        }
        catch (UnauthorizedAccessException)
        {
            return CreateError("extension_not_authorized", "The current owner, definition or host connector policy does not authorize this action.", StatusCodes.Status403Forbidden);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException or InvalidOperationException or KeyNotFoundException or IOException or FormatException)
        {
            return CreateError("extension_action_failed", "The extension action failed. Review the current definition, host policy and required trust.", StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<string?> ApplyAgentExtensionActionAsync(KustoAgentExtensionService service, string action, JsonElement request, CancellationToken cancellationToken)
    {
        if (action == "catalog")
        {
            return KustoAgentExtensionJson.WriteCatalog(await service.GetAsync(cancellationToken).ConfigureAwait(false));
        }

        if (action == "import")
        {
            await service.ImportAsync(request.GetProperty("kind").GetString()!, request.GetProperty("definition").GetString()!, cancellationToken).ConfigureAwait(false);
            return null;
        }

        string id = request.GetProperty("id").GetString()!;
        if (action == "export")
        {
            return await service.ExportAsync(id, cancellationToken).ConfigureAwait(false);
        }

        string hash = request.GetProperty("hash").GetString()!;
        switch (action)
        {
            case "trust":
                await service.TrustAsync(id, hash, cancellationToken).ConfigureAwait(false);
                break;
            case "inspect":
                string review = await service.InspectAsync(id, hash, cancellationToken).ConfigureAwait(false);
                using (MemoryStream bytes = new())
                {
                    using (Utf8JsonWriter writer = new(bytes))
                    {
                        writer.WriteStringValue(review);
                    }

                    return Encoding.UTF8.GetString(bytes.ToArray());
                }

            case "enable":
                await service.SetEnabledAsync(id, hash, request.GetProperty("enabled").GetBoolean(), cancellationToken).ConfigureAwait(false);
                break;
            case "remove":
                await service.RemoveAsync(id, hash, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new ArgumentException("The extension management action is not supported.", nameof(action));
        }

        return null;
    }
}
#pragma warning restore MA0048
