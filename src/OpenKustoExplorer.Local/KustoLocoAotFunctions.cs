using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kusto.Language.Symbols;
using KustoLoco.Core.DataSource;
using KustoLoco.Core.DataSource.Columns;
using KustoLoco.Core.Evaluation;
using KustoLoco.Core.Evaluation.BuiltIns;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Supplies AOT-safe replacements for Kusto-Loco functions that use reflection-based JSON metadata.
/// </summary>
internal static class KustoLocoAotFunctions
{
    /// <summary>Gets the internal name of the AOT-safe two-argument extract_all function.</summary>
    internal const string ExtractAllFunctionName = "__oke_extract_all";

    private static readonly FunctionSymbol ExtractAllFunction = new(
        ExtractAllFunctionName,
        ScalarTypes.Dynamic,
        new Parameter("regex", ScalarTypes.String),
        new Parameter("source", ScalarTypes.String));

    /// <summary>
    /// Creates the additional function registry for one Kusto-Loco query context.
    /// </summary>
    /// <returns>The compatibility function registry.</returns>
    internal static Dictionary<FunctionSymbol, ScalarFunctionInfo> Create()
    {
        ScalarOverloadInfo overload = new(
            new ExtractAllFunctionImplementation(),
            ScalarTypes.Dynamic,
            ScalarTypes.String,
            ScalarTypes.String);
        return new Dictionary<FunctionSymbol, ScalarFunctionInfo>
        {
            [ExtractAllFunction] = new ScalarFunctionInfo(overload),
        };
    }

    private sealed class ExtractAllFunctionImplementation : IScalarFunctionImpl
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

        public ColumnarResult InvokeColumnar(ColumnarResult[] arguments)
        {
            GenericTypedBaseColumnOfstring regexColumn =
                (GenericTypedBaseColumnOfstring)arguments[0].Column;
            GenericTypedBaseColumnOfstring sourceColumn =
                (GenericTypedBaseColumnOfstring)arguments[1].Column;
            int rowCount = regexColumn.RowCount;
            NullableSetBuilderOfJsonNode values = NullableSetBuilderOfJsonNode.CreateFixed(rowCount);
            Parallel.ForEach(Partitioner.Create(0, rowCount), range =>
            {
                string? previousPattern = null;
                string? previousSource = null;
                JsonNode? previousValue = null;
                for (int index = range.Item1; index < range.Item2; index++)
                {
                    string pattern = regexColumn[index] ?? string.Empty;
                    string source = sourceColumn[index] ?? string.Empty;
                    if (!string.Equals(pattern, previousPattern, StringComparison.Ordinal)
                        || !string.Equals(source, previousSource, StringComparison.Ordinal))
                    {
                        previousPattern = pattern;
                        previousSource = source;
                        previousValue = Extract(pattern, source);
                    }

                    values[index] = previousValue;
                }
            });
            return new ColumnarResult(ColumnFactory.CreateFromDataSet(values.ToNullableSet()));
        }

        public ScalarResult InvokeScalar(ScalarResult[] arguments)
        {
            string pattern = arguments[0].Value as string ?? string.Empty;
            string source = arguments[1].Value as string ?? string.Empty;
            return new ScalarResult(ScalarTypes.Dynamic, Extract(pattern, source));
        }

        private static JsonArray? Extract(string pattern, string source)
        {
            if (string.IsNullOrEmpty(pattern))
            {
                return null;
            }

            Regex regex;
            try
            {
                regex = new Regex(pattern, RegexOptions.CultureInvariant, RegexTimeout);
            }
            catch (ArgumentException)
            {
                return null;
            }

            JsonArray matches = [];
            try
            {
                MatchCollection sourceMatches = regex.Matches(source);
                int captureGroupCount = regex.GetGroupNumbers().Length - 1;
                foreach (Match match in sourceMatches)
                {
                    matches.Add(CreateMatchNode(match, captureGroupCount));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }

            return matches;
        }

        private static JsonNode? CreateMatchNode(Match match, int captureGroupCount)
        {
            return captureGroupCount switch
            {
                <= 0 => CreateStringNode(match.Value),
                1 => match.Groups[1].Success
                    ? CreateStringNode(match.Groups[1].Value)
                    : null,
                _ => CreateGroupNodes(match, captureGroupCount),
            };
        }

        private static JsonArray CreateGroupNodes(Match match, int captureGroupCount)
        {
            JsonArray groups = [];
            for (int index = 1; index <= captureGroupCount; index++)
            {
                JsonNode? value = match.Groups[index].Success
                    ? CreateStringNode(match.Groups[index].Value)
                    : null;
                groups.Add(value);
            }

            return groups;
        }

        private static JsonNode? CreateStringNode(string value)
        {
            string json = JsonSerializer.Serialize(value, KustoLocalJsonContext.Default.String);
            return JsonNode.Parse(json);
        }
    }
}
