using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKustoExplorer.Application.Local;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Imports JSON row objects without reflection-based serialization.
/// </summary>
internal static class KustoJsonLocalDataImporter
{
    /// <summary>
    /// Imports one JSON array of row objects.
    /// </summary>
    /// <param name="source">The readable JSON stream.</param>
    /// <param name="request">The destination and inference options.</param>
    /// <returns>The immutable typed local table.</returns>
    internal static KustoLocalTable ImportArray(Stream source, KustoLocalImportRequest request)
    {
        using JsonDocument document = JsonDocument.Parse(source);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new KustoLocalImportException("JSON imports require a top-level array of objects.");
        }

        JsonElement[] rows = document.RootElement.EnumerateArray().Select(row => row.Clone()).ToArray();
        return CreateTable(rows, request);
    }

    /// <summary>
    /// Imports newline-delimited JSON row objects.
    /// </summary>
    /// <param name="source">The readable JSONL stream.</param>
    /// <param name="request">The destination and inference options.</param>
    /// <returns>The immutable typed local table.</returns>
    internal static KustoLocalTable ImportLines(Stream source, KustoLocalImportRequest request)
    {
        List<JsonElement> rows = [];
        using StreamReader reader = new(source, leaveOpen: true);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using JsonDocument document = JsonDocument.Parse(line);
            rows.Add(document.RootElement.Clone());
        }

        return CreateTable(rows.ToArray(), request);
    }

    private static KustoLocalTable CreateTable(
        JsonElement[] rows,
        KustoLocalImportRequest request)
    {
        List<string> names = [];
        HashSet<string> knownNames = new(StringComparer.Ordinal);
        foreach (JsonElement row in rows)
        {
            if (row.ValueKind != JsonValueKind.Object)
            {
                throw new KustoLocalImportException("Every imported JSON row must be an object.");
            }

            foreach (string name in row
                .EnumerateObject()
                .Select(property => property.Name)
                .Where(knownNames.Add))
            {
                names.Add(name);
            }
        }

        KustoLocalColumn[] columns = names
            .Select(name => CreateColumn(name, rows, request.InferColumnTypes))
            .ToArray();
        return new KustoLocalTable(request.DatabaseName, request.TableName, columns);
    }

    private static KustoLocalColumn CreateColumn(
        string name,
        JsonElement[] rows,
        bool inferColumnTypes)
    {
        JsonElement?[] values = rows
            .Select(row => row.TryGetProperty(name, out JsonElement value) ? value : (JsonElement?)null)
            .ToArray();
        JsonElement[] present = values
            .Where(value => value is { ValueKind: not JsonValueKind.Null })
            .Select(value => value!.Value)
            .ToArray();
        Type dataType = inferColumnTypes ? InferType(present) : typeof(string);
        object?[] typedValues = values
            .Select(value => ConvertValue(value, dataType))
            .ToArray();
        return new KustoLocalColumn(name, dataType, typedValues);
    }

    private static object? ConvertValue(JsonElement? value, Type dataType)
    {
        if (value is null || value.Value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        JsonElement element = value.Value;
        if (dataType == typeof(string))
        {
            return element.ValueKind == JsonValueKind.String
                ? element.GetString() ?? string.Empty
                : element.GetRawText();
        }

        if (dataType == typeof(bool))
        {
            return element.GetBoolean();
        }

        if (dataType == typeof(long))
        {
            return element.GetInt64();
        }

        if (dataType == typeof(double))
        {
            return element.GetDouble();
        }

        return JsonNode.Parse(element.GetRawText());
    }

    private static Type InferType(JsonElement[] values)
    {
        if (values.Length == 0)
        {
            return typeof(string);
        }

        if (values.All(value => value.ValueKind is JsonValueKind.True or JsonValueKind.False))
        {
            return typeof(bool);
        }

        if (values.All(value => value.ValueKind == JsonValueKind.Number))
        {
            return values.All(value => value.TryGetInt64(out _)) ? typeof(long) : typeof(double);
        }

        if (values.All(value => value.ValueKind == JsonValueKind.String))
        {
            return typeof(string);
        }

        return typeof(JsonNode);
    }
}
