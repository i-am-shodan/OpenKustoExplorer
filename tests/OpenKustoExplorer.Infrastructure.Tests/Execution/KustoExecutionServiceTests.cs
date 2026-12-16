using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Kusto.Execution;
using OpenKustoExplorer.Kusto.Language;

namespace OpenKustoExplorer.Infrastructure.Tests.Execution;

/// <summary>
/// Verifies the host-neutral Kusto REST execution contract.
/// </summary>
public sealed class KustoExecutionServiceTests
{
    /// <summary>
    /// Verifies oversized tabular responses are rejected before their bodies are buffered.
    /// </summary>
    /// <returns>A task that completes after the response is rejected.</returns>
    [Fact]
    public async Task ExecuteAsyncRejectsOversizedResponse()
    {
        using CapturingHandler handler = new("{}")
        {
            ResponseContentLength = KustoExecutionService.MaximumRestResponseByteCount + 1L,
        };
        using HttpClient httpClient = new(handler);
        KustoExecutionService service = new(
            httpClient,
            new RecordingTokenProvider(),
            new HttpsKustoEndpointPolicy());

        InvalidDataException exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.ExecuteAsync(new KustoQueryRequest(
                new Uri("https://help.kusto.windows.net"),
                "Samples",
                "print Value=42")));

        Assert.Contains("size limit", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies graph error responses obey the same buffering limit as tabular responses.
    /// </summary>
    /// <param name="statusCode">The unsuccessful response status.</param>
    /// <returns>A task that completes after the response is rejected.</returns>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ExecuteGraphAsyncRejectsOversizedErrorResponse(HttpStatusCode statusCode)
    {
        const string Query = "Edges | make-graph Source --> Target";
        using CapturingHandler handler = new("{}")
        {
            ResponseContentLength = KustoExecutionService.MaximumRestResponseByteCount + 1L,
            ResponseStatusCode = statusCode,
        };
        using HttpClient httpClient = new(handler);
        KustoExecutionService service = new(
            httpClient,
            new RecordingTokenProvider(),
            new HttpsKustoEndpointPolicy());
        KustoGraphQueryPlan plan = new(
            new KustoQuerySelection(Query, 0, Query.Length),
            KustoGraphSourceKind.MakeGraph,
            Query,
            "Nodes",
            "Edges",
            "NodeHash",
            "SourceHash",
            "TargetHash",
            "Source",
            "Target");

        InvalidDataException exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.ExecuteGraphAsync(
                new KustoQueryRequest(new Uri("https://help.kusto.windows.net"), "Samples", Query),
                plan,
                new RejectingGraphSink()));

        Assert.Contains("size limit", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies query requests use the canonical cluster, delegated token, and read-only bounds.
    /// </summary>
    /// <returns>A task that completes after the captured request is inspected.</returns>
    [Fact]
    public async Task ExecuteAsyncBuildsBoundedReadOnlyRequest()
    {
        const string Response = """
            {
              "Tables": [{
                "TableName": "PrimaryResult",
                "Columns": [{ "ColumnName": "Value", "ColumnType": "long" }],
                "Rows": [[42]]
              }]
            }
            """;
        using CapturingHandler handler = new(Response);
        using HttpClient httpClient = new(handler);
        RecordingTokenProvider tokenProvider = new();
        KustoExecutionService service = new(
            httpClient,
            tokenProvider,
            new HttpsKustoEndpointPolicy());

        KustoQueryResult result = await service.ExecuteAsync(new KustoQueryRequest(
            new Uri("https://help.kusto.windows.net/some/path"),
            "Samples",
            "print Value=42"));

        Assert.Equal(new Uri("https://help.kusto.windows.net/v1/rest/query"), handler.RequestUri);
        Assert.Equal(new Uri("https://help.kusto.windows.net"), tokenProvider.ClusterUri);
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "test-token"), handler.Authorization);
        Assert.Equal("true", handler.ReadOnlyHeader);
        Assert.StartsWith("OpenKustoExplorer.Query;", handler.ClientRequestId, StringComparison.Ordinal);
        using JsonDocument requestBody = JsonDocument.Parse(handler.RequestBody);
        Assert.Equal("Samples", requestBody.RootElement.GetProperty("db").GetString());
        Assert.Equal("print Value=42", requestBody.RootElement.GetProperty("csl").GetString());
        using JsonDocument properties = JsonDocument.Parse(requestBody.RootElement.GetProperty("properties").GetString()!);
        JsonElement options = properties.RootElement.GetProperty("Options");
        Assert.Equal(KustoExecutionService.MaximumResultRowCount, options.GetProperty("truncationmaxrecords").GetInt32());
        Assert.True(options.GetProperty("request_readonly").GetBoolean());
        Assert.Equal("42", Assert.Single(Assert.Single(result.Tables).Rows).Values[0]);
    }

