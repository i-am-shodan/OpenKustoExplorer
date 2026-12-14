using System.Text;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>Builds an ordinary KQL document from actual Agent receipts and reviewed analysis.</summary>
internal static class KustoAgentInvestigationDocument
{
    /// <summary>Formats the reviewed report and exact query receipts as a saveable KQL document.</summary>
    /// <param name="goal">The user request that produced this investigation.</param>
    /// <param name="result">The actual reviewed result and retained evidence.</param>
    /// <returns>Executable query blocks separated by non-executable analysis and provenance comments.</returns>
    internal static string Create(string goal, KustoAgentRunResult result)
    {
        StringBuilder text = new();
        AppendComments(text, "Agent investigation: " + goal);
        AppendComments(text, $"Run: {result.RunId:D}; status: {(result.IsPartial ? "Partial" : "Reviewed")}");
        text.AppendLine();
        AppendComments(text, "Analysis and summary");
        AppendComments(text, result.Report);
        foreach (KustoAgentQueryEvidence evidence in result.Evidence)
        {
            text.AppendLine();
            AppendComments(text, $"Evidence {evidence.Id:D}");
            AppendComments(text, $"Target: {evidence.Target}");
            AppendComments(text, $"Started UTC: {evidence.StartedAtUtc:O}; outcome: {evidence.Outcome}");
            if (evidence.Error is not null)
            {
                AppendComments(text, evidence.Error);
            }

            AppendResultPreview(text, evidence.Result);
            text.AppendLine(evidence.QueryText).AppendLine();
        }

        foreach (KustoAgentResearchEvidence reference in result.Research)
        {
            AppendComments(text, "External reference (not observed query evidence): " + reference.Url);
            AppendComments(text, reference.Excerpt ?? "Response sharing was withheld.");
        }

        return text.ToString();
    }

    private static void AppendResultPreview(StringBuilder text, KustoQueryResult? result)
    {
        if (result is null)
        {
            return;
        }

        AppendComments(text, $"Retained result: {result.Completeness}; duration: {result.Duration.TotalMilliseconds:N0} ms");
        foreach (KustoResultTable table in result.Tables.Take(3))
        {
            AppendComments(text, $"{table.Name}: {table.Rows.Count} retained rows; {table.Columns.Count} columns. Preview up to 5 rows.");
            AppendComments(text, string.Join(" | ", table.Columns.Take(8).Select(column => column.Name)));
            foreach (KustoResultRow row in table.Rows.Take(5))
            {
                AppendComments(text, string.Join(" | ", row.Values.Take(8).Select(value => value[..Math.Min(value.Length, 200)])));
            }
        }
    }

    private static void AppendComments(StringBuilder text, string value)
    {
        using StringReader reader = new(value);
        while (reader.ReadLine() is string line)
        {
            text.Append("// ").AppendLine(line);
        }
    }
}
