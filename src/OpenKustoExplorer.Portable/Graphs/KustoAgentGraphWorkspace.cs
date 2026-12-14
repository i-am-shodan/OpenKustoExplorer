using System.Text;
using System.Text.Json;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Graph;
using OpenKustoExplorer.Graph.Query;
using OpenKustoExplorer.Kusto.Language;
using OpenKustoExplorer.Portable.Assistance;

namespace OpenKustoExplorer.Portable.Graphs;

/// <summary>
/// Reuses the portable graph store for run-local analysis and atomically applies only reviewed observed deltas.
/// </summary>
public sealed class KustoAgentGraphWorkspace : IKustoAgentGraphWorkspace
{
    private readonly IGraphStore live;
    private readonly JsonGraphStore working;
    private readonly Guid runId;
    private readonly SemaphoreSlim gate = new(1, 1);
    private GraphImportBatch[] drafts = [];
    private long expectedIngestions;

    private KustoAgentGraphWorkspace(IGraphStore live, JsonGraphStore working, Guid runId, GraphStateSummary state, bool limited)
    {
        this.live = live;
        this.working = working;
        this.runId = runId;
        BaseState = state;
        IsSeedLimited = limited;
        expectedIngestions = state.IngestionCount;
    }

    /// <inheritdoc />
    public GraphStateSummary BaseState { get; }

    /// <inheritdoc />
    public bool IsSeedLimited { get; }

    /// <inheritdoc />
    public IReadOnlyList<GraphImportBatch> Drafts => Array.AsReadOnly(Volatile.Read(ref drafts));