    /// <summary>
    /// Verifies typed parameter values are sent through request properties rather than query rewriting.
    /// </summary>
    /// <returns>A task that completes after the request body is inspected.</returns>
    [Fact]
    public async Task ExecuteAsyncWritesTypedQueryParametersIntoProperties()
    {
        const string Query = "declare query_parameters(start:datetime, region:string); Events | where Timestamp >= start and Region == region | count";
        const string Response = """
            {
              "Tables": [{
                "TableName": "PrimaryResult",
                "Columns": [{ "ColumnName": "Count", "ColumnType": "long" }],
                "Rows": [[1]]
              }]
            }
            """;
        using CapturingHandler handler = new(Response);
        using HttpClient httpClient = new(handler);
        KustoExecutionService service = new(
            httpClient,
            new RecordingTokenProvider(),
            new HttpsKustoEndpointPolicy());

        await service.ExecuteAsync(new KustoQueryRequest(
            new Uri("https://help.kusto.windows.net"),
            "Samples",
            Query,
            [
                new KustoQueryParameter("start", "datetime", "datetime(2026-10-15T00:00:00Z)"),
                new KustoQueryParameter("region", "string", "'west'"),
            ]));

        using JsonDocument requestBody = JsonDocument.Parse(handler.RequestBody);
        Assert.Equal(Query, requestBody.RootElement.GetProperty("csl").GetString());
        Assert.Equal(JsonValueKind.String, requestBody.RootElement.GetProperty("properties").ValueKind);
        using JsonDocument properties = JsonDocument.Parse(requestBody.RootElement.GetProperty("properties").GetString()!);
        JsonElement parameters = properties.RootElement.GetProperty("Parameters");
        Assert.Equal("datetime(2026-10-15T00:00:00Z)", parameters.GetProperty("start").GetString());
        Assert.Equal("'west'", parameters.GetProperty("region").GetString());
    }

    /// <summary>Verifies automatically generated shard boundaries are bound through the ADX client-properties contract.</summary>
    /// <returns>A task that completes after the rewritten query's request is inspected.</returns>
    [Fact]
    public async Task ExecuteAsyncBindsGeneratedTimeShardParameters()
    {
        const string Query = "RawLogs\n| where FirstConnection >= ago(3d)\n| summarize by Protocol";
        KustoTimeShardRewrite rewrite = Assert.IsType<KustoTimeShardRewrite>(new KustoLanguageService().TryCreateTimeShardRewrite(Query));
        const string Response = """{"Tables":[{"TableName":"PrimaryResult","Columns":[{"ColumnName":"Protocol","ColumnType":"string"}],"Rows":[["TCP"]]}]}""";
        using CapturingHandler handler = new(Response);
        using HttpClient httpClient = new(handler);
        KustoExecutionService service = new(httpClient, new RecordingTokenProvider(), new HttpsKustoEndpointPolicy());

        await service.ExecuteAsync(new KustoQueryRequest(
            new Uri("https://help.kusto.windows.net"),
            "Samples",
            rewrite.QueryText,
            [
                new KustoQueryParameter(rewrite.StartParameterName, "datetime", "datetime(2026-10-20T00:00:00Z)"),
                new KustoQueryParameter(rewrite.EndParameterName, "datetime", "datetime(2026-10-20T02:00:00Z)"),
            ]));

        using JsonDocument body = JsonDocument.Parse(handler.RequestBody);
        Assert.Equal(rewrite.QueryText, body.RootElement.GetProperty("csl").GetString());
        Assert.Equal(JsonValueKind.String, body.RootElement.GetProperty("properties").ValueKind);
        using JsonDocument properties = JsonDocument.Parse(body.RootElement.GetProperty("properties").GetString()!);
        JsonElement parameters = properties.RootElement.GetProperty("Parameters");
        Assert.Equal("datetime(2026-10-20T00:00:00Z)", parameters.GetProperty(rewrite.StartParameterName).GetString());
        Assert.Equal("datetime(2026-10-20T02:00:00Z)", parameters.GetProperty(rewrite.EndParameterName).GetString());
        Assert.True(properties.RootElement.GetProperty("Options").GetProperty("request_readonly").GetBoolean());
    }

