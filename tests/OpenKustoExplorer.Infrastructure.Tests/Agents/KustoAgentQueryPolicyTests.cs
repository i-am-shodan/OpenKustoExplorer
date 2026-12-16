using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Kusto.Language;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>
/// Verifies query scope is enforced in the official syntax tree before any backend executes.
/// </summary>
public sealed class KustoAgentQueryPolicyTests
{
    private static readonly KustoDataSourceTarget Target = KustoDataSourceTarget.CreateAdx(new Uri("https://cluster.kusto.windows.net"), "Events");
    private static readonly KustoDatabaseSchema Schema = new(
        "cluster.kusto.windows.net",
        "Events",
        [new KustoTableSchema("Activity", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime), new KustoColumnSchema("Value", KustoScalarType.Text)])]);

    /// <summary>Verifies model-authored projections cannot become purported observed graph edges.</summary>
    [Fact]
    public void GraphObservationSourceRejectsDerivedIdentities()
    {
        const string Prefix = "let _startTime=datetime(2026-10-18); let _endTime=datetime(2026-10-19); ";
        KustoAgentQueryPolicy.ValidateGraphSource(Prefix + "Activity | where Timestamp >= _startTime | take 20");
        Assert.Throws<InvalidOperationException>(() => KustoAgentQueryPolicy.ValidateGraphSource(Prefix + "Activity | project Source='invented', Target='invented'"));
        Assert.Throws<InvalidOperationException>(() => KustoAgentQueryPolicy.ValidateGraphSource(Prefix + "Activity | extend Source='invented'"));
    }

    /// <summary>
    /// Verifies source predicates remain present even when the output hides timestamps.
    /// </summary>
    [Fact]
    public void ApprovedTableIsFilteredBeforeProjectionAndAggregation()
    {
        string executable = KustoAgentQueryPolicy.Prepare("Activity | summarize Events=count()", Target, Schema, CreateGrant());

        Assert.Contains("['Timestamp'] >= _startTime", executable, StringComparison.Ordinal);
        Assert.Contains("['Timestamp'] < _endTime", executable, StringComparison.Ordinal);
        Assert.Contains("summarize Events=count()", executable, StringComparison.Ordinal);
        string widgetBody = KustoAgentQueryPolicy.GetDashboardBody(executable);
        Assert.Contains("['Timestamp'] >= _startTime", widgetBody, StringComparison.Ordinal);
        Assert.DoesNotContain("let _startTime", widgetBody, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies a database grant alone does not implicitly choose a table or timestamp field.
    /// </summary>
    [Fact]
    public void MetadataOnlyGrantCannotExecuteDataQueries()
    {
        KustoAgentRunGrant metadata = new([Target], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1));

        Assert.Throws<UnauthorizedAccessException>(() => KustoAgentQueryPolicy.Prepare("Activity | take 1", Target, Schema, metadata));
    }

    /// <summary>
    /// Verifies unsupported access paths are rejected rather than normalized into trusted queries.
    /// </summary>
    /// <param name="query">The unapproved query form.</param>
    [Theory]
    [InlineData(".show tables")]
    [InlineData("let Data = Activity; Data | take 1")]
    [InlineData("cluster('other.kusto.windows.net').database('Events').Activity | take 1")]
    [InlineData("externaldata(Value:string)['https://external.example/data']")]
    [InlineData("Activity | evaluate python(typeof(*), 'print(1)')")]
    [InlineData("Activity | union *")]
    public void UnapprovedQueryFormsFailClosed(string query)
    {
        Assert.ThrowsAny<InvalidOperationException>(() => KustoAgentQueryPolicy.Prepare(query, Target, Schema, CreateGrant()));
    }

    private static KustoAgentRunGrant CreateGrant()
    {
        return new KustoAgentRunGrant(
            [Target],
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddHours(1),
            autonomousQueries: true,
            tableScopes: [new KustoAgentTableScope(Target, "Activity", "Timestamp")]);
    }
}
