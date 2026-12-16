using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKustoExplorer.Application.Local;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Reads and writes typed local Kusto tables without reflection-based serialization.
/// </summary>
internal static class KustoLocalTableJson
{
    private const int CurrentVersion = 1;

    /// <summary>
    /// Reads one complete typed table payload.
    /// </summary>
    /// <param name="stream">The readable payload stream.</param>
    /// <returns>The immutable local table.</returns>
    internal static KustoLocalTable Read(Stream stream)
    {
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement root = document.RootElement;
        int version = root.GetProperty("version").GetInt32();
        if (version != CurrentVersion)
        {
            throw new InvalidDataException($"Unsupported local table version '{version}'.");
        }

        string databaseName = GetRequiredString(root, "database");
        string tableName = GetRequiredString(root, "table");
        List<KustoLocalColumn> columns = [];
        foreach (JsonElement columnElement in root.GetProperty("columns").EnumerateArray())
        {
            string name = GetRequiredString(columnElement, "name");
            string typeName = GetRequiredString(columnElement, "type");
            Type dataType = KustoLocalTypeNames.GetDataType(typeName);
            object?[] values = columnElement
                .GetProperty("values")
                .EnumerateArray()
                .Select(value => ReadValue(value, typeName))
                .ToArray();
            columns.Add(new KustoLocalColumn(name, dataType, values));
        }

        return new KustoLocalTable(databaseName, tableName, columns);
    }

    /// <summary>
    /// Writes one complete typed table payload.
    /// </summary>
    /// <param name="stream">The writable payload stream.</param>
    /// <param name="table">The immutable local table.</param>
    internal static void Write(Stream stream, KustoLocalTable table)
    {
        using Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Indented = false });
        writer.WriteStartObject();
        writer.WriteNumber("version", CurrentVersion);
        writer.WriteString("database", table.DatabaseName);
        writer.WriteString("table", table.Name);
        writer.WriteStartArray("columns");
        foreach (KustoLocalColumn column in table.Columns)
        {
            string typeName = KustoLocalTypeNames.GetName(column.DataType);
            writer.WriteStartObject();
            writer.WriteString("name", column.Name);
            writer.WriteString("type", typeName);
            writer.WriteStartArray("values");
            foreach (object? value in column.Values)
            {
                WriteValue(writer, typeName, value);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static string GetRequiredString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
        {
            throw new InvalidDataException($"The required property '{propertyName}' is missing.");
        }

        return property.GetString()!;
    }

    private static object? ReadValue(JsonElement value, string typeName)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return typeName switch
        {
            "bool" => value.GetBoolean(),
            "int" => value.GetInt32(),
            "long" => value.GetInt64(),
            "real" => ReadReal(value),
            "decimal" => value.GetDecimal(),
            "datetime" => value.GetDateTime(),
            "string" => value.GetString() ?? string.Empty,
            "guid" => value.GetGuid(),
            "timespan" => TimeSpan.Parse(value.GetString() ?? string.Empty, CultureInfo.InvariantCulture),
            "dynamic" => JsonNode.Parse(value.GetRawText()),
            _ => throw new InvalidDataException($"The local Kusto type name '{typeName}' is not supported."),
        };
    }

    private static double ReadReal(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number)
        {
            return value.GetDouble();
        }

        return value.GetString() switch
        {
            "NaN" => double.NaN,
            "Infinity" => double.PositiveInfinity,
            "-Infinity" => double.NegativeInfinity,
            _ => throw new InvalidDataException("The persisted real value is invalid."),
        };
    }

    private static void WriteValue(Utf8JsonWriter writer, string typeName, object? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        switch (typeName)
        {
            case "bool":
                writer.WriteBooleanValue(Convert.ToBoolean(value, CultureInfo.InvariantCulture));
                break;
            case "int":
                writer.WriteNumberValue(Convert.ToInt32(value, CultureInfo.InvariantCulture));
                break;
            case "long":
                writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case "real":
                WriteReal(writer, Convert.ToDouble(value, CultureInfo.InvariantCulture));
                break;
            case "decimal":
                writer.WriteNumberValue(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
                break;
            case "datetime":
                writer.WriteStringValue(Convert.ToDateTime(value, CultureInfo.InvariantCulture));
                break;
            case "string":
                writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
            case "guid":
                writer.WriteStringValue(value is Guid guid ? guid : Guid.Parse(value.ToString()!));
                break;
            case "timespan":
                writer.WriteStringValue(value is TimeSpan timeSpan
                    ? timeSpan.ToString("c", CultureInfo.InvariantCulture)
                    : value.ToString());
                break;
            case "dynamic":
                WriteDynamic(writer, value);
                break;
            default:
                throw new InvalidDataException($"The local Kusto type name '{typeName}' is not supported.");
        }
    }

    private static void WriteReal(Utf8JsonWriter writer, double value)
    {
        if (double.IsFinite(value))
        {
            writer.WriteNumberValue(value);
        }
        else
        {
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static void WriteDynamic(Utf8JsonWriter writer, object value)
    {
        switch (value)
        {
            case JsonNode node:
                node.WriteTo(writer);
                break;
            case JsonElement element:
                element.WriteTo(writer);
                break;
            case string text:
                using (JsonDocument document = JsonDocument.Parse(text))
                {
                    document.RootElement.WriteTo(writer);
                }

                break;
            default:
                throw new InvalidDataException("Dynamic local values must be JsonNode, JsonElement, or JSON text.");
        }
    }
}
