using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Dashboards;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Kusto.Language;
using OpenKustoExplorer.Portable.Assistance;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Owns the bounded application tools and exact query evidence for one independently approved run.
/// </summary>
public sealed class KustoAgentRunTools : IDisposable
{
    private readonly KustoAgentRunRequest request;
    private readonly Func<KustoDataSourceTarget, CancellationToken, Task<KustoDatabaseSchema>> loadSchema;
    private readonly Func<KustoDataSourceTarget, string, CancellationToken, Task<KustoQueryResult>> execute;
    private readonly Func<string, CancellationToken, Task<bool>>? approve;
    private readonly IProgress<KustoAgentActivity>? progress;
    private readonly TimeProvider clock;
    private readonly Func<string, string, CancellationToken, Task<string>>? clientTools;
    private readonly SemaphoreSlim queryGate = new(1, 1);
    private readonly List<KustoAgentQueryEvidence> evidence = [];
    private readonly List<KustoDashboard> dashboards = [];
    private readonly List<KustoAgentGraphProposal> graphProposals = [];
    private readonly KustoAgentTargetScope targetScope;
    private readonly Func<CancellationToken, Task>? checkpoint;
    private int queryCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentRunTools"/> class.
    /// </summary>
    /// <param name="request">The immutable run request.</param>
    /// <param name="loadSchema">The host-owned target-specific schema loader.</param>
    /// <param name="execute">The host-owned ADX/Localhost execution router.</param>
    /// <param name="approve">The optional exact-action approval callback.</param>
    /// <param name="progress">The public activity sink.</param>
    /// <param name="clock">The optional injected clock.</param>
    /// <param name="clientTools">The optional approved local-context callback.</param>
    /// <param name="discover">The optional existing host-authenticated database metadata loader.</param>
    /// <param name="checkpoint">Persists bounded approved state before dispatch and after terminal receipts.</param>
    /// <param name="restored">Approved owner checkpoint evidence and consumed request reservations.</param>
    public KustoAgentRunTools(
        KustoAgentRunRequest request,
        Func<KustoDataSourceTarget, CancellationToken, Task<KustoDatabaseSchema>> loadSchema,
        Func<KustoDataSourceTarget, string, CancellationToken, Task<KustoQueryResult>> execute,
        Func<string, CancellationToken, Task<bool>>? approve = null,
        IProgress<KustoAgentActivity>? progress = null,
        TimeProvider? clock = null,
        Func<string, string, CancellationToken, Task<string>>? clientTools = null,
        Func<Uri, CancellationToken, Task<IReadOnlyList<KustoDatabaseInfo>>>? discover = null,
        Func<CancellationToken, Task>? checkpoint = null,
        KustoAgentRunCheckpoint? restored = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(loadSchema);
        ArgumentNullException.ThrowIfNull(execute);
        this.request = request;
        this.loadSchema = loadSchema;
        this.execute = execute;
        this.approve = approve;
        this.progress = progress;
        this.clock = clock ?? TimeProvider.System;
        this.clientTools = clientTools;
        targetScope = new KustoAgentTargetScope(request.Grant, loadSchema, discover, approve);
        this.checkpoint = checkpoint;
        Goal = new KustoAgentGoalWorkspace(this, loadSchema, targetScope.GetTarget, checkpoint, restored?.Result);
        if (restored is not null)
        {
            if (restored.Request.RunId != request.RunId || restored.QueryReservations > request.Grant.MaximumQueries)
            {
                throw new UnauthorizedAccessException("The retained evidence/budget does not belong to this exact run.");
            }

            evidence.AddRange(restored.Result.Evidence);
            dashboards.AddRange(restored.Result.Dashboards);
            graphProposals.AddRange(restored.Result.GraphProposals);
            queryCount = restored.QueryReservations;
        }
    }

