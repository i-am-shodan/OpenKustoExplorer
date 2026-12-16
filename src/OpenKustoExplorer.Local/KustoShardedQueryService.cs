using System.Globalization;
using System.Net;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Executes materialized ADX shards and optionally persists their strict-schema union in Localhost.
/// </summary>
public sealed class KustoShardedQueryService : IKustoShardedQueryService
{
    /// <summary>Gets the maximum rows retained by one combined sharded execution.</summary>
    public const int MaximumCombinedRowCount = 100_000;

    /// <summary>Gets the maximum estimated managed payload bytes retained by one sharded execution.</summary>
    public const long MaximumCombinedByteCount = 64L * 1024 * 1024;

    private readonly IKustoLocalWorkspaceService localhostWorkspace;
    private readonly IKustoQueryService queryService;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoShardedQueryService"/> class.
    /// </summary>
    /// <param name="queryService">The ADX query executor.</param>
    /// <param name="localhostWorkspace">The optional durable result destination.</param>
    public KustoShardedQueryService(
        IKustoQueryService queryService,
        IKustoLocalWorkspaceService localhostWorkspace)
    {
        ArgumentNullException.ThrowIfNull(queryService);
        ArgumentNullException.ThrowIfNull(localhostWorkspace);
        this.queryService = queryService;
        this.localhostWorkspace = localhostWorkspace;
    }

    /// <inheritdoc />
    public async Task<KustoShardedQueryResult> ExecuteAsync(
        KustoShardedQueryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        List<IReadOnlyList<KustoQueryParameter>> parameterSets = ExpandParameters(request);
        KustoQueryResult?[] results = new KustoQueryResult[parameterSets.Count];
        ResultBudget budget = new();
        await Parallel.ForEachAsync(
            Enumerable.Range(0, parameterSets.Count),
            new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = request.MaximumConcurrency,
            },
            async (index, token) =>
            {
                KustoQueryRequest shardRequest = new(
                    request.Query.ClusterUri,
                    request.Query.DatabaseName,
                    request.Query.QueryText,
                    parameterSets[index]);
                KustoQueryResult result = await ExecuteWithRetryAsync(
                    shardRequest,
                    request.MaximumRetryCount,
                    token).ConfigureAwait(false);
                results[index] = budget.Retain(result, token);
            }).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        KustoQueryResult combined = Combine(results.Select(result => result!).ToArray());
        if (request.DestinationDatabaseName is not null && request.DestinationTableName is not null)
        {
            KustoResultTable table = combined.Tables[0];
            await localhostWorkspace.ReplaceTableAsync(
                KustoResultLocalTableMapper.Create(
                    request.DestinationDatabaseName,
                    request.DestinationTableName,
                    table),
                cancellationToken).ConfigureAwait(false);
        }

