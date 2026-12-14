using System.Text;
using System.Text.Json.Nodes;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Local;

namespace OpenKustoExplorer.Local.Tests;

/// <summary>
/// Verifies the isolated Kusto-Loco adapter and OKE result mapping.
/// </summary>
public sealed class KustoLocoLocalQueryEngineTests
{
    /// <summary>Verifies an empty membership predicate produces an empty table with its original schema.</summary>
    /// <returns>A task that completes after scalar-false filtering and aggregation are evaluated.</returns>
    [Fact]
    public async Task ExecuteAsyncSupportsScalarFalsePredicates()
    {
        using KustoLocoLocalQueryEngine engine = new();
        await engine.ReplaceTableAsync("Events", [new KustoLocalColumn("IPAddress", typeof(string), ["192.0.2.1"])]);

        KustoResultTable empty = Assert.Single((await engine.ExecuteAsync("Events | where false")).Tables);
        KustoResultTable count = Assert.Single((await engine.ExecuteAsync("Events | where false | count")).Tables);

        Assert.Empty(empty.Rows);
        Assert.Equal("IPAddress", Assert.Single(empty.Columns).Name);
        Assert.Equal("0", Assert.Single(count.Rows).Values[0]);
    }

    /// <summary>Verifies every gallery example executes without external tables or credentials.</summary>
    /// <returns>A task that completes after all sample queries are evaluated.</returns>
    [Fact]
    public async Task EveryVisualizationExampleExecutesLocally()
    {
        using KustoLocoLocalQueryEngine engine = new();
        foreach (KustoVisualizationDescriptor descriptor in KustoVisualizationCatalog.All)
        {
            KustoQueryResult result = await engine.ExecuteAsync(descriptor.ExampleQuery);
            KustoResultTable table = Assert.Single(result.Tables);
            int expectedRows = descriptor.Kind switch
            {
                KustoVisualizationKind.Card => 1,
                KustoVisualizationKind.TimePivot => 6,
                KustoVisualizationKind.BarChart or KustoVisualizationKind.ColumnChart
                    or KustoVisualizationKind.PieChart or KustoVisualizationKind.TreeMap => 4,
                _ => 8,
            };

            Assert.Equal(expectedRows, table.Rows.Count);
            Assert.NotEmpty(table.Columns);
            Assert.NotNull(result.Visualization);
            Assert.Equal(descriptor.Kind, result.Visualization.Kind);
            Assert.All(table.Rows, row => Assert.Equal(table.Columns.Count, row.Values.Count));
            if (descriptor.Kind == KustoVisualizationKind.TimePivot)
            {
                Assert.Equal(["Service"], result.Visualization.SeriesColumns);
                Assert.Equal("StartTime", table.Columns[0].Name);
            }
        }
    }

    /// <summary>
    /// Verifies typed local columns can be filtered and summarized into the shared result model.
    /// </summary>
    /// <returns>A task that completes after local query execution.</returns>
    [Fact]
    public async Task ExecuteAsyncFiltersAndSummarizesTypedTable()
    {
        using KustoLocoLocalQueryEngine engine = new();
        await engine.ReplaceTableAsync(
            "Events",
            [
                new KustoLocalColumn("Region", typeof(string), ["west", "east", "west"]),
                new KustoLocalColumn("Duration", typeof(long), [7L, 11L, 5L]),
            ]);

        KustoQueryResult result = await engine.ExecuteAsync(
            "Events | where Region == 'west' | summarize Total=sum(Duration) by Region");

        KustoResultTable table = Assert.Single(result.Tables);
        Assert.Equal(["Region", "Total"], table.Columns.Select(column => column.Name));
        Assert.Equal(["string", "long"], table.Columns.Select(column => column.TypeName));
        KustoResultRow row = Assert.Single(table.Rows);
        Assert.Equal(["west", "12"], row.Values);
        Assert.Equal("\"west\"", row.ResultValues[0].RawJson);
        Assert.Equal("12", row.ResultValues[1].RawJson);
        Assert.False(row.ResultValues[1].IsNull);
    }

    /// <summary>
    /// Verifies null and dynamic cells retain exact JSON semantics.
    /// </summary>
    /// <returns>A task that completes after local query execution.</returns>
    [Fact]
    public async Task ExecuteAsyncMapsNullAndDynamicValues()
    {
        using KustoLocoLocalQueryEngine engine = new();
        JsonNode payload = JsonNode.Parse("""{"severity":7,"active":true}""")!;
        await engine.ReplaceTableAsync(
            "Events",
            [
                new KustoLocalColumn("Optional", typeof(long), [null]),
                new KustoLocalColumn("Payload", typeof(JsonNode), [payload]),
            ]);

        KustoQueryResult result = await engine.ExecuteAsync("Events | project Optional, Payload");

        KustoResultRow row = Assert.Single(Assert.Single(result.Tables).Rows);
        Assert.True(row.ResultValues[0].IsNull);
        Assert.Equal("null", row.ResultValues[0].RawJson);
        Assert.Equal(string.Empty, row.ResultValues[0].DisplayText);
        Assert.False(row.ResultValues[1].IsNull);
        Assert.Equal("""{"severity":7,"active":true}""", row.ResultValues[1].RawJson);
        Assert.Equal("""{"severity":7,"active":true}""", row.ResultValues[1].DisplayText);
    }

    /// <summary>
    /// Verifies inconsistent column lengths are rejected before mutating the local context.
    /// </summary>
    /// <returns>A task that completes after validation.</returns>
    [Fact]
    public async Task ReplaceTableAsyncRejectsInconsistentColumnLengths()
    {
        using KustoLocoLocalQueryEngine engine = new();

        ArgumentException exception = await Assert.ThrowsAsync<ArgumentException>(() => engine.ReplaceTableAsync(
            "Events",
            [
                new KustoLocalColumn("Region", typeof(string), ["west", "east"]),
                new KustoLocalColumn("Duration", typeof(long), [7L]),
            ]));

        Assert.Equal("columns", exception.ParamName);
    }

