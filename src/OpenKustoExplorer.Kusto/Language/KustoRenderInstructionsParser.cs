using System.Globalization;
using Kusto.Language;
using Kusto.Language.Syntax;
using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Kusto.Language;

/// <summary>
/// Separates presentation-only render instructions from an executable data expression.
/// </summary>
public static class KustoRenderInstructionsParser
{
    /// <summary>Extracts the final render operator and its typed options using the KQL syntax tree.</summary>
    /// <param name="queryText">The complete KQL expression.</param>
    /// <returns>The data expression and optional visualization instructions.</returns>
    public static (string QueryText, KustoVisualization? Visualization) Extract(string queryText)
    {
        ArgumentNullException.ThrowIfNull(queryText);
        RenderOperator? render = FindTerminalRender(KustoCode.Parse(queryText).Syntax);

        if (render?.Parent is not PipeExpression pipe
            || !KustoVisualization.TryParseKind(render.ChartType.ValueText, out KustoVisualizationKind kind))
        {
            return (queryText, null);
        }

        Dictionary<string, string> properties = new(StringComparer.OrdinalIgnoreCase);
        render.WalkNodes(node =>
        {
            if (node is NamedParameter parameter)
            {
                properties[parameter.Name.SimpleName] = parameter.Expression is LiteralExpression { LiteralValueInfo.Value: string text }
                    ? text
                    : parameter.Expression.ToString().Trim().Trim('\'', '"');
            }
        });
        KustoVisualization visualization = new(
            kind,
            title: Read("title"),
            xColumn: Read("xcolumn"),
            xTitle: Read("xtitle"),
            yTitle: Read("ytitle"),
            seriesColumns: Columns("series"),
            yColumns: Columns("ycolumns"),
            anomalyColumns: Columns("anomalycolumns"),
            kindOption: Read("kind"),
            legendVisible: !string.Equals(Read("legend"), "hidden", StringComparison.OrdinalIgnoreCase),
            accumulate: string.Equals(Read("accumulate"), "true", StringComparison.OrdinalIgnoreCase),
            yMinimum: Number("ymin"),
            yMaximum: Number("ymax"),
            xAxisLogarithmic: string.Equals(Read("xaxis"), "log", StringComparison.OrdinalIgnoreCase),
            yAxisLogarithmic: string.Equals(Read("yaxis"), "log", StringComparison.OrdinalIgnoreCase),
            ySplit: Read("ysplit"));
        int renderStart = pipe.Expression.TextStart + pipe.Expression.Width;
        int renderEnd = pipe.TextStart + pipe.Width;
        return (queryText.Remove(renderStart, renderEnd - renderStart), visualization);

        string? Read(string name) => properties.GetValueOrDefault(name);

        string[] Columns(string name) => Read(name)?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => value.Trim('[', ']', '\'', '"')).ToArray() ?? [];

        double? Number(string name) => double.TryParse(Read(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            && double.IsFinite(value)
                ? value
                : null;
    }

    private static RenderOperator? FindTerminalRender(SyntaxNode syntax)
    {
        // Only the final top-level expression produces the displayed result; renders in let bodies stay in place.
        if (syntax is not QueryBlock block)
        {
            return null;
        }

        for (int index = block.Statements.Count - 1; index >= 0; index--)
        {
            if (block.Statements[index].Element is ExpressionStatement statement)
            {
                return statement.Expression is PipeExpression { Operator: RenderOperator render } ? render : null;
            }
        }

        return null;
    }
}
