using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Converts one materialized OKE result table into a typed Localhost table snapshot.
/// </summary>
internal static class KustoResultLocalTableMapper
{
    /// <summary>
    /// Converts one result table using exact result JSON where available.
    /// </summary>
    /// <param name="databaseName">The destination Localhost database.</param>
    /// <param name="tableName">The destination Localhost table.</param>
    /// <param name="result">The materialized source result.</param>
    /// <returns>The immutable typed Localhost table.</returns>
    internal static KustoLocalTable Create(
        string databaseName,
        string tableName,
        KustoResultTable result)
    {
        KustoLocalColumn[] columns = result.Columns.Select((column, index) => new KustoLocalColumn(
            column.Name,
            KustoLocalTypeNames.GetDataType(column.TypeName.ToLowerInvariant()),
            result.Rows.Select(row => ConvertValue(row.ResultValues[index], column.TypeName)))).ToArray();
        return new KustoLocalTable(databaseName, tableName, columns);
    }

    /// <summary>
    /// Reconstructs one result table from its durable typed Localhost table.
    /// </summary>
    /// <param name="table">The durable typed table.</param>
    /// <param name="resultName">The original result-table name.</param>
    /// <returns>The materialized query result table.</returns>
    internal static KustoResultTable CreateResult(KustoLocalTable table, string resultName)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(resultName);
        KustoResultColumn[] columns = table.Columns.Select(column => new KustoResultColumn(
            column.Name,
            KustoLocalTypeNames.GetName(column.DataType))).ToArray();
        KustoResultRow[] rows = Enumerable.Range(0, table.RowCount)
            .Select(rowIndex => new KustoResultRow(table.Columns.Select(
                column => CreateResultValue(column.Values[rowIndex]))))
            .ToArray();
        return new KustoResultTable(resultName, columns, rows);
    }

    private static object? ConvertValue(KustoResultValue value, string typeName)
    {
        if (value.IsNull)
        {
            return null;
        }

        string text = value.DisplayText;
        return typeName.ToLowerInvariant() switch
        {
            "bool" => bool.Parse(text),
            "int" => int.Parse(text, CultureInfo.InvariantCulture),
            "long" => long.Parse(text, CultureInfo.InvariantCulture),
            "real" => double.Parse(text, CultureInfo.InvariantCulture),
            "decimal" => decimal.Parse(text, CultureInfo.InvariantCulture),
            "datetime" => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            "guid" => Guid.Parse(text),
            "timespan" => TimeSpan.Parse(text, CultureInfo.InvariantCulture),
            "dynamic" => JsonNode.Parse(value.RawJson ?? text),
            _ => text,
        };
    }

    private static KustoResultValue CreateResultValue(object? value)
    {
        if (value is null)
        {
            return new KustoResultValue(string.Empty, "null", true);
        }

        string displayText = value switch
        {
            bool boolean => boolean ? "true" : "false",
            DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("O", CultureInfo.InvariantCulture),
            TimeSpan timeSpan => timeSpan.ToString("c", CultureInfo.InvariantCulture),
            Guid guid => guid.ToString("D"),
            JsonNode node => node.ToJsonString(),
            JsonElement element => element.ValueKind == JsonValueKind.String
                ? element.GetString() ?? string.Empty
                : element.GetRawText(),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
            _ => value.ToString() ?? string.Empty,
        };
        return new KustoResultValue(displayText, WriteRawJson(value, displayText), false);
    }

    private static string WriteRawJson(object value, string displayText)
    {
        ArrayBufferWriter<byte> buffer = new();
        using Utf8JsonWriter writer = new(buffer);
        switch (value)
        {
            case bool boolean:
                writer.WriteBooleanValue(boolean);
                break;
            case byte number:
                writer.WriteNumberValue(number);
                break;
            case sbyte number:
                writer.WriteNumberValue(number);
                break;
            case short number:
                writer.WriteNumberValue(number);
                break;
            case ushort number:
                writer.WriteNumberValue(number);
                break;
            case int number:
                writer.WriteNumberValue(number);
                break;
            case uint number:
                writer.WriteNumberValue(number);
                break;
            case long number:
                writer.WriteNumberValue(number);
                break;
            case ulong number:
                writer.WriteNumberValue(number);
                break;
            case float number when float.IsFinite(number):
                writer.WriteNumberValue(number);
                break;
            case double number when double.IsFinite(number):
                writer.WriteNumberValue(number);
                break;
            case decimal number:
                writer.WriteNumberValue(number);
                break;
            case JsonNode node:
                node.WriteTo(writer);
                break;
            case JsonElement element:
                element.WriteTo(writer);
                break;
            default:
                writer.WriteStringValue(displayText);
                break;
        }

        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
