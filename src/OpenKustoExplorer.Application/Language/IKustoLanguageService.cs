using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Domain.Schema;

namespace OpenKustoExplorer.Application.Language;

/// <summary>
/// Provides schema-aware editor intelligence for immutable KQL document snapshots.
/// </summary>
public interface IKustoLanguageService
{
    /// <summary>Finds explicit literal cluster/database targets referenced by a query without loading metadata.</summary>
    /// <param name="text">The query text already available to the caller.</param>
    /// <returns>The referenced provider targets, without contacting any service.</returns>
    public IReadOnlyList<OpenKustoExplorer.Application.Connections.KustoDataSourceTarget> GetReferencedDataSources(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [];
    }

    /// <summary>Validates Localhost execution/federation syntax without executing or loading data.</summary>
    /// <param name="text">The proposed complete KQL.</param>
    /// <param name="localDatabaseName">The selected Localhost database.</param>
    /// <returns>A local capability error, or <see langword="null"/> when the supported form is valid.</returns>
    public string? GetLocalQueryValidationError(string text, string localDatabaseName)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(localDatabaseName);
        return null;
    }

    /// <summary>
    /// Creates a reviewable typed time-shard rewrite for one unparameterized query.
    /// </summary>
    /// <param name="text">The complete query block text.</param>
    /// <returns>The conservative rewrite, or <see langword="null"/> when no unambiguous relative-time predicate exists.</returns>
    public KustoTimeShardRewrite? TryCreateTimeShardRewrite(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return null;
    }

    /// <summary>
    /// Gets typed parameters declared in one KQL query block.
    /// </summary>
    /// <param name="text">The complete query block text.</param>
    /// <returns>Declared parameters in source order.</returns>
    public IReadOnlyList<KustoDeclaredQueryParameter> GetDeclaredQueryParameters(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [];
    }

    /// <summary>
    /// Gets the independent KQL query block selected by a caret position.
    /// </summary>
    /// <param name="text">The complete KQL document text.</param>
    /// <param name="caretPosition">The zero-based caret position.</param>
    /// <returns>The selected executable query, or <see langword="null"/> when the document contains no query.</returns>
    public KustoQuerySelection? GetQueryAtPosition(string text, int caretPosition);

    /// <summary>
    /// Gets a safe node-and-edge export plan when the selected query block's terminal value is a graph.
    /// </summary>
    /// <param name="text">The complete KQL document text.</param>
    /// <param name="caretPosition">The zero-based caret position.</param>
    /// <returns>A validated graph export plan, or <see langword="null"/> for an ordinary tabular query.</returns>
    public KustoGraphQueryPlan? GetGraphQueryPlanAtPosition(string text, int caretPosition);

    /// <summary>
    /// Gets render instructions from the independent KQL query selected by a caret position.
    /// </summary>
    /// <param name="text">The complete KQL document text.</param>
    /// <param name="caretPosition">The zero-based caret position.</param>
    /// <returns>The selected query's render instructions, or <see langword="null"/>.</returns>
    public KustoVisualization? GetVisualizationAtPosition(string text, int caretPosition);

    /// <summary>
    /// Gets contextual help for the KQL syntax element at a document position.
    /// </summary>
    /// <param name="text">The complete KQL document text.</param>
    /// <param name="position">The zero-based document position.</param>
    /// <param name="databaseSchema">The active cluster and database schema.</param>
    /// <param name="cancellationToken">A token that cancels parsing and semantic analysis.</param>
    /// <returns>Contextual syntax help, or <see langword="null"/> when no help is available.</returns>
    public KustoSyntaxHelp? GetSyntaxHelp(
        string text,
        int position,
        KustoDatabaseSchema databaseSchema,
        CancellationToken cancellationToken = default);

    /// <summary>Gets help with already-loaded schemas available to qualified references.</summary>
    /// <param name="text">The complete KQL document.</param>
    /// <param name="position">The document position.</param>
    /// <param name="databaseSchema">The default database schema.</param>
    /// <param name="knownDatabaseSchemas">The immutable snapshot of loaded database schemas.</param>
    /// <param name="cancellationToken">Cancels language analysis.</param>
    /// <returns>Contextual syntax help, when available.</returns>
    public KustoSyntaxHelp? GetSyntaxHelp(
        string text,
        int position,
        KustoDatabaseSchema databaseSchema,
        IReadOnlyList<KustoDatabaseSchema> knownDatabaseSchemas,
        CancellationToken cancellationToken)
    {
        return GetSyntaxHelp(text, position, databaseSchema, cancellationToken);
    }

    /// <summary>
    /// Analyzes KQL source text using the supplied active database schema.
    /// </summary>
    /// <param name="text">The complete KQL document text.</param>
    /// <param name="caretPosition">The zero-based caret position used to produce completions.</param>
    /// <param name="databaseSchema">The active cluster and database schema.</param>
    /// <param name="cancellationToken">A token that cancels parsing and semantic analysis.</param>
    /// <returns>Classifications, completions, diagnostics, and completion replacement metadata.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="text"/> or <paramref name="databaseSchema"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="caretPosition"/> is outside the document text.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public KustoLanguageAnalysis Analyze(
        string text,
        int caretPosition,
        KustoDatabaseSchema databaseSchema,
        CancellationToken cancellationToken = default);

    /// <summary>Analyzes KQL with loaded schemas available to cluster/database-qualified references.</summary>
    /// <param name="text">The complete KQL document.</param>
    /// <param name="caretPosition">The completion position.</param>
    /// <param name="databaseSchema">The default database schema for unqualified names.</param>
    /// <param name="knownDatabaseSchemas">The immutable snapshot of loaded database schemas.</param>
    /// <param name="cancellationToken">Cancels language analysis.</param>
    /// <returns>The classifications, completions and diagnostics.</returns>
    public KustoLanguageAnalysis Analyze(
        string text,
        int caretPosition,
        KustoDatabaseSchema databaseSchema,
        IReadOnlyList<KustoDatabaseSchema> knownDatabaseSchemas,
        CancellationToken cancellationToken)
    {
        return Analyze(text, caretPosition, databaseSchema, cancellationToken);
    }

    /// <summary>
    /// Analyzes document classifications and diagnostics without computing caret-specific completion or help data.
    /// </summary>
    /// <param name="text">The complete KQL document text.</param>
    /// <param name="caretPosition">The zero-based caret position.</param>
    /// <param name="databaseSchema">The active cluster and database schema.</param>
    /// <param name="cancellationToken">A token that cancels parsing and semantic analysis.</param>
    /// <returns>Classifications and diagnostics for the document snapshot.</returns>
    public KustoLanguageAnalysis AnalyzeDocument(
        string text,
        int caretPosition,
        KustoDatabaseSchema databaseSchema,
        CancellationToken cancellationToken = default)
    {
        return Analyze(text, caretPosition, databaseSchema, cancellationToken);
    }

    /// <summary>Analyzes document classifications and diagnostics with loaded qualified-reference schemas.</summary>
    /// <param name="text">The complete KQL document.</param>
    /// <param name="caretPosition">The document position.</param>
    /// <param name="databaseSchema">The default database schema.</param>
    /// <param name="knownDatabaseSchemas">The immutable snapshot of loaded database schemas.</param>
    /// <param name="cancellationToken">Cancels language analysis.</param>
    /// <returns>The document classifications and diagnostics.</returns>
    public KustoLanguageAnalysis AnalyzeDocument(
        string text,
        int caretPosition,
        KustoDatabaseSchema databaseSchema,
        IReadOnlyList<KustoDatabaseSchema> knownDatabaseSchemas,
        CancellationToken cancellationToken)
    {
        return AnalyzeDocument(text, caretPosition, databaseSchema, cancellationToken);
    }
}
