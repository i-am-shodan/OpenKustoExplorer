using Microsoft.AspNetCore.Antiforgery;
using OpenKustoExplorer.Application.Sessions;
using OpenKustoExplorer.Kusto.Gateway.V1;
using OpenKustoExplorer.Portable.Sessions;
using static OpenKustoExplorer.Kusto.Gateway.V1.KustoGatewayContracts;

namespace OpenKustoExplorer.Web.Kusto;

#pragma warning disable MA0048, SA1601

internal static partial class KustoGatewayEndpoints
{
    private static void MapRecordingGateway(RouteGroupBuilder routes)
    {
        routes.MapPost(KustoGatewayRoutes.RecordingCatalog, GetRecordedSessionsAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost(KustoGatewayRoutes.RecordingSession, GetRecordedSessionAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost(KustoGatewayRoutes.RecordingInterests, GetRecordedInterestsAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
        routes.MapPost(KustoGatewayRoutes.RecordingMutations, MutateRecordingAsync)
            .WithMetadata(new RequireAntiforgeryTokenAttribute(true));
    }

    private static Task<IResult> GetRecordedSessionsAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry)
    {
        return ExecuteRecordingRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            workspaceRegistry,
            KustoGatewayRecordingOperationKind.GetSessions,
            async (store, _, cancellationToken) => new KustoGatewayRecordingResponse
            {
                Sessions = (await store.GetSessionsAsync(cancellationToken).ConfigureAwait(false))
                    .Select(KustoGatewayMapper.ToGatewayRecordedSessionSummary)
                    .ToArray(),
                Version = KustoGatewayRoutes.Version,
            });
    }

    private static Task<IResult> GetRecordedSessionAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry)
    {
        return ExecuteRecordingRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            workspaceRegistry,
            KustoGatewayRecordingOperationKind.GetSession,
            async (store, request, cancellationToken) =>
            {
                KustoRecordedSession? session = await store
                    .GetSessionAsync(request.SessionId, cancellationToken)
                    .ConfigureAwait(false);
                return new KustoGatewayRecordingResponse
                {
                    SessionJson = session is null ? null : KustoRecordedSessionPayloadJson.Serialize(session),
                    Version = KustoGatewayRoutes.Version,
                };
            });
    }

    private static Task<IResult> GetRecordedInterestsAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry)
    {
        return ExecuteRecordingRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            workspaceRegistry,
            KustoGatewayRecordingOperationKind.GetInterests,
            async (store, request, cancellationToken) => new KustoGatewayRecordingResponse
            {
                Interests = (await store.GetInterestsAsync(request.SessionId, cancellationToken)
                    .ConfigureAwait(false))
                    .Select(KustoGatewayMapper.ToGatewayRecordedInterest)
                    .ToArray(),
                Version = KustoGatewayRoutes.Version,
            });
    }

    private static Task<IResult> MutateRecordingAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry)
    {
        return ExecuteRecordingRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            workspaceRegistry,
            expectedOperationKind: null,
            ExecuteRecordingMutationAsync);
    }

    private static async Task<KustoGatewayRecordingResponse> ExecuteRecordingMutationAsync(
        IKustoRecordedSessionArchiveStore store,
        KustoGatewayRecordingRequest request,
        CancellationToken cancellationToken)
    {
        KustoGatewayRecordingResponse response = new() { Version = KustoGatewayRoutes.Version };
        switch (request.OperationKind)
        {
            case KustoGatewayRecordingOperationKind.CreateSession:
                return new KustoGatewayRecordingResponse
                {
                    Period = KustoGatewayMapper.ToGatewayRecordingPeriod(
                        await store.CreateSessionAsync(
                            RequireText(request.Name, "Investigation name"),
                            request.TimestampUtc,
                            cancellationToken).ConfigureAwait(false)),
                    Version = KustoGatewayRoutes.Version,
                };
            case KustoGatewayRecordingOperationKind.AppendSession:
                return new KustoGatewayRecordingResponse
                {
                    Period = KustoGatewayMapper.ToGatewayRecordingPeriod(
                        await store.AppendSessionAsync(
                            request.SessionId,
                            request.TimestampUtc,
                            cancellationToken).ConfigureAwait(false)),
                    Version = KustoGatewayRoutes.Version,
                };
            case KustoGatewayRecordingOperationKind.StopRecording:
                await store.StopRecordingAsync(
                    request.PeriodId,
                    request.TimestampUtc,
                    cancellationToken).ConfigureAwait(false);
                return response;
            case KustoGatewayRecordingOperationKind.PauseRecording:
                Guid[] discardedExecutionIds = request.DiscardedExecutionIds
                    ?? throw new InvalidDataException("The discarded-execution collection is missing.");
                await store.PauseRecordingAsync(
                    request.PeriodId,
                    request.TimestampUtc,
                    discardedExecutionIds,
                    cancellationToken).ConfigureAwait(false);
                return response;
            case KustoGatewayRecordingOperationKind.BeginExecution:
                return new KustoGatewayRecordingResponse
                {
                    ValueId = await store.BeginExecutionAsync(
                        KustoGatewayMapper.ToDomainRecordedExecutionStart(
                            request.ExecutionStart
                                ?? throw new InvalidDataException("The execution start is missing.")),
                        cancellationToken).ConfigureAwait(false),
                    Version = KustoGatewayRoutes.Version,
                };
            case KustoGatewayRecordingOperationKind.CompleteExecution:
                await store.CompleteExecutionAsync(
                    request.ExecutionId,
                    KustoGatewayMapper.ToDomainRecordedExecutionCompletion(
                        request.ExecutionCompletion
                            ?? throw new InvalidDataException("The execution completion is missing.")),
                    cancellationToken).ConfigureAwait(false);
                return response;
            case KustoGatewayRecordingOperationKind.RenameExecution:
                await store.RenameExecutionAsync(
                    request.ExecutionId,
                    RequireText(request.Name, "Execution display name"),
                    cancellationToken).ConfigureAwait(false);
                return response;
            case KustoGatewayRecordingOperationKind.DeleteExecution:
                await store.DeleteExecutionAsync(request.ExecutionId, cancellationToken).ConfigureAwait(false);
                return response;
            case KustoGatewayRecordingOperationKind.AddMark:
                KustoRecordedMark mark = await store.AddMarkAsync(
                    request.SessionId,
                    ParseEnum<KustoRecordedMarkKind>(request.KindValue, "mark kind"),
                    KustoGatewayMapper.ToDomainRecordedValueCoordinate(
                        request.Coordinate ?? throw new InvalidDataException("The mark coordinate is missing.")),
                    request.TimestampUtc,
                    cancellationToken).ConfigureAwait(false);
                return new KustoGatewayRecordingResponse
                {
                    Marks = [KustoGatewayMapper.ToGatewayRecordedMark(mark)],
                    Version = KustoGatewayRoutes.Version,
                };
            case KustoGatewayRecordingOperationKind.AddMarks:
                KustoGatewayRecordedValueCoordinate[] coordinates = request.Coordinates
                    ?? throw new InvalidDataException("The mark-coordinate collection is missing.");
                IReadOnlyList<KustoRecordedMark> marks = await store.AddMarksAsync(
                    request.SessionId,
                    ParseEnum<KustoRecordedMarkKind>(request.KindValue, "mark kind"),
                    coordinates.Select(KustoGatewayMapper.ToDomainRecordedValueCoordinate).ToArray(),
                    request.TimestampUtc,
                    cancellationToken).ConfigureAwait(false);
                return new KustoGatewayRecordingResponse
                {
                    Marks = marks.Select(KustoGatewayMapper.ToGatewayRecordedMark).ToArray(),
                    Version = KustoGatewayRoutes.Version,
                };
            case KustoGatewayRecordingOperationKind.RemoveMark:
                await store.RemoveMarkAsync(request.MarkId, cancellationToken).ConfigureAwait(false);
                return response;
            case KustoGatewayRecordingOperationKind.SetEndpoint:
                await store.SetEndpointAsync(
                    request.SessionId,
                    ParseEnum<KustoChainEndpointRole>(request.KindValue, "endpoint role"),
                    KustoGatewayMapper.ToDomainRecordedValueCoordinate(
                        request.Coordinate ?? throw new InvalidDataException("The endpoint coordinate is missing.")),
                    cancellationToken).ConfigureAwait(false);
                return response;
            case KustoGatewayRecordingOperationKind.ClearEndpoint:
                await store.ClearEndpointAsync(
                    request.SessionId,
                    ParseEnum<KustoChainEndpointRole>(request.KindValue, "endpoint role"),
                    cancellationToken).ConfigureAwait(false);
                return response;
            case KustoGatewayRecordingOperationKind.DeleteSession:
                await store.DeleteSessionAsync(request.SessionId, cancellationToken).ConfigureAwait(false);
                return response;
            case KustoGatewayRecordingOperationKind.ImportSessionCopy:
                KustoRecordedSessionSummary summary = await store.ImportSessionCopyAsync(
                    KustoRecordedSessionPayloadJson.Deserialize(
                        RequireText(request.SessionJson, "Recorded-session payload")),
                    cancellationToken).ConfigureAwait(false);
                return new KustoGatewayRecordingResponse
                {
                    Summary = KustoGatewayMapper.ToGatewayRecordedSessionSummary(summary),
                    Version = KustoGatewayRoutes.Version,
                };
            default:
                throw new InvalidDataException("This route does not support the requested recording operation.");
        }
    }

    private static async Task<IResult> ExecuteRecordingRequestAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        KustoOperationRegistry operationRegistry,
        WebLocalhostWorkspaceRegistry workspaceRegistry,
        KustoGatewayRecordingOperationKind? expectedOperationKind,
        Func<IKustoRecordedSessionArchiveStore, KustoGatewayRecordingRequest, CancellationToken,
            Task<KustoGatewayRecordingResponse>> executeAsync)
    {
        return await ExecuteGatewayRequestAsync(
            context,
            antiforgery,
            operationRegistry,
            KustoGatewayJsonContext.Default.KustoGatewayRecordingRequest,
            request => request.OperationId,
            async (request, cancellationToken) =>
            {
                KustoGatewayMapper.ValidateRecordingRequest(request);
                if (expectedOperationKind is not null && request.OperationKind != expectedOperationKind)
                {
                    throw new InvalidDataException("This route does not support the requested recording operation.");
                }

                IKustoRecordedSessionArchiveStore store = await workspaceRegistry
                    .GetRecordedSessionStoreAsync(GetAccountId(context.User), cancellationToken)
                    .ConfigureAwait(false);
                KustoGatewayRecordingResponse response = await executeAsync(store, request, cancellationToken)
                    .ConfigureAwait(false);
                return CreateResponse(response, KustoGatewayJsonContext.Default.KustoGatewayRecordingResponse);
            },
            KustoGatewayRoutes.MaximumRecordingRequestByteCount).ConfigureAwait(false);
    }

    private static T ParseEnum<T>(int value, string description)
        where T : struct, Enum
    {
        T parsed = (T)Enum.ToObject(typeof(T), value);
        return Enum.IsDefined(parsed)
            ? parsed
            : throw new InvalidDataException($"The recorded {description} is invalid.");
    }

    private static string RequireText(string? value, string description)
    {
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException($"{description} is required.")
            : value;
    }
}

#pragma warning restore SA1601, MA0048
