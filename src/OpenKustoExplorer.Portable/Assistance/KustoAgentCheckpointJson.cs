using System.Text.Json;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Portable.Assistance;

/// <summary>Reuses explicit run/evidence codecs for bounded public recovery state without SDK serialization.</summary>
public static class KustoAgentCheckpointJson
{
    /// <summary>Writes one versioned bounded checkpoint without reasoning or credentials.</summary>
    /// <param name="checkpoint">The approved application state.</param>
    /// <returns>The explicit UTF-8 JSON.</returns>
    public static byte[] Write(KustoAgentRunCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        using JsonDocument request = JsonDocument.Parse(KustoAgentRunJson.WriteRequest(checkpoint.Request));
        using JsonDocument result = JsonDocument.Parse(KustoAgentRunJson.WriteResult(checkpoint.Result));
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WritePropertyName("request");
            request.RootElement.WriteTo(writer);
            writer.WritePropertyName("result");
            result.RootElement.WriteTo(writer);
            writer.WriteString("phase", checkpoint.Phase);
            writer.WriteString("updatedUtc", checkpoint.UpdatedAtUtc);
            writer.WriteNumber("remainingSeconds", checkpoint.RemainingActiveTime.TotalSeconds);
            writer.WriteNumber("queryReservations", checkpoint.QueryReservations);
            writer.WriteNumber("researchReservations", checkpoint.ResearchReservations);
            writer.WriteNumber("externalReservations", checkpoint.ExternalReservations);
            writer.WriteString("pendingApprovalHash", checkpoint.PendingApprovalHash);
            writer.WriteNumber("toolReservations", checkpoint.ToolReservations);
            writer.WriteEndObject();
        }

        return bytes.Length <= 72 * 1024 * 1024
            ? bytes.ToArray()
            : throw new InvalidDataException("The approved run checkpoint exceeds its storage limit.");
    }

    /// <summary>Reads bounded recovery state without executing or restoring any tool/session.</summary>
    /// <param name="payload">The explicit UTF-8 checkpoint.</param>
    /// <returns>The validated application checkpoint.</returns>
    public static KustoAgentRunCheckpoint Read(ReadOnlyMemory<byte> payload)
    {
        if (payload.Length > 72 * 1024 * 1024)
        {
            throw new InvalidDataException("The run checkpoint exceeds its payload limit.");
        }

        using JsonDocument document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 40 });
        JsonElement root = document.RootElement;
        if (root.GetProperty("version").GetInt32() != 1)
        {
            throw new InvalidDataException("The run checkpoint version is unsupported.");
        }

        KustoAgentRunRequest request = KustoAgentRunJson.ReadRequest(System.Text.Encoding.UTF8.GetBytes(root.GetProperty("request").GetRawText()));
        KustoAgentRunResult result = KustoAgentRunJson.ReadResult(System.Text.Encoding.UTF8.GetBytes(root.GetProperty("result").GetRawText()));
        TimeSpan remaining = TimeSpan.FromSeconds(root.GetProperty("remainingSeconds").GetDouble());
        int queries = root.GetProperty("queryReservations").GetInt32();
        int research = root.GetProperty("researchReservations").GetInt32();
        int external = root.GetProperty("externalReservations").GetInt32();
        int tools = root.TryGetProperty("toolReservations", out JsonElement toolCount) ? toolCount.GetInt32() : 0;
        if (request.RunId != result.RunId || !request.KeepHistory || remaining < TimeSpan.Zero || remaining > request.Grant.ActiveTimeout
            || queries < 0 || queries > request.Grant.MaximumQueries || research is < 0 or > 8 || external is < 0 or > 10 || tools is < 0 or > 100)
        {
            throw new InvalidDataException("The retained run identity, consent or remaining budgets are invalid.");
        }

        return new KustoAgentRunCheckpoint(
            request,
            result,
            root.GetProperty("phase").GetString()!,
            root.GetProperty("updatedUtc").GetDateTimeOffset(),
            remaining,
            queries,
            research,
            external,
            root.GetProperty("pendingApprovalHash").GetString(),
            tools);
    }
}
