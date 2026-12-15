using System.Collections.Concurrent;
using System.Net;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Local;

namespace OpenKustoExplorer.Local.Tests;

/// <summary>
/// Verifies bounded typed ADX shard expansion, execution, and Localhost combination.
/// </summary>
public sealed class KustoShardedQueryServiceTests
{
    /// <summary>
    /// Verifies callers cannot bypass the documented retry budget.
    /// </summary>
    /// <param name="maximumRetryCount">An invalid retry count.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(11)]
    [InlineData(int.MaxValue)]
    public void RequestRejectsInvalidRetryBudget(int maximumRetryCount)
    {
        KustoQueryRequest query = new(
            new Uri("https://cluster.kusto.windows.net"),
            "Telemetry",
            "declare query_parameters(region:string); Events | where Region == region");

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new KustoShardedQueryRequest(
                query,
                timeDimension: null,
                [new KustoShardDimension("region", "string", ["'west'"])],
                maximumRetryCount: maximumRetryCount));

        Assert.Equal("maximumRetryCount", exception.ParamName);
    }

    /// <summary>
    /// Verifies both documented retry boundaries remain supported.
    /// </summary>
    /// <param name="maximumRetryCount">A supported boundary retry count.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void RequestAcceptsRetryBudgetBoundaries(int maximumRetryCount)
    {
        KustoQueryRequest query = new(
            new Uri("https://cluster.kusto.windows.net"),
            "Telemetry",
            "declare query_parameters(region:string); Events | where Region == region");
        KustoShardedQueryRequest request = new(
            query,
            timeDimension: null,
            [new KustoShardDimension("region", "string", ["'west'"])],
            maximumRetryCount: maximumRetryCount);

        Assert.Equal(maximumRetryCount, request.MaximumRetryCount);
    }

    /// <summary>
    /// Verifies time and value dimensions expand deterministically, retry transient failures, and persist union-all rows.
    /// </summary>
    /// <returns>A task that completes after the persisted result is queried.</returns>
    [Fact]
    public async Task ExecuteAsyncExpandsRetriesCombinesAndPersists()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-Shards-{Guid.NewGuid():N}");
        DateTimeOffset startUtc = new(2026, 10, 15, 0, 0, 0, TimeSpan.Zero);
        try
        {
            using FileKustoLocalDatabaseStore store = new(rootPath);
            using KustoLocoLocalQueryService localQuery = new(store);
            KustoLocalWorkspaceService workspace = new(store, localQuery, new KustoLocoLocalDataImporter());
            RecordingShardQueryService remoteQuery = new();
            KustoShardedQueryService service = new(remoteQuery, workspace);
            KustoQueryRequest query = new(
                new Uri("https://cluster.kusto.windows.net"),
                "Telemetry",
                "declare query_parameters(tenant:string, start:datetime, end:datetime, region:string); Events | where Timestamp >= start and Timestamp < end and Region == region",
                [new KustoQueryParameter("tenant", "string", "'contoso'")]);
            KustoShardedQueryRequest request = new(
                query,
                new KustoTimeShardDimension("start", "end", startUtc, startUtc.AddHours(2), TimeSpan.FromHours(1)),
                [new KustoShardDimension("region", "string", ["'west'", "'east'"])],
                maximumConcurrency: 2,
                maximumRetryCount: 2,
                destinationDatabaseName: "Scratch",
                destinationTableName: "ShardRows");

            KustoShardedQueryResult result = await service.ExecuteAsync(request);
            KustoQueryResult persisted = await workspace.ExecuteAsync(new KustoLocalQueryRequest(
                "Scratch",
                "ShardRows | count"));

            Assert.Equal(4, request.ShardCount);
            Assert.Equal(request.ShardCount, result.ShardCount);
            Assert.Equal(4, result.RowCount);
            Assert.Equal(5, remoteQuery.Requests.Count);
            Assert.Equal("4", Assert.Single(Assert.Single(persisted.Tables).Rows).Values[0]);
            string[] regions = result.Result.Tables[0].Rows.Select(row => row.Values[0]).ToArray();
            Assert.Equal(["west", "east", "west", "east"], regions);
            Assert.All(remoteQuery.Requests, shard => Assert.Equal("'contoso'", GetParameter(shard, "tenant").Value));
            Assert.Contains(remoteQuery.Requests, shard => GetParameter(shard, "end").Value.Contains("02:00:00", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies aggregate result limits fail before a Localhost destination is replaced.
    /// </summary>
    /// <param name="limitKind">The aggregate limit exceeded by the synthetic shards.</param>
    /// <returns>A task that completes after the destination remains unchanged.</returns>
    [Theory]
    [InlineData("rows")]
    [InlineData("bytes")]
    public async Task AggregateResultLimitsPreserveDestination(string limitKind)
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-ShardBudget-{Guid.NewGuid():N}");
        try
        {
            using FileKustoLocalDatabaseStore store = new(rootPath);
            using KustoLocoLocalQueryService localQuery = new(store);
            KustoLocalWorkspaceService workspace = new(store, localQuery, new KustoLocoLocalDataImporter());
            await workspace.ReplaceTableAsync(new KustoLocalTable(
                "Scratch", "Destination", [new KustoLocalColumn("Value", typeof(long), [99L])]));
            string value = limitKind == "bytes" ? new string('x', 4 * 1024 * 1024) : "1";
            int rowsPerShard = limitKind == "rows" ? 10_000 : 1;
            int shardCount = limitKind == "rows" ? 11 : 9;
            KustoQueryResult shardResult = new(
                [
                    new KustoResultTable(
                    "PrimaryResult",
                    [new KustoResultColumn("Value", "string")],
                    Enumerable.Repeat(new KustoResultRow([value]), rowsPerShard)),
                ],
                TimeSpan.FromMilliseconds(1));
            RecordingShardQueryService remoteQuery = new()
            {
                Handler = (_, _) => Task.FromResult(shardResult),
            };
            KustoShardedQueryService service = new(remoteQuery, workspace);
            KustoShardedQueryRequest request = new(
                new KustoQueryRequest(
                    new Uri("https://cluster.kusto.windows.net"),
                    "Telemetry",
                    "declare query_parameters(region:string); Events | where Region == region"),
                timeDimension: null,
                [new KustoShardDimension("region", "string", Enumerable.Range(0, shardCount).Select(index => $"'region-{index}'"))],
                maximumConcurrency: 2,
                maximumRetryCount: 0,
                destinationDatabaseName: "Scratch",
                destinationTableName: "Destination");

            InvalidDataException exception = await Assert.ThrowsAsync<InvalidDataException>(() => service.ExecuteAsync(request));

            Assert.Contains("combined", exception.Message, StringComparison.OrdinalIgnoreCase);
            KustoLocalTable destination = Assert.IsType<KustoLocalTable>(await workspace.ReadTableAsync("Scratch", "Destination"));
            Assert.Equal(99L, Assert.Single(Assert.Single(destination.Columns).Values));
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, true);
            }
        }
    }

    /// <summary>
    /// Verifies exhausting the aggregate budget cancels an already running remote shard.
    /// </summary>
    /// <returns>A task that completes after the blocked request observes cancellation.</returns>
    [Fact]
    public async Task AggregateLimitCancelsOutstandingShards()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-ShardCancel-{Guid.NewGuid():N}");
        using FileKustoLocalDatabaseStore store = new(rootPath);
        using KustoLocoLocalQueryService localQuery = new(store);
        KustoLocalWorkspaceService workspace = new(store, localQuery, new KustoLocoLocalDataImporter());
        TaskCompletionSource blockedStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource blockedCanceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<KustoQueryResult> neverCompletes = new(TaskCreationOptions.RunContinuationsAsynchronously);
        KustoQueryResult shardResult = new(
            [
                new KustoResultTable(
                "PrimaryResult",
                [new KustoResultColumn("Value", "long")],
                Enumerable.Repeat(new KustoResultRow(["1"]), 10_000)),
            ],
            TimeSpan.Zero);
        RecordingShardQueryService remoteQuery = new()
        {
            Handler = async (request, token) =>
            {
                if (GetParameter(request, "region").Value == "'blocked'")
                {
                    blockedStarted.SetResult();
                    try
                    {
                        return await neverCompletes.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        blockedCanceled.SetResult();
                        throw;
                    }
                }

                await blockedStarted.Task.WaitAsync(token);
                return shardResult;
            },
        };
        KustoShardedQueryService service = new(remoteQuery, workspace);
        KustoShardedQueryRequest request = new(
            new KustoQueryRequest(
                new Uri("https://cluster.kusto.windows.net"),
                "Telemetry",
                "declare query_parameters(region:string); Events | where Region == region"),
            timeDimension: null,
            [new KustoShardDimension("region", "string", ["'blocked'", .. Enumerable.Range(0, 11).Select(index => $"'region-{index}'")])],
            maximumConcurrency: 2,
            maximumRetryCount: 0);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.ExecuteAsync(request));

        Assert.True(blockedCanceled.Task.IsCompletedSuccessfully);
    }

    /// <summary>
    /// Verifies the exact aggregate row boundary is accepted without truncating the union.
    /// </summary>
    /// <returns>A task that completes after the complete bounded result is returned.</returns>
    [Fact]
    public async Task ExactAggregateRowBudgetIsAccepted()
    {
        string rootPath = Path.Combine(Path.GetTempPath(), $"OpenKustoExplorer-ShardBoundary-{Guid.NewGuid():N}");
        using FileKustoLocalDatabaseStore store = new(rootPath);
        using KustoLocoLocalQueryService localQuery = new(store);
        KustoLocalWorkspaceService workspace = new(store, localQuery, new KustoLocoLocalDataImporter());
        KustoQueryResult shardResult = new(
            [
                new KustoResultTable(
                "PrimaryResult",
                [new KustoResultColumn("Value", "long")],
                Enumerable.Repeat(new KustoResultRow(["1"]), 10_000)),
            ],
            TimeSpan.Zero);
        RecordingShardQueryService remoteQuery = new() { Handler = (_, _) => Task.FromResult(shardResult) };
        KustoShardedQueryService service = new(remoteQuery, workspace);
        KustoShardedQueryRequest request = new(
            new KustoQueryRequest(
                new Uri("https://cluster.kusto.windows.net"),
                "Telemetry",
                "declare query_parameters(region:string); Events | where Region == region"),
            timeDimension: null,
            [new KustoShardDimension("region", "string", Enumerable.Range(0, 10).Select(index => $"'region-{index}'"))]);

        KustoShardedQueryResult result = await service.ExecuteAsync(request);

        Assert.Equal(KustoShardedQueryService.MaximumCombinedRowCount, result.RowCount);
        Assert.Equal(KustoQueryResultCompleteness.Complete, result.Result.Completeness);
    }

    private static KustoQueryParameter GetParameter(KustoQueryRequest request, string name)
        => request.Parameters.Single(parameter => string.Equals(parameter.Name, name, StringComparison.Ordinal));

    private sealed class RecordingShardQueryService : IKustoQueryService
    {
        private readonly ConcurrentDictionary<string, int> attempts = new(StringComparer.Ordinal);

        internal ConcurrentBag<KustoQueryRequest> Requests { get; } = [];

        internal Func<KustoQueryRequest, CancellationToken, Task<KustoQueryResult>>? Handler { get; init; }

        public Task<KustoQueryResult> ExecuteAsync(
            KustoQueryRequest request,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (Handler is not null)
            {
                return Handler(request, cancellationToken);
            }

            string regionLiteral = GetParameter(request, "region").Value;
            string startLiteral = GetParameter(request, "start").Value;
            string key = $"{regionLiteral}|{startLiteral}";
            int attempt = attempts.AddOrUpdate(key, 1, static (_, count) => count + 1);
            if (string.Equals(regionLiteral, "'east'", StringComparison.Ordinal)
                && startLiteral.Contains("00:00:00", StringComparison.Ordinal)
                && attempt == 1)
            {
                throw new HttpRequestException("Throttled", null, HttpStatusCode.TooManyRequests);
            }

            string region = regionLiteral.Trim('\'');
            KustoResultTable table = new(
                "PrimaryResult",
                [
                    new KustoResultColumn("Region", "string"),
                    new KustoResultColumn("Start", "string"),
                    new KustoResultColumn("Value", "long"),
                ],
                [new KustoResultRow([region, startLiteral, "1"])]);
            return Task.FromResult(new KustoQueryResult([table], TimeSpan.FromMilliseconds(1)));
        }
    }
}
