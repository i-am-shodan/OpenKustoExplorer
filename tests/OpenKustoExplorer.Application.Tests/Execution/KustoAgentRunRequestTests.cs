using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;

namespace OpenKustoExplorer.Application.Tests.Execution;

/// <summary>
/// Verifies goals cannot mutate the independently approved target/time/sharing boundary.
/// </summary>
public sealed class KustoAgentRunRequestTests
{
    /// <summary>Verifies suggested question answers are snapshotted and survive portable frontend serialization.</summary>
    [Fact]
    public void QuestionSuggestionsRoundTripWithoutSharingMutableCollections()
    {
        List<string> options = ["Failed sign-ins", "All sign-ins", "Privileged accounts"];
        KustoAgentQuestion question = new("Which events should I investigate?", options);
        options.Clear();

        KustoAgentQuestion restored = KustoAgentQuestion.Read(question.ToJson());

        Assert.Equal(question.Question, restored.Question);
        Assert.Equal(["Failed sign-ins", "All sign-ins", "Privileged accounts"], restored.Options);
        Assert.Empty(KustoAgentQuestion.Read("A legacy free-text question?").Options);
    }

    /// <summary>Verifies questions cannot expand the suggestion count or accept ambiguous/oversized choices.</summary>
    [Fact]
    public void QuestionOptionsStayBoundedAndDistinct()
    {
        Assert.Throws<ArgumentException>(() => new KustoAgentQuestion("Choose one.", ["One"]));
        Assert.Throws<ArgumentException>(() => new KustoAgentQuestion("Choose one.", ["One", "Two", "Three", "Four"]));
        Assert.Throws<ArgumentException>(() => new KustoAgentQuestion("Choose one.", ["One", "one"]));
        Assert.Throws<ArgumentException>(() => new KustoAgentQuestion("Choose one.", ["One", new string('x', 161)]));
        Assert.Throws<ArgumentException>(() => KustoAgentQuestion.Read(new string('x', 32_769)));
    }

    /// <summary>
    /// Verifies grant snapshots preserve exact database identity and normalize UTC bounds.
    /// </summary>
    [Fact]
    public void GrantCapturesTargetsAndIndependentConsents()
    {
        KustoDataSourceTarget approved = KustoDataSourceTarget.CreateAdx(new Uri("https://cluster.kusto.windows.net"), "Events");
        List<KustoDataSourceTarget> targets = [approved];
        DateTimeOffset start = new(2026, 10, 18, 10, 0, 0, TimeSpan.FromHours(2));
        KustoAgentRunGrant grant = new(targets, start, start.AddHours(1));
        targets.Clear();

        Assert.True(grant.Allows(approved));
        Assert.False(grant.Allows(KustoDataSourceTarget.CreateAdx(approved.ClusterUri!, "events")));
        Assert.Equal(TimeSpan.Zero, grant.StartUtc.Offset);
        Assert.Equal(8, grant.StartUtc.Hour);
        Assert.False(grant.AutonomousQueries);
        Assert.False(grant.ShareResults);
    }

    /// <summary>
    /// Verifies empty targets authorize no databases and invalid windows/budgets are rejected.
    /// </summary>
    [Fact]
    public void InvalidRunBoundsAreRejected()
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateLocalhost("Scratch");
        DateTimeOffset start = DateTimeOffset.UnixEpoch;
        Assert.False(new KustoAgentRunGrant([], start, start.AddHours(1)).Allows(target));
        Assert.Throws<ArgumentException>(() => new KustoAgentRunGrant([target], start, start));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KustoAgentRunGrant([target], start, start.AddHours(1), maximumQueries: 101));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KustoAgentRunGrant([target], start, start.AddHours(1), activeTimeout: TimeSpan.FromHours(1)));
    }

    /// <summary>
    /// Verifies a request pins provider/model and preserves an explicitly resumed run identity.
    /// </summary>
    [Fact]
    public void RequestPinsItsRunAndProvider()
    {
        KustoAgentRunGrant grant = new(
            [KustoDataSourceTarget.CreateLocalhost("Scratch")],
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddHours(1));
        Guid runId = Guid.NewGuid();

        KustoAgentRunRequest request = new(" Inspect evidence ", grant, KustoAIProviderKind.OpenAI, " model ", runId);

        Assert.Equal(runId, request.RunId);
        Assert.Same(grant, request.Grant);
        Assert.Equal("Inspect evidence", request.Goal);
        Assert.Equal("model", request.Model);
        Assert.Equal(KustoAIProviderKind.OpenAI, request.ProviderKind);
    }
}
