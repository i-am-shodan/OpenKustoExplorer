using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using Kusto.Language;
using Kusto.Language.Syntax;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Executes remote ADX legs, stages their results, and runs final relational KQL in Localhost.
/// </summary>
public sealed class KustoFederatedQueryService : IKustoFederatedQueryService
{
    private const int MaximumMembershipValues = 10_000;
    private const int MaximumMembershipTextLength = 1_048_576;
    private readonly IKustoFederatedQueryPlanner planner;
    private readonly IKustoQueryService remoteQueryService;
    private readonly IKustoLocalWorkspaceService workspace;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoFederatedQueryService"/> class.
    /// </summary>
    /// <param name="planner">The side-effect-free mixed-query planner.</param>
    /// <param name="remoteQueryService">The ADX query executor.</param>
    /// <param name="workspace">The Localhost staging and final execution workspace.</param>
    public KustoFederatedQueryService(
        IKustoFederatedQueryPlanner planner,
        IKustoQueryService remoteQueryService,
        IKustoLocalWorkspaceService workspace)
    {
        ArgumentNullException.ThrowIfNull(planner);
        ArgumentNullException.ThrowIfNull(remoteQueryService);
        ArgumentNullException.ThrowIfNull(workspace);
        this.planner = planner;
        this.remoteQueryService = remoteQueryService;
        this.workspace = workspace;
    }

    /// <inheritdoc />
    public bool IsFederatedQuery(string queryText, string localDatabaseName)
    {
        return planner.TryPlan(queryText, localDatabaseName, out _);
    }

