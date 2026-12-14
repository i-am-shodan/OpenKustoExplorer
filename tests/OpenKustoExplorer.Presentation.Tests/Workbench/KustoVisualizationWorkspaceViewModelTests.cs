using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Workbench;

/// <summary>Verifies gallery browsing never executes, overwrites or implicitly renders a query.</summary>
public sealed class KustoVisualizationWorkspaceViewModelTests
{
    /// <summary>Verifies a rendered chart collapses the picker and changing charts remains an explicit local action.</summary>
    [Fact]
    public void RenderedChartCollapsesPickerAndCanReopenIt()
    {
        List<KustoVisualizationKind> renders = [];
        KustoVisualizationWorkspaceViewModel workspace = new(renders.Add, (_, _) => { });
        Guid owner = Guid.NewGuid();
        KustoResultTable table = CreateTimeTable();
        workspace.Update(owner, table, null, false);
        Assert.True(workspace.IsPickerVisible);
        workspace.ShowExample = true;
        Assert.True(KustoVisualizationViewModel.TryCreate(table, new(KustoVisualizationKind.LineChart), out KustoVisualizationViewModel? chart, out string message), message);
        Assert.NotNull(chart);

        workspace.Update(owner, table, chart, false);

        Assert.False(workspace.IsPickerVisible);
        Assert.False(workspace.ShowExample);
        Assert.Equal(KustoVisualizationKind.LineChart, workspace.SelectedChoice.Kind);
        workspace.ChangeVisualizationCommand.Execute(null);
        Assert.True(workspace.IsPickerVisible);
        Assert.Empty(renders);
        workspace.Update(owner, table, chart, false);
        Assert.True(workspace.IsPickerVisible);
        workspace.Update(Guid.NewGuid(), null, null, false);
        Assert.True(workspace.IsPickerVisible);
        workspace.Update(owner, table, chart, false);
        Assert.False(workspace.IsPickerVisible);
    }

    /// <summary>Verifies a chart proposal is reviewed and applied without creating or rerunning a query.</summary>
    /// <returns>A task that completes after the fake provider returns a recommendation.</returns>
    [Fact]
    public async Task SuggestionRequiresExplicitApplicationToTheSameResult()
    {
        List<KustoVisualization> applied = [];
        KustoVisualizationWorkspaceViewModel workspace = new(
            _ => Assert.Fail("A chart-only proposal must use its reviewed roles."),
            (_, _) => Assert.Fail("A chart suggestion must not open a query."),
            suggestVisualization: (_, _) => Task.FromResult(new KustoCopilotReply("A time chart fits these columns.", null, null, new(KustoVisualizationKind.TimeChart, xColumn: "Timestamp", yColumns: ["Value"]))),
            applyVisualization: applied.Add);
        workspace.Update(Guid.NewGuid(), CreateTimeTable(), null, false);

        await workspace.SuggestChartCommand.ExecuteAsync(null);

        Assert.Empty(applied);
        Assert.True(workspace.CanApplySuggestion);
        Assert.Contains("Timestamp", workspace.SuggestionDetails, StringComparison.Ordinal);
        workspace.ApplySuggestionCommand.Execute(null);
        Assert.Equal("Timestamp", Assert.Single(applied).XColumn);
        Assert.False(workspace.CanApplySuggestion);
    }

    /// <summary>Verifies delayed provider replies cannot affect a different document or newer result.</summary>
    /// <returns>A task that completes after a stale provider reply is discarded.</returns>
    [Fact]
    public async Task ResultChangesDiscardDelayedSuggestions()
    {
        TaskCompletionSource<KustoCopilotReply> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<KustoVisualization> applied = [];
        KustoVisualizationWorkspaceViewModel workspace = new(_ => { }, (_, _) => { }, suggestVisualization: (_, _) => pending.Task, applyVisualization: applied.Add);
        workspace.Update(Guid.NewGuid(), CreateTimeTable(), null, false);
        Task request = workspace.SuggestChartCommand.ExecuteAsync(null);

        workspace.Update(Guid.NewGuid(), CreateTimeTable(), null, false);
        pending.SetResult(new KustoCopilotReply("Old chart.", null, null, new(KustoVisualizationKind.TimeChart)));
        await request;

        Assert.Null(workspace.ProposedVisualization);
        Assert.False(workspace.ApplySuggestionCommand.CanExecute(null));
        Assert.Empty(applied);
    }

