using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Kusto.Language;

namespace OpenKustoExplorer.Infrastructure.Tests.Language;

/// <summary>
/// Verifies render instructions are separated only from the displayed result expression.
/// </summary>
public sealed class KustoRenderInstructionsParserTests
{
    /// <summary>Verifies a render inside an earlier let body is neither extracted nor removed.</summary>
    [Fact]
    public void ExtractIgnoresRenderOutsideFinalExpression()
    {
        const string Query = "let Preview = print Value=1 | render piechart;\nprint Value=2";

        (string queryText, KustoVisualization? visualization) = KustoRenderInstructionsParser.Extract(Query);

        Assert.Null(visualization);
        Assert.Equal(Query, queryText);
    }

    /// <summary>Verifies the final expression's render is extracted while earlier renders are retained.</summary>
    [Fact]
    public void ExtractUsesOnlyTerminalRenderOfFinalExpression()
    {
        const string Query = "let Preview = print Value=1 | render piechart;\nprint Value=2 | render columnchart";

        (string queryText, KustoVisualization? visualization) = KustoRenderInstructionsParser.Extract(Query);

        Assert.Equal(KustoVisualizationKind.ColumnChart, Assert.IsType<KustoVisualization>(visualization).Kind);
        Assert.Equal("let Preview = print Value=1 | render piechart;\nprint Value=2", queryText);
    }

    /// <summary>Verifies string options are decoded as KQL literals rather than stripped of quotes.</summary>
    [Fact]
    public void ExtractDecodesStringLiteralOptions()
    {
        const string Query = """print Value=1 | render columnchart with (title='"Latency"', xtitle="Region \"A\"", ytitle=@'C:\ms')""";

        KustoVisualization visualization = Assert.IsType<KustoVisualization>(KustoRenderInstructionsParser.Extract(Query).Visualization);

        Assert.Equal("\"Latency\"", visualization.Title);
        Assert.Equal("Region \"A\"", visualization.XTitle);
        Assert.Equal(@"C:\ms", visualization.YTitle);
    }
}
