using OpenKustoExplorer.Application.Connections;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>
/// Pins independently approved targets, time bounds, execution limits, and result-sharing consent.
/// </summary>
public sealed class KustoAgentRunGrant
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentRunGrant"/> class.
    /// </summary>
    /// <param name="targets">The exact databases approved for this run.</param>
    /// <param name="startUtc">The inclusive beginning of the approved time window.</param>
    /// <param name="endUtc">The exclusive end of the approved time window.</param>
    /// <param name="autonomousQueries">Whether bounded queries may run without individual approval.</param>
    /// <param name="shareResults">Whether bounded query results may enter model context.</param>
    /// <param name="maximumQueries">The hard limit on actual query requests.</param>
    /// <param name="activeTimeout">The active run deadline, defaulting to ten minutes.</param>
    /// <param name="tableScopes">Explicit table and timestamp-column approvals; empty permits metadata only.</param>
    /// <param name="timeWindowApproved">Whether the UTC bounds authorize execution; false permits metadata/authoring until the user chooses a window.</param>
    public KustoAgentRunGrant(
        IEnumerable<KustoDataSourceTarget> targets,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        bool autonomousQueries = false,
        bool shareResults = false,
        int maximumQueries = 50,
        TimeSpan? activeTimeout = null,
        IEnumerable<KustoAgentTableScope>? tableScopes = null,
        bool timeWindowApproved = true)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumQueries);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumQueries, 100);

        KustoDataSourceTarget[] captured = targets.Distinct().ToArray();
        if (captured.Length > 32 || captured.Any(target => target is null))
        {
            throw new ArgumentException("Approve at most 32 explicit database targets; empty permits local-context-only work.", nameof(targets));
        }

        if (endUtc <= startUtc)
        {
            throw new ArgumentException("The approved end time must follow its start time.", nameof(endUtc));
        }

        TimeSpan timeout = activeTimeout ?? TimeSpan.FromMinutes(10);
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(30))
        {
            throw new ArgumentOutOfRangeException(nameof(activeTimeout));
        }

        Targets = Array.AsReadOnly(captured);
        KustoAgentTableScope[] capturedTables = tableScopes?.ToArray() ?? [];
        if (capturedTables.Any(table => table is null || !Targets.Contains(table.Target))
            || capturedTables.Select(table => (table.Target, table.TableName)).Distinct().Count() != capturedTables.Length)
        {
            throw new ArgumentException("Table scopes must be unique and belong to approved targets.", nameof(tableScopes));
        }

        TableScopes = Array.AsReadOnly(capturedTables);
        StartUtc = startUtc.ToUniversalTime();
        EndUtc = endUtc.ToUniversalTime();
        AutonomousQueries = autonomousQueries;
        ShareResults = shareResults;
        MaximumQueries = maximumQueries;
        ActiveTimeout = timeout;
        TimeWindowApproved = timeWindowApproved;
    }

    /// <summary>Gets the immutable approved database targets.</summary>
    public IReadOnlyList<KustoDataSourceTarget> Targets { get; }

    /// <summary>Gets the explicitly approved table/time mappings.</summary>
    public IReadOnlyList<KustoAgentTableScope> TableScopes { get; }

    /// <summary>Gets the inclusive UTC time bound.</summary>
    public DateTimeOffset StartUtc { get; }

    /// <summary>Gets the exclusive UTC time bound.</summary>
    public DateTimeOffset EndUtc { get; }

    /// <summary>Gets a value indicating whether bounded queries may execute without individual approval.</summary>
    public bool AutonomousQueries { get; }

    /// <summary>Gets a value indicating whether bounded result sharing is independently approved.</summary>
    public bool ShareResults { get; }

    /// <summary>Gets the hard query-request limit.</summary>
    public int MaximumQueries { get; }

    /// <summary>Gets the active run deadline.</summary>
    public TimeSpan ActiveTimeout { get; }

    /// <summary>Gets a value indicating whether an actual execution window has been independently selected.</summary>
    public bool TimeWindowApproved { get; }

    /// <summary>Checks exact target membership without expanding the grant.</summary>
    /// <param name="target">The requested target.</param>
    /// <returns>Whether the approved target list contains this database.</returns>
    public bool Allows(KustoDataSourceTarget target) => Targets.Contains(target);
}
