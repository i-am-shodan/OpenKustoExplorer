using System.Text;
using Kusto.Language;
using Kusto.Language.Syntax;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Kusto.Language;

/// <summary>
/// Plans a conservative mixed Localhost/ADX subset using official Kusto syntax spans.
/// </summary>
public sealed class KustoFederatedQueryPlanner : IKustoFederatedQueryPlanner
{
    /// <inheritdoc />
    public KustoFederatedQueryPlan Plan(string queryText, string localDatabaseName)
    {
        return TryPlan(queryText, localDatabaseName, out KustoFederatedQueryPlan? plan)
            ? plan!
            : throw new InvalidDataException(
                "A federated query requires at least one remote ADX let expression.");
    }

    /// <inheritdoc />
    public bool TryPlan(
        string queryText,
        string localDatabaseName,
        out KustoFederatedQueryPlan? plan)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        ArgumentException.ThrowIfNullOrWhiteSpace(localDatabaseName);
        KustoCode code = KustoCode.Parse(queryText);
        if (code.Syntax is not QueryBlock block)
        {
            throw new InvalidDataException("The federated query must be one KQL query block.");
        }

        List<KustoFederatedRemoteLeg> remoteLegs = [];
        List<TextReplacement> replacements = [];
        List<TextRange> remoteRanges = [];
        Dictionary<string, int> remoteAliases = new(StringComparer.Ordinal);
        CollectRemoteLegs(block, queryText, remoteLegs, replacements, remoteRanges, remoteAliases);

        QualifiedTableReference[] qualifiedTables = FindQualifiedTables(code.Syntax);
        if (remoteLegs.Count == 0)
        {
            if (qualifiedTables.Any(reference => !reference.IsLocalhost))
            {
                throw new InvalidDataException("Remote ADX references must be isolated in let expressions.");
            }

            if (qualifiedTables.Length == 0)
            {
                plan = null;
                return false;
            }
        }

        foreach (QualifiedTableReference reference in qualifiedTables)
        {
            if (remoteRanges.Any(range => range.Contains(reference.Start)))
            {
                continue;
            }

            if (!reference.IsLocalhost)
            {
                throw new InvalidDataException("Remote ADX references must be isolated in let expressions.");
            }

            if (!string.Equals(reference.DatabaseName, localDatabaseName, StringComparison.Ordinal))
            {
                throw new InvalidDataException("Cross-database Localhost federation is not supported yet.");
            }

            replacements.Add(new TextReplacement(
                reference.Start,
                reference.Length,
                $"['{reference.TableName.Replace("'", "''", StringComparison.Ordinal)}']"));
        }

        List<KustoFederatedMembershipBinding> membershipBindings = [];
        CollectMembershipBindings(
            block,
            queryText,
            remoteAliases,
            remoteRanges,
            replacements,
            membershipBindings);
        string localQueryText = ApplyReplacements(queryText, replacements);
        plan = new KustoFederatedQueryPlan(
            localDatabaseName,
            localQueryText,
            remoteLegs,
            membershipBindings);
        return true;
    }

    /// <summary>Finds literal table targets without planning execution or loading schema/data.</summary>
    /// <param name="queryText">The source query text.</param>
    /// <returns>The distinct referenced Localhost/ADX database targets.</returns>
    internal static IReadOnlyList<KustoDataSourceTarget> GetReferencedDataSources(string queryText)
    {
        return FindQualifiedTables(KustoCode.Parse(queryText).Syntax)
            .Select(reference => reference.IsLocalhost
                ? KustoDataSourceTarget.CreateLocalhost(reference.DatabaseName)
                : KustoDataSourceTarget.CreateAdx(NormalizeClusterUri(reference.ClusterName), reference.DatabaseName))
            .Distinct().ToArray();
    }

    private static string ApplyReplacements(string text, IEnumerable<TextReplacement> replacements)
    {
        StringBuilder builder = new(text);
        foreach (TextReplacement replacement in replacements.OrderByDescending(item => item.Start))
        {
            builder.Remove(replacement.Start, replacement.Length);
            builder.Insert(replacement.Start, replacement.Text);
        }

        return builder.ToString();
    }

