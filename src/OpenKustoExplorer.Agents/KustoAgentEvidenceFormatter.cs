using System.Text;
using System.Text.Json;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Retains bounded primary results and creates independently consented model projections.
/// </summary>
internal static class KustoAgentEvidenceFormatter
{
    /// <summary>Captures at most 500 rows and two MiB while preserving typed cells.</summary>
    /// <param name="result">The completed backend result.</param>
    /// <returns>The bounded retained result, explicitly marked when limited.</returns>
    internal static KustoQueryResult Capture(KustoQueryResult result)
    {
        KustoResultTable? primary = result.Tables.Count > 0 ? result.Tables[0] : null;
        if (primary is null)
        {
            return new KustoQueryResult([], result.Duration, result.Visualization, result.Completeness);
        }

        List<KustoResultRow> rows = [];
        long bytes = 0;
        foreach (KustoResultRow row in primary.Rows.Take(500))
        {
            long rowBytes = row.ResultValues.Sum(value => (long)Encoding.UTF8.GetByteCount(value.DisplayText)
                + (value.RawJson is null ? 0 : Encoding.UTF8.GetByteCount(value.RawJson)));
            if (bytes + rowBytes > 2 * 1024 * 1024)
            {
                break;
            }

            rows.Add(row);
            bytes += rowBytes;
        }

        bool limited = rows.Count != primary.Rows.Count || result.Completeness != KustoQueryResultCompleteness.Complete;
        return new KustoQueryResult(
            [new KustoResultTable(primary.Name, primary.Columns, rows)],
            result.Duration,
            result.Visualization,
            limited ? KustoQueryResultCompleteness.RecordLimitReached : KustoQueryResultCompleteness.Complete);
    }

    /// <summary>Serializes a bounded preview without changing the retained original cells.</summary>
    /// <param name="evidence">The original execution evidence.</param>
    /// <returns>A bounded JSON projection with explicit completeness.</returns>
    internal static string Format(KustoAgentQueryEvidence evidence)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("evidenceId", evidence.Id);
            writer.WriteString("outcome", evidence.Outcome.ToString());
            writer.WriteString("target", Clip(evidence.Target.ToString(), 200));
            writer.WriteString("query", Clip(evidence.QueryText, 500));
            writer.WriteString("error", evidence.Error);
            writer.WriteString("completeness", evidence.Result?.Completeness.ToString() ?? "Failed");
            KustoResultTable? table = evidence.Result is { Tables.Count: > 0 } result ? result.Tables[0] : null;
            WriteTable(writer, table);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string Clip(string value, int limit) => value.Length <= limit ? value : value[..limit];

    private static void WriteTable(Utf8JsonWriter writer, KustoResultTable? table)
    {
        writer.WriteNumber("retainedRows", table?.Rows.Count ?? 0);
        writer.WriteStartArray("columns");
        bool limited = table?.Rows.Count > 50 || table?.Columns.Count > 20;
        foreach (string name in table?.Columns.Take(20).Select(column => column.Name) ?? [])
        {
            limited |= name.Length > 40;
            writer.WriteStringValue(Clip(name, 40));
        }

        writer.WriteEndArray();
        writer.WriteStartArray("rows");
        int remaining = 1_000;
        foreach (KustoResultRow row in table?.Rows.Take(50) ?? [])
        {
            if (remaining <= 0)
            {
                limited = true;
                break;
            }

            writer.WriteStartArray();
            foreach (string value in row.Values.Take(20))
            {
                string projected = Clip(value, Math.Min(500, Math.Max(0, remaining)));
                limited |= value.Length > projected.Length;
                writer.WriteStringValue(projected);
                remaining -= projected.Length;
            }

            writer.WriteEndArray();
        }

        writer.WriteEndArray();
        writer.WriteBoolean("previewLimited", limited);
    }
}
