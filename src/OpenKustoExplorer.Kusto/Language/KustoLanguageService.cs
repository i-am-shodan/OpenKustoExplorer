using System.Text;
using Kusto.Language;
using Kusto.Language.Editor;
using Kusto.Language.Syntax;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Domain.Schema;

namespace OpenKustoExplorer.Kusto.Language;

/// <summary>
/// Provides schema-aware KQL editor intelligence using the official Kusto language service.
/// </summary>
/// <remarks>
/// Instances retain one immutable script snapshot for incremental consecutive edits and are safe
/// to use concurrently. Cancellation is forwarded to the Kusto parser and binder.
/// </remarks>
public sealed class KustoLanguageService : IKustoLanguageService
{
    private readonly Lock scriptCacheLock = new();
    private KustoDatabaseSchema? cachedDatabaseSchema;
    private KustoDatabaseSchema[] cachedKnownDatabaseSchemas = [];
    private CodeScript? cachedScript;

    /// <inheritdoc />
    public IReadOnlyList<OpenKustoExplorer.Application.Connections.KustoDataSourceTarget> GetReferencedDataSources(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            return KustoFederatedQueryPlanner.GetReferencedDataSources(text);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or UriFormatException)
        {
            return [];
        }
    }

    /// <inheritdoc />
    public string? GetLocalQueryValidationError(string text, string localDatabaseName)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(localDatabaseName);
        try
        {
            KustoFederatedQueryPlanner planner = new();
            string localText = planner.TryPlan(text, localDatabaseName, out KustoFederatedQueryPlan? plan)
                ? plan!.LocalQueryText
                : text;
            string? unsupported = null;
            KustoCode.Parse(localText).Syntax.WalkNodes(node =>
            {
                unsupported ??= node switch
                {
                    MakeSeriesOperator => "make-series",
                    FunctionCallExpression call when string.Equals(call.Name.SimpleName, "split", StringComparison.OrdinalIgnoreCase) => "split()",
                    _ => null,
                };
            });
            return unsupported is null ? null : $"Localhost cannot execute '{unsupported}' in its NativeAOT-compatible local engine. Use supported tabular KQL or keep this operation inside a remote-only let expression.";
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or UriFormatException)
        {
            return exception.Message;
        }
    }

    /// <inheritdoc />
    public KustoTimeShardRewrite? TryCreateTimeShardRewrite(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        KustoCode code = KustoCode.Parse(text);
        if (code.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            return null;
        }

        bool hasParameters = false;
        List<(int Start, int Length, string TimestampExpression, TimeSpan Lookback)> candidates = [];
        code.Syntax.WalkNodes(node =>
        {
            if (node is QueryParametersStatement)
            {
                hasParameters = true;
            }
            else if (node is FilterOperator filter)
            {
                filter.Condition.WalkNodes(condition =>
                {
                    if (TryCreateTimeShardCandidate(
                        condition,
                        text,
                        out (int Start, int Length, string TimestampExpression, TimeSpan Lookback) candidate))
                    {
                        candidates.Add(candidate);
                    }
                });
            }
        });
        if (hasParameters || candidates.Count != 1)
        {
            return null;
        }

        (int start, int length, string timestampExpression, TimeSpan lookback) = candidates[0];
        string startParameterName = CreateUniqueShardParameterName(text, "oke_shard_start");
        string endParameterName = CreateUniqueShardParameterName(text, "oke_shard_end");
        string predicate = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"({timestampExpression} >= {startParameterName} and {timestampExpression} < {endParameterName})");
        StringBuilder rewritten = new(text);
        rewritten.Remove(start, length);
        rewritten.Insert(start, predicate);
        rewritten.Insert(
            0,
            $"declare query_parameters({startParameterName}:datetime, {endParameterName}:datetime);{Environment.NewLine}");
        string queryText = rewritten.ToString();
        if (KustoCode.Parse(queryText).GetDiagnostics()
            .Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            return null;
        }

        return new KustoTimeShardRewrite(
            queryText,
            startParameterName,
            endParameterName,
            lookback,
            timestampExpression);
    }

    /// <inheritdoc />
    public IReadOnlyList<KustoDeclaredQueryParameter> GetDeclaredQueryParameters(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<KustoDeclaredQueryParameter> parameters = [];
        KustoCode.Parse(text).Syntax.WalkNodes(node =>
        {
            if (node is not QueryParametersStatement statement)
            {
                return;
            }

            parameters.AddRange(statement.Parameters
                .Select(item => item.Element.NameAndType)
                .Where(declaration => declaration.Type is PrimitiveTypeExpression)
                .Select(declaration => new KustoDeclaredQueryParameter(
                    declaration.Name.SimpleName,
                    ((PrimitiveTypeExpression)declaration.Type).Type.ValueText.ToLowerInvariant())));
        });
        return parameters;
    }

    /// <inheritdoc />
    public KustoGraphQueryPlan? GetGraphQueryPlanAtPosition(string text, int caretPosition)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(caretPosition);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(caretPosition, text.Length);

        KustoQuerySelection? selection = GetQueryAtPosition(text, caretPosition);
        KustoGraphQueryPlan? plan = null;

        if (selection is not null)
        {
            KustoCode code = KustoCode.Parse(selection.Text);
            ExpressionStatement? finalStatement = FindFinalExpressionStatement(code.Syntax);
            MakeGraphOperator? namedMakeGraph = finalStatement?.Expression is NameReference graphReference
                ? FindNamedMakeGraphOperator(code.Syntax, graphReference)
                : null;

            if (finalStatement?.Expression is PipeExpression { Operator: MakeGraphOperator makeGraph })
            {
                plan = CreateGraphQueryPlan(
                    selection,
                    finalStatement.Expression,
                    KustoGraphSourceKind.MakeGraph,
                    makeGraph.SourceColumn.SimpleName,
                    makeGraph.TargetColumn.SimpleName);
            }
            else if (finalStatement?.Expression is NameReference && namedMakeGraph is not null)
            {
                plan = CreateGraphQueryPlan(
                    selection,
                    finalStatement.Expression,
                    KustoGraphSourceKind.MakeGraph,
                    namedMakeGraph.SourceColumn.SimpleName,
                    namedMakeGraph.TargetColumn.SimpleName);
            }
            else if (finalStatement?.Expression is FunctionCallExpression graphFunction
                && string.Equals(graphFunction.Name.SimpleName, "graph", StringComparison.OrdinalIgnoreCase))
            {
                plan = CreateGraphQueryPlan(
                    selection,
                    finalStatement.Expression,
                    KustoGraphSourceKind.GraphFunction,
                    null,
                    null);
            }
        }

        return plan;
    }

    /// <inheritdoc />
    public KustoQuerySelection? GetQueryAtPosition(string text, int caretPosition)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(caretPosition);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(caretPosition, text.Length);

        CodeScript script = CodeScript.From(text, GlobalState.Default);
        CodeBlock? block = GetNearestExecutableBlock(script, caretPosition);
        KustoQuerySelection? selection = block is null ? null : CreateQuerySelection(text, block);

        return selection;
    }

    /// <inheritdoc />
    public KustoVisualization? GetVisualizationAtPosition(string text, int caretPosition)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(caretPosition);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(caretPosition, text.Length);

        CodeScript script = CodeScript.From(text, GlobalState.Default);
        CodeBlock? block = GetNearestExecutableBlock(script, caretPosition);
        KustoVisualization? visualization = null;

        if (block is not null)
        {
            visualization = KustoRenderInstructionsParser.Extract(block.Text).Visualization;
        }

        return visualization;
    }

    /// <inheritdoc />
    public KustoSyntaxHelp? GetSyntaxHelp(
        string text,
        int position,
        KustoDatabaseSchema databaseSchema,
        CancellationToken cancellationToken = default)
    {
        return GetSyntaxHelp(text, position, databaseSchema, [], cancellationToken);
    }

    /// <inheritdoc />
    public KustoSyntaxHelp? GetSyntaxHelp(
        string text,
        int position,
        KustoDatabaseSchema databaseSchema,
        IReadOnlyList<KustoDatabaseSchema> knownDatabaseSchemas,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(databaseSchema);
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, text.Length);
        cancellationToken.ThrowIfCancellationRequested();

        CodeScript script = GetOrUpdateScript(text, databaseSchema, knownDatabaseSchemas);
        return CreateSyntaxHelp(text, position, script, cancellationToken);
    }

    /// <inheritdoc />
    public KustoLanguageAnalysis Analyze(
        string text,
        int caretPosition,
        KustoDatabaseSchema databaseSchema,
        CancellationToken cancellationToken = default)
    {
        return Analyze(text, caretPosition, databaseSchema, [], cancellationToken);
    }

    /// <inheritdoc />
    public KustoLanguageAnalysis Analyze(
        string text,
        int caretPosition,
        KustoDatabaseSchema databaseSchema,
        IReadOnlyList<KustoDatabaseSchema> knownDatabaseSchemas,
        CancellationToken cancellationToken)
    {
        ValidateAnalysisRequest(text, caretPosition, databaseSchema, cancellationToken);
        CodeScript script = GetOrUpdateScript(text, databaseSchema, knownDatabaseSchemas);
        return AnalyzeCore(
            text,
            caretPosition,
            databaseSchema,
            script,
            includeCaretContext: true,
            cancellationToken);
    }

    /// <inheritdoc />
    public KustoLanguageAnalysis AnalyzeDocument(
        string text,
        int caretPosition,
        KustoDatabaseSchema databaseSchema,
        CancellationToken cancellationToken = default)
    {
        return AnalyzeDocument(text, caretPosition, databaseSchema, [], cancellationToken);
    }

    /// <inheritdoc />
    public KustoLanguageAnalysis AnalyzeDocument(
        string text,
        int caretPosition,
        KustoDatabaseSchema databaseSchema,
        IReadOnlyList<KustoDatabaseSchema> knownDatabaseSchemas,
        CancellationToken cancellationToken)
    {
        ValidateAnalysisRequest(text, caretPosition, databaseSchema, cancellationToken);
        CodeScript script = GetOrUpdateScript(text, databaseSchema, knownDatabaseSchemas);
        return AnalyzeCore(
            text,
            caretPosition,
            databaseSchema,
            script,
            includeCaretContext: false,
            cancellationToken);
    }

    private static KustoLanguageAnalysis AnalyzeCore(
        string text,
        int caretPosition,
        KustoDatabaseSchema databaseSchema,
        CodeScript script,
        bool includeCaretContext,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(databaseSchema);
        ArgumentOutOfRangeException.ThrowIfNegative(caretPosition);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(caretPosition, text.Length);
        cancellationToken.ThrowIfCancellationRequested();

        List<KustoClassification> classifications = [];
        List<KustoDiagnostic> diagnostics = [];

        foreach (CodeBlock block in script.Blocks.Where(IsExecutableBlock))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClassificationInfo classificationInfo = block.Service.GetClassifications(
                block.Start,
                block.Length,
                cancellationToken: cancellationToken);
            classifications.AddRange(classificationInfo.Classifications.Select(
                CreateClassification));
            diagnostics.AddRange(block.Service
                .GetDiagnostics(cancellationToken: cancellationToken)
                .Select(CreateDiagnostic));
        }

        int completionEditStart = caretPosition;
        int completionEditLength = 0;
        IReadOnlyList<KustoCompletion> completions = Array.Empty<KustoCompletion>();
        KustoSyntaxHelp? syntaxHelp = null;
        if (includeCaretContext)
        {
            CodeBlock? completionBlock = GetNearestBlock(script, caretPosition);
            CompletionInfo completionInfo = completionBlock is null
                ? CompletionInfo.Empty
                : completionBlock.Service.GetCompletionItems(
                    Math.Clamp(caretPosition, completionBlock.Start, completionBlock.End),
                    cancellationToken: cancellationToken);
            completionEditStart = completionBlock is null ? caretPosition : completionInfo.EditStart;
            completionEditLength = completionInfo.EditLength;
            bool isQuerySourceStart = completionBlock is not null
                && IsQuerySourceStart(completionBlock, caretPosition);
            CompletionItem[] completionItems = completionInfo.Items
                .Where(item => !isQuerySourceStart || IsValidAtQuerySourceStart(item.Kind))
                .ToArray();
            completions = KustoCompletionRanker.Rank(
                completionItems,
                text,
                caretPosition,
                completionEditStart,
                isQuerySourceStart,
                classifications);
            syntaxHelp = CreateSyntaxHelp(
                text,
                caretPosition,
                script,
                cancellationToken);
        }

        KustoLanguageAnalysis analysis = new(
            classifications,
            completions,
            diagnostics,
            completionEditStart,
            completionEditLength,
            syntaxHelp);

        return analysis;
    }

    private static void ValidateAnalysisRequest(
        string text,
        int caretPosition,
        KustoDatabaseSchema databaseSchema,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(databaseSchema);
        ArgumentOutOfRangeException.ThrowIfNegative(caretPosition);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(caretPosition, text.Length);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static KustoSyntaxHelp? CreateSyntaxHelp(
        string text,
        int position,
        CodeScript script,
        CancellationToken cancellationToken)
    {
        if (text.Length == 0)
        {
            return null;
        }

        int helpPosition = GetHelpPosition(text, position);
        CodeBlock? block = GetNearestBlock(script, helpPosition);
        if (block is null)
        {
            return null;
        }

        TextRange element = block.Service.GetElement(
            helpPosition,
            cancellationToken: cancellationToken);
        if (element.Length == 0 || element.Start < 0 || element.End > text.Length)
        {
            return null;
        }

        string elementText = text.Substring(element.Start, element.Length);
        _ = KustoHelpCatalog.TryGet(elementText, out KustoHelpCatalogEntry? catalogEntry);
        QuickInfoItem? semanticItem = null;
        QuickInfo? quickInfo = null;
        if (catalogEntry?.Signature is null)
        {
            quickInfo = block.Service.GetQuickInfo(
                helpPosition,
                QuickInfoOptions.Default.WithShowDiagnostics(false),
                cancellationToken);
            semanticItem = quickInfo.Items.FirstOrDefault(item =>
                item.Kind is not (QuickInfoKind.Text
                    or QuickInfoKind.Error
                    or QuickInfoKind.Literal
                    or QuickInfoKind.Warning
                    or QuickInfoKind.Suggestion));
        }

        if (catalogEntry is not null)
        {
            return new KustoSyntaxHelp(
                catalogEntry.Title,
                catalogEntry.Kind,
                semanticItem?.Text ?? catalogEntry.Signature,
                catalogEntry.Description,
                element.Start,
                element.Length,
                catalogEntry.DocumentationUri);
        }

        if (semanticItem is null)
        {
            return null;
        }

        string? semanticDescription = quickInfo?.Items
            .FirstOrDefault(item => item.Kind == QuickInfoKind.Text && !string.IsNullOrWhiteSpace(item.Text))
            ?.Text;
        return new KustoSyntaxHelp(
            elementText,
            GetHelpKind(semanticItem.Kind),
            semanticItem.Text,
            semanticDescription ?? GetSemanticDescription(semanticItem.Kind),
            element.Start,
            element.Length,
            null);
    }

    private static KustoGraphQueryPlan? CreateGraphQueryPlan(
        KustoQuerySelection selection,
        Expression graphExpression,
        KustoGraphSourceKind sourceKind,
        string? sourceColumnName,
        string? targetColumnName)
    {
        string identifierPrefix = CreateUniqueGraphIdentifierPrefix(selection.Text);
        string nodeTableName = $"{identifierPrefix}_nodes";
        string edgeTableName = $"{identifierPrefix}_edges";
        string nodeHashColumnName = $"{identifierPrefix}_node_hash";
        string sourceHashColumnName = $"{identifierPrefix}_source_hash";
        string targetHashColumnName = $"{identifierPrefix}_target_hash";
        string graphExpressionText = selection.Text.Substring(graphExpression.TextStart, graphExpression.Width).Trim();
        StringBuilder exportQuery = new();
        exportQuery.Append(selection.Text.AsSpan(0, graphExpression.TextStart));
        exportQuery.AppendLine(graphExpressionText);
        exportQuery.Append("| graph-to-table nodes as ")
            .Append(nodeTableName)
            .Append(" with_node_id=")
            .Append(nodeHashColumnName)
            .Append(", edges as ")
            .Append(edgeTableName)
            .Append(" with_source_id=")
            .Append(sourceHashColumnName)
            .Append(" with_target_id=")
            .Append(targetHashColumnName)
            .AppendLine(";");
        exportQuery.Append(nodeTableName).AppendLine(";");
        exportQuery.Append(edgeTableName);
        string exportQueryText = exportQuery.ToString();
        KustoCode exportedCode = KustoCode.Parse(exportQueryText);
        bool hasGraphExport = false;
        exportedCode.Syntax.WalkNodes(node => hasGraphExport |= node is GraphToTableOperator);
        KustoGraphQueryPlan? plan = null;

        if (!exportedCode.Syntax.HasSyntaxDiagnostics && hasGraphExport)
        {
            plan = new KustoGraphQueryPlan(
                selection,
                sourceKind,
                exportQueryText,
                nodeTableName,
                edgeTableName,
                nodeHashColumnName,
                sourceHashColumnName,
                targetHashColumnName,
                sourceColumnName,
                targetColumnName);
        }

        return plan;
    }

    private static string CreateUniqueGraphIdentifierPrefix(string queryText)
    {
        const string BasePrefix = "__oke_graph_export";
        string prefix = BasePrefix;
        int suffix = 1;

        while (queryText.Contains(prefix, StringComparison.Ordinal))
        {
            prefix = $"{BasePrefix}_{suffix}";
            suffix++;
        }

        return prefix;
    }

    private static string CreateUniqueShardParameterName(string queryText, string baseName)
    {
        string name = baseName;
        int suffix = 1;
        while (queryText.Contains(name, StringComparison.Ordinal))
        {
            name = $"{baseName}_{suffix}";
            suffix++;
        }

        return name;
    }

    private static bool TryCreateTimeShardCandidate(
        SyntaxNode node,
        string queryText,
        out (int Start, int Length, string TimestampExpression, TimeSpan Lookback) candidate)
    {
        candidate = default;
        NameReference? timestamp = null;
        TimeSpan lookback = default;
        if (node is BinaryExpression lowerBound
            && lowerBound.Kind == SyntaxKind.GreaterThanOrEqualExpression
            && lowerBound.Left is NameReference lowerBoundTimestamp
            && TryGetAgoLookback(lowerBound.Right, out lookback))
        {
            timestamp = lowerBoundTimestamp;
        }
        else if (node is BetweenExpression between
            && between.Kind == SyntaxKind.BetweenExpression
            && between.Left is NameReference betweenTimestamp
            && TryGetAgoLookback(between.Right.First, out lookback)
            && IsNowCall(between.Right.Second))
        {
            timestamp = betweenTimestamp;
        }

        if (timestamp is null)
        {
            return false;
        }

        candidate = (
            node.TextStart,
            node.Width,
            queryText.Substring(timestamp.TextStart, timestamp.Width),
            lookback);
        return true;
    }

    private static bool TryGetAgoLookback(Expression expression, out TimeSpan lookback)
    {
        lookback = default;
        if (expression is not FunctionCallExpression call
            || !string.Equals(call.Name.SimpleName, "ago", StringComparison.OrdinalIgnoreCase)
            || call.ArgumentList.Expressions.Count != 1
            || call.ArgumentList.Expressions[0].Element is not LiteralExpression literal
            || literal.LiteralValueInfo.Value is not TimeSpan value
            || value <= TimeSpan.Zero)
        {
            return false;
        }

        lookback = value;
        return true;
    }

    private static bool IsNowCall(Expression expression)
    {
        return expression is FunctionCallExpression call
            && string.Equals(call.Name.SimpleName, "now", StringComparison.OrdinalIgnoreCase)
            && call.ArgumentList.Expressions.Count == 0;
    }

    private static MakeGraphOperator? FindNamedMakeGraphOperator(
        SyntaxNode syntax,
        NameReference graphReference)
    {
        MakeGraphOperator? makeGraph = null;
        int declarationStart = -1;
        syntax.WalkNodes(node =>
        {
            if (node is LetStatement declaration
                && declaration.Expression is PipeExpression { Operator: MakeGraphOperator candidateMakeGraph }
                && declaration.TextStart < graphReference.TextStart
                && declaration.TextStart > declarationStart
                && string.Equals(
                    declaration.Name.SimpleName,
                    graphReference.SimpleName,
                    StringComparison.OrdinalIgnoreCase))
            {
                makeGraph = candidateMakeGraph;
                declarationStart = declaration.TextStart;
            }
        });

        return makeGraph;
    }

    private static ExpressionStatement? FindFinalExpressionStatement(SyntaxNode syntax)
    {
        ExpressionStatement? finalStatement = null;
        syntax.WalkNodes(node =>
        {
            if (node is ExpressionStatement candidate
                && (finalStatement is null || candidate.TextStart > finalStatement.TextStart))
            {
                finalStatement = candidate;
            }
        });
        return finalStatement;
    }

    private static KustoQuerySelection CreateQuerySelection(string text, CodeBlock block)
    {
        int start = block.Start;
        int end = block.End;

        while (start < end && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        string selectedText = text.Substring(start, end - start);
        return new KustoQuerySelection(selectedText, start, end - start);
    }

    private static int GetBlockDistance(CodeBlock block, int caretPosition)
    {
        int distance = caretPosition < block.Start
            ? block.Start - caretPosition
            : Math.Max(0, caretPosition - block.End);

        return distance;
    }

    private static CodeBlock? GetNearestExecutableBlock(CodeScript script, int caretPosition)
    {
        CodeBlock? block = script.Blocks
            .Where(IsExecutableBlock)
            .OrderBy(candidate => GetBlockDistance(candidate, caretPosition))
            .ThenBy(candidate => candidate.Start > caretPosition)
            .FirstOrDefault();

        return block;
    }

    private static CodeBlock? GetNearestBlock(CodeScript script, int caretPosition)
    {
        CodeBlock? block = script.Blocks
            .OrderBy(candidate => GetBlockDistance(candidate, caretPosition))
            .ThenBy(candidate => candidate.Start > caretPosition)
            .FirstOrDefault();

        return block;
    }

    private static bool IsExecutableBlock(CodeBlock block)
    {
        return !string.IsNullOrWhiteSpace(block.Text);
    }

    private static bool IsQuerySourceStart(CodeBlock block, int caretPosition)
    {
        int localPosition = Math.Clamp(caretPosition - block.Start, 0, block.Length);
        int tokenStart = localPosition;

        while (tokenStart > 0
            && (char.IsLetterOrDigit(block.Text[tokenStart - 1]) || block.Text[tokenStart - 1] == '_'))
        {
            tokenStart--;
        }

        int previousPosition = tokenStart - 1;

        while (previousPosition >= 0 && char.IsWhiteSpace(block.Text[previousPosition]))
        {
            previousPosition--;
        }

        return previousPosition < 0 || block.Text[previousPosition] == ';';
    }

    private static int GetHelpPosition(string text, int position)
    {
        int boundedPosition = Math.Min(position, text.Length - 1);
        bool followsSyntax = position > 0
            && IsHelpTokenCharacter(text[position - 1])
            && (position == text.Length || !IsHelpTokenCharacter(text[boundedPosition]));
        return followsSyntax ? position - 1 : boundedPosition;
    }

    private static bool IsHelpTokenCharacter(char character)
    {
        return char.IsLetterOrDigit(character)
            || character is '_' or '-' or '=' or '!' or '~' or '<' or '>';
    }

    private static string GetHelpKind(QuickInfoKind kind)
    {
        return kind switch
        {
            QuickInfoKind.BuiltInFunction => "Built-in function",
            QuickInfoKind.DatabaseFunction => "Database function",
            QuickInfoKind.LocalFunction => "Local function",
            _ => kind.ToString(),
        };
    }

    private static string GetSemanticDescription(QuickInfoKind kind)
    {
        return kind switch
        {
            QuickInfoKind.Column => "A column available in the current query scope.",
            QuickInfoKind.Table => "A tabular data source available in the current query scope.",
            QuickInfoKind.Variable => "A value defined in the current query.",
            QuickInfoKind.Parameter => "A parameter accepted by the current function or query.",
            QuickInfoKind.DatabaseFunction => "A stored function in the active database.",
            QuickInfoKind.LocalFunction => "A function defined in the current query.",
            QuickInfoKind.BuiltInFunction => "A built-in KQL function.",
            _ => "A KQL syntax element in the current query.",
        };
    }

    private static bool IsValidAtQuerySourceStart(CompletionKind kind)
    {
        return kind is not CompletionKind.CommandPrefix
            and not CompletionKind.TabularSuffix
            and not CompletionKind.ScalarInfix
            and not CompletionKind.Column
            and not CompletionKind.Parameter
            and not CompletionKind.Punctuation;
    }

    private static KustoClassification CreateClassification(ClassifiedRange classifiedRange)
    {
        KustoClassification classification = new(
            classifiedRange.Kind.ToString(),
            classifiedRange.Start,
            classifiedRange.Length);

        return classification;
    }

    private static KustoDiagnostic CreateDiagnostic(Diagnostic diagnostic)
    {
        KustoDiagnostic result = new(
            diagnostic.Code,
            diagnostic.Severity,
            diagnostic.Message,
            diagnostic.Start,
            diagnostic.Length);

        return result;
    }

    private CodeScript GetOrUpdateScript(string text, KustoDatabaseSchema databaseSchema, IReadOnlyList<KustoDatabaseSchema> knownDatabaseSchemas)
    {
        ArgumentNullException.ThrowIfNull(knownDatabaseSchemas);
        lock (scriptCacheLock)
        {
            if (cachedScript is not null && ReferenceEquals(cachedDatabaseSchema, databaseSchema)
                && cachedKnownDatabaseSchemas.SequenceEqual(knownDatabaseSchemas))
            {
                cachedScript = cachedScript.WithText(text);
            }
            else
            {
                GlobalState globalState = KustoGlobalStateFactory.Create(databaseSchema, knownDatabaseSchemas);
                cachedScript = CodeScript.From(text, globalState);
                cachedDatabaseSchema = databaseSchema;
                cachedKnownDatabaseSchemas = knownDatabaseSchemas.ToArray();
            }

            return cachedScript;
        }
    }
}