    /// <summary>Gets a snapshot of exact execution history.</summary>
    public IReadOnlyList<KustoAgentQueryEvidence> Evidence
    {
        get
        {
            lock (evidence)
            {
                return Array.AsReadOnly(evidence.ToArray());
            }
        }
    }

    /// <summary>Gets a snapshot of uncommitted, evidence-backed dashboard proposals.</summary>
    public IReadOnlyList<KustoDashboard> Dashboards
    {
        get
        {
            lock (dashboards)
            {
                return Array.AsReadOnly(dashboards.ToArray());
            }
        }
    }

    /// <summary>Gets run-local discovered connections, never implicitly saved.</summary>
    public IReadOnlyList<KustoClusterConnection> Connections => targetScope.Connections;

    /// <summary>Gets the current explicitly expanded immutable scope without resetting original limits.</summary>
    public KustoAgentRunGrant EffectiveGrant => targetScope.Grant;

    /// <summary>Gets request reservations, including unresolved write-before-dispatch receipts.</summary>
    public int QueryReservations => Volatile.Read(ref queryCount);

    /// <summary>Gets locally validated query proposals requiring explicit application.</summary>
    public IReadOnlyList<KustoAgentQueryProposal> Queries => Goal.Queries;

    /// <summary>Gets requested deliverables and their verified completion receipts.</summary>
    public IReadOnlyList<KustoAgentTask> Tasks => Goal.Tasks;

    /// <summary>Gets retained verified graph proposals and their original reviewed content pins.</summary>
    public IReadOnlyList<KustoAgentGraphProposal> GraphProposals
    {
        get
        {
            lock (graphProposals)
            {
                return Array.AsReadOnly(graphProposals.ToArray());
            }
        }
    }

    /// <summary>Gets the goal-owned plan, validated drafts and verified completion state.</summary>
    internal KustoAgentGoalWorkspace Goal { get; }

    /// <summary>Creates candidate SDK tools; the caller must register them through the run guard.</summary>
    /// <returns>The schema, query, and evidence functions for this run.</returns>
    public IReadOnlyList<AIFunction> CreateTools()
    {
        Report("Tools", "Prepared schema, query, and evidence tools for this run.");
        return Array.AsReadOnly<AIFunction>(
        [
            AIFunctionFactory.Create(GetSchemaAsync, name: "get_schema", description: "Read schema for an approved target index. No row data is read."),
            AIFunctionFactory.Create(ExecuteQueryAsync, name: "execute_query", description: "Validate and execute one bounded read-only KQL expression. Requires table/time and result-sharing consent."),
            AIFunctionFactory.Create(ReadEvidence, name: "read_evidence", description: "Read a bounded projection of one retained evidence identifier."),
            AIFunctionFactory.Create(ProcessEvidenceCell, name: "process_evidence_cell", description: "Inspect/process one full retained primary-result cell by evidenceId,row,column. Operation json uses path as JSON array of exact property names/indices. Other fixed operations: trim/lower/upper/split/join/replace/substring/regex/url_decode/base64_decode; argument and replacement are explicit strings. Derived data inherits result-sharing consent and never executes code."),
            AIFunctionFactory.Create(StageDashboardAsync, name: "stage_dashboard", description: "Stage an uncommitted dashboard JSON {title,widgets:[{title,targetIndex,query,visualization}]}. Every exact widget query must first succeed through execute_query. Visualization is an OKE enum name, default Table. No refresh or publication occurs."),
            AIFunctionFactory.Create(StageGraphAsync, name: "stage_graph", description: "Stage observed graph rows from an actual execute_query evidenceId. Query must return at most20 unchanged raw ADX table rows, with only where/sort/take operators. Mapping is JSON {sourceColumn,targetColumn,relationshipColumn,sourceType,targetType}; identities and relationship types come from the named cells. This updates only the approved working graph, never live saved work.", serializerOptions: KustoAgentToolJsonContext.ToolOptions),
            AIFunctionFactory.Create(UseContextAsync, name: "use_context", description: "Read approved untrusted local context. Actions: conversation.history {}, workspace.search {query}, workspace.read {tabId}, workspace.result {tabId,row,column}, workspace.process {tabId,row,column,operation,argument,replacement,path}, graph.inspect/graph.query/graph.routes/graph.stage. Use conversation.history for follow-up context. Only exact action names in the user grant are available; no scripts or arbitrary commands."),
            AIFunctionFactory.Create(ReportProgress, name: "report_progress", description: "Show a concise public plan or progress update in the conversation before a meaningful action. Explain the next step or a supported finding, never private chain-of-thought."),
            .. CreateConversationTools(),
            .. targetScope.CreateTools(),
            .. Goal.CreateTools(),
        ]);
    }

