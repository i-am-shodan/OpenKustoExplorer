using System.Text.Json;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Workbench;

/// <summary>Verifies selected immutable tab context and full-cell processing do not reinterpret UI state.</summary>
public sealed class KustoWorkspaceSnapshotServiceTests
{
    /// <summary>Verifies unauthorized searches/cells reveal neither text nor counts.</summary>
    /// <returns>A task that completes after denial assertions.</returns>
    [Fact]
    public async Task ScopeAndSharingAreIndependent()
    {
        KustoAgentWorkspaceTab tab = CreateTab();
        KustoWorkspaceSnapshotService denied = new([tab], false, false);
        KustoWorkspaceSnapshotService resultsOnly = new([tab], false, true);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => denied.InvokeAsync("workspace.search", "{}"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => resultsOnly.InvokeAsync("workspace.read", Arguments(tab.Id)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => resultsOnly.InvokeAsync("workspace.result", Arguments(Guid.NewGuid())));
        Assert.Equal("[]", await resultsOnly.InvokeAsync("workspace.search", "{\"query\":\"SensitiveEditorText\"}"));
    }

    /// <summary>Verifies captured query provenance differs from editor text and raw values are not preview inputs.</summary>
    /// <returns>A task that completes after nested data is extracted.</returns>
    [Fact]
    public async Task FullCellProcessingPinsItsExecution()
    {
        KustoAgentWorkspaceTab tab = CreateTab();
        KustoWorkspaceSnapshotService snapshot = new([tab], true, true);

        string text = await snapshot.InvokeAsync("workspace.read", Arguments(tab.Id));
        string derived = await snapshot.InvokeAsync("workspace.process", Arguments(tab.Id, ",\"operation\":\"json\",\"path\":[\"answer\"]"));

        using JsonDocument query = JsonDocument.Parse(text);
        using JsonDocument value = JsonDocument.Parse(derived);
        Assert.Equal("SensitiveEditorText | count", query.RootElement.GetProperty("editorText").GetString());
        Assert.Equal("Activity | take 1", query.RootElement.GetProperty("executedQuery").GetString());
        Assert.Equal(tab.ExecutionId, value.RootElement.GetProperty("executionId").GetGuid());
        Assert.Equal("42", value.RootElement.GetProperty("derived").GetString());
        Assert.Equal("RecordLimitReached", value.RootElement.GetProperty("completeness").GetString());
    }

    private static string Arguments(Guid id, string extra = "") => $"{{\"tabId\":\"{id:D}\",\"row\":0,\"column\":0{extra}}}";

    private static KustoAgentWorkspaceTab CreateTab()
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateLocalhost("Local");
        KustoResultTable table = new(
            "Primary",
            [new KustoResultColumn("Payload", "string")],
            [new KustoResultRow(["{\"padding\":\"" + new string('x', 2_000) + "\",\"answer\":42}"])]);
        return new KustoAgentWorkspaceTab(
            Guid.NewGuid(),
            "Captured tab",
            "SensitiveEditorText | count",
            target,
            Guid.NewGuid(),
            target,
            "Activity | take 1",
            table,
            KustoQueryResultCompleteness.RecordLimitReached);
    }
}
