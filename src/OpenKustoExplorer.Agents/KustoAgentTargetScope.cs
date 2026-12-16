using Microsoft.Extensions.AI;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Domain.Schema;

namespace OpenKustoExplorer.Agents;

/// <summary>Owns explicit run-local metadata connections and separately approved table/time scope expansion.</summary>
public sealed class KustoAgentTargetScope
{
    private readonly Lock sync = new();
    private readonly Func<KustoDataSourceTarget, CancellationToken, Task<KustoDatabaseSchema>> loadSchema;
    private readonly Func<Uri, CancellationToken, Task<IReadOnlyList<KustoDatabaseInfo>>>? discover;
    private readonly Func<string, CancellationToken, Task<bool>>? approve;
    private readonly List<KustoClusterConnection> connections = [];
    private KustoAgentRunGrant current;
    private int discoveryCalls;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentTargetScope"/> class.</summary>
    /// <param name="grant">The immutable initial approved scope.</param>
    /// <param name="loadSchema">The host-authenticated schema loader preserving endpoint policy.</param>
    /// <param name="discover">The optional host-authenticated database catalogue loader.</param>
    /// <param name="approve">Separate user approval for metadata and exact row scope.</param>
    public KustoAgentTargetScope(
        KustoAgentRunGrant grant,
        Func<KustoDataSourceTarget, CancellationToken, Task<KustoDatabaseSchema>> loadSchema,
        Func<Uri, CancellationToken, Task<IReadOnlyList<KustoDatabaseInfo>>>? discover = null,
        Func<string, CancellationToken, Task<bool>>? approve = null)
    {
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentNullException.ThrowIfNull(loadSchema);
        current = grant;
        this.loadSchema = loadSchema;
        this.discover = discover;
        this.approve = approve;
    }

    /// <summary>Gets the latest independently approved immutable scope; execution budgets never reset.</summary>
    public KustoAgentRunGrant Grant
    {
        get
        {
            lock (sync)
            {
                return current;
            }
        }
    }

    /// <summary>Gets run-local connection proposals; none have been persisted to Explorer.</summary>
    public IReadOnlyList<KustoClusterConnection> Connections
    {
        get
        {
            lock (sync)
            {
                return Array.AsReadOnly(connections.ToArray());
            }
        }
    }

    /// <summary>Creates candidate metadata/expansion tools for common guarded registration.</summary>
    /// <returns>The run-local connection and exact-scope tools.</returns>
    public IReadOnlyList<AIFunction> CreateTools()
    {
        List<AIFunction> tools =
        [
            AIFunctionFactory.Create(ListTargets, name: "get_targets", description: "List current run-local target indices. Metadata approval never authorizes row access; explicit table/time mappings are required."),
            AIFunctionFactory.Create(ReadFunctionAsync, name: "inspect_function", description: "Read an actual approved target's function signature/docs/body in bounded pages. Metadata is not permission to execute the stored function."),
        ];
        if (discover is not null && approve is not null)
        {
            tools.Add(AIFunctionFactory.Create(DiscoverAsync, name: "connect_cluster", description: "Request independent user approval before connecting to a new HTTPS cluster for database metadata only. Existing host identity/endpoint policy applies. Nothing is saved to Explorer."));
        }

        if (approve is not null)
        {
            tools.Add(AIFunctionFactory.Create(ApproveTableAsync, name: "request_query_scope", description: "Request independent exact table/timestamp access for an already metadata-approved target index. Original absolute UTC, request/time budgets and sharing consent remain unchanged."));
            tools.Add(AIFunctionFactory.Create(RequestTimeWindowAsync, name: "request_time_window", description: "Ask the user to approve a longer query lookback, in hours, up to720 (30 days). For example 168 hours means7 days. The original fixed UTC end, targets, table mappings, query budget, active deadline and sharing consent do not change. Use this when the user's requested time range exceeds the initial window; never claim the UI default cannot be increased."));
        }

        return tools.AsReadOnly();
    }

