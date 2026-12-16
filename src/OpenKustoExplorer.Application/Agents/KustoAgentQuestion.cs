using System.Text;
using System.Text.Json;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>Describes one bounded clarification with optional suggested answers and an always-available custom answer.</summary>
public sealed class KustoAgentQuestion
{
    /// <summary>Initializes a new instance of the <see cref="KustoAgentQuestion"/> class.</summary>
    /// <param name="question">The concise question to show.</param>
    /// <param name="options">Two or three suggestions, or none for a legacy free-text question.</param>
    public KustoAgentQuestion(string question, IEnumerable<string>? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        string[] captured = options?.Take(4).ToArray() ?? [];
        if (question.Length > 4_096 || captured.Length is 1 or > 3 || captured.Any(option => string.IsNullOrWhiteSpace(option) || option.Length > 160)
            || captured.Distinct(StringComparer.OrdinalIgnoreCase).Count() != captured.Length)
        {
            throw new ArgumentException("A question requires bounded text and either two or three distinct suggestions, or no suggestions.", nameof(options));
        }

        Question = question.Trim();
        Options = Array.AsReadOnly(captured);
    }

    /// <summary>Gets the public clarification text.</summary>
    public string Question { get; }

    /// <summary>Gets the suggested answers without any default selection.</summary>
    public IReadOnlyList<string> Options { get; }

    /// <summary>Reads a structured question or a compatible legacy plain-text question.</summary>
    /// <param name="payload">The bounded frontend callback payload.</param>
    /// <returns>The validated question and suggestions.</returns>
    public static KustoAgentQuestion Read(string payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);
        if (payload.Length > 32_768)
        {
            throw new ArgumentException("The question payload exceeds its limit.", nameof(payload));
        }

        if (!payload.TrimStart().StartsWith('{'))
        {
            return new KustoAgentQuestion(payload);
        }

        using JsonDocument data = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 4 });
        JsonElement root = data.RootElement;
        return new KustoAgentQuestion(
            root.GetProperty("question").GetString() ?? string.Empty,
            root.GetProperty("options").EnumerateArray().Select(option => option.GetString() ?? string.Empty));
    }

    /// <summary>Writes the portable frontend-tool payload without reflection-dependent serialization.</summary>
    /// <returns>The bounded JSON question and option strings.</returns>
    public string ToJson()
    {
        using MemoryStream data = new();
        using (Utf8JsonWriter writer = new(data))
        {
            writer.WriteStartObject();
            writer.WriteString("question", Question);
            writer.WriteStartArray("options");
            foreach (string option in Options)
            {
                writer.WriteStringValue(option);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(data.ToArray());
    }
}
