using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>Verifies durable opt-in recovery never turns pending receipts into silent replay.</summary>
public sealed class KustoAgentRunJournalTests
{
    /// <summary>Verifies restart restores original budgets and explicit unknown outcomes without any execution.</summary>
    /// <returns>A task that completes after restore, active-lock denial and deletion.</returns>
    [Fact]
    public async Task RestartReconcilesPendingDispatchAndRetainsOriginalBudgets()
    {
        string root = Path.Combine(Path.GetTempPath(), "OKE-AgentJournal-" + Guid.NewGuid().ToString("N"));
        try
        {
            using KustoAgentRunJournal journal = new(root);
            KustoAgentRunRequest request = new("Inspect evidence.", new KustoAgentRunGrant([], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1)), KustoAIProviderKind.OpenAI, "model", keepHistory: true);
            KustoAgentQueryEvidence pending = new(Guid.NewGuid(), KustoDataSourceTarget.CreateLocalhost("Scratch"), "Events | count", DateTimeOffset.UnixEpoch, null, "Dispatch pending.", KustoAgentQueryOutcome.Pending);
            KustoAgentQueryProposal query = new(Guid.NewGuid(), pending.Target, "Events", "Events | count");
            KustoAgentTask task = new("query", "Write KQL", KustoAgentTaskKind.Query, ArtifactId: query.Id.ToString("D"));
            KustoAgentRunCheckpoint checkpoint = new(request, new KustoAgentRunResult(request.RunId, "Awaiting receipt.", [pending], isPartial: true, queries: [query], tasks: [task]), "Query", DateTimeOffset.UnixEpoch, TimeSpan.FromMinutes(7), 1, 2, 3);
            await journal.SaveAsync(checkpoint);
            using KustoAgentRunJournal restarted = new(root);

            KustoAgentRunCheckpoint loaded = Assert.IsType<KustoAgentRunCheckpoint>(await restarted.LoadAsync(request.RunId));

            Assert.Equal(KustoAgentQueryOutcome.Unknown, Assert.Single(loaded.Result.Evidence).Outcome);
            Assert.Equal(query.QueryText, Assert.Single(loaded.Result.Queries).QueryText);
            Assert.Equal(task, Assert.Single(loaded.Result.Tasks));
            Assert.Equal(1, loaded.QueryReservations);
            Assert.Equal(2, loaded.ResearchReservations);
            Assert.Equal(3, loaded.ExternalReservations);
            Assert.Equal(TimeSpan.FromMinutes(7), loaded.RemainingActiveTime);
            Assert.Single(await restarted.GetAsync());
            using (IDisposable active = restarted.Acquire(request.RunId))
            {
                await Assert.ThrowsAsync<IOException>(() => restarted.DeleteAsync(request.RunId));
            }

            await restarted.DeleteAsync(request.RunId);
            Assert.Null(await restarted.LoadAsync(request.RunId));
            Assert.Empty(await restarted.GetAsync());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
