using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Antiforgery;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Kusto.Execution;
using OpenKustoExplorer.Kusto.Gateway.V1;
using OpenKustoExplorer.Local;
using OpenKustoExplorer.Web.Assistance;
using OpenKustoExplorer.Web.Authentication;
using static OpenKustoExplorer.Kusto.Gateway.V1.KustoGatewayContracts;

namespace OpenKustoExplorer.Web.Kusto;

/// <summary>
/// Maps the authenticated version-one Kusto gateway.
/// </summary>
internal static partial class KustoGatewayEndpoints
{
    /// <summary>
    /// Maps the same-origin Kusto gateway endpoints.
    /// </summary>
    /// <param name="endpoints">The Web endpoint route builder.</param>
    /// <param name="routePrefix">The path prefix that owns the gateway.</param>
    /// <param name="authorizationPolicy">The optional host authorization policy.</param>
    /// <returns>The supplied route builder.</returns>
    public static IEndpointRouteBuilder MapKustoGateway(
        this IEndpointRouteBuilder endpoints,
        string routePrefix = "/",
        string? authorizationPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(routePrefix);

        RouteGroupBuilder routes = endpoints.MapGroup(routePrefix);
        if (string.IsNullOrWhiteSpace(authorizationPolicy))
        {
            routes.RequireAuthorization();
        }
        else
        {
            routes.RequireAuthorization(authorizationPolicy);
        }

        routes.MapGet(KustoGatewayRoutes.Session, GetSession);
        routes.MapPost(KustoGatewayRoutes.SignOut, SignOutAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost(KustoGatewayRoutes.Query, ExecuteQueryAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost(KustoGatewayRoutes.FederatedQuery, ExecuteFederatedQueryAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost(KustoGatewayRoutes.ShardedQuery, ExecuteShardedQueryAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost(KustoGatewayRoutes.Graph, ExecuteGraphAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapGet(KustoGatewayRoutes.CopilotModels, GetCopilotModels);
        routes.MapPost(KustoGatewayRoutes.Copilot, ExecuteCopilotAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost(KustoGatewayRoutes.Databases, GetDatabasesAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost(KustoGatewayRoutes.Schema, GetSchemaAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapGet(KustoGatewayRoutes.LocalCatalog, GetLocalCatalogAsync);
        MapRecordingGateway(routes);
        MapAgentGateway(routes);
        routes.MapPost(KustoGatewayRoutes.LocalDatabase, CreateLocalDatabaseAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapDelete(KustoGatewayRoutes.LocalDatabase, DeleteLocalDatabaseAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapDelete(KustoGatewayRoutes.LocalTable, DeleteLocalTableAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost(KustoGatewayRoutes.LocalQuery, ExecuteLocalQueryAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost(KustoGatewayRoutes.LocalImport, ImportLocalDataAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapDelete(
            $"{KustoGatewayRoutes.Operations}/{{operationId:guid}}",
            CancelOperationAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));

        return endpoints;
    }

    private static async Task<IResult> CancelOperationAsync(
        Guid operationId,
        HttpContext context,
        IAntiforgery antiforgery,
        ClaimsPrincipal user,
        KustoOperationRegistry operationRegistry)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context).ConfigureAwait(false);
        }
        catch (AntiforgeryValidationException exception)
        {
            return CreateError("invalid_antiforgery_token", exception.Message, StatusCodes.Status400BadRequest);
        }

        string ownerId = GetAccountId(user);
        return operationRegistry.TryCancel(operationId, ownerId)
            ? Results.NoContent()
            : Results.NotFound();
    }

    private static IResult CreateError(string code, string message, int statusCode)
    {
        KustoGatewayErrorResponse response = new()
        {
            Code = code,
            Message = message,
            Version = KustoGatewayRoutes.Version,
        };
        return Results.Json(
            response,
            KustoGatewayJsonContext.Default.KustoGatewayErrorResponse,
            statusCode: statusCode);
    }

    private static IResult CreateResponse<T>(T response, JsonTypeInfo<T> typeInfo)
    {
        byte[] responseBytes = JsonSerializer.SerializeToUtf8Bytes(response, typeInfo);
        return responseBytes.Length <= KustoGatewayRoutes.MaximumResponseByteCount
            ? Results.Json(response, typeInfo)
            : CreateError(
                "response_too_large",
                "The Kusto result exceeds the Web response size limit.",
                StatusCodes.Status502BadGateway);
    }

    private static async Task<IResult> ExecuteGatewayRequestAsync<TRequest>(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoOperationRegistry operationRegistry,
        JsonTypeInfo<TRequest> typeInfo,
        Func<TRequest, Guid> getOperationId,
        Func<TRequest, CancellationToken, Task<IResult>> executeAsync,
        int maximumRequestByteCount = KustoGatewayRoutes.MaximumRequestByteCount)
        where TRequest : class
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context).ConfigureAwait(false);
            TRequest request = await ReadRequestAsync(
                context.Request,
                typeInfo,
                context.RequestAborted,
                maximumRequestByteCount)
                .ConfigureAwait(false);
            Guid operationId = getOperationId(request);
            string ownerId = GetAccountId(context.User);
            using KustoOperationRegistry.OperationLease operation = operationRegistry.Begin(
                operationId,
                ownerId,
                context.RequestAborted);
            return await executeAsync(request, operation.CancellationToken).ConfigureAwait(false);
        }
        catch (AntiforgeryValidationException exception)
        {
            return CreateError("invalid_antiforgery_token", exception.Message, StatusCodes.Status400BadRequest);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or JsonException)
        {
            return CreateError("invalid_request", exception.Message, StatusCodes.Status400BadRequest);
        }
        catch (UnauthorizedAccessException exception)
        {
            return CreateError("authentication_required", exception.Message, StatusCodes.Status401Unauthorized);
        }
        catch (WebCopilotUnavailableException exception)
        {
            return CreateError("copilot_unavailable", exception.Message, StatusCodes.Status503ServiceUnavailable);
        }
        catch (HttpRequestException exception)
        {
            return CreateError("adx_request_failed", exception.Message, StatusCodes.Status502BadGateway);
        }
        catch (InvalidOperationException exception)
        {
            return CreateError("invalid_destination", exception.Message, StatusCodes.Status400BadRequest);
        }
        catch (OperationCanceledException)
        {
            return CreateError("operation_cancelled", "The Kusto operation was cancelled.", 499);
        }
    }

    private static async Task<IResult> ExecuteQueryAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoExecutionService executionService,
        KustoOperationRegistry operationRegistry)
    {
        return await ExecuteGatewayRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            KustoGatewayJsonContext.Default.KustoGatewayQueryRequest,
            request => request.OperationId,
            async (request, cancellationToken) =>
            {
                KustoQueryResult result = await executionService
                    .ExecuteAsync(KustoGatewayMapper.ToDomainRequest(request), cancellationToken)
                    .ConfigureAwait(false);
                KustoGatewayQueryResponse response = KustoGatewayMapper.ToGatewayQueryResponse(result);
                return CreateResponse(
                    response,
                    KustoGatewayJsonContext.Default.KustoGatewayQueryResponse);
            }).ConfigureAwait(false);
    }

    private static async Task<IResult> ExecuteFederatedQueryAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoExecutionService executionService,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry,
        IKustoFederatedQueryPlanner planner)
    {
        return await ExecuteGatewayRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            KustoGatewayJsonContext.Default.KustoGatewayLocalQueryRequest,
            request => request.OperationId,
            async (request, cancellationToken) =>
            {
                KustoLocalQueryRequest domainRequest = KustoGatewayMapper.ToDomainLocalQueryRequest(request);
                IKustoLocalWorkspaceService workspace = workspaceRegistry.GetWorkspace(GetAccountId(context.User));
                KustoFederatedQueryService service = new(planner, executionService, workspace);
                KustoQueryResult result = await service.ExecuteAsync(
                    domainRequest.QueryText,
                    domainRequest.DatabaseName,
                    cancellationToken).ConfigureAwait(false);
                KustoGatewayQueryResponse response = KustoGatewayMapper.ToGatewayQueryResponse(result);
                return CreateResponse(
                    response,
                    KustoGatewayJsonContext.Default.KustoGatewayQueryResponse);
            }).ConfigureAwait(false);
    }

    private static async Task<IResult> ExecuteShardedQueryAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoExecutionService executionService,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry)
    {
        return await ExecuteGatewayRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            KustoGatewayJsonContext.Default.KustoGatewayShardedQueryRequest,
            request => request.OperationId,
            async (request, cancellationToken) =>
            {
                KustoShardedQueryRequest domainRequest = KustoGatewayMapper.ToDomainShardedQueryRequest(request);
                IKustoLocalWorkspaceService workspace = workspaceRegistry.GetWorkspace(GetAccountId(context.User));
                KustoShardedQueryService service = new(executionService, workspace);
                KustoShardedQueryResult result = await service.ExecuteAsync(
                    domainRequest,
                    cancellationToken).ConfigureAwait(false);
                KustoGatewayQueryResponse response = KustoGatewayMapper.ToGatewayQueryResponse(result.Result);
                return CreateResponse(
                    response,
                    KustoGatewayJsonContext.Default.KustoGatewayQueryResponse);
            }).ConfigureAwait(false);
    }