    /// <summary>Verifies invalid role proposals never enable the Apply command.</summary>
    /// <returns>A task that completes after local compatibility validation.</returns>
    [Fact]
    public async Task InvalidSuggestedRolesCannotBeApplied()
    {
        KustoVisualizationWorkspaceViewModel workspace = new(
            _ => { },
            (_, _) => { },
            suggestVisualization: (_, _) => Task.FromResult(new KustoCopilotReply("A chart.", null, null, new(KustoVisualizationKind.TimeChart, xColumn: "Missing"))));
        workspace.Update(Guid.NewGuid(), CreateTimeTable(), null, false);

        await workspace.SuggestChartCommand.ExecuteAsync(null);

        Assert.False(workspace.CanApplySuggestion);
        Assert.Contains("Missing", workspace.SuggestionText, StringComparison.Ordinal);
    }

    /// <summary>Verifies all chart examples remain accessible without a query result.</summary>
    [Fact]
    public void ExamplesAreAvailableBeforeQueryExecution()
    {
        List<(string Title, string Query)> opened = [];
        List<KustoVisualizationKind> rendered = [];
        KustoVisualizationWorkspaceViewModel workspace = new(rendered.Add, (title, query) => opened.Add((title, query)));

        workspace.Choices.Single(choice => choice.Kind == KustoVisualizationKind.TimePivot).SelectCommand.Execute(null);
        workspace.OpenExampleCommand.Execute(null);

        Assert.Equal(14, workspace.Choices.Count);
        Assert.False(workspace.ApplyChartCommand.CanExecute(null));
        Assert.Empty(rendered);
        Assert.Equal("Time pivot example", Assert.Single(opened).Title);
        Assert.Contains("| render timepivot", opened[0].Query, StringComparison.Ordinal);
    }

    /// <summary>Verifies incompatible browsing leaves the active render unchanged.</summary>
    [Fact]
    public void BrowsingAndApplyingAreIndependentActions()
    {
        List<KustoVisualizationKind> rendered = [];
        KustoVisualizationWorkspaceViewModel workspace = new(rendered.Add, (_, _) => { });
        KustoResultTable table = new("PrimaryResult", [new("Category", "string"), new("Count", "long")], [new(["A", "3"])]);
        workspace.Update(Guid.NewGuid(), table, null, false);

        workspace.Choices.Single(choice => choice.Kind == KustoVisualizationKind.BarChart).SelectCommand.Execute(null);
        Assert.Empty(rendered);
        Assert.True(workspace.CanApplyChart);
        workspace.ApplyChartCommand.Execute(null);
        Assert.Equal([KustoVisualizationKind.BarChart], rendered);
        Assert.True(workspace.IsPickerVisible);
        workspace.Choices.Single(choice => choice.Kind == KustoVisualizationKind.TimePivot).SelectCommand.Execute(null);
        Assert.False(workspace.CanApplyChart);
        Assert.NotEmpty(workspace.CompatibilityText);
        Assert.Equal([KustoVisualizationKind.BarChart], rendered);
    }

    /// <summary>Verifies chart browsing is isolated between query documents.</summary>
    [Fact]
    public void GalleryRestoresEachDocumentsChoice()
    {
        KustoVisualizationWorkspaceViewModel workspace = new(_ => { }, (_, _) => { });
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        workspace.Update(first, null, null, false);
        workspace.Choices.Single(choice => choice.Kind == KustoVisualizationKind.PieChart).SelectCommand.Execute(null);
        workspace.Update(second, null, null, false);
        Assert.Equal(KustoVisualizationKind.TimeChart, workspace.SelectedChoice.Kind);
        workspace.Choices.Single(choice => choice.Kind == KustoVisualizationKind.Card).SelectCommand.Execute(null);
        workspace.Update(first, null, null, false);

        Assert.Equal(KustoVisualizationKind.PieChart, workspace.SelectedChoice.Kind);
        Assert.Single(workspace.Choices, choice => choice.IsSelected);
    }

    private static KustoResultTable CreateTimeTable() => new(
        "PrimaryResult",
        [new("Timestamp", "datetime"), new("Value", "long")],
        [new(["2026-01-01T00:00:00Z", "10"])]);
}
