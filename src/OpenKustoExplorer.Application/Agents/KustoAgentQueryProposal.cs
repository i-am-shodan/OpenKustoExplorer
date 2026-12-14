using OpenKustoExplorer.Application.Connections;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>Contains complete locally validated KQL for an exact target, without applying or executing it.</summary>
public sealed class KustoAgentQueryProposal
{
    /// <summary>Initializes a new instance of the <see cref="KustoAgentQueryProposal"/> class.</summary>
    /// <param name="id">The stable proposal identifier.</param>
    /// <param name="target">The schema-validation and intended execution target.</param>
    /// <param name="title">The bounded user-facing title.</param>
    /// <param name="queryText">The complete locally validated query.</param>
    /// <param name="evidenceId">An optional exact successful preview receipt, never inferred execution.</param>
    public KustoAgentQueryProposal(Guid id, KustoDataSourceTarget target, string title, string queryText, Guid? evidenceId = null)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        if (title.Length > 160 || queryText.Length > 16_384 || evidenceId == Guid.Empty)
        {
            throw new ArgumentException("The query proposal exceeds its bounds or has an invalid preview receipt.", nameof(queryText));
        }

        Id = id;
        Target = target;
        Title = title.Trim();
        QueryText = queryText;
        EvidenceId = evidenceId;
    }

    /// <summary>Gets the stable proposal identifier.</summary>
    public Guid Id { get; }

    /// <summary>Gets the pinned target, independent of subsequent tab selection.</summary>
    public KustoDataSourceTarget Target { get; }

    /// <summary>Gets the user-facing title.</summary>
    public string Title { get; }

    /// <summary>Gets the complete locally validated KQL.</summary>
    public string QueryText { get; }

    /// <summary>Gets the optional exact executed preview receipt.</summary>
    public Guid? EvidenceId { get; }

    /// <summary>Gets the distinction between local validation and actual execution.</summary>
    public string ValidationSummary => EvidenceId is null ? "Schema-validated; not executed." : "Schema-validated with an executed preview.";
}