    /// <summary>Captures a stable bounded source projection without creating or activating a live graph.</summary>
    /// <param name="live">The existing host-owned graph store.</param>
    /// <param name="runId">The originating Agent run.</param>
    /// <param name="cancellationToken">Cancels capture.</param>
    /// <returns>The isolated graph workspace.</returns>
    public static async Task<IKustoAgentGraphWorkspace> CreateAsync(IGraphStore live, Guid runId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentOutOfRangeException.ThrowIfEqual(runId, Guid.Empty);
        GraphStateSummary before = await live.GetStateAsync(cancellationToken).ConfigureAwait(false);
        GraphViewport seed = await live.GetViewportAsync(before.Snapshot, null, 200, 500, cancellationToken).ConfigureAwait(false);
        GraphCatalog catalog = await live.GetCatalogAsync(cancellationToken).ConfigureAwait(false);
        GraphStateSummary after = await live.GetStateAsync(before.Snapshot, cancellationToken).ConfigureAwait(false);
        if (!catalog.Graphs.Any(graph => graph.Snapshot == before.Snapshot) || after.IngestionCount != before.IngestionCount)
        {
            throw new InvalidOperationException("The source graph changed during capture. Review the graph scope again.");
        }

        JsonGraphStore projectionStore = await JsonGraphStore.CreateAsync(new RunSnapshotStore(), cancellationToken: cancellationToken).ConfigureAwait(false);
        try
        {
            await projectionStore.ImportAsync(CreateSeed(before, seed, runId), GraphImportMode.Add, cancellationToken).ConfigureAwait(false);
            return new KustoAgentGraphWorkspace(live, projectionStore, runId, before, seed.IsTruncated);
        }
        catch
        {
            projectionStore.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<string> InvokeAsync(string action, string parameters, CancellationToken cancellationToken = default)
    {
        if (parameters.Length > 16_384)
        {
            throw new InvalidOperationException("The graph-context request exceeds its limit.");
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using JsonDocument arguments = JsonDocument.Parse(parameters, new JsonDocumentOptions { MaxDepth = 32 });
            GraphStateSummary state = await working.GetStateAsync(cancellationToken).ConfigureAwait(false);
            using MemoryStream bytes = new();
            using (Utf8JsonWriter writer = new(bytes))
            {
                writer.WriteStartObject();
                writer.WriteString("sourceGraphId", BaseState.GraphId);
                writer.WriteString("sourceGenerationId", BaseState.GenerationId);
                writer.WriteNumber("sourceIngestionRevision", BaseState.IngestionCount);
                writer.WriteBoolean("seedLimited", IsSeedLimited);
                writer.WriteString("semantics", "bounded working projection; route search is undirected, not causal or time-valid proof; seed properties/history are not fully copied");
                await WriteActionAsync(writer, action, arguments.RootElement, state, cancellationToken).ConfigureAwait(false);
                writer.WriteEndObject();
            }

            string result = Encoding.UTF8.GetString(bytes.ToArray());
            return result.Length <= 16_384 ? result : throw new InvalidOperationException("Choose a smaller graph projection.");
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task RestoreDraftAsync(KustoAgentGraphProposal proposal, KustoAgentQueryEvidence evidence, CancellationToken cancellationToken = default)
    {
        if (BaseState.GraphId != proposal.GraphId || BaseState.GenerationId != proposal.GenerationId
            || evidence.Id != proposal.EvidenceId)
        {
            throw new InvalidOperationException("The retained graph proposal requires its original unchanged source graph and verified evidence. Review a new graph scope instead of rebasing silently.");
        }

        KustoAgentQueryPolicy.ValidateGraphSource(evidence.QueryText);
        GraphImportBatch draft = KustoAgentGraphDraft.Create(runId, evidence, proposal.Mapping);
        if (draft.Ingestion.Id != proposal.Id)
        {
            throw new InvalidDataException("The retained graph mapping does not match its stable proposal identifier.");
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (BaseState.IngestionCount != proposal.IngestionRevision && !await HasPublishedReceiptAsync(proposal.Id, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException("The original graph content changed without a matching proposal publication receipt. Review a new graph scope instead of rebasing silently.");
            }

            await AddDraftAsync(draft, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task PublishAsync(Guid ingestionId, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            GraphImportBatch draft = drafts.Single(batch => batch.Ingestion.Id == ingestionId);
            if (await HasPublishedReceiptAsync(ingestionId, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            GraphEntityIdentityCandidate[] candidates = draft.EntityObservations.Select(observation =>
                new GraphEntityIdentityCandidate(observation.Entity, observation.DisplayLabel, 1, false)).ToArray();
            IReadOnlyList<GraphEntityIdentityConflict> conflicts = await live.FindIdentityConflictsAsync(BaseState.Snapshot, candidates, cancellationToken).ConfigureAwait(false);
            if (conflicts.Count > 0)
            {
                throw new InvalidOperationException("Graph identity ambiguity requires analyst resolution before publication.");
            }

            await live.ImportAsync(new GraphWriteTarget(BaseState.GraphId, BaseState.GenerationId, expectedIngestions), draft, GraphImportMode.Add, cancellationToken).ConfigureAwait(false);
            expectedIngestions++;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        working.Dispose();
        gate.Dispose();
    }

    private static GraphImportBatch CreateSeed(GraphStateSummary state, GraphViewport seed, Guid runId)
    {
        GraphTemporalInterval discovery = new(state.LastUpdatedAtUtc);
        return new GraphImportBatch(
            new GraphIngestion(
                Guid.NewGuid(),
                GraphIngestionSourceKind.Agent,
                runId,
                "Read-only bounded source graph projection",
                new UriBuilder(Uri.UriSchemeHttps, "local-graph.oke.invalid").Uri,
                state.GraphId.ToString("D"),
                "Source graph projection; not a newly executed KQL query",
                state.LastUpdatedAtUtc,
                state.LastUpdatedAtUtc),
            [],
            seed.Entities.Select(entity => new GraphEntityObservation(Guid.NewGuid(), entity.Entity, entity.DisplayLabel, [], new Dictionary<string, string>(StringComparer.Ordinal), discovery, [])),
            seed.Relationships.Select(relationship => new GraphRelationshipObservation(Guid.NewGuid(), relationship, [], new Dictionary<string, string>(StringComparer.Ordinal), discovery, [])));
    }

    private static GraphEntityKey ReadEntity(JsonElement value) => new(
        (GraphEntityKind)value.GetProperty("kind").GetInt32(),
        value.GetProperty("type").GetString()!,
        value.GetProperty("id").GetString()!,
        value.GetProperty("namespace").GetString() ?? string.Empty);

    private static void WriteEntity(Utf8JsonWriter writer, GraphEntityKey entity)
    {
        writer.WriteStartObject();
        writer.WriteNumber("kind", (int)entity.Kind);
        writer.WriteString("type", entity.TypeName);
        writer.WriteString("id", entity.CanonicalId);
        writer.WriteString("namespace", entity.SourceNamespace);
        writer.WriteEndObject();
    }

    private static void WriteViewport(Utf8JsonWriter writer, GraphViewport viewport)
    {
        writer.WriteBoolean("projectionLimited", viewport.IsTruncated || viewport.Entities.Count > 10 || viewport.Relationships.Count > 10);
        writer.WriteStartArray("entities");
        foreach (GraphEntitySummary entity in viewport.Entities.Take(10))
        {
            WriteEntity(writer, entity.Entity);
        }

        writer.WriteEndArray();
        writer.WriteStartArray("relationships");
        foreach (GraphRelationshipKey relationship in viewport.Relationships.Take(10))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("source");
            WriteEntity(writer, relationship.Source);
            writer.WritePropertyName("target");
            WriteEntity(writer, relationship.Target);
            writer.WriteString("type", relationship.TypeName);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private async Task<bool> HasPublishedReceiptAsync(Guid ingestionId, CancellationToken cancellationToken)
    {
        IReadOnlyList<GraphTimelinePoint> receipts = await live.GetTimelineAsync(BaseState.GraphId, 100, cancellationToken).ConfigureAwait(false);
        return receipts.Any(point => point.IngestionId == ingestionId && point.Snapshot == BaseState.Snapshot && point.SourceKind == GraphIngestionSourceKind.Agent);
    }

    private async Task WriteActionAsync(Utf8JsonWriter writer, string action, JsonElement arguments, GraphStateSummary state, CancellationToken cancellationToken)
    {
        switch (action)
        {
            case "graph.inspect":
                WriteViewport(writer, await working.GetViewportAsync(state.Snapshot, null, 100, 200, cancellationToken).ConfigureAwait(false));
                break;
            case "graph.query":
                GraphQueryResult result = await working.ExecuteOpenCypherAsync(new GraphQueryRequest(state.Snapshot, arguments.GetProperty("query").GetString()!, 20, 100, 200), cancellationToken).ConfigureAwait(false);
                writer.WriteBoolean("succeeded", result.Succeeded);
                writer.WriteBoolean("rowsLimited", result.AreRowsTruncated);
                writer.WriteStartArray("rows");
                foreach (GraphQueryRow row in result.Rows)
                {
                    writer.WriteStartArray();
                    foreach (string display in row.Values.Take(10).Select(value => value.DisplayText))
                    {
                        writer.WriteStringValue(display.Length <= 100 ? display : display[..100]);
                    }

                    writer.WriteEndArray();
                }

                writer.WriteEndArray();
                break;
            case "graph.routes":
                GraphRouteResult routes = await working.FindRoutesAsync(state.Snapshot, ReadEntity(arguments.GetProperty("start")), ReadEntity(arguments.GetProperty("end")), 100, 200, cancellationToken).ConfigureAwait(false);
                writer.WriteBoolean("connectedInProjection", routes.IsConnected);
                if (routes.ShortestHopCount is int count)
                {
                    writer.WriteNumber("shortestUndirectedHops", count);
                }

                WriteViewport(writer, routes.Viewport);
                break;
            case "graph.stage":
                await StageAsync(writer, arguments, cancellationToken).ConfigureAwait(false);
                break;
            default:
                throw new UnauthorizedAccessException("The graph context action is not supported.");
        }
    }

    private async Task StageAsync(Utf8JsonWriter writer, JsonElement arguments, CancellationToken cancellationToken)
    {
        KustoAgentRunResult source = KustoAgentRunJson.ReadResult(Encoding.UTF8.GetBytes(arguments.GetProperty("evidence").GetRawText()));
        if (source.RunId != runId || source.Evidence.Count != 1)
        {
            throw new InvalidOperationException("The graph proposal does not match this run's verified query evidence.");
        }

        KustoAgentQueryPolicy.ValidateGraphSource(source.Evidence[0].QueryText);
        GraphImportBatch draft = KustoAgentGraphDraft.Create(runId, source.Evidence[0], arguments.GetProperty("mapping").GetString()!);
        await AddDraftAsync(draft, cancellationToken).ConfigureAwait(false);

        writer.WriteString("draftId", draft.Ingestion.Id);
        writer.WriteNumber("observedRows", source.Evidence[0].Result!.Tables[0].Rows.Count);
        writer.WriteString("publication", "Not published; independent review and exact source-content revision are required.");
    }

    private async Task AddDraftAsync(GraphImportBatch draft, CancellationToken cancellationToken)
    {
        if (drafts.Any(existing => existing.Ingestion.Id == draft.Ingestion.Id))
        {
            return;
        }

        if (drafts.Length >= 4)
        {
            throw new InvalidOperationException("The graph proposal budget was reached.");
        }

        await working.ImportAsync(draft, GraphImportMode.Add, cancellationToken).ConfigureAwait(false);
        Volatile.Write(ref drafts, [.. drafts, draft]);
    }

    private sealed class RunSnapshotStore : IGraphSnapshotStore
    {
        private string? json;

        public Task<string?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(json);

        public Task SaveAsync(string snapshotJson, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            json = snapshotJson;
            return Task.CompletedTask;
        }
    }
}