    /// <inheritdoc />
    public void Dispose() => queryGate.Dispose();

    private static string DescribeRetainedResult(KustoAgentQueryEvidence retained)
    {
        if (retained.Result is not KustoQueryResult result)
        {
            return $"Query did not produce a complete result. {retained.Error} Retained the outcome for review; no retry was performed.";
        }

        int rows = result.Tables.Count > 0 ? result.Tables[0].Rows.Count : 0;
        return $"Query completed in {result.Duration.TotalMilliseconds:N0} ms. Retained {rows:N0} primary result rows; completeness: {result.Completeness}. The investigator can inspect these results without running the query again.";
    }

    private AIFunction[] CreateConversationTools() => clientTools is not null && request.ClientCapabilities.Contains("conversation.ask", StringComparer.Ordinal)
        ? [AIFunctionFactory.Create(AskUserAsync, name: "ask_user", description: "Ask one concise clarification and wait for its answer. Supply options with two or three short, specific suggested answers; the user can always enter a custom answer. Suggestions are choices, never implied approvals. Use when intent or needed evidence is ambiguous; do not ask them to preconfigure tools.", serializerOptions: KustoAgentToolJsonContext.ToolOptions)]
        : [];

    private string ReportProgress(string update)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(update);
        if (update.Length > 2_048)
        {
            throw new ArgumentException("A public progress update exceeds its limit.", nameof(update));
        }