    private static void CollectRemoteLegs(
        QueryBlock block,
        string queryText,
        List<KustoFederatedRemoteLeg> remoteLegs,
        List<TextReplacement> replacements,
        List<TextRange> remoteRanges,
        Dictionary<string, int> remoteAliases)
    {
        foreach (SeparatedElement<Statement> statementElement in block.Statements)
        {
            if (statementElement.Element is not LetStatement letStatement
                || !TryCreateRemoteLeg(
                    letStatement,
                    remoteLegs.Count,
                    queryText,
                    out KustoFederatedRemoteLeg? leg))
            {
                continue;
            }

            QualifiedTableReference[] references = FindQualifiedTables(letStatement.Expression);
            if (references.Any(reference => reference.IsLocalhost))
            {
                throw new InvalidDataException("A remote federated let expression cannot reference Localhost data.");
            }

            int legIndex = remoteLegs.Count;
            remoteLegs.Add(leg!);
            remoteAliases.Add(letStatement.Name.SimpleName, legIndex);
            replacements.Add(new TextReplacement(
                letStatement.Expression.TextStart,
                letStatement.Expression.Width,
                $"['{leg!.StagedTableName}']"));
            remoteRanges.Add(new TextRange(letStatement.Expression.TextStart, letStatement.Expression.Width));
        }
    }

    private static void CollectMembershipBindings(
        QueryBlock block,
        string queryText,
        Dictionary<string, int> remoteAliases,
        IReadOnlyCollection<TextRange> remoteRanges,
        List<TextReplacement> replacements,
        List<KustoFederatedMembershipBinding> membershipBindings)
    {
        block.WalkNodes(node =>
        {
            if (node is not InExpression expression
                || remoteRanges.Any(range => range.Contains(expression.TextStart)))
            {
                return;
            }

            NameReference[] referencedAliases = expression.Right.Expressions
                .Select(item => item.Element)
                .OfType<NameReference>()
                .Where(name => remoteAliases.ContainsKey(name.SimpleName))
                .ToArray();
            if (referencedAliases.Length == 0)
            {
                CollectLocalMembershipBinding(block, expression, queryText, replacements, membershipBindings);
                return;
            }

            if (expression.Right.Expressions.Count != 1 || referencedAliases.Length != 1)
            {
                throw new InvalidDataException(
                    "A federated in expression must contain exactly one remote let name.");
            }

            NameReference reference = referencedAliases[0];
            if (!string.Equals(expression.Operator.Text, "in", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "Federated membership currently supports only the case-sensitive in operator.");
            }

            string placeholder = CreateUniqueName(queryText, "__oke_membership_", membershipBindings.Count);
            replacements.Add(new TextReplacement(expression.TextStart, expression.Width, placeholder));
            membershipBindings.Add(new KustoFederatedMembershipBinding(
                placeholder,
                remoteAliases[reference.SimpleName],
                queryText.Substring(expression.Left.TextStart, expression.Left.Width)));
        });
    }

