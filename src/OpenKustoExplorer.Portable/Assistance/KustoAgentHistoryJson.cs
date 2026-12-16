using System.Text;
using System.Text.Json;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Portable.Assistance;

/// <summary>Exchanges bounded run-history summaries without loading or exposing private SDK state.</summary>
public static class KustoAgentHistoryJson
{
    /// <summary>Writes at most20 owner-resolved public summaries.</summary>
    /// <param name="summaries">The current owner's bounded retained run list.</param>
    /// <returns>The explicit UTF-8 JSON.</returns>
    public static string Write(IEnumerable<KustoAgentRunSummary> summaries)
    {
        ArgumentNullException.ThrowIfNull(summaries);
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartArray();
            foreach (KustoAgentRunSummary run in summaries.Take(20))
            {
                writer.WriteStartObject();
                writer.WriteString("runId", run.RunId);
                writer.WriteString("goal", run.Goal);
                writer.WriteString("phase", run.Phase);
                writer.WriteString("updatedUtc", run.UpdatedAtUtc);
                writer.WriteNumber("queries", run.QueryReservations);
                writer.WriteNumber("remainingSeconds", run.RemainingActiveTime.TotalSeconds);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>Reads a bounded explicit summary catalogue without taking execution authority from it.</summary>
    /// <param name="json">The owner metadata payload.</param>
    /// <returns>The immutable summary list.</returns>
    public static IReadOnlyList<KustoAgentRunSummary> Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > 64 * 1024)
        {
            throw new InvalidDataException("The history summary payload exceeds its limit.");
        }

        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
        if (document.RootElement.GetArrayLength() > 20)
        {
            throw new InvalidDataException("The history summary catalogue exceeds its entry limit.");
        }

        return Array.AsReadOnly(document.RootElement.EnumerateArray().Select(value => new KustoAgentRunSummary(
            value.GetProperty("runId").GetGuid(),
            value.GetProperty("goal").GetString()!,
            value.GetProperty("phase").GetString()!,
            value.GetProperty("updatedUtc").GetDateTimeOffset(),
            value.GetProperty("queries").GetInt32(),
            TimeSpan.FromSeconds(value.GetProperty("remainingSeconds").GetDouble()))).ToArray());
    }
}
