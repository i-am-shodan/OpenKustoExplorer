using System.Globalization;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Workbench;

/// <summary>Verifies event slicing, bin selection and original result-row lineage.</summary>
public sealed class KustoTimePivotViewModelTests
{
    /// <summary>Verifies timestamp and categorical defaults yield useful groups without a render series clause.</summary>
    [Fact]
    public void InfersUsefulTimeAndSliceDefaults()
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [new("LastConnection", "datetime"), new("ObservedAt", "datetime"), new("FirstConnection", "datetime"), new("RequestId", "string"), new("Protocol", "string")],
            Enumerable.Range(0, 20).Select(index => new KustoResultRow(
            [
                "2026-01-01T01:00:00Z",
                "2026-01-01T02:00:00Z",
                "2026-01-01T00:00:00Z",
                index.ToString(CultureInfo.InvariantCulture),
                index % 2 == 0 ? "TCP" : "UDP",
            ])));

        Assert.True(KustoTimePivotViewModel.TryCreate(table, new(KustoVisualizationKind.TimePivot), out KustoTimePivotViewModel? pivot, out string message), message);

        Assert.NotNull(pivot);
        Assert.Equal("FirstConnection", pivot.StartTimeColumn);
        Assert.Equal("LastConnection", pivot.EndTimeColumn);
        Assert.Equal(["Protocol"], pivot.ActiveSlices);
        Assert.Equal("Protocol", pivot.SelectedSlice);
        Assert.Equal(["All events", "TCP", "UDP"], pivot.VisibleRows.Select(row => row.Label));
        Assert.False(pivot.UseEndTime);
        Assert.False(pivot.IsAdditiveSelection);
        Assert.Equal(20, pivot.FilteredRowOrdinals.Count);
    }

    /// <summary>Verifies explicit render roles take precedence and the next unused slice is preselected.</summary>
    [Fact]
    public void ExplicitRolesAndUsefulSliceControlDefaultsArePreserved()
    {
        KustoTimePivotViewModel pivot = CreatePivot();

        Assert.Equal(["Service"], pivot.ActiveSlices);
        Assert.Equal("Service", pivot.SelectedSlice);
        Assert.Equal("Region", pivot.SelectedDimension);
        Assert.True(pivot.AddSliceCommand.CanExecute(null));
        Assert.True(pivot.RemoveSliceCommand.CanExecute(null));
    }

    /// <summary>Verifies high-cardinality identifiers are not automatically expanded into one row per event.</summary>
    [Fact]
    public void DoesNotAutomaticallySliceUniqueIdentifiers()
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [new("Timestamp", "datetime"), new("RequestId", "string")],
            Enumerable.Range(0, 100).Select(index => new KustoResultRow(["2026-01-01T00:00:00Z", index.ToString(CultureInfo.InvariantCulture)])));

        Assert.True(KustoTimePivotViewModel.TryCreate(table, new(KustoVisualizationKind.TimePivot), out KustoTimePivotViewModel? pivot, out string message), message);

        Assert.NotNull(pivot);
        Assert.Empty(pivot.ActiveSlices);
        Assert.Single(pivot.VisibleRows);
        Assert.Equal("RequestId", pivot.SelectedDimension);
        Assert.Null(pivot.EndTimeColumn);
    }

    /// <summary>Verifies event pivots do not need numeric measures.</summary>
    [Fact]
    public void CreatesRawEventGroupsWithoutNumericMeasures()
    {
        KustoTimePivotViewModel pivot = CreatePivot();

        Assert.Equal(4, pivot.EventCount);
        Assert.Equal(["All events", "API", "Worker"], pivot.VisibleRows.Select(row => row.Label));
        Assert.Equal([4, 2, 2], pivot.VisibleRows.Select(row => row.EventCount));
        Assert.Equal([0, 1, 2, 3], pivot.FilteredRowOrdinals);
        Assert.True(pivot.HasEndTime);
    }

    /// <summary>Verifies nested dimensions can be added, expanded, reordered and removed.</summary>
    /// <returns>A task that completes after the projections are refreshed.</returns>
    [Fact]
    public async Task SliceLevelsExpandAndCanBeReordered()
    {
        KustoTimePivotViewModel pivot = CreatePivot();
        pivot.AddSlice("Region");
        await pivot.RefreshCommand.ExecuteAsync(null);
        KustoTimePivotRowViewModel api = pivot.VisibleRows.Single(row => row.Label == "API");

        api.ToggleCommand.Execute(null);
        await pivot.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(["All events", "API", "East", "West", "Worker"], pivot.VisibleRows.Select(row => row.Label));
        pivot.MoveSlice("Region", -1);
        await pivot.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(["Region", "Service"], pivot.ActiveSlices);
        Assert.Equal(["All events", "East", "West"], pivot.VisibleRows.Select(row => row.Label));
        pivot.RemoveSlice("Region");
        await pivot.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(["Service"], pivot.ActiveSlices);
        pivot.RemoveSlice("Service");
        await pivot.RefreshCommand.ExecuteAsync(null);
        Assert.Empty(pivot.ActiveSlices);
        Assert.Single(pivot.VisibleRows);
    }

    /// <summary>Verifies selecting groups and bins unions exact original row ordinals.</summary>
    [Fact]
    public void SelectionPreservesOriginalRowsAndDeduplicatesUnions()
    {
        KustoTimePivotViewModel pivot = CreatePivot();
        KustoTimePivotRowViewModel worker = pivot.VisibleRows.Single(row => row.Label == "Worker");
        KustoTimePivotRowViewModel api = pivot.VisibleRows.Single(row => row.Label == "API");

        pivot.SelectGroup(worker);
        Assert.Equal([1, 3], pivot.Rows.Select(row => row.RowIndex));
        pivot.SelectGroup(api, additive: true);
        Assert.Equal([0, 1, 2, 3], pivot.FilteredRowOrdinals);
        pivot.SelectGroup(pivot.VisibleRows[0], additive: true);
        Assert.Equal(4, pivot.Rows.Count);
        pivot.SelectBin(pivot.VisibleRows[0], pivot.BinCount - 1);
        Assert.Equal([3], pivot.FilteredRowOrdinals);
        Assert.Equal("Worker", Assert.Single(pivot.Rows).Cells[2].Text);
        pivot.ClearSelectionCommand.Execute(null);
        Assert.Equal(4, pivot.Rows.Count);
    }

    /// <summary>Verifies adjacent half-open bins include every event exactly once, including the final endpoint.</summary>
    [Fact]
    public void BinsPartitionEventsWithoutLosingTheFinalTimestamp()
    {
        KustoTimePivotViewModel pivot = CreatePivot();
        pivot.SetViewportWidth(96);
        int[] counts = pivot.GetBinCounts(pivot.VisibleRows[0]);

        Assert.Equal(4, counts.Length);
        Assert.Equal(4, counts.Sum());
        List<int> seen = [];
        for (int bin = 0; bin < pivot.BinCount; bin++)
        {
            pivot.SelectBin(pivot.VisibleRows[0], bin);
            seen.AddRange(pivot.FilteredRowOrdinals);
        }

        Assert.Equal([0, 1, 2, 3], seen.Order());
    }

    /// <summary>Verifies changing time mode moves the shared domain and resets selection.</summary>
    /// <returns>A task that completes after the time projection is refreshed.</returns>
    [Fact]
    public async Task EndTimeModeUsesEndTimestampsAndResetsSelection()
    {
        KustoTimePivotViewModel pivot = CreatePivot();
        double originalMinimum = pivot.WindowMinimum;
        pivot.SelectGroup(pivot.VisibleRows[1]);

        pivot.UseEndTime = true;
        await pivot.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(originalMinimum + 60_000, pivot.WindowMinimum);
        Assert.Equal(4, pivot.FilteredRowOrdinals.Count);
    }

    /// <summary>Verifies zoom/pan stay bounded and reset restores the full range.</summary>
    [Fact]
    public void ZoomAndPanRemainWithinTheEventDomain()
    {
        KustoTimePivotViewModel pivot = CreatePivot();
        double minimum = pivot.WindowMinimum;
        double maximum = pivot.WindowMaximum;

        pivot.ZoomInCommand.Execute(null);
        Assert.True(pivot.WindowMaximum - pivot.WindowMinimum < maximum - minimum);
        pivot.PanRightCommand.Execute(null);
        Assert.InRange(pivot.WindowMaximum, minimum, maximum);
        pivot.ResetViewCommand.Execute(null);
        Assert.Equal(minimum, pivot.WindowMinimum);
        Assert.Equal(maximum, pivot.WindowMaximum);
    }

    /// <summary>Verifies large results materialize at most one linked page and viewport-bounded bins.</summary>
    [Fact]
    public void LargeResultsProjectOnlyOnePageOfRawCells()
    {
        KustoTimePivotViewModel pivot = CreatePivot(10_000);

        Assert.Equal(10_000, pivot.EventCount);
        Assert.Equal(100, pivot.Rows.Count);
        Assert.Equal(3, pivot.VisibleRows.Count);
        pivot.SetViewportWidth(100_000);
        Assert.Equal(96, pivot.GetBinCounts(pivot.VisibleRows[0]).Length);
        pivot.NextPageCommand.Execute(null);
        Assert.Equal(100, pivot.Rows[0].RowIndex);
    }

    /// <summary>Verifies malformed event times cannot silently fall back to a point chart.</summary>
    [Fact]
    public void RejectsResultsWithoutValidEventTimes()
    {
        KustoResultTable table = new("PrimaryResult", [new("Timestamp", "datetime")], [new(["invalid"])]);

        Assert.False(KustoTimePivotViewModel.TryCreate(table, new(KustoVisualizationKind.TimePivot), out KustoTimePivotViewModel? pivot, out string message));
        Assert.Null(pivot);
        Assert.Contains("valid datetime", message, StringComparison.Ordinal);
    }

    private static KustoTimePivotViewModel CreatePivot(int count = 4)
    {
        DateTimeOffset start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        KustoResultTable table = new(
            "PrimaryResult",
            [new("StartTime", "datetime"), new("EndTime", "datetime"), new("Service", "string"), new("Region", "string")],
            Enumerable.Range(0, count).Select(index => new KustoResultRow(
            [
                start.AddMinutes(index).ToString("O", CultureInfo.InvariantCulture),
                start.AddMinutes(index + 1).ToString("O", CultureInfo.InvariantCulture),
                index % 2 == 0 ? "API" : "Worker",
                index % 3 == 0 ? "East" : "West",
            ])));
        Assert.True(KustoTimePivotViewModel.TryCreate(table, new(KustoVisualizationKind.TimePivot, seriesColumns: ["Service"]), out KustoTimePivotViewModel? pivot, out string message), message);
        return Assert.IsType<KustoTimePivotViewModel>(pivot);
    }
}