    /// <inheritdoc />
    public async Task<KustoQueryResult> ExecuteAsync(
        string queryText,
        string localDatabaseName,
        CancellationToken cancellationToken = default)
    {
        KustoFederatedQueryPlan plan = planner.Plan(queryText, localDatabaseName);
        List<string> stagedTableNames = [];
        KustoQueryResult? result = null;
        ExceptionDispatchInfo? executionFailure = null;
        try
        {
            result = await ExecutePlanAsync(
                plan,
                remoteQueryService,
                workspace,
                stagedTableNames,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            executionFailure = ExceptionDispatchInfo.Capture(exception);
        }

        List<Exception> cleanupExceptions = await CleanupStagingAsync(
            plan,
            workspace,
            stagedTableNames).ConfigureAwait(false);
        if (executionFailure is not null)
        {
            for (int index = 0; index < cleanupExceptions.Count; index++)
            {
                executionFailure.SourceException.Data[$"FederationCleanup:{index}"] = cleanupExceptions[index].Message;
            }

            executionFailure.Throw();
        }

        if (cleanupExceptions.Count > 0)
        {
            throw new AggregateException("Federated staging cleanup failed.", cleanupExceptions);
        }

        return result ?? throw new InvalidOperationException("Federated execution produced no result.");
    }

    private static async Task<List<Exception>> CleanupStagingAsync(
        KustoFederatedQueryPlan plan,
        IKustoLocalWorkspaceService workspace,
        IEnumerable<string> stagedTableNames)
    {
        List<Exception> cleanupExceptions = [];
        foreach (string tableName in stagedTableNames)
        {
            try
            {
                await workspace.DeleteTableAsync(
                    plan.LocalDatabaseName,
                    tableName,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception cleanupException)
            {
                cleanupExceptions.Add(cleanupException);
            }
        }

        return cleanupExceptions;
    }

    private static async Task<KustoQueryResult> ExecutePlanAsync(
        KustoFederatedQueryPlan plan,
        IKustoQueryService remoteQueryService,
        IKustoLocalWorkspaceService workspace,
        List<string> stagedTableNames,
        CancellationToken cancellationToken)
    {
        await EnsureStagingTablesAvailableAsync(plan, workspace, cancellationToken).ConfigureAwait(false);
        Task<KustoQueryResult>[] remoteTasks = plan.RemoteLegs
            .Select(leg => remoteQueryService.ExecuteAsync(leg.Request, cancellationToken))
            .ToArray();
        KustoQueryResult[] remoteResults = await Task.WhenAll(remoteTasks).ConfigureAwait(false);
        KustoResultTable[] primaryTables = new KustoResultTable[remoteResults.Length];
        for (int index = 0; index < remoteResults.Length; index++)
        {
            KustoResultTable table = remoteResults[index].Tables.Count > 0
                ? remoteResults[index].Tables[0]
                : throw new InvalidDataException("Every federated remote leg must return a primary table.");
            primaryTables[index] = table;
            await workspace.ReplaceTableAsync(
                KustoResultLocalTableMapper.Create(
                    plan.LocalDatabaseName,
                    plan.RemoteLegs[index].StagedTableName,
                    table),
                cancellationToken).ConfigureAwait(false);
            stagedTableNames.Add(plan.RemoteLegs[index].StagedTableName);
        }

        string localQueryText = await ApplyMembershipBindingsAsync(plan, primaryTables, workspace, cancellationToken).ConfigureAwait(false);
        KustoQueryResult result = await workspace.ExecuteAsync(
            new KustoLocalQueryRequest(plan.LocalDatabaseName, localQueryText),
            cancellationToken).ConfigureAwait(false);
        return remoteResults.Any(remote => remote.Completeness != KustoQueryResultCompleteness.Complete)
            ? new KustoQueryResult(result.Tables, result.Duration, result.Visualization, KustoQueryResultCompleteness.RecordLimitReached)
            : result;
    }

    private static async Task EnsureStagingTablesAvailableAsync(
        KustoFederatedQueryPlan plan,
        IKustoLocalWorkspaceService workspace,
        CancellationToken cancellationToken)
    {
        KustoLocalDatabaseInfo? database = (await workspace
            .GetDatabasesAsync(cancellationToken)
            .ConfigureAwait(false))
            .FirstOrDefault(candidate => string.Equals(
                candidate.Name,
                plan.LocalDatabaseName,
                StringComparison.Ordinal));
        if (database is null)
        {
            return;
        }

        HashSet<string> existingNames = new(
            database.Tables.Select(table => table.Name),
            StringComparer.Ordinal);
        if (plan.RemoteLegs.Any(leg => existingNames.Contains(leg.StagedTableName)))
        {
            throw new InvalidOperationException("A federated staging table name collides with an existing Localhost table.");
        }
    }

    private static async Task<string> ApplyMembershipBindingsAsync(
        KustoFederatedQueryPlan plan,
        KustoResultTable[] primaryTables,
        IKustoLocalWorkspaceService workspace,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string> predicates = new(StringComparer.Ordinal);
        foreach (KustoFederatedMembershipBinding binding in plan.MembershipBindings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            KustoResultTable table;
            if (binding.LocalQueryText is string localSource)
            {
                localSource = ReplaceMembershipMarkers(localSource, predicates);
                KustoQueryResult values = await workspace.ExecuteAsync(
                    new KustoLocalQueryRequest(plan.LocalDatabaseName, localSource), cancellationToken).ConfigureAwait(false);
                table = values.Tables.Count > 0
                    ? values.Tables[0]
                    : throw new InvalidDataException("A local in source must return a primary table.");
            }
            else
            {
                table = primaryTables[binding.RemoteLegIndex];
            }

            string predicate = CreateMembershipPredicate(table, binding.LeftExpression);
            predicates.Add(binding.Placeholder, predicate);
        }

        return ReplaceMembershipMarkers(plan.LocalQueryText, predicates);
    }

    private static string ReplaceMembershipMarkers(string queryText, Dictionary<string, string> predicates)
    {
        List<(int Start, int Length, string Text)> replacements = [];
        KustoCode.Parse(queryText).Syntax.WalkNodes(node =>
        {
            if (node is NameReference reference && predicates.TryGetValue(reference.SimpleName, out string? predicate))
            {
                replacements.Add((reference.TextStart, reference.Width, predicate));
            }
        });
        StringBuilder builder = new(queryText);
        foreach ((int start, int length, string text) in replacements.OrderByDescending(item => item.Start))
        {
            builder.Remove(start, length);
            builder.Insert(start, text);
        }

        return builder.ToString();
    }

    private static string CreateMembershipPredicate(
        KustoResultTable table,
        string leftExpression)
    {
        if (table.Columns.Count == 0)
        {
            throw new InvalidDataException("A federated in source must return at least one column.");
        }

        if (table.Rows.Count > MaximumMembershipValues)
        {
            throw new InvalidDataException(
                $"A federated in source cannot exceed {MaximumMembershipValues.ToString(CultureInfo.InvariantCulture)} values.");
        }

        KustoResultColumn column = table.Columns[0];
        HashSet<string> uniqueValues = new(StringComparer.Ordinal);
        List<string> literals = [];
        foreach (KustoResultRow row in table.Rows)
        {
            string literal = FormatLiteral(row.ResultValues[0], column.TypeName);
            if (uniqueValues.Add(literal))
            {
                literals.Add(literal);
            }
        }

        if (literals.Count == 0)
        {
            return "false";
        }

        StringBuilder builder = new();
        builder.Append('(');
        foreach (string literal in literals)
        {
            if (builder.Length > 1)
            {
                builder.Append(" or ");
            }

            builder.Append('(');
            builder.Append(leftExpression);
            builder.Append(" == ");
            builder.Append(literal);
            builder.Append(')');
            if (builder.Length > MaximumMembershipTextLength)
            {
                throw new InvalidDataException("A federated in source produced more than 1 MiB of local predicates.");
            }
        }

        return builder.Append(')').ToString();
    }

    private static string FormatLiteral(KustoResultValue value, string typeName)
    {
        string normalizedType = typeName.ToLowerInvariant();
        if (value.IsNull)
        {
            return FormatNullLiteral(normalizedType);
        }

        return normalizedType switch
        {
            "string" => QuoteString(value.DisplayText),
            "bool" => $"bool({value.DisplayText.ToLowerInvariant()})",
            "int" => $"int({value.DisplayText})",
            "long" => $"long({value.DisplayText})",
            "real" => $"real({value.DisplayText.ToLowerInvariant()})",
            "decimal" => $"decimal({value.DisplayText})",
            "datetime" => $"datetime({value.DisplayText})",
            "guid" => $"guid({value.DisplayText})",
            "timespan" => $"timespan({value.DisplayText})",
            _ => throw new InvalidDataException(
                $"The remote type '{typeName}' is not supported by federated in expressions."),
        };
    }

    private static string FormatNullLiteral(string typeName)
    {
        string normalizedType = typeName.ToLowerInvariant();
        return normalizedType switch
        {
            "string" or "bool" or "int" or "long" or "real" or "decimal" or "datetime" or "guid" or "timespan"
                => $"{normalizedType}(null)",
            _ => throw new InvalidDataException(
                $"The remote type '{typeName}' is not supported by federated in expressions."),
        };
    }

    private static string QuoteString(string value)
    {
        StringBuilder builder = new(value.Length + 2);
        builder.Append('"');
        foreach (char character in value)
        {
            _ = character switch
            {
                '"' => builder.Append("\\\""),
                '\\' => builder.Append("\\\\"),
                '\b' => builder.Append("\\b"),
                '\f' => builder.Append("\\f"),
                '\n' => builder.Append("\\n"),
                '\r' => builder.Append("\\r"),
                '\t' => builder.Append("\\t"),
                _ when char.IsControl(character) => builder.Append(
                    CultureInfo.InvariantCulture,
                    $"\\u{(int)character:X4}"),
                _ => builder.Append(character),
            };
        }

        return builder.Append('"').ToString();
    }
}
