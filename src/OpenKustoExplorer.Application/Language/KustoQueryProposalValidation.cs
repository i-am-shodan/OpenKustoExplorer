using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Domain.Schema;

namespace OpenKustoExplorer.Application.Language;

/// <summary>Shares non-executing proposal validation between conversational and goal-oriented assistance.</summary>
public static class KustoQueryProposalValidation
{
    /// <summary>Checks local compatibility and schema diagnostics without executing KQL.</summary>
    /// <param name="languageService">The host's KQL language service.</param>
    /// <param name="queryText">The complete proposed query.</param>
    /// <param name="schema">The intended target's actual schema.</param>
    /// <param name="knownSchemas">Other loaded schemas available to qualified references.</param>
    /// <param name="cancellationToken">Cancels language analysis.</param>
    /// <returns>Actionable diagnostics, or null when local validation succeeds.</returns>
    public static string? Validate(
        IKustoLanguageService languageService,
        string queryText,
        KustoDatabaseSchema schema,
        IReadOnlyList<KustoDatabaseSchema> knownSchemas,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(languageService);
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        ArgumentNullException.ThrowIfNull(schema);
        if (string.Equals(schema.ClusterName, KustoDataSourceTarget.LocalhostClusterName, StringComparison.OrdinalIgnoreCase)
            && languageService.GetLocalQueryValidationError(queryText, schema.DatabaseName) is string localError)
        {
            return "Localhost execution validation: " + localError
                + "\nFor mixed queries, put each ADX source in a remote-only let and keep local tables and the final join/in expression local.";
        }

        KustoLanguageAnalysis analysis = languageService.Analyze(queryText, queryText.Length, schema, knownSchemas, cancellationToken);
        return analysis.Diagnostics.Count == 0
            ? null
            : string.Join(Environment.NewLine, analysis.Diagnostics.Take(20).Select(diagnostic => Format(queryText, diagnostic)));
    }

    private static string Format(string queryText, KustoDiagnostic diagnostic)
    {
        int boundedOffset = Math.Clamp(diagnostic.Start, 0, queryText.Length);
        int line = 1;
        int lineStart = 0;
        for (int index = 0; index < boundedOffset; index++)
        {
            if (queryText[index] == '\n')
            {
                line++;
                lineStart = index + 1;
            }
        }

        return $"{diagnostic.Severity} {diagnostic.Code} at line {line:N0}, column {boundedOffset - lineStart + 1:N0}: {diagnostic.Message}";
    }
}
