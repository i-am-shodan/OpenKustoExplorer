using OpenKustoExplorer.Application.Sessions;
using static OpenKustoExplorer.Kusto.Gateway.V1.KustoGatewayContracts;

namespace OpenKustoExplorer.Kusto.Gateway.V1;

#pragma warning disable CS1591, MA0048, SA1600, SA1601

public sealed partial class KustoGatewayClient
{
    public async Task<IReadOnlyList<KustoRecordedSessionSummary>> GetRecordedSessionsAsync(
        CancellationToken cancellationToken = default)
    {
        KustoGatewayRecordingResponse response = await SendRecordingOperationAsync(
            KustoGatewayRoutes.RecordingCatalog,
            CreateRecordingRequest(KustoGatewayRecordingOperationKind.GetSessions),
            cancellationToken).ConfigureAwait(false);
        KustoGatewayRecordedSessionSummary[] sessions = response.Sessions
            ?? throw new InvalidDataException("The gateway returned no recorded-session catalog.");
        return sessions.Select(KustoGatewayMapper.ToDomainRecordedSessionSummary).ToArray();
    }

    public async Task<string?> GetRecordedSessionJsonAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
        KustoGatewayRecordingRequest request = CreateRecordingRequest(
            KustoGatewayRecordingOperationKind.GetSession,
            sessionId: sessionId);
        KustoGatewayRecordingResponse response = await SendRecordingOperationAsync(
            KustoGatewayRoutes.RecordingSession,
            request,
            cancellationToken).ConfigureAwait(false);
        return response.SessionJson;
    }

    public async Task<IReadOnlyList<KustoRecordedInterest>> GetRecordedInterestsAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
        KustoGatewayRecordingRequest request = CreateRecordingRequest(
            KustoGatewayRecordingOperationKind.GetInterests,
            sessionId: sessionId);
        KustoGatewayRecordingResponse response = await SendRecordingOperationAsync(
            KustoGatewayRoutes.RecordingInterests,
            request,
            cancellationToken).ConfigureAwait(false);
        KustoGatewayRecordedInterest[] interests = response.Interests
            ?? throw new InvalidDataException("The gateway returned no recorded-interest collection.");
        return interests.Select(KustoGatewayMapper.ToDomainRecordedInterest).ToArray();
    }

    public async Task<KustoRecordingPeriod> CreateRecordedSessionAsync(
        string name,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        KustoGatewayRecordingRequest request = CreateRecordingRequest(
            KustoGatewayRecordingOperationKind.CreateSession,
            name: name,
            timestampUtc: startedAtUtc);
        KustoGatewayRecordingResponse response = await SendRecordingMutationAsync(request, cancellationToken)
            .ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainRecordingPeriod(
            response.Period ?? throw new InvalidDataException("The gateway returned no recording period."));
    }

    public async Task<KustoRecordingPeriod> AppendRecordedSessionAsync(
        Guid sessionId,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
        KustoGatewayRecordingRequest request = CreateRecordingRequest(
            KustoGatewayRecordingOperationKind.AppendSession,
            sessionId: sessionId,
            timestampUtc: startedAtUtc);
        KustoGatewayRecordingResponse response = await SendRecordingMutationAsync(request, cancellationToken)
            .ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainRecordingPeriod(
            response.Period ?? throw new InvalidDataException("The gateway returned no recording period."));
    }

    public Task StopRecordedSessionAsync(
        Guid periodId,
        DateTimeOffset stoppedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(periodId, Guid.Empty);
        return SendRecordingMutationWithoutResultAsync(
            CreateRecordingRequest(
                KustoGatewayRecordingOperationKind.StopRecording,
                periodId: periodId,
                timestampUtc: stoppedAtUtc),
            cancellationToken);
    }

    public Task PauseRecordedSessionAsync(
        Guid periodId,
        DateTimeOffset pausedAtUtc,
        IReadOnlyCollection<Guid> discardedExecutionIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(periodId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(discardedExecutionIds);
        KustoGatewayRecordingRequest request = CreateRecordingRequest(
            KustoGatewayRecordingOperationKind.PauseRecording,
            periodId: periodId,
            timestampUtc: pausedAtUtc,
            discardedExecutionIds: discardedExecutionIds.ToArray());
        return SendRecordingMutationWithoutResultAsync(request, cancellationToken);
    }

    public async Task<Guid> BeginRecordedExecutionAsync(
        KustoRecordedExecutionStart execution,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(execution);
        KustoGatewayRecordingRequest request = CreateRecordingRequest(
            KustoGatewayRecordingOperationKind.BeginExecution,
            executionStart: KustoGatewayMapper.ToGatewayRecordedExecutionStart(execution));
        KustoGatewayRecordingResponse response = await SendRecordingMutationAsync(request, cancellationToken)
            .ConfigureAwait(false);
        return response.ValueId != Guid.Empty
            ? response.ValueId
            : throw new InvalidDataException("The gateway returned no recorded execution identifier.");
    }

    public Task CompleteRecordedExecutionAsync(
        Guid executionId,
        KustoRecordedExecutionCompletion completion,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(executionId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(completion);
        KustoGatewayRecordingRequest request = CreateRecordingRequest(
            KustoGatewayRecordingOperationKind.CompleteExecution,
            executionId: executionId,
            executionCompletion: KustoGatewayMapper.ToGatewayRecordedExecutionCompletion(completion));
        return SendRecordingMutationWithoutResultAsync(request, cancellationToken);
    }

    public Task RenameRecordedExecutionAsync(
        Guid executionId,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(executionId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        return SendRecordingMutationWithoutResultAsync(
            CreateRecordingRequest(
                KustoGatewayRecordingOperationKind.RenameExecution,
                executionId: executionId,
                name: displayName),
            cancellationToken);
    }

    public Task DeleteRecordedExecutionAsync(
        Guid executionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(executionId, Guid.Empty);
        return SendRecordingMutationWithoutResultAsync(
            CreateRecordingRequest(
                KustoGatewayRecordingOperationKind.DeleteExecution,
                executionId: executionId),
            cancellationToken);
    }

    public async Task<KustoRecordedMark> AddRecordedMarkAsync(
        Guid sessionId,
        KustoRecordedMarkKind kind,
        KustoRecordedValueCoordinate coordinate,
        DateTimeOffset createdAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(coordinate);
        KustoGatewayRecordingRequest request = CreateRecordingRequest(
            KustoGatewayRecordingOperationKind.AddMark,
            sessionId: sessionId,
            timestampUtc: createdAtUtc,
            kindValue: (int)kind,
            coordinate: KustoGatewayMapper.ToGatewayRecordedValueCoordinate(coordinate));
        KustoGatewayRecordingResponse response = await SendRecordingMutationAsync(request, cancellationToken)
            .ConfigureAwait(false);
        KustoGatewayRecordedMark mark = AssertSingle(response.Marks, "recorded mark");
        return KustoGatewayMapper.ToDomainRecordedMark(mark);
    }

    public async Task<IReadOnlyList<KustoRecordedMark>> AddRecordedMarksAsync(
        Guid sessionId,
        KustoRecordedMarkKind kind,
        IReadOnlyList<KustoRecordedValueCoordinate> coordinates,
        DateTimeOffset createdAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(coordinates);
        KustoGatewayRecordingRequest request = CreateRecordingRequest(
            KustoGatewayRecordingOperationKind.AddMarks,
            sessionId: sessionId,
            timestampUtc: createdAtUtc,
            kindValue: (int)kind,
            coordinates: coordinates.Select(KustoGatewayMapper.ToGatewayRecordedValueCoordinate).ToArray());
        KustoGatewayRecordingResponse response = await SendRecordingMutationAsync(request, cancellationToken)
            .ConfigureAwait(false);
        KustoGatewayRecordedMark[] marks = response.Marks
            ?? throw new InvalidDataException("The gateway returned no recorded-mark collection.");
        return marks.Select(KustoGatewayMapper.ToDomainRecordedMark).ToArray();
    }

    public Task RemoveRecordedMarkAsync(Guid markId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(markId, Guid.Empty);
        return SendRecordingMutationWithoutResultAsync(
            CreateRecordingRequest(KustoGatewayRecordingOperationKind.RemoveMark, markId: markId),
            cancellationToken);
    }

    public Task SetRecordedEndpointAsync(
        Guid sessionId,
        KustoChainEndpointRole role,
        KustoRecordedValueCoordinate coordinate,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(coordinate);
        KustoGatewayRecordingRequest request = CreateRecordingRequest(
            KustoGatewayRecordingOperationKind.SetEndpoint,
            sessionId: sessionId,
            kindValue: (int)role,
            coordinate: KustoGatewayMapper.ToGatewayRecordedValueCoordinate(coordinate));
        return SendRecordingMutationWithoutResultAsync(request, cancellationToken);
    }

    public Task ClearRecordedEndpointAsync(
        Guid sessionId,
        KustoChainEndpointRole role,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
        return SendRecordingMutationWithoutResultAsync(
            CreateRecordingRequest(
                KustoGatewayRecordingOperationKind.ClearEndpoint,
                sessionId: sessionId,
                kindValue: (int)role),
            cancellationToken);
    }

    public Task DeleteRecordedSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
        return SendRecordingMutationWithoutResultAsync(
            CreateRecordingRequest(KustoGatewayRecordingOperationKind.DeleteSession, sessionId: sessionId),
            cancellationToken);
    }

    public async Task<KustoRecordedSessionSummary> ImportRecordedSessionCopyAsync(
        string sessionJson,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionJson);
        KustoGatewayRecordingRequest request = CreateRecordingRequest(
            KustoGatewayRecordingOperationKind.ImportSessionCopy,
            sessionJson: sessionJson);
        KustoGatewayRecordingResponse response = await SendRecordingMutationAsync(request, cancellationToken)
            .ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainRecordedSessionSummary(
            response.Summary ?? throw new InvalidDataException("The gateway returned no imported session summary."));
    }

    private static T AssertSingle<T>(T[]? values, string description)
    {
        return values is { Length: 1 }
            ? values[0]
            : throw new InvalidDataException($"The gateway returned an invalid {description} response.");
    }

    private KustoGatewayRecordingRequest CreateRecordingRequest(
        KustoGatewayRecordingOperationKind operationKind,
        Guid sessionId = default,
        Guid periodId = default,
        Guid executionId = default,
        Guid markId = default,
        string? name = null,
        string? sessionJson = null,
        DateTimeOffset timestampUtc = default,
        int kindValue = default,
        Guid[]? discardedExecutionIds = null,
        KustoGatewayRecordedExecutionStart? executionStart = null,
        KustoGatewayRecordedExecutionCompletion? executionCompletion = null,
        KustoGatewayRecordedValueCoordinate? coordinate = null,
        KustoGatewayRecordedValueCoordinate[]? coordinates = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return new KustoGatewayRecordingRequest
        {
            Coordinate = coordinate,
            Coordinates = coordinates ?? [],
            DiscardedExecutionIds = discardedExecutionIds ?? [],
            ExecutionCompletion = executionCompletion,
            ExecutionId = executionId,
            ExecutionStart = executionStart,
            KindValue = kindValue,
            MarkId = markId,
            Name = name,
            OperationId = Guid.NewGuid(),
            OperationKind = operationKind,
            PeriodId = periodId,
            SessionId = sessionId,
            SessionJson = sessionJson,
            TimestampUtc = timestampUtc,
            Version = KustoGatewayRoutes.Version,
        };
    }

    private Task<KustoGatewayRecordingResponse> SendRecordingMutationAsync(
        KustoGatewayRecordingRequest request,
        CancellationToken cancellationToken)
        => SendRecordingOperationAsync(KustoGatewayRoutes.RecordingMutations, request, cancellationToken);

    private async Task SendRecordingMutationWithoutResultAsync(
        KustoGatewayRecordingRequest request,
        CancellationToken cancellationToken)
    {
        _ = await SendRecordingMutationAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<KustoGatewayRecordingResponse> SendRecordingOperationAsync(
        string route,
        KustoGatewayRecordingRequest request,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        KustoGatewayRecordingResponse response = await SendOperationAsync(
            route,
            request.OperationId,
            request,
            KustoGatewayJsonContext.Default.KustoGatewayRecordingRequest,
            KustoGatewayJsonContext.Default.KustoGatewayRecordingResponse,
            cancellationToken,
            maximumRequestByteCount: KustoGatewayRoutes.MaximumRecordingRequestByteCount)
            .ConfigureAwait(false);
        KustoGatewayMapper.ValidateRecordingResponse(response);
        return response;
    }
}

#pragma warning restore SA1601, SA1600, MA0048, CS1591