    private static void CollectLocalMembershipBinding(
        QueryBlock block,
        InExpression expression,
        string queryText,
        List<TextReplacement> replacements,
        List<KustoFederatedMembershipBinding> bindings)
    {
        if (expression.Right.Expressions.Count != 1 || expression.Right.Expressions[0].Element is not NameReference reference
            || !string.Equals(expression.Operator.Text, "in", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        LetStatement? declaration = block.Statements.Select(statement => statement.Element).OfType<LetStatement>()
            .FirstOrDefault(statement => statement.Name.SimpleName == reference.SimpleName);
        if (declaration is null || declaration.Expression is not (PipeExpression or NameReference or PathExpression))
        {
            return;
        }

        int prefixLength = block.Statements
            .Where(statement => statement.TextStart + statement.Width <= expression.TextStart)
            .Select(statement => statement.TextStart + statement.Width)
            .DefaultIfEmpty(0).Max();
        string prefix = ApplyReplacements(queryText[..prefixLength], replacements.Where(replacement => replacement.Start + replacement.Length <= prefixLength));
        string localSource = string.Concat(prefix.AsSpan(), Environment.NewLine.AsSpan(), queryText.AsSpan(reference.TextStart, reference.Width));
        string placeholder = CreateUniqueName(queryText, "__oke_membership_", bindings.Count);
        replacements.Add(new TextReplacement(expression.TextStart, expression.Width, placeholder));
        bindings.Add(new KustoFederatedMembershipBinding(
            placeholder,
            localSource,
            queryText.Substring(expression.Left.TextStart, expression.Left.Width)));
    }

    private static string CreateUniqueName(string queryText, string prefix, int startIndex)
    {
        int index = startIndex;
        string candidate;
        do
        {
            candidate = $"{prefix}{index:D4}";
            index++;
        }
        while (queryText.Contains(candidate, StringComparison.Ordinal));

        return candidate;
    }

    private static QualifiedTableReference[] FindQualifiedTables(SyntaxNode syntax)
    {
        List<QualifiedTableReference> references = [];
        syntax.WalkNodes(node =>
        {
            if (node is PathExpression path && TryReadQualifiedTable(path, out QualifiedTableReference? reference))
            {
                references.Add(reference!);
            }
        });
        return references.ToArray();
    }

    private static string GetLiteral(FunctionCallExpression call, string functionName)
    {
        if (call.ArgumentList.Expressions.Count != 1
            || call.ArgumentList.Expressions[0].Element is not LiteralExpression literal
            || literal.LiteralValueInfo.Value is not string value
            || string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidDataException($"The {functionName}() reference must contain one string literal.");
        }

        return value;
    }

    private static Uri NormalizeClusterUri(string value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out Uri? absolute))
        {
            return KustoDataSourceTarget.CreateAdx(absolute, "placeholder").ClusterUri!;
        }

        string host = value.Contains('.', StringComparison.Ordinal)
            ? value
            : $"{value}.kusto.windows.net";
        return new Uri($"https://{host}", UriKind.Absolute);
    }

    private static bool TryCreateRemoteLeg(
        LetStatement statement,
        int index,
        string queryText,
        out KustoFederatedRemoteLeg? leg)
    {
        QualifiedTableReference[] references = FindQualifiedTables(statement.Expression);
        QualifiedTableReference[] remoteReferences = references.Where(reference => !reference.IsLocalhost).ToArray();
        if (remoteReferences.Length == 0)
        {
            leg = null;
            return false;
        }

        QualifiedTableReference first = remoteReferences[0];
        if (remoteReferences.Any(reference => !string.Equals(
                reference.ClusterName,
                first.ClusterName,
                StringComparison.OrdinalIgnoreCase)
            || !string.Equals(reference.DatabaseName, first.DatabaseName, StringComparison.Ordinal)))
        {
            throw new InvalidDataException("One remote federated let expression may target only one ADX database.");
        }

        string expressionText = queryText.Substring(
            statement.Expression.TextStart,
            statement.Expression.Width).Trim();
        string stagedTableName = $"__oke_remote_{index:D4}_{Guid.NewGuid():N}";
        leg = new KustoFederatedRemoteLeg(
            stagedTableName,
            new KustoQueryRequest(
                NormalizeClusterUri(first.ClusterName),
                first.DatabaseName,
                expressionText));
        return true;
    }

    private static bool TryReadQualifiedTable(
        PathExpression path,
        out QualifiedTableReference? reference)
    {
        reference = null;
        if (path.Selector is not NameReference table
            || path.Expression is not PathExpression databasePath
            || databasePath.Selector is not FunctionCallExpression databaseCall
            || !string.Equals(databaseCall.Name.SimpleName, "database", StringComparison.OrdinalIgnoreCase)
            || databasePath.Expression is not FunctionCallExpression clusterCall
            || !string.Equals(clusterCall.Name.SimpleName, "cluster", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string clusterName = GetLiteral(clusterCall, "cluster");
        string databaseName = GetLiteral(databaseCall, "database");
        reference = new QualifiedTableReference(
            path.TextStart,
            path.Width,
            clusterName,
            databaseName,
            table.SimpleName,
            string.Equals(clusterName, KustoDataSourceTarget.LocalhostClusterName, StringComparison.OrdinalIgnoreCase));
        return true;
    }

    private sealed record QualifiedTableReference(
        int Start,
        int Length,
        string ClusterName,
        string DatabaseName,
        string TableName,
        bool IsLocalhost);

    private sealed record TextRange(int Start, int Length)
    {
        internal bool Contains(int position) => position >= Start && position < Start + Length;
    }

    private sealed record TextReplacement(int Start, int Length, string Text);
}