    /// <summary>Resolves only the exact current metadata-approved target index.</summary>
    /// <param name="index">The run-local target index.</param>
    /// <returns>The approved database target.</returns>
    public KustoDataSourceTarget GetTarget(int index)
    {
        lock (sync)
        {
            return index >= 0 && index < current.Targets.Count
                ? current.Targets[index]
                : throw new UnauthorizedAccessException("The target index is outside the run's current approved metadata scope.");
        }
    }

    /// <summary>Adopts the user's first explicit execution window without changing other permissions or budgets.</summary>
    /// <param name="startUtc">The independently selected inclusive start.</param>
    /// <param name="endUtc">The independently selected exclusive end.</param>
    internal void SelectTimeWindow(DateTimeOffset startUtc, DateTimeOffset endUtc)
    {
        if (endUtc <= startUtc || endUtc - startUtc > TimeSpan.FromDays(30))
        {
            throw new ArgumentException("Choose an execution window greater than zero and at most 30 days.", nameof(endUtc));
        }

        lock (sync)
        {
            if (current.TimeWindowApproved)
            {
                throw new InvalidOperationException("An approved window can only be extended through independent scope review.");
            }

            current = new KustoAgentRunGrant(current.Targets, startUtc, endUtc, current.AutonomousQueries, current.ShareResults, current.MaximumQueries, current.ActiveTimeout, current.TableScopes);
        }
    }

    private static KustoAgentRunGrant Copy(KustoAgentRunGrant grant, IEnumerable<KustoDataSourceTarget> targets, IEnumerable<KustoAgentTableScope> tables, DateTimeOffset? startUtc = null)
        => new(targets, startUtc ?? grant.StartUtc, grant.EndUtc, grant.AutonomousQueries, grant.ShareResults, grant.MaximumQueries, grant.ActiveTimeout, tables, grant.TimeWindowApproved);

    private string ListTargets()
    {
        KustoAgentRunGrant grant = Grant;
        return (grant.TimeWindowApproved
            ? $"Approved UTC query window: {grant.StartUtc:O} to {grant.EndUtc:O} (exclusive).\n"
            : "No execution window selected. Metadata and query authoring need no time picker; execute_query will request a window before dispatch.\n")
            + string.Join("\n", grant.Targets.Select((target, index) => $"{index}: {target}"));
    }

