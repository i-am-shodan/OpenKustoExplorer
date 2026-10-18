using OpenKustoExplorer.Application.Graphs;
using OpenKustoExplorer.Graph;
using OpenKustoExplorer.Portable.Graphs;

namespace OpenKustoExplorer.Infrastructure.Tests.Graph;

/// <summary>
/// Verifies MSAGL layout is projected into dependency-neutral render geometry.
/// </summary>
public sealed class MsaglGraphLayoutServiceTests
{
    /// <summary>
    /// Verifies connected nodes receive distinct positions and a routed directed edge.
    /// </summary>
    /// <returns>A task that completes when layout finishes.</returns>
    [Fact]
    public async Task LayoutPositionsConnectedViewport()
    {
        DateTimeOffset discoveredAt = new(2026, 7, 23, 12, 0, 0, TimeSpan.Zero);
        GraphEntityKey source = new(GraphEntityKind.User, "User", "alice");
        GraphEntityKey target = new(GraphEntityKind.Host, "Host", "server-1");
        GraphEntitySummary sourceSummary = new(source, "Alice", discoveredAt, discoveredAt, 1);
        GraphEntitySummary targetSummary = new(target, "Server 1", discoveredAt, discoveredAt, 1);
        GraphRelationshipKey relationship = new(source, target, "AuthenticatedTo");
        GraphViewport viewport = new(source, [sourceSummary, targetSummary], [relationship], false);
        MsaglGraphLayoutService service = new();

        GraphLayout layout = await service.LayoutAsync(viewport);

        Assert.Equal(2, layout.Nodes.Count);
        Assert.Single(layout.Edges);
        Assert.True(layout.Width > 0);
        Assert.True(layout.Height > 0);
        Assert.NotEqual(layout.Nodes[0].Center, layout.Nodes[1].Center);
        Assert.All(layout.Nodes, node =>
        {
            Assert.InRange(node.Center.X, 0, layout.Width);
            Assert.InRange(node.Center.Y, 0, layout.Height);
        });
        Assert.True(Assert.Single(layout.Edges).Route.Count >= 2);
        Assert.True(Assert.Single(layout.Nodes, node => node.IsCenter).Entity.Entity == source);
    }

    /// <summary>
    /// Verifies equivalent inputs reuse geometry without leaking it across generations or changed content.
    /// </summary>
    /// <returns>A task that completes after cached and invalidated layouts are compared.</returns>
    [Fact]
    public async Task LayoutCacheIsGenerationScopedAndContentAware()
    {
        IGraphLayoutService service = new MsaglGraphLayoutService();
        GraphSnapshot snapshot = new(Guid.NewGuid(), Guid.NewGuid());
        GraphLayout first = await service.LayoutAsync(snapshot, CreateCacheViewport("Alice"));
        GraphLayout repeated = await service.LayoutAsync(snapshot, CreateCacheViewport("Alice"));

        Assert.Same(first, repeated);

        GraphSnapshot nextGeneration = new(snapshot.GraphId, Guid.NewGuid());
        GraphLayout differentGeneration = await service.LayoutAsync(nextGeneration, CreateCacheViewport("Alice"));
        GraphLayout renamed = await service.LayoutAsync(snapshot, CreateCacheViewport("Renamed Alice"));
        Assert.NotSame(first, differentGeneration);
        Assert.NotSame(first, renamed);
        Assert.Contains(renamed.Nodes, node => node.Entity.DisplayLabel == "Renamed Alice");
    }

    /// <summary>
    /// Verifies an elongated investigation chain is oriented across both canvas dimensions.
    /// </summary>
    /// <returns>A task that completes when layout finishes.</returns>
    [Fact]
    public async Task LayoutBalancesElongatedViewport()
    {
        const int NodeCount = 24;
        DateTimeOffset discoveredAt = new(2026, 7, 23, 12, 0, 0, TimeSpan.Zero);
        List<GraphEntitySummary> entities = [];
        List<GraphRelationshipKey> relationships = [];

        for (int index = 0; index < NodeCount; index++)
        {
            GraphEntityKey entity = new(GraphEntityKind.Host, "Host", $"server-{index:N0}");
            entities.Add(new GraphEntitySummary(
                entity,
                $"Server {index:N0}",
                discoveredAt,
                discoveredAt,
                index is 0 or NodeCount - 1 ? 1 : 2));

            if (index > 0)
            {
                relationships.Add(new GraphRelationshipKey(
                    entities[index - 1].Entity,
                    entity,
                    "ConnectedTo"));
            }
        }

        GraphViewport viewport = new(entities[0].Entity, entities, relationships, false);
        MsaglGraphLayoutService service = new();

        GraphLayout layout = await service.LayoutAsync(viewport);
        double aspectRatio = layout.Width / layout.Height;

        Assert.InRange(aspectRatio, 0.75, 2.5);
        Assert.Equal(NodeCount, layout.Nodes.Count);
        Assert.Equal(NodeCount - 1, layout.Edges.Count);
        Assert.All(layout.Edges, edge => Assert.True(edge.Route.Count >= 2));

        for (int firstIndex = 0; firstIndex < layout.Nodes.Count; firstIndex++)
        {
            GraphLayoutNode first = layout.Nodes[firstIndex];

            for (int secondIndex = firstIndex + 1; secondIndex < layout.Nodes.Count; secondIndex++)
            {
                GraphLayoutNode second = layout.Nodes[secondIndex];
                bool overlaps = Math.Abs(first.Center.X - second.Center.X) < (first.Width + second.Width) / 2
                    && Math.Abs(first.Center.Y - second.Center.Y) < (first.Height + second.Height) / 2;
                Assert.False(overlaps, $"Layout nodes '{first.Entity.DisplayLabel}' and '{second.Entity.DisplayLabel}' overlap.");
            }
        }
    }

