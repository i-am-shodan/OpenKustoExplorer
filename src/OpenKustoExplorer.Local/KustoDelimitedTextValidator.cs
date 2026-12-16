using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using CsvHelper.TypeConversion;
using OpenKustoExplorer.Application.Local;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Validates delimited text structure before Kusto-Loco infers a table.
/// </summary>
internal static class KustoDelimitedTextValidator
{
    /// <summary>
    /// Validates headers, quoting, and record widths from the current stream position.
    /// </summary>
    /// <param name="source">The readable delimited source.</param>
    /// <param name="request">The import options.</param>
    internal static void Validate(Stream source, KustoLocalImportRequest request)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Format == KustoLocalDataFormat.Csv && !request.HasHeader)
        {
            throw new KustoLocalImportException("CSV files must contain a header row.");
        }

        string delimiter = request.Separator
            ?? (request.Format == KustoLocalDataFormat.Tsv ? "\t" : ",");
        CsvConfiguration configuration = new(CultureInfo.InvariantCulture)
        {
            Delimiter = delimiter,
            DetectColumnCountChanges = true,
            HasHeaderRecord = request.HasHeader,
            IgnoreBlankLines = false,
            ExceptionMessagesContainRawData = false,
            TrimOptions = request.TrimCells ? TrimOptions.Trim : TrimOptions.None,
        };
        try
        {
            using StreamReader reader = new(
                source,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true,
                bufferSize: 4096,
                leaveOpen: true);
            using CsvReader csv = new(reader, configuration);
            if (!csv.Read())
            {
                throw new KustoLocalImportException("The delimited file is empty.");
            }

            int expectedFieldCount = csv.Parser.Count;
            if (request.HasHeader)
            {
                csv.ReadHeader();
                ValidateHeaders(csv.HeaderRecord);
            }

            while (csv.Read())
            {
                if (csv.Parser.Count != expectedFieldCount)
                {
                    throw new KustoLocalImportException(
                        $"Delimited row {csv.Parser.Row:N0} has {csv.Parser.Count:N0} fields; expected {expectedFieldCount:N0}.");
                }

                for (int index = 0; index < expectedFieldCount; index++)
                {
                    _ = csv.GetField(index);
                }
            }
        }
        catch (KustoLocalImportException)
        {
            throw;
        }
        catch (Exception exception) when (exception is CsvHelperException
            or TypeConverterException)
        {
            throw new KustoLocalImportException($"The delimited file is invalid: {exception.Message}");
        }
    }

    private static void ValidateHeaders(string[]? headers)
    {
        if (headers is null || headers.Length == 0)
        {
            throw new KustoLocalImportException("The delimited file must contain a header row.");
        }

        if (headers.Any(string.IsNullOrWhiteSpace))
        {
            throw new KustoLocalImportException("Delimited column names cannot be empty.");
        }

        if (headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != headers.Length)
        {
            throw new KustoLocalImportException("Delimited column names must be unique.");
        }

        if (headers.Any(header => header.Any(char.IsControl)))
        {
            throw new KustoLocalImportException("Delimited column names cannot contain control characters.");
        }

        if (headers.Any(LooksLikeScalarData))
        {
            throw new KustoLocalImportException(
                "The first CSV row looks like data. CSV files must begin with column names.");
        }
    }

    private static bool LooksLikeScalarData(string value)
    {
        return bool.TryParse(value, out _)
            || decimal.TryParse(
                value,
                NumberStyles.Float | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture,
                out _)
            || (value.Any(char.IsDigit)
                && DateTimeOffset.TryParse(
                    value,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
                    out _))
            || Guid.TryParse(value, out _);
    }
}
