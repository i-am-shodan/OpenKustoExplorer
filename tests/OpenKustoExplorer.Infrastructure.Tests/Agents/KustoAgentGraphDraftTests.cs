using System.Text;
using System.Text.Json;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Graph;
using OpenKustoExplorer.Portable.Assistance;
using OpenKustoExplorer.Portable.Graphs;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>Verifies graph proposals contain normalized observed fields and original query provenance.</summary>
public sealed class KustoAgentGraphDraftTests
{
    /// <summary>Verifies deterministic identities and relationship types come from retained query cells.</summary>
    [Fact]
    public void DraftReusesObservedRowsAndExistingNormalizer()
    {
        KustoQueryResult result = new(
            [new KustoResultTable("Primary", [new("Source", "string"), new("Target", "string"), new("Action", "string")], [new KustoResultRow(["alice@example.com", "server-1", "AuthenticatedTo"])])],
            TimeSpan.FromMilliseconds(1));
        KustoAgentQueryEvidence evidence = new(Guid.NewGuid(), KustoDataSourceTarget.CreateAdx(new Uri("https://cluster.kusto.windows.net"), "Security"), "Events | take 1", DateTimeOffset.UnixEpoch, result, null);
        const string Mapping = """{"sourceColumn":"Source","targetColumn":"Target","relationshipColumn":"Action","sourceType":"User","targetType":"Host"}""";
        Guid run = Guid.NewGuid();

        GraphImportBatch batch = KustoAgentGraphDraft.Create(run, evidence, Mapping);
        GraphImportBatch repeated = KustoAgentGraphDraft.Create(run, evidence, Mapping);

        GraphRelationshipObservation edge = Assert.Single(batch.RelationshipObservations);
        Assert.Equal(GraphEntityKind.User, edge.Relationship.Source.Kind);
        Assert.Equal("alice@example.com", edge.Relationship.Source.CanonicalId);
        Assert.Equal("server-1", edge.Relationship.Target.CanonicalId);
        Assert.Equal("AuthenticatedTo", edge.Relationship.TypeName);
        Assert.Equal(evidence.QueryText, batch.Ingestion.QueryText);
        Assert.Equal(batch.Ingestion.Id, repeated.Ingestion.Id);
        Assert.Equal(GraphIngestionSourceKind.Agent, batch.Ingestion.SourceKind);
        Assert.Contains("retainedRow", batch.Evidence[^1].RowJson, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => KustoAgentGraphDraft.Create(run, evidence with { Error = "failed" }, Mapping));
    }

    /// <summary>Verifies run-local staging, stable selection and idempotent explicit additive publication.</summary>
    /// <param name="concurrentAdd">Whether an intervening observation must invalidate review.</param>
    /// <returns>A task that completes after publication or conflict is verified.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkingGraphStagesWithoutLiveMutationAndPublishesOnlyAgainstReviewedContent(bool concurrentAdd)
    {
        using JsonGraphStore live = await JsonGraphStore.CreateAsync(new MemorySnapshotStore());
        GraphStateSummary source = await live.GetStateAsync();
        Guid run = Guid.NewGuid();
        using IKustoAgentGraphWorkspace workspace = await KustoAgentGraphWorkspace.CreateAsync(live, run);
        KustoAgentQueryEvidence evidence = CreatePreparedEvidence();

        await workspace.InvokeAsync("graph.stage", CreateStageArguments(run, evidence));

        GraphImportBatch draft = Assert.Single(workspace.Drafts);
        Assert.Equal(0, (await live.GetStateAsync()).IngestionCount);
        using JsonDocument projection = JsonDocument.Parse(await workspace.InvokeAsync("graph.inspect", "{}"));
        Assert.Single(projection.RootElement.GetProperty("relationships").EnumerateArray());
        GraphStateSummary other = await live.CreateGraphAsync("Other investigation", null);
        if (concurrentAdd)
        {
            GraphImportBatch intervening = KustoAgentGraphDraft.Create(
                run,
                evidence with { Id = Guid.NewGuid() },
                """{"sourceColumn":"Source","targetColumn":"Target","relationshipColumn":"Action","sourceType":"User","targetType":"Host"}""");
            await live.ImportAsync(new GraphWriteTarget(source.Snapshot), intervening, GraphImportMode.Add);
            await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.PublishAsync(draft.Ingestion.Id));
        }
        else
        {
            await workspace.PublishAsync(draft.Ingestion.Id);
            await workspace.PublishAsync(draft.Ingestion.Id);
        }

