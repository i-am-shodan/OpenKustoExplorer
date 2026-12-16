using System.Text;
using System.Text.Json.Nodes;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Portable.Assistance;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>
/// Verifies shared transport/checkpoint codecs preserve consent and typed evidence without execution.
/// </summary>
public sealed class KustoAgentRunJsonTests
{
    /// <summary>Verifies query artifacts, task receipts and metadata-only time state survive transport and checkpoints.</summary>
    [Fact]
    public void GoalArtifactsRoundTripWithoutInventingExecutionOrTimeApproval()
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateLocalhost("Scratch");
        KustoAgentRunGrant grant = new([target], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), timeWindowApproved: false);
        KustoAgentRunRequest request = new("Write KQL.", grant, KustoAIProviderKind.AzureOpenAI, "synthetic", keepHistory: true);
        KustoAgentQueryProposal query = new(Guid.NewGuid(), target, "Daily events", "Events | count");
        KustoAgentTask task = new("query", "Write KQL", KustoAgentTaskKind.Query, ArtifactId: query.Id.ToString("D"));
        KustoAgentRunResult result = new(request.RunId, "Locally validated; not executed.", [], queries: [query], tasks: [task]);
        KustoAgentRunCheckpoint checkpoint = new(request, result, "Completed", DateTimeOffset.UnixEpoch, TimeSpan.FromMinutes(5), 0, 0, 0);

        KustoAgentRunCheckpoint restored = KustoAgentCheckpointJson.Read(KustoAgentCheckpointJson.Write(checkpoint));

        Assert.False(restored.Request.Grant.TimeWindowApproved);
        Assert.False(restored.Result.IsPartial);
        Assert.Empty(restored.Result.Evidence);
        Assert.Equal(task, Assert.Single(restored.Result.Tasks));
        KustoAgentQueryProposal retained = Assert.Single(restored.Result.Queries);
        Assert.Equal(target, retained.Target);
        Assert.Equal(query.QueryText, retained.QueryText);
        Assert.Null(retained.EvidenceId);
        Assert.Contains(query.Id.ToString("D"), restored.Result.DescribeGoal(), StringComparison.Ordinal);
        Assert.Contains(query.QueryText, restored.Result.DescribeGoal(query.Id.ToString("D")), StringComparison.Ordinal);
    }

    /// <summary>Verifies old investigation checkpoints remain readable while new incomplete tasks cannot masquerade as success.</summary>
    [Fact]
    public void LegacyPayloadsRemainReadableAndMissingDeliverablesRemainPartial()
    {
        KustoAgentRunResult result = new(Guid.NewGuid(), "Missing query.", [], tasks: [new("query", "Write KQL", KustoAgentTaskKind.Query)]);
        JsonObject payload = Assert.IsType<JsonObject>(JsonNode.Parse(KustoAgentRunJson.WriteResult(result)));
        payload["partial"] = false;

        Assert.True(KustoAgentRunJson.ReadResult(Encoding.UTF8.GetBytes(payload.ToJsonString())).IsPartial);
        payload.Remove("tasks");
        payload.Remove("queries");
        payload["version"] = 1;
        KustoAgentRunResult legacy = KustoAgentRunJson.ReadResult(Encoding.UTF8.GetBytes(payload.ToJsonString()));
        Assert.Empty(legacy.Tasks);
        Assert.Empty(legacy.Queries);
        Assert.False(legacy.IsPartial);
    }

    /// <summary>Verifies new metadata-only requests cannot silently acquire legacy time approval by omitting the new field.</summary>
    [Fact]
    public void MissingTimeApprovalIsRejectedExceptForLegacyInvestigationRequests()
    {
        KustoAgentRunRequest request = new("Write KQL.", new KustoAgentRunGrant([], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), timeWindowApproved: false), KustoAIProviderKind.OpenAI, "synthetic");
        JsonObject payload = Assert.IsType<JsonObject>(JsonNode.Parse(KustoAgentRunJson.WriteRequest(request)));
        payload.Remove("timeWindowApproved");

        Assert.Throws<InvalidDataException>(() => KustoAgentRunJson.ReadRequest(Encoding.UTF8.GetBytes(payload.ToJsonString())));
        payload["version"] = 1;
        Assert.True(KustoAgentRunJson.ReadRequest(Encoding.UTF8.GetBytes(payload.ToJsonString())).Grant.TimeWindowApproved);
    }

    /// <summary>Verifies exact scopes and independent consent survive the wire format.</summary>
    [Fact]
    public void RequestRoundTripsWithoutAddingPermissions()
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateLocalhost("Scratch");
        KustoAgentRunGrant grant = new(
            [target],
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddHours(1),
            tableScopes: [new KustoAgentTableScope(target, "Events", "Timestamp")]);
        KustoAgentRunRequest original = new("Inspect evidence.", grant, KustoAIProviderKind.AzureOpenAI, "model", clientCapabilities: ["workspace.process"]);

        KustoAgentRunRequest restored = KustoAgentRunJson.ReadRequest(KustoAgentRunJson.WriteRequest(original));

        Assert.Equal(original.RunId, restored.RunId);
        Assert.False(restored.Grant.ShareResults);
        Assert.False(restored.Grant.AutonomousQueries);
        Assert.Equal(target, Assert.Single(restored.Grant.Targets));
        Assert.Equal("Timestamp", Assert.Single(restored.Grant.TableScopes).TimestampColumn);
        Assert.Equal(["workspace.process"], restored.ClientCapabilities);
    }

    /// <summary>Verifies portable extension content and per-run pins do not carry imported authority.</summary>
    [Fact]
    public void ExtensionPackageAndRunPinsRoundTripWithoutTrust()
    {
        KustoAgentSkillPackage package = new("inspect-payload", new Dictionary<string, string> { ["SKILL.md"] = "---\nname: inspect-payload\ndescription: Inspect retained JSON.\n---\nUse bounded tools.\n" });
        string exported = KustoAgentExtensionJson.WriteSkill(package);
        KustoAgentSkillPackage restored = KustoAgentExtensionJson.ReadSkill(exported);
        KustoAgentRunGrant grant = new([], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1));
        KustoAgentRunRequest request = new("Inspect JSON.", grant, KustoAIProviderKind.AzureOpenAI, "model", extensions: [new("skill/inspect-payload", package.ContentHash)]);

        KustoAgentRunRequest run = KustoAgentRunJson.ReadRequest(KustoAgentRunJson.WriteRequest(request));

        Assert.Equal(package.ContentHash, restored.ContentHash);
        Assert.Equal(request.Extensions, run.Extensions);
        Assert.DoesNotContain("trusted", exported, StringComparison.Ordinal);
        Assert.Empty(run.Grant.Targets);
    }

    /// <summary>Verifies typed values, null identity, and result limits are retained.</summary>
    [Fact]
    public void ResultRoundTripsTypedEvidenceAndCompleteness()
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateLocalhost("Scratch");
        KustoQueryResult result = new(
            [new KustoResultTable("Result", [new KustoResultColumn("Value", "long")], [new KustoResultRow([new KustoResultValue("42", "42", false)])])],
            TimeSpan.FromMilliseconds(1),
            completeness: KustoQueryResultCompleteness.RecordLimitReached);
        KustoAgentQueryEvidence evidence = new(Guid.NewGuid(), target, "Events | count", DateTimeOffset.UnixEpoch, result, null);
        KustoAgentRunResult original = new(Guid.NewGuid(), "Partial evidence.", [evidence], isPartial: true);

        KustoAgentRunResult restored = KustoAgentRunJson.ReadResult(KustoAgentRunJson.WriteResult(original));

        Assert.True(restored.IsPartial);
        Assert.Equal(original.RunId, restored.RunId);
        KustoAgentQueryEvidence retained = Assert.Single(restored.Evidence);
        Assert.Equal("42", retained.Result!.Tables[0].Rows[0].ResultValues[0].RawJson);
        Assert.Equal(KustoQueryResultCompleteness.RecordLimitReached, retained.Result.Completeness);
    }
}
