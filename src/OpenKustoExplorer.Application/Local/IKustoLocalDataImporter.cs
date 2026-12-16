namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Converts external tabular streams into immutable local Kusto tables.
/// </summary>
public interface IKustoLocalDataImporter
{
    /// <summary>
    /// Reads and converts one tabular stream.
    /// </summary>
    /// <param name="source">The readable source stream.</param>
    /// <param name="request">The destination and format options.</param>
    /// <param name="cancellationToken">A token observed before and after format parsing.</param>
    /// <returns>The immutable typed table snapshot.</returns>
    public Task<KustoLocalTable> ImportAsync(
        Stream source,
        KustoLocalImportRequest request,
        CancellationToken cancellationToken = default);
}
