using KustoLoco.Core;
using KustoLoco.Core.Console;
using KustoLoco.Core.Evaluation;
using KustoLoco.Core.Settings;
using KustoLoco.FileFormats;
using OpenKustoExplorer.Application.Local;
using LocoQueryResult = KustoLoco.Core.KustoQueryResult;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Imports delimited streams through Kusto-Loco's typed file-format readers.
/// </summary>
public sealed class KustoLocoLocalDataImporter : IKustoLocalDataImporter
{
    private const int MaximumBufferedDelimitedByteCount = 67_108_864;

    /// <inheritdoc />
    public async Task<KustoLocalTable> ImportAsync(
        Stream source,
        KustoLocalImportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(request);
        if (!source.CanRead)
        {
            throw new ArgumentException("The local import stream must be readable.", nameof(source));
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (request.Format == KustoLocalDataFormat.Json)
        {
            return await RunSynchronousImportAsync(
                () => KustoJsonLocalDataImporter.ImportArray(source, request),
                cancellationToken).ConfigureAwait(false);
        }

        if (request.Format == KustoLocalDataFormat.JsonLines)
        {
            return await RunSynchronousImportAsync(
                () => KustoJsonLocalDataImporter.ImportLines(source, request),
                cancellationToken).ConfigureAwait(false);
        }

        if (request.Format == KustoLocalDataFormat.Text)
        {
            return await RunSynchronousImportAsync(
                () => ImportText(source, request),
                cancellationToken).ConfigureAwait(false);
        }

        MemoryStream? bufferedSource = null;
        try
        {
            Stream importSource = source;
            if (request.Format is KustoLocalDataFormat.Csv or KustoLocalDataFormat.Tsv)
            {
                if (!source.CanSeek)
                {
                    bufferedSource = await CopyBoundedAsync(source, cancellationToken).ConfigureAwait(false);
                    importSource = bufferedSource;
                }

                long originalPosition = importSource.Position;
                await RunSynchronousValidationAsync(
                    () => KustoDelimitedTextValidator.Validate(importSource, request),
                    cancellationToken).ConfigureAwait(false);
                importSource.Position = originalPosition;
            }

            KustoSettingsProvider settings = CreateSettings(request);
            TableLoadResult loadResult = await LoadTableAsync(importSource, request, settings).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (!string.IsNullOrWhiteSpace(loadResult.Error))
            {
                throw new KustoLocalImportException(loadResult.Error);
            }

            LocoQueryResult result = new(
                string.Empty,
                loadResult.Table,
                VisualizationState.Empty,
                TimeSpan.Zero,
                string.Empty);
            KustoLocalColumn[] columns = result
                .ColumnDefinitions()
                .Select(column => new KustoLocalColumn(
                    column.Name,
                    column.UnderlyingType,
                    result.EnumerateColumnData(column)))
                .ToArray();
            return new KustoLocalTable(request.DatabaseName, request.TableName, columns);
        }
        finally
        {
            if (bufferedSource is not null)
            {
                await bufferedSource.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<MemoryStream> CopyBoundedAsync(
        Stream source,
        CancellationToken cancellationToken)
    {
        MemoryStream destination = new();
        byte[] buffer = new byte[81920];
        int totalByteCount = 0;
        while (true)
        {
            int read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                destination.Position = 0;
                return destination;
            }

            totalByteCount += read;
            if (totalByteCount > MaximumBufferedDelimitedByteCount)
            {
                await destination.DisposeAsync().ConfigureAwait(false);
                throw new KustoLocalImportException("A non-seekable delimited source cannot exceed 64 MiB.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    private static KustoLocalTable ImportText(Stream source, KustoLocalImportRequest request)
    {
        List<object?> lines = [];
        using StreamReader reader = new(source, leaveOpen: true);
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return new KustoLocalTable(
            request.DatabaseName,
            request.TableName,
            [new KustoLocalColumn("Line", typeof(string), lines)]);
    }

    private static async Task<TableLoadResult> LoadTableAsync(
        Stream source,
        KustoLocalImportRequest request,
        KustoSettingsProvider settings)
    {
        NullConsole console = new();
        return request.Format switch
        {
            KustoLocalDataFormat.Csv => await CsvSerializer
                .Default(settings, console)
                .LoadTable(source, request.TableName)
                .ConfigureAwait(false),
            KustoLocalDataFormat.Tsv => await CsvSerializer
                .Tsv(settings, console)
                .LoadTable(source, request.TableName)
                .ConfigureAwait(false),
            KustoLocalDataFormat.Excel => await new ExcelSerializer(settings, console)
                .LoadTable(source, request.TableName)
                .ConfigureAwait(false),
            KustoLocalDataFormat.Parquet => await new ParquetSerializer(settings, console)
                .LoadTable(source, request.TableName)
                .ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(request)),
        };
    }

    private static async Task<KustoLocalTable> RunSynchronousImportAsync(
        Func<KustoLocalTable> import,
        CancellationToken cancellationToken)
    {
        KustoLocalTable table = await Task.Run(import, CancellationToken.None).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return table;
    }

    private static async Task RunSynchronousValidationAsync(
        Action validate,
        CancellationToken cancellationToken)
    {
        await Task.Run(validate, CancellationToken.None).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static KustoSettingsProvider CreateSettings(KustoLocalImportRequest request)
    {
        KustoSettingsProvider settings = new();
        settings.Set(CsvSerializer.CsvSerializerSettings.InferColumnNames.Name, !request.HasHeader);
        settings.Set(CsvSerializer.CsvSerializerSettings.SkipTypeInference.Name, !request.InferColumnTypes);
        settings.Set(CsvSerializer.CsvSerializerSettings.TrimCells.Name, request.TrimCells);
        settings.Set(ExcelSerializerSettings.SkipTypeInference.Name, !request.InferColumnTypes);
        string separator = request.Separator
            ?? (request.Format == KustoLocalDataFormat.Tsv ? "\t" : ",");
        settings.Set(CsvSerializer.CsvSerializerSettings.Separator.Name, separator);
        return settings;
    }
}