    private static async Task<IResult> CreateLocalDatabaseAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry)
    {
        return await ExecuteGatewayRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            KustoGatewayJsonContext.Default.KustoGatewayLocalDatabaseRequest,
            request => request.OperationId,
            async (request, cancellationToken) =>
            {
                string databaseName = KustoGatewayMapper.ToDomainLocalDatabaseName(request);
                IKustoLocalWorkspaceService workspace = workspaceRegistry.GetWorkspace(GetAccountId(context.User));
                await workspace.CreateDatabaseAsync(databaseName, cancellationToken).ConfigureAwait(false);
                KustoGatewayLocalCatalogResponse response = KustoGatewayMapper.ToGatewayLocalCatalog(
                    await workspace.GetDatabasesAsync(cancellationToken).ConfigureAwait(false));
                return CreateResponse(response, KustoGatewayJsonContext.Default.KustoGatewayLocalCatalogResponse);
            }).ConfigureAwait(false);
    }

    private static async Task<IResult> ExecuteLocalQueryAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry)
    {
        return await ExecuteGatewayRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            KustoGatewayJsonContext.Default.KustoGatewayLocalQueryRequest,
            request => request.OperationId,
            async (request, cancellationToken) =>
            {
                IKustoLocalWorkspaceService workspace = workspaceRegistry.GetWorkspace(GetAccountId(context.User));
                KustoQueryResult result = await workspace.ExecuteAsync(
                    KustoGatewayMapper.ToDomainLocalQueryRequest(request),
                    cancellationToken).ConfigureAwait(false);
                KustoGatewayQueryResponse response = KustoGatewayMapper.ToGatewayQueryResponse(result);
                return CreateResponse(response, KustoGatewayJsonContext.Default.KustoGatewayQueryResponse);
            }).ConfigureAwait(false);
    }

    private static async Task<IResult> DeleteLocalDatabaseAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry)
    {
        return await ExecuteGatewayRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            KustoGatewayJsonContext.Default.KustoGatewayLocalDatabaseRequest,
            request => request.OperationId,
            async (request, cancellationToken) =>
            {
                string databaseName = KustoGatewayMapper.ToDomainLocalDatabaseName(request);
                IKustoLocalWorkspaceService workspace = workspaceRegistry.GetWorkspace(GetAccountId(context.User));
                await workspace.DeleteDatabaseAsync(databaseName, cancellationToken).ConfigureAwait(false);
                KustoGatewayLocalCatalogResponse response = KustoGatewayMapper.ToGatewayLocalCatalog(
                    await workspace.GetDatabasesAsync(cancellationToken).ConfigureAwait(false));
                return CreateResponse(response, KustoGatewayJsonContext.Default.KustoGatewayLocalCatalogResponse);
            }).ConfigureAwait(false);
    }

    private static async Task<IResult> DeleteLocalTableAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry)
    {
        return await ExecuteGatewayRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            KustoGatewayJsonContext.Default.KustoGatewayLocalTableRequest,
            request => request.OperationId,
            async (request, cancellationToken) =>
            {
                (string databaseName, string tableName) = KustoGatewayMapper.ToDomainLocalTableTarget(request);
                IKustoLocalWorkspaceService workspace = workspaceRegistry.GetWorkspace(GetAccountId(context.User));
                await workspace.DeleteTableAsync(databaseName, tableName, cancellationToken).ConfigureAwait(false);
                KustoGatewayLocalCatalogResponse response = KustoGatewayMapper.ToGatewayLocalCatalog(
                    await workspace.GetDatabasesAsync(cancellationToken).ConfigureAwait(false));
                return CreateResponse(response, KustoGatewayJsonContext.Default.KustoGatewayLocalCatalogResponse);
            }).ConfigureAwait(false);
    }

    private static async Task<IResult> GetLocalCatalogAsync(
        HttpContext context,
        WebLocalhostWorkspaceRegistry workspaceRegistry)
    {
        IKustoLocalWorkspaceService workspace = workspaceRegistry.GetWorkspace(GetAccountId(context.User));
        await workspace.CreateDatabaseAsync("Scratch", context.RequestAborted).ConfigureAwait(false);
        KustoGatewayLocalCatalogResponse response = KustoGatewayMapper.ToGatewayLocalCatalog(
            await workspace.GetDatabasesAsync(context.RequestAborted).ConfigureAwait(false));
        return CreateResponse(response, KustoGatewayJsonContext.Default.KustoGatewayLocalCatalogResponse);
    }

    private static async Task<IResult> ImportLocalDataAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry)
    {
        string temporaryPath = Path.Combine(Path.GetTempPath(), $"oke-local-import-{Guid.NewGuid():N}.tmp");
        try
        {
            await antiforgery.ValidateRequestAsync(context).ConfigureAwait(false);
            Guid operationId = ParseRequiredGuidQuery(context.Request, "operationId");
            string databaseName = GetRequiredQuery(context.Request, "databaseName");
            string tableName = GetRequiredQuery(context.Request, "tableName");
            string formatText = GetRequiredQuery(context.Request, "format");
            if (!Enum.TryParse(formatText, ignoreCase: true, out KustoLocalDataFormat format)
                || !Enum.IsDefined(format))
            {
                return CreateError("invalid_request", "The Localhost import format is invalid.", StatusCodes.Status400BadRequest);
            }

            string ownerId = GetAccountId(context.User);
            using KustoOperationRegistry.OperationLease operation = operationRegistry.Begin(
                operationId,
                ownerId,
                context.RequestAborted);
            await using (FileStream staging = File.Create(temporaryPath))
            {
                await CopyBoundedAsync(
                    context.Request.Body,
                    staging,
                    KustoGatewayRoutes.MaximumLocalImportByteCount,
                    operation.CancellationToken).ConfigureAwait(false);
            }

            await using FileStream source = File.OpenRead(temporaryPath);
            IKustoLocalWorkspaceService workspace = workspaceRegistry.GetWorkspace(ownerId);
            KustoLocalTableInfo table = await workspace.ImportAsync(
                source,
                new KustoLocalImportRequest(databaseName, tableName, format),
                operation.CancellationToken).ConfigureAwait(false);
            KustoGatewayLocalImportResponse response = KustoGatewayMapper.ToGatewayLocalImportResponse(table);
            return CreateResponse(response, KustoGatewayJsonContext.Default.KustoGatewayLocalImportResponse);
        }
        catch (AntiforgeryValidationException exception)
        {
            return CreateError("invalid_antiforgery_token", exception.Message, StatusCodes.Status400BadRequest);
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidDataException
            or JsonException
            or IOException)
        {
            return CreateError("invalid_request", exception.Message, StatusCodes.Status400BadRequest);
        }
        catch (OperationCanceledException)
        {
            return CreateError("operation_cancelled", "The Localhost import was cancelled.", 499);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static async Task CopyBoundedAsync(
        Stream source,
        Stream destination,
        int maximumByteCount,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[64 * 1024];
        int totalByteCount = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            totalByteCount = checked(totalByteCount + read);
            if (totalByteCount > maximumByteCount)
            {
                throw new InvalidDataException("The Localhost import exceeds the Web upload limit.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    private static string GetRequiredQuery(HttpRequest request, string name)
    {
        string value = request.Query[name].ToString();
        return string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException($"The query parameter '{name}' is required.", nameof(request))
            : value;
    }

    private static Guid ParseRequiredGuidQuery(HttpRequest request, string name)
    {
        return Guid.TryParse(GetRequiredQuery(request, name), out Guid value) && value != Guid.Empty
            ? value
            : throw new ArgumentException(
                $"The query parameter '{name}' must be a non-empty GUID.",
                nameof(request));
    }

    private static async Task<IResult> ExecuteCopilotAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        IWebCopilotService copilotService,
        KustoOperationRegistry operationRegistry)
    {
        return await ExecuteGatewayRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            KustoGatewayJsonContext.Default.KustoGatewayCopilotRequest,
            request => request.OperationId,
            async (request, cancellationToken) =>
            {
                KustoCopilotContext copilotContext = KustoGatewayMapper.ToDomainCopilotContext(request);
                KustoCopilotReply reply = await copilotService.SendAsync(
                    copilotContext,
                    request.Request,
                    request.ModelId,
                    request.History,
                    cancellationToken).ConfigureAwait(false);
                KustoGatewayCopilotResponse response = KustoGatewayMapper.ToGatewayCopilotResponse(reply);
                return CreateResponse(
                    response,
                    KustoGatewayJsonContext.Default.KustoGatewayCopilotResponse);
            }).ConfigureAwait(false);
    }

    private static async Task<IResult> ExecuteGraphAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoExecutionService executionService,
        IKustoLanguageService languageService,
        KustoOperationRegistry operationRegistry)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context).ConfigureAwait(false);
            KustoGatewayQueryRequest request = await ReadRequestAsync(
                context.Request,
                KustoGatewayJsonContext.Default.KustoGatewayQueryRequest,
                context.RequestAborted).ConfigureAwait(false);
            KustoQueryRequest query = KustoGatewayMapper.ToDomainRequest(request);
            KustoGraphQueryPlan plan = languageService.GetGraphQueryPlanAtPosition(
                query.QueryText,
                query.QueryText.Length)
                ?? throw new InvalidDataException("The selected query does not produce a supported graph.");
            string ownerId = GetAccountId(context.User);
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.Append("X-Accel-Buffering", "no");
            return Results.Stream(
                stream => StreamGraphAsync(
                    stream,
                    query,
                    plan,
                    request.OperationId,
                    ownerId,
                    executionService,
                    operationRegistry,
                    context.RequestAborted),
                "application/json; charset=utf-8");
        }
        catch (AntiforgeryValidationException exception)
        {
            return CreateError("invalid_antiforgery_token", exception.Message, StatusCodes.Status400BadRequest);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or JsonException)
        {
            return CreateError("invalid_request", exception.Message, StatusCodes.Status400BadRequest);
        }
        catch (UnauthorizedAccessException exception)
        {
            return CreateError("authentication_required", exception.Message, StatusCodes.Status401Unauthorized);
        }
    }

    private static string GetAccountId(ClaimsPrincipal user)
    {
        string? objectId = user.FindFirstValue("oid")
            ?? user.FindFirstValue("http://schemas.microsoft.com/identity/claims/objectidentifier")
            ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(objectId))
        {
            throw new UnauthorizedAccessException("The authenticated account has no stable identifier.");
        }

        string? tenantId = user.FindFirstValue("tid")
            ?? user.FindFirstValue("http://schemas.microsoft.com/identity/claims/tenantid");
        string? ownerScope = tenantId
            ?? user.FindFirstValue("iss")
            ?? user.Identity?.AuthenticationType;
        if (string.IsNullOrWhiteSpace(ownerScope))
        {
            throw new UnauthorizedAccessException("The authenticated account has no stable identity scope.");
        }

        return $"{objectId}.{ownerScope}";
    }

    private static async Task<IResult> GetDatabasesAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoExecutionService executionService,
        KustoOperationRegistry operationRegistry)
    {
        return await ExecuteGatewayRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            KustoGatewayJsonContext.Default.KustoGatewayDatabasesRequest,
            request => request.OperationId,
            async (request, cancellationToken) =>
            {
                IReadOnlyList<KustoDatabaseInfo> databases = await executionService
                    .GetDatabasesAsync(
                        KustoGatewayMapper.ToDomainClusterUri(request),
                        cancellationToken)
                    .ConfigureAwait(false);
                KustoGatewayDatabasesResponse response = KustoGatewayMapper
                    .ToGatewayDatabasesResponse(databases);
                return CreateResponse(
                    response,
                    KustoGatewayJsonContext.Default.KustoGatewayDatabasesResponse);
            }).ConfigureAwait(false);
    }

    private static IResult GetSession(HttpContext context, IAntiforgery antiforgery)
    {
        AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(context);
        string accountId = GetAccountId(context.User);
        string accountName = context.User.FindFirstValue("preferred_username")
            ?? context.User.FindFirstValue(ClaimTypes.Upn)
            ?? context.User.FindFirstValue(ClaimTypes.Email)
            ?? context.User.Identity?.Name
            ?? accountId;
        string displayName = context.User.FindFirstValue("name")
            ?? context.User.FindFirstValue(ClaimTypes.Name)
            ?? accountName;
        KustoGatewaySessionResponse response = new()
        {
            AccountId = accountId,
            AccountName = accountName,
            AntiforgeryToken = tokens.RequestToken
                ?? throw new InvalidOperationException("Antiforgery did not issue a request token."),
            DisplayName = displayName,
            StoragePartition = Convert.ToHexStringLower(
                SHA256.HashData(Encoding.UTF8.GetBytes(accountId))),
            Version = KustoGatewayRoutes.Version,
        };
        return Results.Json(
            response,
            KustoGatewayJsonContext.Default.KustoGatewaySessionResponse);
    }

    private static IResult GetCopilotModels(IWebCopilotService copilotService)
    {
        try
        {
            KustoCopilotModel model = copilotService.GetModel();
            KustoGatewayCopilotModelsResponse response = new()
            {
                Models =
                [
                    new KustoGatewayCopilotModel
                    {
                        DisplayName = model.Name,
                        Id = model.Id,
                    },
                ],
                ProviderDisplayName = "Azure OpenAI",
                ProviderKind = (int)KustoAIProviderKind.AzureOpenAI,
                Version = KustoGatewayRoutes.Version,
            };
            return Results.Json(
                response,
                KustoGatewayJsonContext.Default.KustoGatewayCopilotModelsResponse);
        }
        catch (WebCopilotUnavailableException exception)
        {
            return CreateError("copilot_unavailable", exception.Message, StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static async Task<IResult> GetSchemaAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoExecutionService executionService,
        KustoOperationRegistry operationRegistry)
    {
        return await ExecuteGatewayRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            KustoGatewayJsonContext.Default.KustoGatewaySchemaRequest,
            request => request.OperationId,
            async (request, cancellationToken) =>
            {
                (Uri clusterUri, string databaseName) = KustoGatewayMapper.ToDomainSchemaTarget(request);
                KustoDatabaseSchema schema = await executionService
                    .GetDatabaseSchemaAsync(clusterUri, databaseName, cancellationToken)
                    .ConfigureAwait(false);
                KustoGatewaySchemaResponse response = KustoGatewayMapper.ToGatewaySchemaResponse(schema);
                return CreateResponse(
                    response,
                    KustoGatewayJsonContext.Default.KustoGatewaySchemaResponse);
            }).ConfigureAwait(false);
    }

    private static async Task<T> ReadRequestAsync<T>(
        HttpRequest request,
        JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken,
        int maximumRequestByteCount = KustoGatewayRoutes.MaximumRequestByteCount)
        where T : class
    {
        if (request.ContentLength > maximumRequestByteCount)
        {
            throw new InvalidDataException("The gateway request exceeds the configured size limit.");
        }

        using MemoryStream buffer = new();
        byte[] readBuffer = new byte[81920];
        int bytesRead;
        while ((bytesRead = await request.Body
            .ReadAsync(readBuffer.AsMemory(), cancellationToken)
            .ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + bytesRead > maximumRequestByteCount)
            {
                throw new InvalidDataException("The gateway request exceeds the configured size limit.");
            }

            await buffer.WriteAsync(
                readBuffer.AsMemory(0, bytesRead),
                cancellationToken).ConfigureAwait(false);
        }

        return JsonSerializer.Deserialize(buffer.ToArray(), typeInfo)
            ?? throw new InvalidDataException("The gateway request body is empty.");
    }

    private static async Task StreamGraphAsync(
        Stream stream,
        KustoQueryRequest query,
        KustoGraphQueryPlan plan,
        Guid operationId,
        string ownerId,
        KustoExecutionService executionService,
        KustoOperationRegistry operationRegistry,
        CancellationToken requestCancellationToken)
    {
        GraphResponseSink sink = new(stream);
        await sink.BeginAsync(requestCancellationToken).ConfigureAwait(false);

        try
        {
            using KustoOperationRegistry.OperationLease operation = operationRegistry.Begin(
                operationId,
                ownerId,
                requestCancellationToken);
            KustoGraphExportSummary summary = await executionService.ExecuteGraphAsync(
                query,
                plan,
                sink,
                operation.CancellationToken).ConfigureAwait(false);
            await sink.CompleteAsync(summary, requestCancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (requestCancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            await sink.CompleteWithErrorAsync(
                CreateGraphErrorFrame(exception),
                requestCancellationToken).ConfigureAwait(false);
        }
    }

    private static KustoGatewayGraphFrame CreateGraphErrorFrame(Exception exception)
    {
        (string code, string message) = exception switch
        {
            ArgumentException or InvalidDataException or JsonException => ("invalid_request", exception.Message),
            UnauthorizedAccessException => ("authentication_required", exception.Message),
            HttpRequestException => ("adx_request_failed", exception.Message),
            InvalidOperationException => ("invalid_destination", exception.Message),
            OperationCanceledException => ("operation_cancelled", "The Kusto operation was cancelled."),
            _ => ("internal_error", "The graph export failed unexpectedly."),
        };
        return new KustoGatewayGraphFrame
        {
            ErrorCode = code,
            ErrorMessage = message,
            FrameKind = KustoGatewayGraphFrameKind.Error,
            Version = KustoGatewayRoutes.Version,
        };
    }

    private static async Task<IResult> SignOutAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        IWebSignOutService signOutService)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context).ConfigureAwait(false);
        }
        catch (AntiforgeryValidationException exception)
        {
            return CreateError("invalid_antiforgery_token", exception.Message, StatusCodes.Status400BadRequest);
        }

        return await signOutService.SignOutAsync(context.RequestAborted).ConfigureAwait(false);
    }

    private sealed class GraphResponseSink : IKustoGraphExportSink
    {
        private static readonly byte[] ArrayEnd = "]"u8.ToArray();
        private static readonly byte[] ArrayStart = "["u8.ToArray();
        private static readonly byte[] ItemSeparator = ","u8.ToArray();
        private readonly Stream stream;
        private bool completed;
        private bool hasFrame;

        internal GraphResponseSink(Stream stream)
        {
            this.stream = stream;
        }

        public ValueTask WriteBatchAsync(
            KustoGraphExportBatch batch,
            CancellationToken cancellationToken = default)
        {
            return WriteFrameAsync(
                KustoGatewayMapper.ToGatewayGraphBatchFrame(batch),
                cancellationToken);
        }

        internal async ValueTask BeginAsync(CancellationToken cancellationToken)
        {
            await stream.WriteAsync(ArrayStart, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        internal async ValueTask CompleteAsync(
            KustoGraphExportSummary summary,
            CancellationToken cancellationToken)
        {
            await WriteFrameAsync(
                KustoGatewayMapper.ToGatewayGraphSummaryFrame(summary),
                cancellationToken).ConfigureAwait(false);
            await CompleteArrayAsync(cancellationToken).ConfigureAwait(false);
        }

        internal async ValueTask CompleteWithErrorAsync(
            KustoGatewayGraphFrame error,
            CancellationToken cancellationToken)
        {
            await WriteFrameAsync(error, cancellationToken).ConfigureAwait(false);
            await CompleteArrayAsync(cancellationToken).ConfigureAwait(false);
        }

        private async ValueTask CompleteArrayAsync(CancellationToken cancellationToken)
        {
            await stream.WriteAsync(ArrayEnd, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            completed = true;
        }

        private async ValueTask WriteFrameAsync(
            KustoGatewayGraphFrame frame,
            CancellationToken cancellationToken)
        {
            if (completed)
            {
                throw new InvalidOperationException("The graph response stream is already complete.");
            }

            if (hasFrame)
            {
                await stream.WriteAsync(ItemSeparator, cancellationToken).ConfigureAwait(false);
            }

            await JsonSerializer.SerializeAsync(
                stream,
                frame,
                KustoGatewayJsonContext.Default.KustoGatewayGraphFrame,
                cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            hasFrame = true;
        }
    }
}