        GraphStateSummary published = await live.GetStateAsync(source.Snapshot);
        Assert.Equal(1, published.IngestionCount);
        Assert.Equal(1, published.RelationshipCount);
        Assert.Equal(other.GraphId, (await live.GetCatalogAsync()).ActiveGraphId);
    }

    /// <summary>Verifies retained observed deltas rebuild locally only against the originally reviewed graph revision.</summary>
    /// <returns>A task that completes after original restoration and changed-content denial.</returns>
    [Fact]
    public async Task RetainedDraftRestoresOnlyAgainstItsOriginalUnchangedGraph()
    {
        using JsonGraphStore live = await JsonGraphStore.CreateAsync(new MemorySnapshotStore());
        Guid run = Guid.NewGuid();
        KustoAgentQueryEvidence evidence = CreatePreparedEvidence();
        const string Mapping = """{"sourceColumn":"Source","targetColumn":"Target","relationshipColumn":"Action","sourceType":"User","targetType":"Host"}""";
        GraphImportBatch batch = KustoAgentGraphDraft.Create(run, evidence, Mapping);
        GraphStateSummary source = await live.GetStateAsync();
        KustoAgentGraphProposal proposal = new(batch.Ingestion.Id, evidence.Id, Mapping, source.GraphId, source.GenerationId, source.IngestionCount);
        using (IKustoAgentGraphWorkspace restored = await KustoAgentGraphWorkspace.CreateAsync(live, run))
        {
            await restored.RestoreDraftAsync(proposal, evidence);
            Assert.Single(restored.Drafts);
            Assert.Equal(0, (await live.GetStateAsync()).IngestionCount);
        }

        await live.ImportAsync(KustoAgentGraphDraft.Create(run, evidence with { Id = Guid.NewGuid() }, Mapping), GraphImportMode.Add);
        using IKustoAgentGraphWorkspace changed = await KustoAgentGraphWorkspace.CreateAsync(live, run);
        await Assert.ThrowsAsync<InvalidOperationException>(() => changed.RestoreDraftAsync(proposal, evidence));
        Assert.Empty(changed.Drafts);
    }

    /// <summary>Verifies recovery reconciles an already-published observed proposal without replaying its additive write.</summary>
    /// <returns>A task that completes after restoration and repeated reviewed publication remain idempotent.</returns>
    [Fact]
    public async Task PublishedDraftReceiptReconcilesWithoutReplayingTheWrite()
    {
        using JsonGraphStore live = await JsonGraphStore.CreateAsync(new MemorySnapshotStore());
        Guid run = Guid.NewGuid();
        KustoAgentQueryEvidence evidence = CreatePreparedEvidence();
        const string Mapping = """{"sourceColumn":"Source","targetColumn":"Target","relationshipColumn":"Action","sourceType":"User","targetType":"Host"}""";
        GraphStateSummary source = await live.GetStateAsync();
        Guid draft = KustoAgentGraphDraft.Create(run, evidence, Mapping).Ingestion.Id;
        KustoAgentGraphProposal proposal = new(draft, evidence.Id, Mapping, source.GraphId, source.GenerationId, source.IngestionCount);
        using (IKustoAgentGraphWorkspace original = await KustoAgentGraphWorkspace.CreateAsync(live, run))
        {
            await original.RestoreDraftAsync(proposal, evidence);
            await original.PublishAsync(draft);
        }

        using IKustoAgentGraphWorkspace resumed = await KustoAgentGraphWorkspace.CreateAsync(live, run);
        await resumed.RestoreDraftAsync(proposal, evidence);
        await resumed.PublishAsync(draft);
        await resumed.PublishAsync(draft);

        Assert.Single(resumed.Drafts);
        GraphStateSummary current = await live.GetStateAsync(source.Snapshot);
        Assert.Equal(1, current.IngestionCount);
        Assert.Equal(1, current.RelationshipCount);
    }

    /// <summary>Verifies the graph context pin survives explicit request/checkpoint serialization before any proposal exists.</summary>
    [Fact]
    public void InitialGraphScopeRoundTripsWithoutGraphProposals()
    {
        GraphWriteTarget pin = new(Guid.NewGuid(), Guid.NewGuid(), 3);
        KustoAgentRunRequest request = new("Inspect graph connectivity.", new KustoAgentRunGrant([], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)), KustoAIProviderKind.OpenAI, "synthetic", graphScope: pin);

        KustoAgentRunRequest restored = KustoAgentRunJson.ReadRequest(KustoAgentRunJson.WriteRequest(request));

        Assert.Equal(pin, restored.GraphScope);
        Assert.Throws<ArgumentException>(() => new KustoAgentRunRequest(request.Goal, request.Grant, request.ProviderKind, request.Model, graphScope: new GraphWriteTarget(pin.Snapshot)));
    }

    private static KustoAgentQueryEvidence CreatePreparedEvidence()
    {
        KustoQueryResult result = new(
            [new KustoResultTable("Primary", [new("Source", "string"), new("Target", "string"), new("Action", "string")], [new KustoResultRow(["alice@example.com", "server-1", "AuthenticatedTo"])])],
            TimeSpan.FromMilliseconds(1));
        return new KustoAgentQueryEvidence(
            Guid.NewGuid(),
            KustoDataSourceTarget.CreateAdx(new Uri("https://cluster.kusto.windows.net"), "Security"),
            "let _startTime=datetime(2026-10-18); let _endTime=datetime(2026-10-19); (Events | where Timestamp >= _startTime and Timestamp < _endTime) | take 1",
            DateTimeOffset.UnixEpoch,
            result,
            null);
    }

    private static string CreateStageArguments(Guid run, KustoAgentQueryEvidence evidence)
    {
        using JsonDocument source = JsonDocument.Parse(KustoAgentRunJson.WriteResult(new KustoAgentRunResult(run, "Verified query preview.", [evidence])));
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("evidence");
            source.RootElement.WriteTo(writer);
            writer.WriteString("mapping", """{"sourceColumn":"Source","targetColumn":"Target","relationshipColumn":"Action","sourceType":"User","targetType":"Host"}""");
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private sealed class MemorySnapshotStore : IGraphSnapshotStore
    {
        private string? json;

        public Task<string?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(json);

        public Task SaveAsync(string snapshotJson, CancellationToken cancellationToken = default)
        {
            json = snapshotJson;
            return Task.CompletedTask;
        }
    }
}