    private async Task<string> DiscoverAsync(string clusterUrl, CancellationToken cancellationToken)
    {
        if (discover is null || approve is null || !Uri.TryCreate(clusterUrl, UriKind.Absolute, out Uri? cluster)
            || cluster.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(cluster.UserInfo) || !string.IsNullOrEmpty(cluster.Query)
            || !string.IsNullOrEmpty(cluster.Fragment) || cluster.AbsolutePath != "/" || clusterUrl.Length > 2_048)
        {
            throw new UnauthorizedAccessException("Only an explicitly reviewed host-supported HTTPS cluster can be connected for run-local metadata.");
        }

        if (!await approve($"Connect to {cluster.AbsoluteUri} using existing host identity for database metadata only? No rows are approved, no connection is saved to Explorer, and host endpoint policy still applies.", cancellationToken).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException("The new metadata connection was not approved.");
        }

        if (Interlocked.Increment(ref discoveryCalls) > 4)
        {
            throw new InvalidOperationException("The run-local connection discovery budget was reached.");
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        IReadOnlyList<KustoDatabaseInfo> databases = await discover(cluster, timeout.Token).ConfigureAwait(false);
        KustoDatabaseConnection[] retained = databases.Take(32).Select(database => new KustoDatabaseConnection(database.Name, database.Name, null)).ToArray();
        lock (sync)
        {
            KustoDataSourceTarget[] targets = current.Targets.Concat(retained.Select(database => KustoDataSourceTarget.CreateAdx(cluster, database.Name))).Distinct().ToArray();
            current = Copy(current, targets, current.TableScopes);
            if (!connections.Any(connection => connection.ClusterUri == cluster))
            {
                connections.Add(new KustoClusterConnection(cluster, cluster.Host, retained));
            }
        }

        return "Metadata approved only. Connections remain run-local; at most32 databases retained.\n" + ListTargets();
    }

    private async Task<string> ApproveTableAsync(int targetIndex, string tableName, string timestampColumn, CancellationToken cancellationToken)
    {
        KustoDataSourceTarget target = GetTarget(targetIndex);
        if (approve is null)
        {
            throw new UnauthorizedAccessException("Additional query scope requires an independent user decision.");
        }

        KustoDatabaseSchema schema = await loadSchema(target, cancellationToken).ConfigureAwait(false);
        KustoTableSchema? table = schema.Tables.SingleOrDefault(table => table.Name == tableName);
        if (schema.DatabaseName != target.DatabaseName || table is null || !table.Columns.Any(column => column.Name == timestampColumn && column.Type == KustoScalarType.DateTime))
        {
            throw new InvalidOperationException("The requested table or datetime mapping does not exist in the actual target schema.");
        }

        KustoAgentRunGrant pinned = Grant;
        string window = pinned.TimeWindowApproved
            ? $"from {pinned.StartUtc:O} to {pinned.EndUtc:O} (exclusive)"
            : "with no execution period selected yet; a period must be chosen separately before dispatch";
        if (!await approve($"Add exact read-only query scope {target}/{tableName}, event-time column {timestampColumn}, {window}? Existing autonomy, result sharing and remaining request/time budgets are unchanged.", cancellationToken).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException("The additional table/time scope was not approved.");
        }

        lock (sync)
        {
            KustoAgentTableScope mapping = new(target, tableName, timestampColumn);
            current = Copy(current, current.Targets, current.TableScopes.Where(table => !table.Target.Equals(target) || table.TableName != tableName).Append(mapping));
        }

        return $"Approved target {targetIndex}, table {tableName}, event-time column {timestampColumn}; no query has run and no budget was reset.";
    }

    private async Task<string> RequestTimeWindowAsync(double lookbackHours, CancellationToken cancellationToken)
    {
        if (!double.IsFinite(lookbackHours) || lookbackHours <= 0 || lookbackHours > 720)
        {
            throw new ArgumentOutOfRangeException(nameof(lookbackHours), "Request a lookback greater than zero and at most720 hours (30 days).");
        }

        KustoAgentRunGrant pinned = Grant;
        if (!pinned.TimeWindowApproved)
        {
            throw new InvalidOperationException("No execution window is selected. execute_query will request the user's period before dispatch.");
        }

        DateTimeOffset start = pinned.EndUtc.AddHours(-lookbackHours);
        if (start >= pinned.StartUtc)
        {
            return $"That lookback is already inside the approved window: {pinned.StartUtc:O} to {pinned.EndUtc:O} (exclusive). No scope change or query was performed.";
        }

        if (approve is null || !await approve($"Extend the investigation lookback to {lookbackHours:N1} hours?\n\nCurrent UTC window: {pinned.StartUtc:O} to {pinned.EndUtc:O} (exclusive).\nRequested UTC window: {start:O} to {pinned.EndUtc:O} (exclusive).\n\nOnly the beginning of the query window changes. Targets, table mappings, query count, active time budget, sharing consent and per-query approvals are unchanged. No query will run as part of this approval.", cancellationToken).ConfigureAwait(false))
        {
            return $"The user declined the longer lookback. The approved UTC window remains {pinned.StartUtc:O} to {pinned.EndUtc:O}; do not query outside it.";
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (sync)
        {
            if (start < current.StartUtc)
            {
                current = Copy(current, current.Targets, current.TableScopes, start);
            }
        }

        return $"Approved query window: {Grant.StartUtc:O} to {Grant.EndUtc:O} (exclusive). Query and active-time budgets were not reset; no query has run.";
    }

    private async Task<string> ReadFunctionAsync(int targetIndex, string name, int offset, CancellationToken cancellationToken)
    {
        KustoDatabaseSchema schema = await loadSchema(GetTarget(targetIndex), cancellationToken).ConfigureAwait(false);
        KustoFunctionSchema function = schema.Functions.Single(function => function.Name == name);
        if (offset < 0 || offset > function.Body.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        string body = function.Body.Substring(offset, Math.Min(2_000, function.Body.Length - offset));
        return $"{function.Signature}\nBody offset {offset}; full length {function.Body.Length}.\n{body}";
    }
}
