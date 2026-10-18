using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Kusto.Language;

namespace OpenKustoExplorer.Infrastructure.Tests.Language;

/// <summary>
/// Verifies conservative AST-based Localhost/ADX federation planning.
/// </summary>
public sealed class KustoFederatedQueryPlannerTests
{
    /// <summary>
    /// Verifies a remote-only let expression is staged and a qualified Localhost table is rewritten by syntax span.
    /// </summary>
    [Fact]
    public void PlanExtractsRemoteLetAndRewritesLocalhostTable()
    {
        const string Query = """
            let Remote = cluster("https://remote.kusto.windows.net").database("Telemetry").Events
                | project Key, RemoteValue;
            cluster("localhost").database("Scratch").LocalRows
            | join kind=inner (Remote) on Key
            | project Key, LocalValue, RemoteValue
            """;
        KustoFederatedQueryPlanner planner = new();

        KustoFederatedQueryPlan plan = planner.Plan(Query, "Scratch");

        KustoFederatedRemoteLeg leg = Assert.Single(plan.RemoteLegs);
        Assert.Equal(new Uri("https://remote.kusto.windows.net"), leg.Request.ClusterUri);
        Assert.Equal("Telemetry", leg.Request.DatabaseName);
        Assert.Contains("| project Key, RemoteValue", leg.Request.QueryText, StringComparison.Ordinal);
        Assert.StartsWith("__oke_remote_0000_", leg.StagedTableName, StringComparison.Ordinal);
        Assert.Contains(
            $"let Remote = ['{leg.StagedTableName}'];",
            plan.LocalQueryText,
            StringComparison.Ordinal);
        Assert.Contains("['LocalRows']", plan.LocalQueryText, StringComparison.Ordinal);
        Assert.DoesNotContain("cluster(\"localhost\")", plan.LocalQueryText, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies a remote reference outside an isolated let expression is rejected.
    /// </summary>
    [Fact]
    public void PlanRejectsRemoteReferenceOutsideLet()
    {
        const string Query = """
            let Remote = cluster("https://remote.kusto.windows.net").database("Telemetry").Events | project Key;
            cluster("https://other.kusto.windows.net").database("Other").Rows | join (Remote) on Key
            """;
        KustoFederatedQueryPlanner planner = new();

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => planner.Plan(Query, "Scratch"));

        Assert.Contains("let expressions", exception.Message, StringComparison.Ordinal);
    }
}
