using System.Text;
using System.Text.Json.Nodes;
using KustoLoco.Core;
using KustoLoco.Core.Console;
using KustoLoco.Core.Evaluation;
using KustoLoco.Core.Settings;
using KustoLoco.FileFormats;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Local;
using LocoQueryResult = KustoLoco.Core.KustoQueryResult;

namespace OpenKustoExplorer.Local.Tests;

/// <summary>
/// Verifies every supported Localhost file import branch.
/// </summary>
public sealed class KustoLocoLocalDataImporterTests
{
    /// <summary>
    /// Verifies JSON arrays preserve scalar types, missing values, and nested dynamic objects.
    /// </summary>
    /// <returns>A task that completes after JSON import.</returns>
    [Fact]
    public async Task ImportJsonPreservesTypedAndDynamicValues()
    {
        const string Json = """
            [
              {"name":"alpha","count":2,"active":true,"metadata":{"score":1}},
              {"name":"beta","count":3,"active":false}
            ]
            """;
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(Json));

        KustoLocalTable table = await CreateImporter().ImportAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "JsonRows", KustoLocalDataFormat.Json));

        Assert.Equal(
            [typeof(string), typeof(long), typeof(bool), typeof(JsonNode)],
            table.Columns.Select(column => column.DataType));
        Assert.Equal(2L, table.Columns[1].Values[0]);
        Assert.True(Assert.IsType<bool>(table.Columns[2].Values[0]));
        Assert.Equal("""{"score":1}""", Assert.IsType<JsonObject>(table.Columns[3].Values[0]).ToJsonString());
        Assert.Null(table.Columns[3].Values[1]);
    }

    /// <summary>
    /// Verifies newline-delimited JSON imports each object as one row.
    /// </summary>
    /// <returns>A task that completes after JSONL import.</returns>
    [Fact]
    public async Task ImportJsonLinesCreatesRows()
    {
        const string JsonLines = "{\"name\":\"alpha\",\"count\":2}\n{\"name\":\"beta\",\"count\":3}\n";
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(JsonLines));

        KustoLocalTable table = await CreateImporter().ImportAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "JsonLines", KustoLocalDataFormat.JsonLines));

        Assert.Equal(2, table.RowCount);
        Assert.Equal(["alpha", "beta"], table.Columns[0].Values);
        Assert.Equal([2L, 3L], table.Columns[1].Values);
    }

    /// <summary>
    /// Verifies quoted commas and multiline fields remain valid CSV data.
    /// </summary>
    /// <returns>A task that completes after valid CSV import.</returns>
    [Fact]
    public async Task ImportCsvAcceptsQuotedAndMultilineFields()
    {
        const string Csv = "Name,Note\nalpha,\"one,two\"\nbeta,\"line one\nline two\"\n";
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(Csv));

        KustoLocalTable table = await CreateImporter().ImportAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "CsvRows", KustoLocalDataFormat.Csv));

        Assert.Equal(2, table.RowCount);
        Assert.Equal(["one,two", "line one\nline two"], table.Columns[1].Values);
    }

    /// <summary>
    /// Verifies malformed CSV is rejected before table inference.
    /// </summary>
    /// <param name="csv">The invalid CSV source.</param>
    /// <returns>A task that completes after validation fails.</returns>
    [Theory]
    [InlineData("")]
    [InlineData("\nName,Value\nalpha,1\n")]
    [InlineData(",Value\nalpha,1\n")]
    [InlineData("Name,Name\nalpha,1\n")]
    [InlineData("Name,Value\nalpha,1,extra\n")]
    [InlineData("Name,Value\nalpha,\"unterminated\n")]
    [InlineData("alpha,1\nbeta,2\n")]
    public async Task ImportCsvRejectsInvalidStructure(string csv)
    {
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(csv));

        await Assert.ThrowsAsync<KustoLocalImportException>(() => CreateImporter().ImportAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "CsvRows", KustoLocalDataFormat.Csv)));
    }

    /// <summary>
    /// Verifies CSV cannot opt out of its required header row.
    /// </summary>
    /// <returns>A task that completes after validation fails.</returns>
    [Fact]
    public async Task ImportCsvRejectsHeaderlessMode()
    {
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes("alpha,1\nbeta,2\n"));

        KustoLocalImportException exception = await Assert.ThrowsAsync<KustoLocalImportException>(() =>
            CreateImporter().ImportAsync(
                stream,
                new KustoLocalImportRequest(
                    "Scratch",
                    "CsvRows",
                    KustoLocalDataFormat.Csv,
                    hasHeader: false)));

        Assert.Contains("header", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies plain text imports as a single Line column.
    /// </summary>
    /// <returns>A task that completes after text import.</returns>
    [Fact]
    public async Task ImportTextCreatesLineColumn()
    {
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes("first\nsecond\n"));

        KustoLocalTable table = await CreateImporter().ImportAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "Lines", KustoLocalDataFormat.Text));

        KustoLocalColumn column = Assert.Single(table.Columns);
        Assert.Equal("Line", column.Name);
        Assert.Equal(typeof(string), column.DataType);
        Assert.Equal(["first", "second"], column.Values);
    }

    /// <summary>
    /// Verifies a real Parquet payload preserves primitive column types.
    /// </summary>
    /// <returns>A task that completes after Parquet import.</returns>
    [Fact]
    public async Task ImportParquetPreservesPrimitiveTypes()
    {
        await using MemoryStream stream = new();
        ParquetSerializer serializer = new(new KustoSettingsProvider(), new NullConsole());
        await serializer.SaveTable(stream, CreateLocoResult());
        stream.Position = 0;

        KustoLocalTable table = await CreateImporter().ImportAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "ParquetRows", KustoLocalDataFormat.Parquet));

        AssertPrimitiveFixture(table);
    }

    /// <summary>
    /// Verifies a real Excel workbook imports its first worksheet with typed values.
    /// </summary>
    /// <returns>A task that completes after Excel import.</returns>
    [Fact]
    public async Task ImportExcelPreservesPrimitiveTypes()
    {
        await using MemoryStream stream = new();
        ExcelSerializer serializer = new(new KustoSettingsProvider(), new NullConsole());
        await serializer.SaveTable(stream, CreateLocoResult());
        stream.Position = 0;

        KustoLocalTable table = await CreateImporter().ImportAsync(
            stream,
            new KustoLocalImportRequest("Scratch", "ExcelRows", KustoLocalDataFormat.Excel));

        AssertPrimitiveFixture(table);
    }

    private static void AssertPrimitiveFixture(KustoLocalTable table)
    {
        Assert.Equal(2, table.RowCount);
        Assert.Equal(["Name", "Count"], table.Columns.Select(column => column.Name));
        Assert.Equal(typeof(string), table.Columns[0].DataType);
        Assert.True(table.Columns[1].DataType == typeof(int)
            || table.Columns[1].DataType == typeof(long)
            || table.Columns[1].DataType == typeof(double));
        Assert.Equal(["alpha", "beta"], table.Columns[0].Values);
        Assert.Equal([2L, 3L], table.Columns[1].Values.Select(Convert.ToInt64));
    }

    private static KustoLocoLocalDataImporter CreateImporter() => new();

    private static LocoQueryResult CreateLocoResult()
    {
        IMaterializedTableSource table = TableBuilder
            .CreateEmpty("Rows", 2)
            .WithColumn("Name", typeof(string), ["alpha", "beta"])
            .WithColumn("Count", typeof(long), [2L, 3L])
            .ToTableSource();
        return new LocoQueryResult(string.Empty, table, VisualizationState.Empty, TimeSpan.Zero, string.Empty);
    }
}
