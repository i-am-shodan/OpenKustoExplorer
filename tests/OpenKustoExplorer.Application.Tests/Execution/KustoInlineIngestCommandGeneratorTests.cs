using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Application.Tests.Execution;

/// <summary>
/// Verifies bounded typed ADX ingest command generation.
/// </summary>
public sealed class KustoInlineIngestCommandGeneratorTests
{
    /// <summary>
    /// Verifies typed schema, string escaping, nulls, and exact dynamic JSON are preserved.
    /// </summary>
    [Fact]
    public void GenerateCreatesTypedReplaceCommand()
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [
                new KustoResultColumn("Message", "string"),
                new KustoResultColumn("Count", "long"),
                new KustoResultColumn("Payload", "dynamic"),
            ],
            [
                new KustoResultRow(
            [
                new KustoResultValue("a\"b\n", "\"a\\\"b\\n\"", isNull: false),
                new KustoResultValue(string.Empty, "null", isNull: true),
                new KustoResultValue("{\"x\":1}", "{\"x\":1}", isNull: false),
            ]),
            ]);

        string command = KustoInlineIngestCommandGenerator.Generate(
            table,
            "Destination",
            KustoIngestCommandMode.Replace);

        Assert.StartsWith(".set-or-replace Destination <|", command, StringComparison.Ordinal);
        Assert.Contains(
            "datatable(['Message']:string, ['Count']:long, ['Payload']:dynamic)",
            command,
            StringComparison.Ordinal);
        Assert.Contains("\"a\\\"b\\n\", long(null), dynamic({\"x\":1})", command, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies generated inline ingestion refuses unbounded result sets.
    /// </summary>
    [Fact]
    public void GenerateRejectsMoreThanMaximumRows()
    {
        KustoResultTable table = new(
            "PrimaryResult",
            [new KustoResultColumn("Value", "long")],
            Enumerable.Range(0, KustoInlineIngestCommandGenerator.MaximumRowCount + 1)
                .Select(value => new KustoResultRow([value.ToString(System.Globalization.CultureInfo.InvariantCulture)])));

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            KustoInlineIngestCommandGenerator.Generate(table, "Destination", KustoIngestCommandMode.Append));

        Assert.Contains("10,000", exception.Message, StringComparison.Ordinal);
    }
}
