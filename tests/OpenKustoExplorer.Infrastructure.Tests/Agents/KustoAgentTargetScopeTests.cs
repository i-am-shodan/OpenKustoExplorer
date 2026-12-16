using Microsoft.Extensions.AI;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Domain.Schema;
using OpenKustoExplorer.Kusto.Language;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>Verifies run-local connections do not implicitly grant row access or reset execution budgets.</summary>
public sealed class KustoAgentTargetScopeTests
{
    /// <summary>Verifies metadata then exact table/time approval is required and no persistent connection is changed.</summary>
    /// <returns>A task that completes after the effective immutable scope is checked.</returns>
    [Fact]
    public async Task DiscoveryAndRowsNeedDistinctApprovalsAndKeepOriginalBounds()
    {
        KustoAgentRunGrant original = new([], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1), maximumQueries: 3);
        List<string> decisions = [];
        KustoAgentTargetScope scope = new(
            original,
            (_, _) => Task.FromResult(new KustoDatabaseSchema("cluster.kusto.windows.net", "Security", [new KustoTableSchema("Events", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime)])])),
            (_, _) => Task.FromResult<IReadOnlyList<KustoDatabaseInfo>>([new("Security", "Security")]),
            (detail, _) =>
            {
                decisions.Add(detail);
                return Task.FromResult(true);
            });
        AIFunction connect = scope.CreateTools().Single(tool => tool.Name == "connect_cluster");
        await connect.InvokeAsync(new AIFunctionArguments { ["clusterUrl"] = "https://cluster.kusto.windows.net" });
        KustoDataSourceTarget target = scope.GetTarget(0);
        KustoDatabaseSchema schema = new("cluster.kusto.windows.net", "Security", [new KustoTableSchema("Events", [new KustoColumnSchema("Timestamp", KustoScalarType.DateTime)])]);
        Assert.Throws<UnauthorizedAccessException>(() => KustoAgentQueryPolicy.Prepare("Events | take 1", target, schema, scope.Grant));
        AIFunction expand = scope.CreateTools().Single(tool => tool.Name == "request_query_scope");

        await expand.InvokeAsync(new AIFunctionArguments { ["targetIndex"] = 0, ["tableName"] = "Events", ["timestampColumn"] = "Timestamp" });

        Assert.Equal(2, decisions.Count);
        Assert.Contains("metadata only", decisions[0], StringComparison.Ordinal);
        Assert.Single(scope.Grant.TableScopes);
        Assert.Equal(original.StartUtc, scope.Grant.StartUtc);
        Assert.Equal(original.EndUtc, scope.Grant.EndUtc);
        Assert.Equal(3, scope.Grant.MaximumQueries);
        Assert.False(scope.Grant.ShareResults);
        Assert.Single(scope.Connections);
        Assert.Empty(original.Targets);
        Assert.Contains("Timestamp", KustoAgentQueryPolicy.Prepare("Events | take 1", target, schema, scope.Grant), StringComparison.Ordinal);
    }

    /// <summary>Verifies the agent can request a longer lookback without resetting other permissions or budgets.</summary>
    /// <param name="approved">The user's independent time-scope decision.</param>
    /// <returns>A task that completes after the scope expansion decision.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LongerLookbackRequiresApprovalAndPreservesOtherBounds(bool approved)
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateAdx(new Uri("https://cluster.kusto.windows.net"), "Security");
        KustoAgentRunGrant original = new([target], DateTimeOffset.UnixEpoch.AddDays(6), DateTimeOffset.UnixEpoch.AddDays(7), autonomousQueries: true, shareResults: true, maximumQueries: 3, tableScopes: [new(target, "Events", "Timestamp")]);
        int decisions = 0;
        KustoAgentTargetScope scope = new(original, (_, _) => throw new InvalidOperationException("Changing time bounds must not fetch data."), approve: (detail, _) =>
        {
            decisions++;
            Assert.Contains("168.0 hours", detail, StringComparison.Ordinal);
            Assert.Contains("No query will run", detail, StringComparison.Ordinal);
            return Task.FromResult(approved);
        });
        AIFunction tool = scope.CreateTools().Single(function => function.Name == "request_time_window");

        await tool.InvokeAsync(new AIFunctionArguments { ["lookbackHours"] = 168d });

        Assert.Equal(1, decisions);
        Assert.Equal(approved ? DateTimeOffset.UnixEpoch : original.StartUtc, scope.Grant.StartUtc);
        Assert.Equal(original.EndUtc, scope.Grant.EndUtc);
        Assert.Equal(original.MaximumQueries, scope.Grant.MaximumQueries);
        Assert.Equal(original.ActiveTimeout, scope.Grant.ActiveTimeout);
        Assert.Equal(original.Targets, scope.Grant.Targets);
        Assert.Equal(original.TableScopes, scope.Grant.TableScopes);
        Assert.True(scope.Grant.AutonomousQueries);
        Assert.True(scope.Grant.ShareResults);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddDays(6), original.StartUtc);
    }

    /// <summary>Verifies invalid lookbacks are rejected before any approval or data access.</summary>
    /// <param name="hours">The invalid requested lookback.</param>
    /// <returns>A task that completes after validation rejects the request.</returns>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(721)]
    [InlineData(double.NaN)]
    public async Task InvalidLookbacksCannotChangeTheGrant(double hours)
    {
        KustoAgentRunGrant original = new([], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1));
        KustoAgentTargetScope scope = new(original, (_, _) => throw new InvalidOperationException("No schema request is allowed."), approve: (_, _) => throw new InvalidOperationException("Invalid scope must not reach approval."));
        AIFunction tool = scope.CreateTools().Single(function => function.Name == "request_time_window");

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => tool.InvokeAsync(new AIFunctionArguments { ["lookbackHours"] = hours }).AsTask());

        Assert.Same(original, scope.Grant);
    }
}
