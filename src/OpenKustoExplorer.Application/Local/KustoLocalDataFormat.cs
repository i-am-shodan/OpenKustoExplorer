namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Identifies a data format accepted by the first local import slice.
/// </summary>
public enum KustoLocalDataFormat
{
    /// <summary>
    /// Comma-separated values.
    /// </summary>
    Csv,

    /// <summary>
    /// Tab-separated values.
    /// </summary>
    Tsv,

    /// <summary>
    /// A JSON array containing row objects.
    /// </summary>
    Json,

    /// <summary>
    /// Newline-delimited JSON row objects.
    /// </summary>
    JsonLines,

    /// <summary>
    /// An Excel workbook; the first worksheet is imported by this request.
    /// </summary>
    Excel,

    /// <summary>
    /// Apache Parquet columnar data.
    /// </summary>
    Parquet,

    /// <summary>
    /// Plain text imported as one <c>Line</c> column.
    /// </summary>
    Text,
}