        Report("Assistant", update);
        return "The progress update was shown to the user.";
    }

    private Task<string> AskUserAsync(string question, CancellationToken cancellationToken, string[]? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        if (question.Length > 4_096)
        {
            throw new ArgumentException("The question exceeds its limit.", nameof(question));
        }

        return clientTools!("conversation.ask", new KustoAgentQuestion(question, options).ToJson(), cancellationToken);
    }

    private KustoDataSourceTarget GetTarget(int targetIndex)
    {
        return targetScope.GetTarget(targetIndex);
    }

    private async Task<string> GetSchemaAsync(int targetIndex, CancellationToken cancellationToken)
    {
        KustoDataSourceTarget target = GetTarget(targetIndex);
        KustoDatabaseSchema schema = await loadSchema(target, cancellationToken).ConfigureAwait(false);
        StringBuilder text = new($"Target {targetIndex}: {target}\n");
        foreach (KustoTableSchema table in schema.Tables.Take(100))
        {
            text.Append(table.Name).Append(": ");
            foreach (KustoColumnSchema column in table.Columns.Take(50))
            {
                text.Append(column.Name).Append(':').Append(column.Type).Append(' ');
            }

            text.AppendLine();
            if (text.Length > 12_000)
            {
                text.AppendLine("Schema limited; use selected table context.");
                break;
            }
        }

        foreach (KustoFunctionSchema function in schema.Functions.Take(20))
        {
            text.Append("Function ").Append(function.Signature).Append(": ")
                .Append(function.Body.AsSpan(0, Math.Min(500, function.Body.Length))).AppendLine();
            if (text.Length > 16_000)
            {
                break;
            }
        }

        Report("Schema", $"Read approved schema for {target}.");
        return text.ToString();
    }

    private async Task<string> ExecuteQueryAsync(int targetIndex, string query, CancellationToken cancellationToken)
    {
        if (!Goal.RequiresExecution)
        {
            throw new InvalidOperationException("The goal does not request execution. Use set_plan for the requested deliverables and propose_query for non-executing query authoring.");
        }

        if (!request.Grant.ShareResults)
        {
            throw new UnauthorizedAccessException("Sharing query results with the model has not been approved.");
        }

        KustoDataSourceTarget target = GetTarget(targetIndex);
        await queryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureTimeWindowAsync(cancellationToken).ConfigureAwait(false);
            KustoDatabaseSchema schema = await loadSchema(target, cancellationToken).ConfigureAwait(false);
            string prepared = KustoAgentQueryPolicy.Prepare(query, target, schema, targetScope.Grant);
            return await ExecutePreparedAsync(target, prepared, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            queryGate.Release();
        }
    }

    private async Task EnsureTimeWindowAsync(CancellationToken cancellationToken)
    {
        if (targetScope.Grant.TimeWindowApproved)
        {
            return;
        }

        if (clientTools is null || !request.ClientCapabilities.Contains("conversation.time", StringComparer.Ordinal))
        {
            throw new UnauthorizedAccessException("Choose an explicit execution time window before running queries.");
        }

        string response = await clientTools("conversation.time", "{}", cancellationToken).ConfigureAwait(false);
        if (response.Length > 512)
        {
            throw new InvalidDataException("The selected time window exceeds its limit.");
        }

        using JsonDocument document = JsonDocument.Parse(response, new JsonDocumentOptions { MaxDepth = 2 });
        targetScope.SelectTimeWindow(document.RootElement.GetProperty("startUtc").GetDateTimeOffset(), document.RootElement.GetProperty("endUtc").GetDateTimeOffset());
        await CheckpointAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> ExecutePreparedAsync(KustoDataSourceTarget target, string prepared, CancellationToken cancellationToken)
    {
        ValidateReplay(target, prepared);
        if (queryCount >= request.Grant.MaximumQueries)
        {
            throw new InvalidOperationException("The approved query-request budget is exhausted.");
        }

        if (!request.Grant.AutonomousQueries
            && (approve is null || !await approve($"Execute read-only query on {target}:\n\n{prepared}", cancellationToken).ConfigureAwait(false)))
        {
            throw new UnauthorizedAccessException("The query was not approved.");
        }

        queryCount++;
        Report("Query", $"Executing approved query {queryCount} on {target}.");
        Guid evidenceId = Guid.NewGuid();
        DateTimeOffset started = clock.GetUtcNow();
        int position;
        lock (evidence)
        {
            position = evidence.Count;
            evidence.Add(new KustoAgentQueryEvidence(evidenceId, target, prepared, started, null, "Dispatch pending; a complete backend receipt is not available.", KustoAgentQueryOutcome.Pending));
        }

        await CheckpointAsync(cancellationToken).ConfigureAwait(false);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        KustoAgentQueryEvidence retained;
        try
        {
            KustoQueryResult result = await execute(target, prepared, timeout.Token).ConfigureAwait(false);
            retained = new(evidenceId, target, prepared, started, KustoAgentEvidenceFormatter.Capture(result), null);
        }
        catch (OperationCanceledException)
        {
            lock (evidence)
            {
                evidence[position] = new KustoAgentQueryEvidence(evidenceId, target, prepared, started, null, "Query canceled or timed out; no complete result was retained.", KustoAgentQueryOutcome.Canceled);
            }

            using CancellationTokenSource receipt = new(TimeSpan.FromSeconds(5));
            await CheckpointAsync(receipt.Token).ConfigureAwait(false);
            throw;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            retained = new(evidenceId, target, prepared, started, null, $"{error.GetType().Name}: query execution failed.", KustoAgentQueryOutcome.Failed);
        }

        lock (evidence)
        {
            if (evidence.Count(item => item.Result is { Tables.Count: > 0 } captured && captured.Tables[0].Rows.Count > 0) >= 8
                && retained.Result is KustoQueryResult capturedResult)
            {
                KustoResultTable? primary = capturedResult.Tables.Count > 0 ? capturedResult.Tables[0] : null;
                KustoQueryResult limited = new(
                    primary is null ? [] : [new KustoResultTable(primary.Name, primary.Columns, Array.Empty<KustoResultRow>())],
                    capturedResult.Duration,
                    capturedResult.Visualization,
                    KustoQueryResultCompleteness.RecordLimitReached);
                retained = retained with { Result = limited };
            }

            evidence[position] = retained;
        }

        await CheckpointAsync(cancellationToken).ConfigureAwait(false);
        Report("Evidence", DescribeRetainedResult(retained));
        return KustoAgentEvidenceFormatter.Format(retained);
    }

    private void ValidateReplay(KustoDataSourceTarget target, string prepared)
    {
        if (Evidence.Any(item => item.Target.Equals(target)
            && ((request.Resume && item.QueryText == prepared) || item.Outcome is KustoAgentQueryOutcome.Pending or KustoAgentQueryOutcome.Unknown or KustoAgentQueryOutcome.Canceled)))
        {
            throw new UnauthorizedAccessException("A prior query on this target has an existing or unresolved receipt. Inspect retained evidence; deliberate retry of uncertain work requires a fresh independently approved run.");
        }
    }

    private string ReadEvidence(string evidenceId)
    {
        if (!request.Grant.ShareResults || !Guid.TryParse(evidenceId, out Guid identifier))
        {
            throw new UnauthorizedAccessException("The requested evidence is not approved for sharing.");
        }

        KustoAgentQueryEvidence selected = Evidence.SingleOrDefault(item => item.Id == identifier)
            ?? throw new InvalidOperationException("The evidence does not belong to this run.");
        return KustoAgentEvidenceFormatter.Format(selected);
    }

    private string ProcessEvidenceCell(string evidenceId, int row, int column, string operation, string argument = "", string replacement = "", string path = "[]")
    {
        if (!request.Grant.ShareResults || !Guid.TryParse(evidenceId, out Guid id))
        {
            throw new UnauthorizedAccessException("The retained source cell was not approved for model sharing.");
        }

        KustoAgentQueryEvidence source = Evidence.Single(item => item.Id == id);
        KustoResultTable? table = source.Result?.Tables.Count > 0 ? source.Result.Tables[0] : null;
        if (table is null || row < 0 || column < 0 || row >= table.Rows.Count || column >= table.Columns.Count)
        {
            throw new ArgumentException("The requested full retained primary-result cell is unavailable.", nameof(evidenceId));
        }

        KustoResultValue value = table.Rows[row].ResultValues[column];
        if (value.IsNull)
        {
            return $"Source evidence {id:D}, row {row}, column {column}: the retained value is null, not empty or missing.";
        }

        string derived = operation == "json"
            ? KustoAgentValueTools.InspectJson(value.DisplayText, path)
            : KustoAgentValueTools.Transform(value.DisplayText, operation, argument, replacement);
        return $"Derived from evidence {id:D}, primary row {row}, column {column}, operation {operation}, path {path}, argument {argument}, replacement {replacement}. Original evidence unchanged.\n{derived}";
    }

    private async Task<string> StageDashboardAsync(string definition, CancellationToken cancellationToken)
    {
        if (Dashboards.Count >= 4)
        {
            throw new InvalidOperationException("The run has reached its dashboard proposal limit.");
        }

        KustoDashboard dashboard = await KustoAgentDashboardDraft.CreateAsync(
            definition, new KustoAgentRunRequest(request.Goal, targetScope.Grant, request.ProviderKind, request.Model, request.RunId), Evidence, loadSchema, cancellationToken).ConfigureAwait(false);
        lock (dashboards)
        {
            dashboards.Add(dashboard);
        }

        await CheckpointAsync(cancellationToken).ConfigureAwait(false);
        Report("Artifact", $"Staged dashboard '{dashboard.Title}' with {dashboard.Widgets.Count} widgets for review.");
        return $"Dashboard proposal {dashboard.Id}: {dashboard.Title}. {dashboard.Widgets.Count} previewed widgets. Not published; five-minute refresh requires explicit publication approval.";
    }

    private Task CheckpointAsync(CancellationToken cancellationToken) => checkpoint?.Invoke(cancellationToken) ?? Task.CompletedTask;

    private void Report(string phase, string message)
    {
        progress?.Report(new KustoAgentActivity(request.RunId, phase, message, clock.GetUtcNow()));
    }

    private async Task<string> UseContextAsync(string action, string parameters, CancellationToken cancellationToken)
    {
        if (action is "graph.stage" or "conversation.time" || clientTools is null || !request.ClientCapabilities.Contains(action, StringComparer.Ordinal))
        {
            throw new UnauthorizedAccessException("This local-context action was not approved for the run.");
        }

        if (parameters.Length > 16_384)
        {
            throw new InvalidOperationException("The local-context request exceeds its size limit.");
        }

        using JsonDocument validated = JsonDocument.Parse(parameters, new JsonDocumentOptions { MaxDepth = 16 });
        string result = await clientTools(action, parameters, cancellationToken).ConfigureAwait(false);
        if (result.Length > 16_384)
        {
            throw new InvalidOperationException("The local-context reply exceeds its output limit.");
        }

        return result;
    }

    private async Task<string> StageGraphAsync(Guid evidenceId, string mapping, CancellationToken cancellationToken)
    {
        if (!request.Grant.ShareResults || clientTools is null || !request.ClientCapabilities.Contains("graph.stage", StringComparer.Ordinal))
        {
            throw new UnauthorizedAccessException("Observed graph staging and result sharing were not approved for this run.");
        }

        KustoAgentQueryEvidence retained;
        lock (evidence)
        {
            retained = evidence.Single(item => item.Id == evidenceId);
        }

        KustoAgentQueryPolicy.ValidateGraphSource(retained.QueryText);
        Guid expectedId = KustoAgentGraphDraft.Create(request.RunId, retained, mapping).Ingestion.Id;
        using JsonDocument verified = JsonDocument.Parse(KustoAgentRunJson.WriteResult(new KustoAgentRunResult(request.RunId, "Verified source evidence only.", [retained])));
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("evidence");
            verified.RootElement.WriteTo(writer);
            writer.WriteString("mapping", mapping);
            writer.WriteEndObject();
        }

        if (bytes.Length > 16_384)
        {
            throw new InvalidOperationException("Choose fewer source rows for the bounded graph proposal.");
        }

        string staged = await clientTools("graph.stage", Encoding.UTF8.GetString(bytes.ToArray()), cancellationToken).ConfigureAwait(false);
        using JsonDocument receipt = JsonDocument.Parse(staged, new JsonDocumentOptions { MaxDepth = 8 });
        JsonElement data = receipt.RootElement;
        if (data.GetProperty("draftId").GetGuid() != expectedId)
        {
            throw new InvalidDataException("The local graph proposal does not match its verified source rows and mapping.");
        }

        KustoAgentGraphProposal proposal = new(expectedId, evidenceId, mapping, data.GetProperty("sourceGraphId").GetGuid(), data.GetProperty("sourceGenerationId").GetGuid(), data.GetProperty("sourceIngestionRevision").GetInt64());
        lock (graphProposals)
        {
            if (!graphProposals.Any(existing => existing.Id == proposal.Id))
            {
                graphProposals.Add(proposal);
            }
        }

        await CheckpointAsync(cancellationToken).ConfigureAwait(false);
        return staged;
    }
}
