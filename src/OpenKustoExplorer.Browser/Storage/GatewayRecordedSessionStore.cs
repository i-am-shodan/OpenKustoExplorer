using OpenKustoExplorer.Application.Sessions;
using OpenKustoExplorer.Kusto.Gateway.V1;
using OpenKustoExplorer.Portable.Sessions;

namespace OpenKustoExplorer.Browser.Storage;

/// <summary>
/// Adapts direct owner-scoped recording gateway operations to the application store contract.
/// </summary>
internal sealed class GatewayRecordedSessionStore : IKustoRecordedSessionArchiveStore
{
    private readonly KustoGatewayClient gatewayClient;
    private readonly BrowserLocalhostWorkspaceService localhostWorkspace;

    /// <summary>
    /// Initializes a new instance of the <see cref="GatewayRecordedSessionStore"/> class.
    /// </summary>
    /// <param name="gatewayClient">The authenticated same-origin gateway client.</param>
    /// <param name="localhostWorkspace">The preloaded Localhost catalog adapter.</param>
    internal GatewayRecordedSessionStore(
        KustoGatewayClient gatewayClient,
        BrowserLocalhostWorkspaceService localhostWorkspace)
    {
        ArgumentNullException.ThrowIfNull(gatewayClient);
        ArgumentNullException.ThrowIfNull(localhostWorkspace);
        this.gatewayClient = gatewayClient;
        this.localhostWorkspace = localhostWorkspace;
    }

    /// <inheritdoc />
    public async Task<KustoRecordingPeriod> CreateSessionAsync(
        string name,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken = default)
    {
        KustoRecordingPeriod period = await gatewayClient
            .CreateRecordedSessionAsync(name, startedAtUtc, cancellationToken)
            .ConfigureAwait(false);
        await RefreshCatalogAsync(cancellationToken).ConfigureAwait(false);
        return period;
    }

    /// <inheritdoc />
    public Task<KustoRecordingPeriod> AppendSessionAsync(
        Guid sessionId,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken = default)
        => gatewayClient.AppendRecordedSessionAsync(sessionId, startedAtUtc, cancellationToken);

    /// <inheritdoc />
    public Task StopRecordingAsync(
        Guid periodId,
        DateTimeOffset stoppedAtUtc,
        CancellationToken cancellationToken = default)
        => gatewayClient.StopRecordedSessionAsync(periodId, stoppedAtUtc, cancellationToken);

    /// <inheritdoc />
    public Task PauseRecordingAsync(
        Guid periodId,
        DateTimeOffset pausedAtUtc,
        IReadOnlyCollection<Guid> discardedExecutionIds,
        CancellationToken cancellationToken = default)
        => gatewayClient.PauseRecordedSessionAsync(
            periodId,
            pausedAtUtc,
            discardedExecutionIds,
            cancellationToken);

    /// <inheritdoc />
    public Task<Guid> BeginExecutionAsync(
        KustoRecordedExecutionStart execution,
        CancellationToken cancellationToken = default)
        => gatewayClient.BeginRecordedExecutionAsync(execution, cancellationToken);

    /// <inheritdoc />
    public async Task CompleteExecutionAsync(
        Guid executionId,
        KustoRecordedExecutionCompletion completion,
        CancellationToken cancellationToken = default)
    {
        await gatewayClient.CompleteRecordedExecutionAsync(executionId, completion, cancellationToken)
            .ConfigureAwait(false);
        await RefreshCatalogAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<KustoRecordedMark> AddMarkAsync(
        Guid sessionId,
        KustoRecordedMarkKind kind,
        KustoRecordedValueCoordinate coordinate,
        DateTimeOffset createdAtUtc,
        CancellationToken cancellationToken = default)
        => gatewayClient.AddRecordedMarkAsync(
            sessionId,
            kind,
            coordinate,
            createdAtUtc,
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KustoRecordedMark>> AddMarksAsync(
        Guid sessionId,
        KustoRecordedMarkKind kind,
        IReadOnlyList<KustoRecordedValueCoordinate> coordinates,
        DateTimeOffset createdAtUtc,
        CancellationToken cancellationToken = default)
        => gatewayClient.AddRecordedMarksAsync(
            sessionId,
            kind,
            coordinates,
            createdAtUtc,
            cancellationToken);

    /// <inheritdoc />
    public Task RemoveMarkAsync(Guid markId, CancellationToken cancellationToken = default)
        => gatewayClient.RemoveRecordedMarkAsync(markId, cancellationToken);

    /// <inheritdoc />
    public Task SetEndpointAsync(
        Guid sessionId,
        KustoChainEndpointRole role,
        KustoRecordedValueCoordinate coordinate,
        CancellationToken cancellationToken = default)
        => gatewayClient.SetRecordedEndpointAsync(sessionId, role, coordinate, cancellationToken);

    /// <inheritdoc />
    public Task ClearEndpointAsync(
        Guid sessionId,
        KustoChainEndpointRole role,
        CancellationToken cancellationToken = default)
        => gatewayClient.ClearRecordedEndpointAsync(sessionId, role, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KustoRecordedSessionSummary>> GetSessionsAsync(
        CancellationToken cancellationToken = default)
        => gatewayClient.GetRecordedSessionsAsync(cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KustoRecordedInterest>> GetInterestsAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
        => gatewayClient.GetRecordedInterestsAsync(sessionId, cancellationToken);

    /// <inheritdoc />
    public async Task<KustoRecordedSession?> GetSessionAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        string? sessionJson = await gatewayClient
            .GetRecordedSessionJsonAsync(sessionId, cancellationToken)
            .ConfigureAwait(false);
        return sessionJson is null ? null : KustoRecordedSessionPayloadJson.Deserialize(sessionJson);
    }

    /// <inheritdoc />
    public Task RenameExecutionAsync(
        Guid executionId,
        string displayName,
        CancellationToken cancellationToken = default)
        => gatewayClient.RenameRecordedExecutionAsync(executionId, displayName, cancellationToken);

    /// <inheritdoc />
    public async Task DeleteExecutionAsync(
        Guid executionId,
        CancellationToken cancellationToken = default)
    {
        await gatewayClient.DeleteRecordedExecutionAsync(executionId, cancellationToken).ConfigureAwait(false);
        await RefreshCatalogAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteSessionAsync(
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        await gatewayClient.DeleteRecordedSessionAsync(sessionId, cancellationToken).ConfigureAwait(false);
        await RefreshCatalogAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<KustoRecordedSessionSummary> ImportSessionCopyAsync(
        KustoRecordedSession source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        KustoRecordedSessionSummary summary = await gatewayClient
            .ImportRecordedSessionCopyAsync(
                KustoRecordedSessionPayloadJson.Serialize(source),
                cancellationToken)
            .ConfigureAwait(false);
        await RefreshCatalogAsync(cancellationToken).ConfigureAwait(false);
        return summary;
    }

    private Task RefreshCatalogAsync(CancellationToken cancellationToken)
        => localhostWorkspace.RefreshAsync(cancellationToken);
}
