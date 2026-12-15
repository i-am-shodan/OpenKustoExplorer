using System.Text;
using System.Text.Json;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Portable.Assistance;

/// <summary>Exchanges bounded explicit extension/package data without reflection or credential serialization.</summary>
public static class KustoAgentExtensionJson
{
    /// <summary>Writes a portable skill package without trust, owner, enablement or executable content.</summary>
    /// <param name="package">The immutable text package.</param>
    /// <returns>The explicit portable JSON.</returns>
    public static string WriteSkill(KustoAgentSkillPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return Write(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            writer.WriteString("id", package.Id);
            writer.WriteStartObject("files");
            foreach (KeyValuePair<string, string> file in package.Files.OrderBy(file => file.Key, StringComparer.Ordinal))
            {
                writer.WriteString(file.Key, file.Value);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        });
    }

    /// <summary>Reads an explicit text package; standard frontmatter parsing still belongs to the framework.</summary>
    /// <param name="json">The bounded portable JSON.</param>
    /// <returns>The immutable text package.</returns>
    public static KustoAgentSkillPackage ReadSkill(string json)
    {
        using JsonDocument document = Parse(json);
        JsonElement root = document.RootElement;
        if (root.GetProperty("version").GetInt32() != 1 || root.EnumerateObject().Any(property => property.Name is not ("version" or "id" or "files")))
        {
            throw new InvalidDataException("The portable skill package version or fields are not supported.");
        }

        return new KustoAgentSkillPackage(
            root.GetProperty("id").GetString()!,
            root.GetProperty("files").EnumerateObject().Select(file => new KeyValuePair<string, string>(file.Name, file.Value.GetString()!)));
    }

    /// <summary>Writes bounded owner-resolved extension metadata for the shared management UI.</summary>
    /// <param name="entries">The owner-scoped public metadata.</param>
    /// <returns>The explicit metadata JSON.</returns>
    public static string WriteCatalog(IEnumerable<KustoAgentExtensionInfo> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return Write(writer =>
        {
            writer.WriteStartArray();
            foreach (KustoAgentExtensionInfo entry in entries.Take(33))
            {
                writer.WriteStartObject();
                writer.WriteString("id", entry.Id);
                writer.WriteString("name", entry.Name);
                writer.WriteString("hash", entry.ContentHash);
                writer.WriteBoolean("enabled", entry.IsEnabled);
                writer.WriteBoolean("trusted", entry.IsTrusted);
                writer.WriteBoolean("reviewed", entry.IsReviewed);
                writer.WriteString("detail", entry.Detail);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    /// <summary>Reads bounded metadata, never SDK clients or model/ADX credentials.</summary>
    /// <param name="json">The explicit metadata payload.</param>
    /// <returns>The immutable catalogue entries.</returns>
    public static IReadOnlyList<KustoAgentExtensionInfo> ReadCatalog(string json)
    {
        using JsonDocument document = Parse(json);
        if (document.RootElement.GetArrayLength() > 32)
        {
            throw new InvalidDataException("The extension catalogue exceeds its entry limit.");
        }

        return Array.AsReadOnly(document.RootElement.EnumerateArray().Select(entry => new KustoAgentExtensionInfo(
            entry.GetProperty("id").GetString()!,
            entry.GetProperty("name").GetString()!,
            entry.GetProperty("hash").GetString()!,
            entry.GetProperty("enabled").GetBoolean(),
            entry.GetProperty("trusted").GetBoolean(),
            entry.GetProperty("reviewed").GetBoolean(),
            entry.GetProperty("detail").GetString()!)).ToArray());
    }

    private static JsonDocument Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return json.Length <= 8 * 1024 * 1024
            ? JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 })
            : throw new InvalidDataException("The explicit extension payload exceeds its size limit.");
    }

    private static string Write(Action<Utf8JsonWriter> action)
    {
        using MemoryStream bytes = new();
        using (Utf8JsonWriter writer = new(bytes))
        {
            action(writer);
        }

        return bytes.Length <= 8 * 1024 * 1024
            ? Encoding.UTF8.GetString(bytes.ToArray())
            : throw new InvalidDataException("The extension payload exceeds its limit.");
    }
}