    /// <summary>
    /// Verifies local parser and binder failures use the adapter-specific exception.
    /// </summary>
    /// <returns>A task that completes after the query fails.</returns>
    [Fact]
    public async Task ExecuteAsyncThrowsKustoLocalQueryException()
    {
        using KustoLocoLocalQueryEngine engine = new();

        KustoLocalQueryException exception = await Assert.ThrowsAsync<KustoLocalQueryException>(
            () => engine.ExecuteAsync("MissingTable | count"));

        Assert.NotEmpty(exception.Message);
    }

    /// <summary>
    /// Verifies an AOT-unsafe dynamic-array function is rejected before local evaluation.
    /// </summary>
    /// <returns>A task that completes after local query execution.</returns>
    [Fact]
    public async Task ExecuteAsyncRejectsAotUnsafeSplitFunction()
    {
        using KustoLocoLocalQueryEngine engine = new();

        KustoLocalQueryException exception = await Assert.ThrowsAsync<KustoLocalQueryException>(
            () => engine.ExecuteAsync("print Parts=split('alpha,beta', ',')"));

        Assert.Contains("split()", exception.Message, StringComparison.Ordinal);
        Assert.Contains("NativeAOT", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies the AOT-safe extract_all replacement preserves multiple capture groups.
    /// </summary>
    /// <returns>A task that completes after local extraction.</returns>
    [Fact]
    public async Task ExecuteAsyncPreservesExtractAllCaptureGroups()
    {
        using KustoLocoLocalQueryEngine engine = new();
        await engine.ReplaceTableAsync(
            "Lines",
            [new KustoLocalColumn("Line", typeof(string), ["Found CVE-2024-12345"])]);

        KustoQueryResult result = await engine.ExecuteAsync(
            "Lines | project Matches=extract_all(@\"(CVE-\\d{4})-(\\d{4,})\", Line)");

        KustoResultValue value = Assert.Single(Assert.Single(Assert.Single(result.Tables).Rows).ResultValues);
        Assert.Equal("[[\"CVE-2024\",\"12345\"]]", value.DisplayText);
        Assert.Equal(value.DisplayText, value.RawJson);
    }

    /// <summary>
    /// Verifies tables with the same name remain isolated by local database.
    /// </summary>
    /// <returns>A task that completes after both databases are queried.</returns>
    [Fact]
    public async Task QueryServiceIsolatesDatabaseContexts()
    {
        using KustoLocoLocalQueryService service = new();
        await service.ReplaceTableAsync(new KustoLocalTable(
            "First",
            "Events",
            [new KustoLocalColumn("Value", typeof(long), [1L])]));
        await service.ReplaceTableAsync(new KustoLocalTable(
            "Second",
            "Events",
            [new KustoLocalColumn("Value", typeof(long), [2L])]));

        KustoQueryResult first = await service.ExecuteAsync(new KustoLocalQueryRequest("First", "Events"));
        KustoQueryResult second = await service.ExecuteAsync(new KustoLocalQueryRequest("Second", "Events"));

        Assert.Equal("1", Assert.Single(Assert.Single(first.Tables).Rows).Values[0]);
        Assert.Equal("2", Assert.Single(Assert.Single(second.Tables).Rows).Values[0]);
    }

    /// <summary>
    /// Verifies a CSV stream is inferred, imported, and immediately queryable.
    /// </summary>
    /// <returns>A task that completes after import and local execution.</returns>
    [Fact]
    public async Task CsvImporterCreatesQueryableTypedTable()
    {
        const string Csv = "Region,Duration\nwest,7\neast,11\nwest,5\n";
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(Csv));
        KustoLocoLocalDataImporter importer = new();
        using KustoLocoLocalQueryService service = new();

        KustoLocalTable table = await importer.ImportAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "Events", KustoLocalDataFormat.Csv));
        await service.ReplaceTableAsync(table);
        KustoQueryResult result = await service.ExecuteAsync(new KustoLocalQueryRequest(
            "Scratch",
            "Events | summarize Total=sum(Duration) by Region | order by Region asc"));

        Assert.Equal(3, table.RowCount);
        Assert.Equal(["Region", "Duration"], table.Columns.Select(column => column.Name));
        Assert.Equal([typeof(string), typeof(long)], table.Columns.Select(column => column.DataType));
        KustoResultTable resultTable = Assert.Single(result.Tables);
        Assert.Equal(2, resultTable.Rows.Count);
        Assert.Equal(["east", "11"], resultTable.Rows[0].Values);
        Assert.Equal(["west", "12"], resultTable.Rows[1].Values);
    }

    /// <summary>
    /// Verifies tab-separated data uses the same typed import contract.
    /// </summary>
    /// <returns>A task that completes after TSV import.</returns>
    [Fact]
    public async Task TsvImporterCreatesTypedTable()
    {
        const string Tsv = "Name\tCount\nalpha\t2\nbeta\t3\n";
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(Tsv));
        KustoLocoLocalDataImporter importer = new();

        KustoLocalTable table = await importer.ImportAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "Counts", KustoLocalDataFormat.Tsv));

        Assert.Equal(2, table.RowCount);
        Assert.Equal(["Name", "Count"], table.Columns.Select(column => column.Name));
        Assert.Equal([typeof(string), typeof(long)], table.Columns.Select(column => column.DataType));
        Assert.Equal([2L, 3L], table.Columns[1].Values);
    }
}
