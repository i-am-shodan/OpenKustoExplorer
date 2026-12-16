namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Contains remote ADX legs and the rewritten final Localhost KQL.
/// </summary>
public sealed class KustoFederatedQueryPlan
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoFederatedQueryPlan"/> class.
    /// </summary>
    /// <param name="localDatabaseName">The Localhost database used for final execution.</param>
    /// <param name="localQueryText">The KQL rewritten to internal staging tables.</param>
    /// <param name="remoteLegs">Remote-only ADX legs in statement order.</param>
    /// <param name="membershipBindings">Tabular membership markers populated from remote results or local expressions.</param>
    public KustoFederatedQueryPlan(
        string localDatabaseName,
        string localQueryText,
        IEnumerable<KustoFederatedRemoteLeg> remoteLegs,
        IEnumerable<KustoFederatedMembershipBinding>? membershipBindings = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localDatabaseName);
        ArgumentException.ThrowIfNullOrWhiteSpace(localQueryText);
        ArgumentNullException.ThrowIfNull(remoteLegs);
        KustoFederatedRemoteLeg[] legs = remoteLegs.ToArray();
        LocalDatabaseName = localDatabaseName;
        LocalQueryText = localQueryText;
        RemoteLegs = Array.AsReadOnly(legs);
        MembershipBindings = Array.AsReadOnly((membershipBindings ?? []).ToArray());
    }

    /// <summary>Gets the Localhost database used for final execution.</summary>
    public string LocalDatabaseName { get; }

    /// <summary>Gets the KQL rewritten to internal Localhost staging tables.</summary>
    public string LocalQueryText { get; }

    /// <summary>Gets remote-only ADX legs in statement order.</summary>
    public IReadOnlyList<KustoFederatedRemoteLeg> RemoteLegs { get; }

    /// <summary>Gets tabular membership markers populated from remote results or local expressions.</summary>
    public IReadOnlyList<KustoFederatedMembershipBinding> MembershipBindings { get; }
}
