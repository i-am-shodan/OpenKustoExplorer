using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Generates a bounded, explicit ADX management command from one materialized table.
/// </summary>
public static class KustoInlineIngestCommandGenerator
{
    /// <summary>Gets the maximum row count embedded in one generated command.</summary>
    public const int MaximumRowCount = 10_000;

    /// <summary>Gets the maximum generated command length.</summary>
    public const int MaximumTextLength = 1_048_576;

    /// <summary>
    /// Generates a typed datatable piped to an explicit ADX table mutation.
    /// </summary>
    /// <param name="table">The materialized source table.</param>
    /// <param name="destinationTableName">The ADX destination table identifier.</param>
    /// <param name="mode">Whether the generated command appends or replaces.</param>
    /// <returns>The generated KQL management command.</returns>
    public static string Generate(
        KustoResultTable table,
        string destinationTableName,
        KustoIngestCommandMode mode)
    {
        ArgumentNullException.ThrowIfNull(table);
        ValidateIdentifier(destinationTableName, nameof(destinationTableName));
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        if (table.Columns.Count == 0)
        {
            throw new InvalidDataException("A generated ingest command requires at least one result column.");
        }

        if (table.Rows.Count > MaximumRowCount)
        {
            throw new InvalidDataException(
                $"A generated ingest command cannot exceed {MaximumRowCount:N0} rows.");
        }

        string operation = mode == KustoIngestCommandMode.Append ? ".set-or-append" : ".set-or-replace";
        StringBuilder builder = new();
        builder.Append(operation).Append(' ').Append(destinationTableName).AppendLine(" <|");
        AppendSchema(builder, table.Columns);
        AppendRows(builder, table);
        EnsureBounded(builder);
        return builder.ToString();
    }

    private static void AppendRows(StringBuilder builder, KustoResultTable table)
    {
        builder.AppendLine("[");
        for (int rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
        {
            KustoResultRow row = table.Rows[rowIndex];
            if (row.ResultValues.Count != table.Columns.Count)
            {
                throw new InvalidDataException("The result row width does not match its schema.");
            }

            builder.Append("    ");
            AppendRowValues(builder, row, table.Columns);
            builder.AppendLine(rowIndex + 1 < table.Rows.Count ? "," : string.Empty);
            EnsureBounded(builder);
        }

        builder.Append(']');
    }

    private static void AppendRowValues(
        StringBuilder builder,
        KustoResultRow row,
        IReadOnlyList<KustoResultColumn> columns)
    {
        for (int columnIndex = 0; columnIndex < columns.Count; columnIndex++)
        {
            if (columnIndex > 0)
            {
                builder.Append(", ");
            }

            builder.Append(FormatLiteral(
                row.ResultValues[columnIndex],
                NormalizeType(columns[columnIndex].TypeName)));
        }
    }

    private static void AppendSchema(
        StringBuilder builder,
        IReadOnlyList<KustoResultColumn> columns)
    {
        builder.Append("datatable(");
        for (int index = 0; index < columns.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(", ");
            }

            KustoResultColumn column = columns[index];
            builder.Append(BracketName(column.Name)).Append(':').Append(NormalizeType(column.TypeName));
        }

        builder.AppendLine(")");
    }

    private static string BracketName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return $"['{value.Replace("'", "''", StringComparison.Ordinal)}']";
    }

    private static void EnsureBounded(StringBuilder builder)
    {
        if (builder.Length > MaximumTextLength)
        {
            throw new InvalidDataException("The generated ingest command exceeds 1 MiB.");
        }
    }

    private static string FormatLiteral(KustoResultValue value, string typeName)
    {
        if (value.IsNull)
        {
            return $"{typeName}(null)";
        }

        return typeName switch
        {
            "string" => QuoteString(value.DisplayText),
            "bool" => $"bool({value.DisplayText.ToLowerInvariant()})",
            "int" => $"int({value.DisplayText})",
            "long" => $"long({value.DisplayText})",
            "real" => $"real({value.DisplayText.ToLowerInvariant()})",
            "decimal" => $"decimal({value.DisplayText})",
            "datetime" => $"datetime({value.DisplayText})",
            "guid" => $"guid({QuoteString(value.DisplayText)})",
            "timespan" => $"timespan({value.DisplayText})",
            "dynamic" => FormatDynamic(value),
            _ => throw new InvalidDataException($"The result type '{typeName}' is not supported."),
        };
    }

    private static string FormatDynamic(KustoResultValue value)
    {
        string json = value.RawJson ?? value.DisplayText;
        using JsonDocument document = JsonDocument.Parse(json);
        return $"dynamic({document.RootElement.GetRawText()})";
    }

    private static string NormalizeType(string typeName)
    {
        return typeName.ToLowerInvariant() switch
        {
            "bool" or "boolean" => "bool",
            "int" or "int32" => "int",
            "long" or "int64" => "long",
            "real" or "double" => "real",
            "decimal" => "decimal",
            "datetime" => "datetime",
            "guid" or "uniqueid" => "guid",
            "timespan" => "timespan",
            "string" => "string",
            "dynamic" => "dynamic",
            _ => throw new InvalidDataException($"The result type '{typeName}' is not supported."),
        };
    }

    private static string QuoteString(string value)
    {
        StringBuilder builder = new(value.Length + 2);
        builder.Append('"');
        foreach (char character in value)
        {
            _ = character switch
            {
                '"' => builder.Append("\\\""),
                '\\' => builder.Append("\\\\"),
                '\b' => builder.Append("\\b"),
                '\f' => builder.Append("\\f"),
                '\n' => builder.Append("\\n"),
                '\r' => builder.Append("\\r"),
                '\t' => builder.Append("\\t"),
                _ when char.IsControl(character) => builder.Append(
                    CultureInfo.InvariantCulture,
                    $"\\u{(int)character:X4}"),
                _ => builder.Append(character),
            };
        }

        return builder.Append('"').ToString();
    }

    private static void ValidateIdentifier(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !(char.IsLetter(value[0]) || value[0] == '_')
            || value.Skip(1).Any(character => !(char.IsLetterOrDigit(character) || character == '_')))
        {
            throw new ArgumentException("The destination table name must be a KQL identifier.", parameterName);
        }
    }
}
