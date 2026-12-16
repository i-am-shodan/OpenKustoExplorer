using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KustoLoco.Core;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Kusto.Language;
using LocoQueryResult = KustoLoco.Core.KustoQueryResult;
using OkeQueryResult = OpenKustoExplorer.Application.Execution.KustoQueryResult;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Executes KQL over mutable, process-local table snapshots using Kusto-Loco.
/// </summary>
public sealed class KustoLocoLocalQueryEngine : IDisposable
{
    private readonly SemaphoreSlim executionGate = new(1, 1);
    private KustoQueryContext queryContext;
    private bool disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocoLocalQueryEngine"/> class.
    /// </summary>
    public KustoLocoLocalQueryEngine()
    {
        queryContext = CreateQueryContext();
    }

    /// <summary>
    /// Replaces one local table with an immutable column snapshot.
    /// </summary>
    /// <param name="tableName">The local table name.</param>
    /// <param name="columns">The typed columns in schema order.</param>
    /// <param name="cancellationToken">A token that cancels before the table mutation begins.</param>
    /// <returns>A task that completes after the table is available to queries.</returns>
    public async Task ReplaceTableAsync(
        string tableName,
        IEnumerable<KustoLocalColumn> columns,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentNullException.ThrowIfNull(columns);
        KustoLocalColumn[] columnArray = columns.ToArray();
        int rowCount = columnArray.Length == 0 ? 0 : columnArray[0].Values.Count;

        if (columnArray.Any(column => column.Values.Count != rowCount))
        {
            throw new ArgumentException("Every local table column must contain the same number of values.", nameof(columns));
        }

        await executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            TableBuilder builder = TableBuilder.CreateEmpty(tableName, rowCount);
            foreach (KustoLocalColumn column in columnArray)
            {
                builder.WithColumn(column.Name, column.DataType, column.Values);
            }

            queryContext.AddTable(builder);
        }
        finally
        {
            executionGate.Release();
        }
    }

    /// <summary>
    /// Removes one table from the current local query context.
    /// </summary>
    /// <param name="tableName">The case-sensitive table name.</param>
    /// <param name="cancellationToken">Cancels before mutation begins.</param>
    /// <returns>A task that completes after the table is no longer queryable.</returns>
    public async Task DeleteTableAsync(
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        await executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            queryContext.RemoveTable(tableName);
        }
        finally
        {
            executionGate.Release();
        }
    }

    /// <summary>
    /// Executes one KQL query against the current local table snapshot.
    /// </summary>
    /// <remarks>
    /// Kusto-Loco 1.4.9 does not expose evaluator cancellation. The token is observed before and
    /// after evaluation, while the engine gate remains held until evaluation has actually stopped.
    /// </remarks>
    /// <param name="queryText">The KQL query text.</param>
    /// <param name="cancellationToken">A token observed before and after local evaluation.</param>
    /// <returns>The result mapped to OKE's shared tabular result model.</returns>
    public async Task<OkeQueryResult> ExecuteAsync(
        string queryText,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        await executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            KustoLocalQueryCompatibility.Validate(queryText);
            string compatibleQueryText = KustoLocalQueryCompatibility.Rewrite(queryText);
            (string dataQuery, KustoVisualization? visualization) = KustoRenderInstructionsParser.Extract(compatibleQueryText);
            LocoQueryResult localResult = await Task.Run(
                () => queryContext.RunQueryWithoutDemandBasedTableLoading(dataQuery),
                CancellationToken.None).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (!string.IsNullOrWhiteSpace(localResult.Error))
            {
                throw new KustoLocalQueryException(localResult.Error);
            }

            return MapResult(localResult, visualization);
        }
        finally
        {
            executionGate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!disposed)
        {
            disposed = true;
            executionGate.Dispose();
        }
    }

    /// <summary>
    /// Clears the database after any active local evaluation has completed.
    /// </summary>
    /// <param name="cancellationToken">Cancels before resetting the context.</param>
    /// <returns>A task that completes after all cached tables are removed.</returns>
    internal async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            queryContext = CreateQueryContext();
        }
        finally
        {
            executionGate.Release();
        }
    }

    private static KustoQueryContext CreateQueryContext()
    {
        KustoQueryContext context = new();
        context.AddFunctions(KustoLocoAotFunctions.Create());
        return context;
    }

    private static OkeQueryResult MapResult(LocoQueryResult localResult, KustoVisualization? requestedVisualization)
    {
        ColumnResult[] localColumns = localResult.ColumnDefinitions();
        KustoResultColumn[] columns = localColumns
            .Select(column => new KustoResultColumn(column.Name, GetKustoTypeName(column.UnderlyingType)))
            .ToArray();
        KustoResultRow[] rows = localResult
            .EnumerateRows()
            .Select(row => new KustoResultRow(row.Select(CreateResultValue)))
            .ToArray();
        KustoResultTable table = new("PrimaryResult", columns, rows);
        KustoVisualization? visualization = KustoVisualization.TryParseKind(
            localResult.Visualization.ChartType,
            out KustoVisualizationKind kind)
                ? new KustoVisualization(kind)
                : null;

        return new OkeQueryResult([table], localResult.QueryDuration, requestedVisualization ?? visualization);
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
            JsonElement element => FormatJsonElement(element),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
            _ => value.ToString() ?? string.Empty,
        };

        return new KustoResultValue(displayText, WriteRawJson(value, displayText), false);
    }

    private static string FormatJsonElement(JsonElement element)
    {
        return element.ValueKind == JsonValueKind.String
            ? element.GetString() ?? string.Empty
            : element.GetRawText();
    }

    private static string GetKustoTypeName(Type type)
    {
        Type scalarType = Nullable.GetUnderlyingType(type) ?? type;
        return Type.GetTypeCode(scalarType) switch
        {
            TypeCode.Boolean => "bool",
            TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Byte or TypeCode.SByte or TypeCode.Int32 => "int",
            TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 => "long",
            TypeCode.Single or TypeCode.Double => "real",
            TypeCode.Decimal => "decimal",
            TypeCode.DateTime => "datetime",
            TypeCode.String or TypeCode.Char => "string",
            _ when scalarType == typeof(Guid) => "guid",
            _ when scalarType == typeof(TimeSpan) => "timespan",
            _ when typeof(JsonNode).IsAssignableFrom(scalarType) || scalarType == typeof(JsonElement) => "dynamic",
            _ => scalarType.FullName ?? scalarType.Name,
        };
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
