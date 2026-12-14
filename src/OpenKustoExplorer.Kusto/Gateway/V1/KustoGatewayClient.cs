using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Kusto.Language;
using static OpenKustoExplorer.Kusto.Gateway.V1.KustoGatewayContracts;

namespace OpenKustoExplorer.Kusto.Gateway.V1;

/// <summary>
/// Calls the same-origin version-one Kusto gateway from a portable client.
/// </summary>
public sealed partial class KustoGatewayClient :
    IKustoCatalogService,
    IKustoFederatedQueryService,
    IKustoGraphQueryService,
    IKustoQueryService,
    IKustoShardedQueryService,
    IDisposable
{
    private static readonly TimeSpan CancellationRequestTimeout = TimeSpan.FromSeconds(5);
    private readonly HttpClient httpClient;
    private readonly KustoFederatedQueryPlanner federatedQueryPlanner = new();
    private readonly SemaphoreSlim sessionGate = new(1, 1);
    private KustoGatewaySessionResponse? session;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoGatewayClient"/> class.
    /// </summary>
    /// <param name="httpClient">The same-origin HTTP client.</param>
    public KustoGatewayClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        this.httpClient = httpClient;
    }

    /// <summary>
    /// Starts one same-origin Agent stream using the existing authenticated session.
    /// </summary>
    /// <param name="payload">The bounded explicit application run request.</param>
    /// <param name="cancellationToken">Cancels the request and its active server operation.</param>
    /// <returns>The caller-owned streamed HTTP response.</returns>
    public Task<HttpResponseMessage> StartAgentRunAsync(byte[] payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return SendAgentActionAsync("api/v1/agent/run", payload, cancellationToken);
    }

    /// <summary>
    /// Responds once to a server-issued pending action; ownership is independently checked by the BFF.
    /// </summary>
    /// <param name="runId">The originating run.</param>
    /// <param name="actionId">The exact server-issued pending action.</param>
    /// <param name="approved">The user's independent decision.</param>
    /// <param name="cancellationToken">Cancels delivery.</param>
    /// <returns>A task that completes after the server accepts or rejects the response.</returns>
    public async Task RespondAgentApprovalAsync(Guid runId, Guid actionId, bool approved, CancellationToken cancellationToken = default)
    {
        byte[] payload = approved ? "{\"approved\":true}"u8.ToArray() : "{\"approved\":false}"u8.ToArray();
        using HttpResponseMessage response = await SendAgentActionAsync(
            $"api/v1/agent/{runId:D}/approval/{actionId:D}", payload, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns bounded untrusted local context for one server-issued fixed frontend action.</summary>
    /// <param name="runId">The originating run.</param>
    /// <param name="actionId">The exact server-issued action identifier.</param>
    /// <param name="value">The selected local-context projection, never credentials or execution authority.</param>
    /// <param name="cancellationToken">Cancels delivery.</param>
    /// <returns>A task that completes after the owner-bound response is checked.</returns>
    public async Task RespondAgentContextAsync(Guid runId, Guid actionId, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > 16_384)
        {
            throw new InvalidDataException("The local-context result exceeds its size limit.");
        }

        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            writer.WriteString("result", value);
            writer.WriteEndObject();
        }

        using HttpResponseMessage response = await SendAgentActionAsync(
            $"api/v1/agent/{runId:D}/context/{actionId:D}", bytes.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Invokes one fixed user-owned extension management action through the same-origin session.</summary>
    /// <param name="action">catalog, import, trust, inspect, enable, remove, or export; never a model-defined route.</param>
    /// <param name="payload">The explicit bounded management arguments.</param>
    /// <param name="cancellationToken">Cancels delivery and response reading.</param>
    /// <returns>The bounded explicit metadata/portable-definition response.</returns>
    public Task<string> ManageAgentExtensionsAsync(string action, byte[] payload, CancellationToken cancellationToken = default)
    {
        if (action is not ("catalog" or "import" or "trust" or "inspect" or "enable" or "remove" or "export"))
        {
            throw new ArgumentException("The extension management action is not supported.", nameof(action));
        }

        return ReadAgentActionAsync("api/v1/agent/extensions/" + action, payload, 8 * 1024 * 1024, 8 * 1024 * 1024, cancellationToken);
    }

    /// <summary>Invokes fixed owner-only retained-history actions, never an execution replay route.</summary>
    /// <param name="action">The exact catalog, load or delete action.</param>
    /// <param name="payload">The bounded explicit run identifier, never an owner or storage path.</param>
    /// <param name="cancellationToken">Cancels transport.</param>
    /// <returns>The bounded owner history/checkpoint response.</returns>
    public Task<string> ManageAgentHistoryAsync(string action, byte[] payload, CancellationToken cancellationToken = default)
    {
        if (action is not ("catalog" or "load" or "delete"))
        {
            throw new ArgumentException("The run-history action is not supported.", nameof(action));
        }

        return ReadAgentActionAsync("api/v1/agent/history/" + action, payload, 1024, 72 * 1024 * 1024, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<KustoQueryResult> ExecuteAsync(
        KustoQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = Guid.NewGuid();
        KustoGatewayQueryRequest gatewayRequest = KustoGatewayMapper.ToGatewayRequest(
            operationId,
            request);
        KustoGatewayQueryResponse response = await SendOperationAsync(
            KustoGatewayRoutes.Query,
            operationId,
            gatewayRequest,
            KustoGatewayJsonContext.Default.KustoGatewayQueryRequest,
            KustoGatewayJsonContext.Default.KustoGatewayQueryResponse,
            cancellationToken).ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainResult(response);
    }

    /// <inheritdoc />
    public bool IsFederatedQuery(string queryText, string localDatabaseName)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return federatedQueryPlanner.TryPlan(queryText, localDatabaseName, out _);
    }

    /// <inheritdoc />
    public async Task<KustoQueryResult> ExecuteAsync(
        string queryText,
        string localDatabaseName,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Guid operationId = Guid.NewGuid();
        KustoGatewayLocalQueryRequest gatewayRequest = KustoGatewayMapper.ToGatewayLocalQueryRequest(
            operationId,
            new KustoLocalQueryRequest(localDatabaseName, queryText));
        KustoGatewayQueryResponse response = await SendOperationAsync(
            KustoGatewayRoutes.FederatedQuery,
            operationId,
            gatewayRequest,
            KustoGatewayJsonContext.Default.KustoGatewayLocalQueryRequest,
            KustoGatewayJsonContext.Default.KustoGatewayQueryResponse,
            cancellationToken).ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainResult(response);
    }

    /// <inheritdoc />
    public async Task<KustoShardedQueryResult> ExecuteAsync(
        KustoShardedQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = Guid.NewGuid();
        KustoGatewayShardedQueryRequest gatewayRequest = KustoGatewayMapper.ToGatewayShardedQueryRequest(
            operationId,
            request);
        KustoGatewayQueryResponse response = await SendOperationAsync(
            KustoGatewayRoutes.ShardedQuery,
            operationId,
            gatewayRequest,
            KustoGatewayJsonContext.Default.KustoGatewayShardedQueryRequest,
            KustoGatewayJsonContext.Default.KustoGatewayQueryResponse,
            cancellationToken).ConfigureAwait(false);
        KustoQueryResult result = KustoGatewayMapper.ToDomainResult(response);
        int rowCount = result.Tables.Count == 0 ? 0 : result.Tables[0].Rows.Count;
        return new KustoShardedQueryResult(request.ShardCount, rowCount, result);
    }

    /// <summary>
    /// Creates one database in the authenticated user's Localhost workspace.
    /// </summary>
    /// <param name="databaseName">The case-sensitive database name.</param>
    /// <param name="cancellationToken">Cancels the gateway operation.</param>
    /// <returns>The updated durable Localhost catalog.</returns>
    public async Task<IReadOnlyList<KustoLocalDatabaseInfo>> CreateLocalDatabaseAsync(
        string databaseName,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Guid operationId = Guid.NewGuid();
        KustoGatewayLocalDatabaseRequest request = KustoGatewayMapper.ToGatewayLocalDatabaseRequest(
            operationId,
            databaseName);
        KustoGatewayLocalCatalogResponse response = await SendOperationAsync(
            KustoGatewayRoutes.LocalDatabase,
            operationId,
            request,
            KustoGatewayJsonContext.Default.KustoGatewayLocalDatabaseRequest,
            KustoGatewayJsonContext.Default.KustoGatewayLocalCatalogResponse,
            cancellationToken).ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainLocalCatalog(response);
    }

    /// <summary>
    /// Deletes one database in the authenticated user's Localhost workspace.
    /// </summary>
    /// <param name="databaseName">The case-sensitive database name.</param>
    /// <param name="cancellationToken">Cancels the gateway operation.</param>
    /// <returns>The updated durable Localhost catalog.</returns>
    public async Task<IReadOnlyList<KustoLocalDatabaseInfo>> DeleteLocalDatabaseAsync(
        string databaseName,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Guid operationId = Guid.NewGuid();
        KustoGatewayLocalDatabaseRequest request = KustoGatewayMapper.ToGatewayLocalDatabaseRequest(
            operationId,
            databaseName);
        KustoGatewayLocalCatalogResponse response = await SendOperationAsync(
            KustoGatewayRoutes.LocalDatabase,
            operationId,
            request,
            KustoGatewayJsonContext.Default.KustoGatewayLocalDatabaseRequest,
            KustoGatewayJsonContext.Default.KustoGatewayLocalCatalogResponse,
            cancellationToken,
            HttpMethod.Delete).ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainLocalCatalog(response);
    }

    /// <summary>
    /// Deletes one table in the authenticated user's Localhost workspace.
    /// </summary>
    /// <param name="databaseName">The case-sensitive database name.</param>
    /// <param name="tableName">The case-sensitive table name.</param>
    /// <param name="cancellationToken">Cancels the gateway operation.</param>
    /// <returns>The updated durable Localhost catalog.</returns>
    public async Task<IReadOnlyList<KustoLocalDatabaseInfo>> DeleteLocalTableAsync(
        string databaseName,
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Guid operationId = Guid.NewGuid();
        KustoGatewayLocalTableRequest request = KustoGatewayMapper.ToGatewayLocalTableRequest(
            operationId,
            databaseName,
            tableName);
        KustoGatewayLocalCatalogResponse response = await SendOperationAsync(
            KustoGatewayRoutes.LocalTable,
            operationId,
            request,
            KustoGatewayJsonContext.Default.KustoGatewayLocalTableRequest,
            KustoGatewayJsonContext.Default.KustoGatewayLocalCatalogResponse,
            cancellationToken,
            HttpMethod.Delete).ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainLocalCatalog(response);
    }

    /// <summary>
    /// Executes one query in the authenticated user's Localhost workspace.
    /// </summary>
    /// <param name="request">The local database and KQL query.</param>
    /// <param name="cancellationToken">Cancels the gateway operation.</param>
    /// <returns>The materialized query result.</returns>
    public async Task<KustoQueryResult> ExecuteLocalAsync(
        KustoLocalQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Guid operationId = Guid.NewGuid();
        KustoGatewayLocalQueryRequest gatewayRequest = KustoGatewayMapper.ToGatewayLocalQueryRequest(
            operationId,
            request);
        KustoGatewayQueryResponse response = await SendOperationAsync(
            KustoGatewayRoutes.LocalQuery,
            operationId,
            gatewayRequest,
            KustoGatewayJsonContext.Default.KustoGatewayLocalQueryRequest,
            KustoGatewayJsonContext.Default.KustoGatewayQueryResponse,
            cancellationToken).ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainResult(response);
    }

    /// <summary>
    /// Gets the authenticated user's durable Localhost catalog.
    /// </summary>
    /// <param name="cancellationToken">Cancels the gateway request.</param>
    /// <returns>The durable Localhost databases.</returns>
    public async Task<IReadOnlyList<KustoLocalDatabaseInfo>> GetLocalDatabasesAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        KustoGatewayLocalCatalogResponse response = await GetAsync(
            KustoGatewayRoutes.LocalCatalog,
            KustoGatewayJsonContext.Default.KustoGatewayLocalCatalogResponse,
            cancellationToken).ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainLocalCatalog(response);
    }

    /// <summary>
    /// Streams one data source directly into the authenticated user's Localhost workspace.
    /// </summary>
    /// <param name="source">The readable source stream.</param>
    /// <param name="request">The destination and format options.</param>
    /// <param name="cancellationToken">Cancels upload and import.</param>
    /// <returns>The imported durable table metadata.</returns>
    public async Task<KustoLocalTableInfo> ImportLocalAsync(
        Stream source,
        KustoLocalImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = Guid.NewGuid();
        string route = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{KustoGatewayRoutes.LocalImport}?operationId={operationId:D}&databaseName={Uri.EscapeDataString(request.DatabaseName)}&tableName={Uri.EscapeDataString(request.TableName)}&format={request.Format}");
        KustoGatewayLocalImportResponse response = await SendStreamOperationAsync(
            route,
            operationId,
            source,
            KustoGatewayJsonContext.Default.KustoGatewayLocalImportResponse,
            cancellationToken).ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainLocalImportResponse(response);
    }

    /// <summary>
    /// Gets the Azure OpenAI model configured by the authenticated Web host.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the request.</param>
    /// <returns>The configured model collection.</returns>
    public async Task<KustoGatewayCopilotModelsResponse> GetCopilotModelsAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        KustoGatewayCopilotModelsResponse response = await GetAsync(
            KustoGatewayRoutes.CopilotModels,
            KustoGatewayJsonContext.Default.KustoGatewayCopilotModelsResponse,
            cancellationToken).ConfigureAwait(false);
        EnsureVersion(response.Version);
        return response;
    }

    /// <summary>
    /// Sends one stateless Copilot turn with bounded browser-local history.
    /// </summary>
    /// <param name="context">The current workbench context.</param>
    /// <param name="request">The current natural-language request.</param>
    /// <param name="modelId">The selected server model.</param>
    /// <param name="sharedDataText">The complete consented local snapshot.</param>
    /// <param name="history">Prior browser-local turns.</param>
    /// <param name="cancellationToken">A token that cancels the request.</param>
    /// <returns>The assistant reply.</returns>
    public async Task<KustoCopilotReply> SendCopilotAsync(
        KustoCopilotContext context,
        string request,
        string modelId,
        string sharedDataText,
        IReadOnlyList<KustoGatewayCopilotTurn> history,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Guid operationId = Guid.NewGuid();
        KustoGatewayCopilotRequest gatewayRequest = KustoGatewayMapper.ToGatewayCopilotRequest(
            operationId,
            context,
            request,
            modelId,
            sharedDataText,
            history);
        KustoGatewayCopilotResponse response = await SendOperationAsync(
            KustoGatewayRoutes.Copilot,
            operationId,
            gatewayRequest,
            KustoGatewayJsonContext.Default.KustoGatewayCopilotRequest,
            KustoGatewayJsonContext.Default.KustoGatewayCopilotResponse,
            cancellationToken).ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainCopilotReply(response);
    }

    /// <inheritdoc />
    public async Task<KustoGraphExportSummary> ExecuteGraphAsync(
        KustoQueryRequest request,
        KustoGraphQueryPlan plan,
        IKustoGraphExportSink sink,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(sink);

        if (!string.Equals(request.QueryText.Trim(), plan.Selection.Text, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "The graph export plan does not describe the requested query.",
                nameof(plan));
        }

        Guid operationId = Guid.NewGuid();
        KustoGatewayQueryRequest gatewayRequest = KustoGatewayMapper.ToGatewayRequest(
            operationId,
            request);
        return await SendGraphOperationAsync(
            operationId,
            gatewayRequest,
            sink,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<KustoDatabaseInfo>> GetDatabasesAsync(
        Uri clusterUri,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Guid operationId = Guid.NewGuid();
        KustoGatewayDatabasesRequest request = KustoGatewayMapper.ToGatewayDatabasesRequest(
            operationId,
            clusterUri);
        KustoGatewayDatabasesResponse response = await SendOperationAsync(
            KustoGatewayRoutes.Databases,
            operationId,
            request,
            KustoGatewayJsonContext.Default.KustoGatewayDatabasesRequest,
            KustoGatewayJsonContext.Default.KustoGatewayDatabasesResponse,
            cancellationToken).ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainDatabases(response);
    }

    /// <inheritdoc />
    public async Task<KustoDatabaseSchema> GetDatabaseSchemaAsync(
        Uri clusterUri,
        string databaseName,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Guid operationId = Guid.NewGuid();
        KustoGatewaySchemaRequest request = KustoGatewayMapper.ToGatewaySchemaRequest(
            operationId,
            clusterUri,
            databaseName);
        KustoGatewaySchemaResponse response = await SendOperationAsync(
            KustoGatewayRoutes.Schema,
            operationId,
            request,
            KustoGatewayJsonContext.Default.KustoGatewaySchemaRequest,
            KustoGatewayJsonContext.Default.KustoGatewaySchemaResponse,
            cancellationToken).ConfigureAwait(false);
        return KustoGatewayMapper.ToDomainSchema(response);
    }

    /// <summary>
    /// Gets the current authenticated gateway session and antiforgery token.
    /// </summary>
    /// <param name="cancellationToken">A token that cancels the request.</param>
    /// <returns>The authenticated gateway session.</returns>
    public async Task<KustoGatewaySessionResponse> GetSessionAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (session is not null)
        {
            return session;
        }

        await sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            session ??= await GetAsync(
                KustoGatewayRoutes.Session,
                KustoGatewayJsonContext.Default.KustoGatewaySessionResponse,
                cancellationToken).ConfigureAwait(false);
            EnsureVersion(session.Version);
            if (string.IsNullOrWhiteSpace(session.AntiforgeryToken))
            {
                throw new InvalidDataException("The gateway returned no antiforgery token.");
            }

            if (string.IsNullOrWhiteSpace(session.StoragePartition))
            {
                throw new InvalidDataException("The gateway returned no browser-storage partition.");
            }

            return session;
        }
        finally
        {
            sessionGate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        sessionGate.Dispose();
        disposed = true;
    }

    private static ByteArrayContent CreateJsonContent<T>(
        T value,
        JsonTypeInfo<T> typeInfo,
        int maximumRequestByteCount = KustoGatewayRoutes.MaximumRequestByteCount)
    {
        byte[] contentBytes = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        if (contentBytes.Length > maximumRequestByteCount)
        {
            throw new InvalidOperationException("The gateway request exceeds the configured size limit.");
        }

        ByteArrayContent content = new(contentBytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
        {
            CharSet = "utf-8",
        };
        return content;
    }

    private static void EnsureVersion(int version)
    {
        if (version != KustoGatewayRoutes.Version)
        {
            throw new InvalidDataException($"Gateway protocol version {version} is not supported.");
        }
    }

    private static async Task<byte[]> ReadBoundedContentAsync(
        HttpContent content,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > KustoGatewayRoutes.MaximumResponseByteCount)
        {
            throw new InvalidDataException("The gateway response exceeds the configured size limit.");
        }

        await using Stream contentStream = await content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using MemoryStream buffer = new();
        byte[] readBuffer = new byte[81920];
        int bytesRead;
        while ((bytesRead = await contentStream
            .ReadAsync(readBuffer.AsMemory(), cancellationToken)
            .ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + bytesRead > KustoGatewayRoutes.MaximumResponseByteCount)
            {
                throw new InvalidDataException("The gateway response exceeds the configured size limit.");
            }

            await buffer.WriteAsync(
                readBuffer.AsMemory(0, bytesRead),
                cancellationToken).ConfigureAwait(false);
        }

        return buffer.ToArray();
    }

    private static async Task<T> ReadResponseAsync<T>(
        HttpResponseMessage response,
        JsonTypeInfo<T> responseTypeInfo,
        CancellationToken cancellationToken)
        where T : class
    {
        byte[] responseBytes = await ReadBoundedContentAsync(response.Content, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string message = GetErrorMessage(response, responseBytes);
            throw new HttpRequestException(message, null, response.StatusCode);
        }

        return JsonSerializer.Deserialize(responseBytes, responseTypeInfo)
            ?? throw new InvalidDataException("The Kusto gateway returned an empty JSON response.");
    }

    private static string GetErrorMessage(HttpResponseMessage response, byte[] responseBytes)
    {
        string fallbackMessage = $"The Kusto gateway returned {(int)response.StatusCode} {response.ReasonPhrase}.";
        try
        {
            KustoGatewayErrorResponse? error = JsonSerializer.Deserialize(
                responseBytes,
                KustoGatewayJsonContext.Default.KustoGatewayErrorResponse);
            return string.IsNullOrWhiteSpace(error?.Message) ? fallbackMessage : error.Message;
        }
        catch (JsonException)
        {
            return fallbackMessage;
        }
    }

    private static async Task<KustoGraphExportSummary> ReadGraphResponseAsync(
        HttpResponseMessage response,
        IKustoGraphExportSink sink,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            byte[] responseBytes = await ReadBoundedContentAsync(response.Content, cancellationToken)
                .ConfigureAwait(false);
            string message = GetErrorMessage(response, responseBytes);
            throw new HttpRequestException(message, null, response.StatusCode);
        }

        await using Stream contentStream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        KustoGraphExportSummary? summary = null;
        await foreach (KustoGatewayGraphFrame? frame in JsonSerializer.DeserializeAsyncEnumerable(
            contentStream,
            KustoGatewayJsonContext.Default.KustoGatewayGraphFrame,
            cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            if (frame is null)
            {
                throw new InvalidDataException("The Kusto gateway returned a null graph frame.");
            }

            EnsureVersion(frame.Version);
            if (summary is not null)
            {
                throw new InvalidDataException("The Kusto gateway returned data after the graph summary.");
            }

            switch (frame.FrameKind)
            {
                case KustoGatewayGraphFrameKind.Batch:
                    KustoGraphExportBatch batch = KustoGatewayMapper.ToDomainGraphBatch(frame);
                    await sink.WriteBatchAsync(batch, cancellationToken).ConfigureAwait(false);
                    break;
                case KustoGatewayGraphFrameKind.Summary:
                    summary = KustoGatewayMapper.ToDomainGraphSummary(frame);
                    break;
                case KustoGatewayGraphFrameKind.Error:
                    throw new HttpRequestException(
                        string.IsNullOrWhiteSpace(frame.ErrorMessage)
                            ? "The Kusto gateway graph export failed."
                            : frame.ErrorMessage);
                default:
                    throw new InvalidDataException("The Kusto gateway returned an unknown graph frame kind.");
            }
        }

        return summary
            ?? throw new InvalidDataException("The Kusto gateway returned no graph export summary.");
    }

    private async Task<string> ReadAgentActionAsync(string route, byte[] payload, int requestLimit, int responseLimit, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendAgentActionAsync(route, payload, requestLimit, cancellationToken).ConfigureAwait(false);
        using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream bytes = new();
        byte[] buffer = new byte[16_384];
        int read;
        while ((read = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (bytes.Length + read > responseLimit)
            {
                throw new InvalidDataException("The owner Agent action response exceeds its limit.");
            }

            await bytes.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
    }

    private Task<HttpResponseMessage> SendAgentActionAsync(string route, byte[] payload, CancellationToken cancellationToken)
        => SendAgentActionAsync(route, payload, 1024 * 1024, cancellationToken);

    private async Task<HttpResponseMessage> SendAgentActionAsync(string route, byte[] payload, int maximumBytes, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (payload.Length > maximumBytes)
        {
            throw new InvalidDataException("The agent request exceeds its payload limit.");
        }

        KustoGatewaySessionResponse current = await GetSessionAsync(cancellationToken).ConfigureAwait(false);
        using HttpRequestMessage request = new(HttpMethod.Post, route) { Content = new ByteArrayContent(payload) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add(KustoGatewayRoutes.AntiforgeryHeaderName, current.AntiforgeryToken);
        HttpResponseMessage response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            throw new HttpRequestException("The authenticated Agent action was rejected by the Web host.");
        }

        return response;
    }

    private async Task<T> GetAsync<T>(
        string route,
        JsonTypeInfo<T> responseTypeInfo,
        CancellationToken cancellationToken)
        where T : class
    {
        using HttpRequestMessage request = new(HttpMethod.Get, route);
        using HttpResponseMessage response = await httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        return await ReadResponseAsync(response, responseTypeInfo, cancellationToken).ConfigureAwait(false);
    }

    private async Task<KustoGraphExportSummary> SendGraphOperationAsync(
        Guid operationId,
        KustoGatewayQueryRequest value,
        IKustoGraphExportSink sink,
        CancellationToken cancellationToken)
    {
        KustoGatewaySessionResponse currentSession = await GetSessionAsync(cancellationToken)
            .ConfigureAwait(false);
        using HttpRequestMessage request = new(HttpMethod.Post, KustoGatewayRoutes.Graph)
        {
            Content = CreateJsonContent(
                value,
                KustoGatewayJsonContext.Default.KustoGatewayQueryRequest),
        };
        request.Headers.Add(KustoGatewayRoutes.AntiforgeryHeaderName, currentSession.AntiforgeryToken);

        try
        {
            using HttpResponseMessage response = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            return await ReadGraphResponseAsync(response, sink, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await TryCancelOperationAsync(operationId, currentSession.AntiforgeryToken).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<TResponse> SendOperationAsync<TRequest, TResponse>(
        string route,
        Guid operationId,
        TRequest value,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken,
        HttpMethod? method = null,
        int maximumRequestByteCount = KustoGatewayRoutes.MaximumRequestByteCount)
        where TResponse : class
    {
        KustoGatewaySessionResponse currentSession = await GetSessionAsync(cancellationToken)
            .ConfigureAwait(false);
        using HttpRequestMessage request = new(method ?? HttpMethod.Post, route)
        {
            Content = CreateJsonContent(value, requestTypeInfo, maximumRequestByteCount),
        };
        request.Headers.Add(KustoGatewayRoutes.AntiforgeryHeaderName, currentSession.AntiforgeryToken);

        try
        {
            using HttpResponseMessage response = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            return await ReadResponseAsync(response, responseTypeInfo, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await TryCancelOperationAsync(operationId, currentSession.AntiforgeryToken).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<TResponse> SendStreamOperationAsync<TResponse>(
        string route,
        Guid operationId,
        Stream source,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken)
        where TResponse : class
    {
        KustoGatewaySessionResponse currentSession = await GetSessionAsync(cancellationToken)
            .ConfigureAwait(false);
        using HttpRequestMessage request = new(HttpMethod.Post, route)
        {
            Content = new StreamContent(source),
        };
        request.Headers.Add(KustoGatewayRoutes.AntiforgeryHeaderName, currentSession.AntiforgeryToken);
        try
        {
            using HttpResponseMessage response = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            return await ReadResponseAsync(response, responseTypeInfo, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await TryCancelOperationAsync(operationId, currentSession.AntiforgeryToken).ConfigureAwait(false);
            throw;
        }
    }

    private async Task TryCancelOperationAsync(Guid operationId, string antiforgeryToken)
    {
        using CancellationTokenSource timeout = new(CancellationRequestTimeout);
        using HttpRequestMessage request = new(
            HttpMethod.Delete,
            $"{KustoGatewayRoutes.Operations}/{operationId:D}");
        request.Headers.Add(KustoGatewayRoutes.AntiforgeryHeaderName, antiforgeryToken);

        try
        {
            using HttpResponseMessage response = await httpClient
                .SendAsync(request, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
    }
}
