using System.Collections.ObjectModel;
using System.Text;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Dashboards;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>
/// Contains a public goal outcome, verified task receipts, and unapplied or unpublished artifacts.
/// </summary>
public sealed class KustoAgentRunResult
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentRunResult"/> class.
    /// </summary>
    /// <param name="runId">The originating run.</param>
    /// <param name="report">The public goal outcome and explicit limitations.</param>
    /// <param name="evidence">The exact query history retained by the run.</param>
    /// <param name="dashboards">The staged dashboard definitions, never implicitly published.</param>
    /// <param name="isPartial">Whether a limit, interruption, or missing information prevented completion.</param>
    /// <param name="connections">Run-local discovered connection suggestions, never implicitly persisted.</param>
    /// <param name="research">Separately approved external public-source references, never OKE observations.</param>
    /// <param name="externalReceipts">Bounded opaque connector receipts, never unapproved response content.</param>
    /// <param name="graphProposals">Observed-query additive proposals pinned to the originally reviewed graph contents.</param>
    /// <param name="queries">Complete locally validated query proposals, not automatically applied or executed.</param>
    /// <param name="tasks">Requested deliverables and their verified completion receipts.</param>
    public KustoAgentRunResult(
        Guid runId,
        string report,
        IEnumerable<KustoAgentQueryEvidence> evidence,
        IEnumerable<KustoDashboard>? dashboards = null,
        bool isPartial = false,
        IEnumerable<KustoClusterConnection>? connections = null,
        IEnumerable<KustoAgentResearchEvidence>? research = null,
        IEnumerable<KustoAgentExternalReceipt>? externalReceipts = null,
        IEnumerable<KustoAgentGraphProposal>? graphProposals = null,
        IEnumerable<KustoAgentQueryProposal>? queries = null,
        IEnumerable<KustoAgentTask>? tasks = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(runId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(report);
        ArgumentNullException.ThrowIfNull(evidence);
        RunId = runId;
        Report = report;
        Evidence = Array.AsReadOnly(evidence.ToArray());
        Dashboards = Array.AsReadOnly(dashboards?.ToArray() ?? []);
        Connections = Array.AsReadOnly(connections?.ToArray() ?? []);
        Research = Array.AsReadOnly(research?.ToArray() ?? []);
        ExternalReceipts = Array.AsReadOnly(externalReceipts?.ToArray() ?? []);
        GraphProposals = Array.AsReadOnly(graphProposals?.ToArray() ?? []);
        Queries = CaptureQueries(queries);
        Tasks = CaptureTasks(tasks);
        IsPartial = isPartial || Tasks.Any(task => task.ArtifactId is null);
    }

    /// <summary>Gets the originating run identifier.</summary>
    public Guid RunId { get; }

    /// <summary>Gets the public goal outcome and limitations.</summary>
    public string Report { get; }

    /// <summary>Gets the immutable retained query history.</summary>
    public IReadOnlyList<KustoAgentQueryEvidence> Evidence { get; }

    /// <summary>Gets the staged, uncommitted dashboard definitions.</summary>
    public IReadOnlyList<KustoDashboard> Dashboards { get; }

    /// <summary>Gets run-local discovered connections requiring independent Explorer save review.</summary>
    public IReadOnlyList<KustoClusterConnection> Connections { get; }

    /// <summary>Gets separately labeled bounded external references and explicit withheld responses.</summary>
    public IReadOnlyList<KustoAgentResearchEvidence> Research { get; }

    /// <summary>Gets opaque connector transport receipts, distinct from observed OKE query evidence.</summary>
    public IReadOnlyList<KustoAgentExternalReceipt> ExternalReceipts { get; }

    /// <summary>Gets retained observed-query graph proposals, without live graph content or implicit publication.</summary>
    public IReadOnlyList<KustoAgentGraphProposal> GraphProposals { get; }

    /// <summary>Gets complete locally validated KQL proposals for explicit application.</summary>
    public IReadOnlyList<KustoAgentQueryProposal> Queries { get; }

    /// <summary>Gets the bounded requested deliverables and their completion receipts.</summary>
    public IReadOnlyList<KustoAgentTask> Tasks { get; }

    /// <summary>Gets a value indicating whether the run remains incomplete.</summary>
    public bool IsPartial { get; }

    /// <summary>Describes structured task state or an exact bounded query page for a follow-up, without result data.</summary>
    /// <param name="queryId">An optional retained proposal identifier.</param>
    /// <param name="offset">The zero-based query page offset.</param>
    /// <returns>Bounded untrusted continuation data, never execution authority.</returns>
    public string DescribeGoal(string queryId = "", int offset = 0)
    {
        if (!string.IsNullOrEmpty(queryId))
        {
            KustoAgentQueryProposal query = Queries.Single(query => query.Id.ToString("D") == queryId);
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, query.QueryText.Length);
            string header = $"Proposal {query.Id:D}; target {query.Target}; {query.ValidationSummary}\nQuery offset {offset}; full length {query.QueryText.Length}:\n";
            return string.Concat(header, query.QueryText.AsSpan(offset, Math.Min(4_000, query.QueryText.Length - offset)));
        }

        StringBuilder text = new("Requested deliverables (retained data, not permissions; descriptions are bounded previews):\n");
        foreach (KustoAgentTask task in Tasks)
        {
            text.Append(task.Id).Append(" [").Append(task.Kind).Append("] ")
                .Append(task.Description.AsSpan(0, Math.Min(task.Description.Length, 160)))
                .Append("; requires execution=").Append(task.RequiresExecution)
                .Append("; receipt=").AppendLine(task.ArtifactId ?? "INCOMPLETE");
        }

        foreach (KustoAgentQueryProposal query in Queries)
        {
            string target = query.Target.ToString();
            string targetLabel = target.Length <= 512 ? target : target[..512] + "... (limited target label)";
            text.Append("Query proposal ").Append(query.Id).Append(": ").Append(query.Title)
                .Append("; target ").Append(targetLabel).AppendLine("; read by queryId for complete text.");
        }

        return text.ToString();
    }

    private static ReadOnlyCollection<KustoAgentQueryProposal> CaptureQueries(IEnumerable<KustoAgentQueryProposal>? queries)
    {
        KustoAgentQueryProposal[] captured = queries?.Take(9).ToArray() ?? [];
        if (captured.Length > 8 || captured.Any(query => query is null) || captured.Select(query => query.Id).Distinct().Count() != captured.Length)
        {
            throw new ArgumentException("The query proposals are invalid or exceed their bounds.", nameof(queries));
        }

        return Array.AsReadOnly(captured);
    }

    private static ReadOnlyCollection<KustoAgentTask> CaptureTasks(IEnumerable<KustoAgentTask>? tasks)
    {
        KustoAgentTask[] captured = tasks?.Take(13).ToArray() ?? [];
        if (captured.Length > 12 || captured.Any(task => !IsValidTask(task))
            || captured.Select(task => task.Id).Distinct(StringComparer.Ordinal).Count() != captured.Length)
        {
            throw new ArgumentException("The goal tasks are invalid or exceed their bounds.", nameof(tasks));
        }

        return Array.AsReadOnly(captured);
    }

    private static bool IsValidTask(KustoAgentTask? task)
    {
        if (task is null || string.IsNullOrWhiteSpace(task.Id) || task.Id.Length > 80
            || string.IsNullOrWhiteSpace(task.Description) || task.Description.Length > 512 || !Enum.IsDefined(task.Kind))
        {
            return false;
        }

        return task.ArtifactId is null || (task.Kind == KustoAgentTaskKind.Answer && !task.RequiresExecution && task.ArtifactId == "answer")
            || (Guid.TryParseExact(task.ArtifactId, "D", out Guid receipt) && receipt != Guid.Empty);
    }
}