    /// <summary>
    /// Verifies dot-prefixed commands use the management endpoint and command request category.
    /// </summary>
    /// <returns>A task that completes after the captured request is inspected.</returns>
    [Fact]
    public async Task ExecuteAsyncRoutesManagementCommandToManagementEndpoint()
    {
        const string Response = """
            {
              "Tables": [{
                "TableName": "PrimaryResult",
                "Columns": [{ "ColumnName": "TableName", "ColumnType": "string" }],
                "Rows": [["SyntheticEvents"]]
              }]
            }
            """;
        using CapturingHandler handler = new(Response);
        using HttpClient httpClient = new(handler);
        KustoExecutionService service = new(
            httpClient,
            new RecordingTokenProvider(),
            new HttpsKustoEndpointPolicy());

        KustoQueryResult result = await service.ExecuteAsync(new KustoQueryRequest(
            new Uri("https://help.kusto.windows.net"),
            "Samples",
            " \r\n.show tables"));

        Assert.Equal(new Uri("https://help.kusto.windows.net/v1/rest/mgmt"), handler.RequestUri);
        Assert.StartsWith("OpenKustoExplorer.Command;", handler.ClientRequestId, StringComparison.Ordinal);
        Assert.Equal("SyntheticEvents", Assert.Single(Assert.Single(result.Tables).Rows).Values[0]);
    }

    /// <summary>
    /// Verifies catalog discovery uses the management endpoint and maps database display names once.
    /// </summary>
    /// <returns>A task that completes after the catalog response is mapped.</returns>
    [Fact]
    public async Task GetDatabasesAsyncUsesSharedManagementRequestAndMapping()
    {
        const string Response = """
            {
              "Tables": [{
                "TableName": "PrimaryResult",
                "Columns": [
                  { "ColumnName": "DatabaseName", "ColumnType": "string" },
                  { "ColumnName": "PrettyName", "ColumnType": "string" }
                ],
                "Rows": [["Samples", "Sample data"], ["Samples", "Duplicate"], ["Telemetry", ""]]
              }]
            }
            """;
        using CapturingHandler handler = new(Response);
        using HttpClient httpClient = new(handler);
        KustoExecutionService service = new(
            httpClient,
            new RecordingTokenProvider(),
            new HttpsKustoEndpointPolicy());

        IReadOnlyList<KustoDatabaseInfo> databases = await service.GetDatabasesAsync(
            new Uri("https://help.kusto.windows.net"));

        Assert.Equal(new Uri("https://help.kusto.windows.net/v1/rest/mgmt"), handler.RequestUri);
        using JsonDocument requestBody = JsonDocument.Parse(handler.RequestBody);
        Assert.False(requestBody.RootElement.TryGetProperty("db", out _));
        Assert.Equal(".show databases", requestBody.RootElement.GetProperty("csl").GetString());
        Assert.Equal(2, databases.Count);
        Assert.Equal("Sample data", databases[0].DisplayName);
        Assert.Equal("Telemetry", databases[1].DisplayName);
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly string response;

        internal CapturingHandler(string response)
        {
            this.response = response;
        }

        internal AuthenticationHeaderValue? Authorization { get; private set; }

        internal string ClientRequestId { get; private set; } = string.Empty;

        internal string ReadOnlyHeader { get; private set; } = string.Empty;

        internal string RequestBody { get; private set; } = string.Empty;

        internal Uri? RequestUri { get; private set; }

        internal long? ResponseContentLength { get; init; }

        internal HttpStatusCode ResponseStatusCode { get; init; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization;
            ClientRequestId = request.Headers.GetValues("x-ms-client-request-id").Single();
            ReadOnlyHeader = request.Headers.GetValues("x-ms-readonly").Single();
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            StringContent content = new(response, Encoding.UTF8, "application/json");
            content.Headers.ContentLength = ResponseContentLength;
            return new HttpResponseMessage(ResponseStatusCode)
            {
                Content = content,
            };
        }
    }

    private sealed class RejectingGraphSink : IKustoGraphExportSink
    {
        public ValueTask WriteBatchAsync(
            KustoGraphExportBatch batch,
            CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("Graph error responses must not produce data.");
        }
    }

    private sealed class RecordingTokenProvider : IKustoAccessTokenProvider
    {
        internal Uri? ClusterUri { get; private set; }

        public Task<string> GetAccessTokenAsync(
            Uri clusterUri,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClusterUri = clusterUri;
            return Task.FromResult("test-token");
        }
    }
}