    /// <summary>
    /// Verifies layout rejects oversized viewports before entering MSAGL.
    /// </summary>
    /// <param name="nodeCount">The viewport node count.</param>
    /// <param name="relationshipCount">The viewport relationship count.</param>
    /// <returns>A task that completes after validation rejects the viewport.</returns>
    [Theory]
    [InlineData(501, 0)]
    [InlineData(2, 2_001)]
    public async Task LayoutRejectsUnboundedViewports(int nodeCount, int relationshipCount)
    {
        DateTimeOffset discoveredAt = new(2026, 7, 23, 12, 0, 0, TimeSpan.Zero);
        GraphEntitySummary[] entities = Enumerable.Range(0, nodeCount)
            .Select(index => new GraphEntitySummary(
                new GraphEntityKey(GraphEntityKind.Host, "Host", $"server-{index}"),
                $"Server {index}",
                discoveredAt,
                discoveredAt,
                0))
            .ToArray();
        GraphRelationshipKey[] relationships = Enumerable.Range(0, relationshipCount)
            .Select(index => new GraphRelationshipKey(entities[0].Entity, entities[1].Entity, "ConnectedTo", $"edge-{index}"))
            .ToArray();
        GraphViewport viewport = new(entities[0].Entity, entities, relationships, false);
        MsaglGraphLayoutService service = new();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.LayoutAsync(viewport));
    }

    /// <summary>
    /// Verifies old generation layouts are evicted instead of retained indefinitely.
    /// </summary>
    /// <returns>A task that completes after an old generation must be recomputed.</returns>
    [Fact]
    public async Task LayoutCacheEvictsOldGenerations()
    {
        IGraphLayoutService service = new MsaglGraphLayoutService();
        GraphSnapshot snapshot = new(Guid.NewGuid(), Guid.NewGuid());
        GraphLayout original = await service.LayoutAsync(snapshot, CreateCacheViewport("Alice"));
        for (int index = 0; index < 5; index++)
        {
            await service.LayoutAsync(new GraphSnapshot(snapshot.GraphId, Guid.NewGuid()), CreateCacheViewport("Alice"));
        }

        GraphLayout reloaded = await service.LayoutAsync(snapshot, CreateCacheViewport("Alice"));

        Assert.NotSame(original, reloaded);
    }

    /// <summary>
    /// Verifies a cache hit still observes caller cancellation.
    /// </summary>
    /// <returns>A task that completes after cancellation is reported.</returns>
    [Fact]
    public async Task CachedLayoutObservesCancellation()
    {
        IGraphLayoutService service = new MsaglGraphLayoutService();
        GraphSnapshot snapshot = new(Guid.NewGuid(), Guid.NewGuid());
        await service.LayoutAsync(snapshot, CreateCacheViewport("Alice"));
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.LayoutAsync(
            snapshot,
            CreateCacheViewport("Alice"),
            cancellation.Token));
    }

    private static GraphViewport CreateCacheViewport(string displayLabel)
    {
        DateTimeOffset discoveredAt = new(2026, 7, 23, 12, 0, 0, TimeSpan.Zero);
        GraphEntityKey source = new(GraphEntityKind.User, "User", "alice");
        GraphEntityKey target = new(GraphEntityKind.Host, "Host", "server-1");
        return new GraphViewport(
            source,
            [
                new GraphEntitySummary(source, displayLabel, discoveredAt, discoveredAt, 1),
                new GraphEntitySummary(target, "Server 1", discoveredAt, discoveredAt, 1),
            ],
            [new GraphRelationshipKey(source, target, "AuthenticatedTo")],
            false);
    }
}
