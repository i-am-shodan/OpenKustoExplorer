using System.Text;
using Kusto.Language;
using Kusto.Language.Syntax;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Rejects Kusto-Loco paths that require reflection-based JSON serialization under NativeAOT.
/// </summary>
internal static class KustoLocalQueryCompatibility
{
    private const string ExtractAllFunctionName = "extract_all";
    private static readonly HashSet<string> UnsupportedFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "split",
    };

    /// <summary>
    /// Verifies the query avoids runtime paths known to fail in NativeAOT builds.
    /// </summary>
    /// <param name="queryText">The local KQL query.</param>
    /// <exception cref="KustoLocalQueryException">The query uses an unsupported runtime path.</exception>
    internal static void Validate(string queryText)
    {
        string? unsupportedFeature = null;
        KustoCode code = KustoCode.Parse(queryText);
        code.Syntax.WalkNodes(node =>
        {
            if (unsupportedFeature is not null)
            {
                return;
            }

            unsupportedFeature = node switch
            {
                MakeSeriesOperator => "make-series",
                FunctionCallExpression call when UnsupportedFunctions.Contains(call.Name.SimpleName) =>
                    $"{call.Name.SimpleName}()",
                _ => null,
            };
        });

        if (unsupportedFeature is not null)
        {
            throw new KustoLocalQueryException(
                $"The local Kusto engine cannot execute '{unsupportedFeature}' in NativeAOT builds yet.");
        }
    }

    /// <summary>
    /// Rewrites reflection-dependent and unsupported scalar-filter evaluator paths into compatible equivalents.
    /// </summary>
    /// <param name="queryText">The local KQL query.</param>
    /// <returns>The equivalent query using OKE's AOT-safe compatibility functions.</returns>
    internal static string Rewrite(string queryText)
    {
        KustoCode code = KustoCode.Parse(queryText);
        List<(int Start, int Length, string Text)> replacements = [];
        code.Syntax.WalkNodes(node =>
        {
            if (node is FilterOperator { Condition: LiteralExpression literal } filter
                && literal.LiteralValueInfo.Value is false)
            {
                replacements.Add((filter.TextStart, filter.Width, "take 0"));
            }
            else if (node is FunctionCallExpression call
                && string.Equals(
                    call.Name.SimpleName,
                    ExtractAllFunctionName,
                    StringComparison.OrdinalIgnoreCase)
                && call.ArgumentList.Expressions.Count == 2)
            {
                replacements.Add((call.Name.TextStart, call.Name.Width, KustoLocoAotFunctions.ExtractAllFunctionName));
            }
        });

        if (replacements.Count == 0)
        {
            return queryText;
        }

        StringBuilder rewritten = new(queryText);
        foreach ((int start, int length, string replacement) in replacements.OrderByDescending(item => item.Start))
        {
            rewritten.Remove(start, length);
            rewritten.Insert(start, replacement);
        }

        return rewritten.ToString();
    }
}
