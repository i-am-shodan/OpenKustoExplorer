using System.Text;
using Kusto.Language;
using Kusto.Language.Symbols;
using Kusto.Language.Syntax;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Dashboards;
using OpenKustoExplorer.Domain.Schema;

namespace OpenKustoExplorer.Kusto.Language;

/// <summary>
/// Prepares a conservative, schema-bound read-only query with approved time filters on every source.
/// </summary>
public static class KustoAgentQueryPolicy
{
    private static readonly HashSet<string> AllowedOperators = new(StringComparer.Ordinal)
    {
        "FilterOperator", "ProjectOperator", "ProjectAwayOperator", "ProjectRenameOperator", "ExtendOperator",
        "SummarizeOperator", "SortOperator", "TakeOperator", "TopOperator", "DistinctOperator", "CountOperator",
        "RenderOperator", "SerializeOperator", "JoinOperator", "LookupOperator",
    };

    private static readonly HashSet<string> AllowedFunctions = new(StringComparer.Ordinal)
    {
        "count", "countif", "sum", "sumif", "avg", "min", "max", "dcount", "bin", "datetime", "timespan",
        "tostring", "tolong", "toint", "todouble", "toreal", "todatetime", "tolower", "toupper", "coalesce",
        "isempty", "isnotempty", "isnull", "isnotnull", "strlen", "strcat", "substring", "replace_string",
        "extract", "parse_json", "bag_keys", "array_length", "ago", "now", "startofday", "endofday",
    };

    /// <summary>
    /// Validates an agent query and inserts approved half-open UTC filters at its bound table references.
    /// </summary>
    /// <param name="queryText">The proposed complete query expression.</param>
    /// <param name="target">The requested database.</param>
    /// <param name="schema">The schema loaded for that database.</param>
    /// <param name="grant">The independently approved run scope.</param>
    /// <returns>The exact bounded query to review and execute.</returns>
    public static string Prepare(
        string queryText,
        KustoDataSourceTarget target,
        KustoDatabaseSchema schema,
        KustoAgentRunGrant grant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(grant);
        if (!grant.TimeWindowApproved)
        {
            throw new UnauthorizedAccessException("An explicit execution time window must be selected before preparing a query.");
        }

        if (!grant.Allows(target) || !string.Equals(target.DatabaseName, schema.DatabaseName, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("The requested database is outside the approved run scope.");
        }

        if (queryText.Length > 32_768)
        {
            throw new InvalidOperationException("The proposed query exceeds the supported length.");
        }

        KustoCode parsed = KustoCode.Parse(queryText);
        if (parsed.Syntax is not QueryBlock block || block.Statements.Count != 1
            || block.Statements[0].Element is not ExpressionStatement)
        {
            throw new InvalidOperationException("Agent execution requires one supported read-only query expression.");
        }

        string source = KustoDashboardQueryComposer.Compose(queryText, new KustoDashboardTimeRangeBounds(grant.StartUtc, grant.EndUtc));
        int prefixLength = source.Length - queryText.Length;
        KustoCode bound = KustoCode.ParseAndAnalyze(source, KustoGlobalStateFactory.Create(schema));
        if (bound.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            throw new InvalidOperationException("The proposed query has schema or syntax errors.");
        }

        List<(int Start, int Length, string Text)> replacements = [];
        bound.Syntax.WalkNodes(node =>
        {
            if (node.TextStart < prefixLength)
            {
                return;
            }

            ValidateNode(node, schema);

            if (node is NameReference reference && reference.ReferencedSymbol is TableSymbol table)
            {
                replacements.Add((reference.TextStart, reference.Width, BoundSource(reference, table, source, target, schema, grant)));
            }
        });
        if (replacements.Count == 0)
        {
            throw new InvalidOperationException("Agent queries must read at least one explicitly approved table.");
        }

        StringBuilder prepared = new(source);
        foreach ((int start, int length, string text) in replacements.OrderByDescending(replacement => replacement.Start))
        {
            prepared.Remove(start, length);
            prepared.Insert(start, text);
        }

        string executable = prepared.ToString();
        if (KustoCode.ParseAndAnalyze(executable, KustoGlobalStateFactory.Create(schema)).GetDiagnostics()
            .Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            throw new InvalidOperationException("The bounded query could not be validated against the approved schema.");
        }

        return executable;
    }

    /// <summary>
    /// Extracts the already validated, source-filtered body for a proposed dashboard widget.
    /// </summary>
    /// <param name="preparedQuery">The complete output of <see cref="Prepare"/>.</param>
    /// <returns>The expression retaining its dashboard time-variable predicates.</returns>
    public static string GetDashboardBody(string preparedQuery)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(preparedQuery);
        if (KustoCode.Parse(preparedQuery).Syntax is not QueryBlock block || block.Statements.Count != 3
            || block.Statements[2].Element is not ExpressionStatement expression)
        {
            throw new InvalidOperationException("The prepared widget query does not have the expected bounded structure.");
        }

        return preparedQuery.Substring(expression.TextStart, expression.Width);
    }

    /// <summary>
    /// Requires unmodified source rows before mapping retained fields into observed graph identities.
    /// </summary>
    /// <param name="preparedQuery">The exact previously executed policy-prepared query.</param>
    public static void ValidateGraphSource(string preparedQuery)
    {
        string body = GetDashboardBody(preparedQuery);
        KustoCode.Parse(body).Syntax.WalkNodes(node =>
        {
            if (node is QueryOperator operation
                && operation.Kind.ToString() is not ("FilterOperator" or "SortOperator" or "TakeOperator"))
            {
                throw new InvalidOperationException("Observed graph enrichment requires unchanged table rows, optionally filtered, sorted, or limited. Projected or derived identities require a separate semantic adapter.");
            }
        });
    }

    private static void ValidateNode(SyntaxNode node, KustoDatabaseSchema schema)
    {
        if (node is QueryOperator queryOperator && !AllowedOperators.Contains(queryOperator.Kind.ToString()))
        {
            throw new InvalidOperationException("The proposed query uses an operator not approved for agent execution.");
        }

        if (node is PathExpression || (node is FunctionCallExpression call
            && (!AllowedFunctions.Contains(call.Name.SimpleName)
                || schema.Functions.Any(function => string.Equals(function.Name, call.Name.SimpleName, StringComparison.Ordinal)))))
        {
            throw new InvalidOperationException("External, stored, and unsupported functions require separate review.");
        }
    }

    private static string BoundSource(
        NameReference reference,
        TableSymbol table,
        string source,
        KustoDataSourceTarget target,
        KustoDatabaseSchema schema,
        KustoAgentRunGrant grant)
    {
        KustoAgentTableScope approved = grant.TableScopes.SingleOrDefault(candidate =>
            candidate.Target.Equals(target) && string.Equals(candidate.TableName, table.Name, StringComparison.Ordinal))
            ?? throw new UnauthorizedAccessException("The query reads a table without an approved event-time mapping.");
        KustoTableSchema tableSchema = schema.Tables.Single(candidate => candidate.Name == table.Name);
        if (!tableSchema.Columns.Any(column => column.Name == approved.TimestampColumn && column.Type == KustoScalarType.DateTime))
        {
            throw new InvalidOperationException("The approved event-time column is not a datetime in the current schema.");
        }

        string timestamp = "['" + approved.TimestampColumn.Replace("'", "''", StringComparison.Ordinal) + "']";
        string original = source.Substring(reference.TextStart, reference.Width);
        return $"({original} | where {timestamp} >= _startTime and {timestamp} < _endTime)";
    }
}