        int rowCount = combined.Tables.Count == 0 ? 0 : combined.Tables[0].Rows.Count;
        return new KustoShardedQueryResult(parameterSets.Count, rowCount, combined);
    }

    private static KustoQueryResult Combine(KustoQueryResult[] results)
    {
        if (results.Length == 0)
        {
            throw new InvalidOperationException("A sharded query produced no executions.");
        }

        KustoResultTable[] tables = results.Select(result => result.Tables.Count > 0
            ? result.Tables[0]
            : throw new InvalidDataException("Every shard must return a primary result table.")).ToArray();
        KustoResultTable first = tables[0];
        if (tables.Skip(1).Any(table => !SchemasEqual(first, table)))
        {
            throw new InvalidDataException("Sharded query result schemas do not match.");
        }

        KustoResultRow[] rows = results.SelectMany(result => result.Tables[0].Rows).ToArray();
        TimeSpan duration = new(results.Sum(result => result.Duration.Ticks));
        KustoQueryResultCompleteness completeness = results.All(
            result => result.Completeness == KustoQueryResultCompleteness.Complete)
                ? KustoQueryResultCompleteness.Complete
                : KustoQueryResultCompleteness.RecordLimitReached;
        return new KustoQueryResult(
            [new KustoResultTable(first.Name, first.Columns, rows)],
            duration,
            results[0].Visualization,
            completeness);
    }

    private static List<IReadOnlyList<KustoQueryParameter>> ExpandParameters(
        KustoShardedQueryRequest request)
    {
        List<IReadOnlyList<KustoQueryParameter>> sets = [request.Query.Parameters.ToArray()];
        if (request.TimeDimension is not null)
        {
            sets = ExpandTime(sets, request.TimeDimension);
        }

        foreach (KustoShardDimension dimension in request.ValueDimensions)
        {
            sets = sets.SelectMany(existing => dimension.Values.Select(value =>
                (IReadOnlyList<KustoQueryParameter>)[
                    .. existing, new KustoQueryParameter(
                    dimension.ParameterName,
                    dimension.TypeName,
                    value),
                ])).ToList();
        }

        return sets;
    }

    private static List<IReadOnlyList<KustoQueryParameter>> ExpandTime(
        IReadOnlyList<IReadOnlyList<KustoQueryParameter>> existingSets,
        KustoTimeShardDimension dimension)
    {
        List<(DateTimeOffset Start, DateTimeOffset End)> slices = [];
        for (DateTimeOffset start = dimension.StartUtc; start < dimension.EndUtc; start += dimension.Interval)
        {
            DateTimeOffset end = start + dimension.Interval;
            slices.Add((start, end < dimension.EndUtc ? end : dimension.EndUtc));
        }

        return existingSets.SelectMany(existing => slices.Select(slice =>
            (IReadOnlyList<KustoQueryParameter>)[
                .. existing,
                new KustoQueryParameter(dimension.StartParameterName, "datetime", FormatDateTime(slice.Start)),
                new KustoQueryParameter(dimension.EndParameterName, "datetime", FormatDateTime(slice.End)),
            ])).ToList();
    }

    private static string FormatDateTime(DateTimeOffset value)
        => $"datetime({value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)})";

    private static bool IsTransient(HttpRequestException exception)
        => exception.StatusCode is HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            or >= HttpStatusCode.InternalServerError;

    private static bool SchemasEqual(KustoResultTable left, KustoResultTable right)
        => left.Columns.Count == right.Columns.Count
            && left.Columns.Zip(right.Columns).All(pair =>
                string.Equals(pair.First.Name, pair.Second.Name, StringComparison.Ordinal)
                && string.Equals(pair.First.TypeName, pair.Second.TypeName, StringComparison.OrdinalIgnoreCase));

    private async Task<KustoQueryResult> ExecuteWithRetryAsync(
        KustoQueryRequest request,
        int maximumRetryCount,
        CancellationToken cancellationToken)
    {
        int attempt = 0;
        while (true)
        {
            try
            {
                return await queryService.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (attempt < maximumRetryCount && IsTransient(exception))
            {
                attempt++;
                await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    private sealed class ResultBudget
    {
        private readonly Lock synchronizationRoot = new();
        private long byteCount;
        private int rowCount;
        private KustoResultTable? schema;

        internal KustoQueryResult Retain(KustoQueryResult result, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            KustoResultTable table = result.Tables.Count > 0
                ? result.Tables[0]
                : throw new InvalidDataException("Every shard must return a primary result table.");
            if (table.Rows.Count > MaximumCombinedRowCount)
            {
                throw new InvalidDataException("Combined sharded results exceed the 100,000-row limit.");
            }

            long retainedBytes = EstimateBytes(table, cancellationToken);
            lock (synchronizationRoot)
            {
                if (schema is not null && !SchemasEqual(schema, table))
                {
                    throw new InvalidDataException("Sharded query result schemas do not match.");
                }

                if (table.Rows.Count > MaximumCombinedRowCount - rowCount)
                {
                    throw new InvalidDataException("Combined sharded results exceed the 100,000-row limit.");
                }

                if (retainedBytes > MaximumCombinedByteCount - byteCount)
                {
                    throw new InvalidDataException("Combined sharded results exceed the 64 MiB retained-data limit.");
                }

                schema ??= table;
                rowCount += table.Rows.Count;
                byteCount += retainedBytes;
            }

            return result.Tables.Count == 1
                ? result
                : new KustoQueryResult([table], result.Duration, result.Visualization, result.Completeness);
        }

        private static long EstimateBytes(KustoResultTable table, CancellationToken cancellationToken)
        {
            long bytes = 256 + (table.Name.Length * 2L) + table.Columns.Sum(column =>
                128L + (column.Name.Length * 2L) + (column.TypeName.Length * 2L));
            foreach (KustoResultRow row in table.Rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bytes += 128;
                foreach (KustoResultValue value in row.ResultValues)
                {
                    bytes += 128 + (value.DisplayText.Length * 2L) + ((value.RawJson?.Length ?? 0) * 2L);
                    if (bytes > MaximumCombinedByteCount)
                    {
                        throw new InvalidDataException("Combined sharded results exceed the 64 MiB retained-data limit.");
                    }
                }
            }

            return bytes;
        }
    }
}
