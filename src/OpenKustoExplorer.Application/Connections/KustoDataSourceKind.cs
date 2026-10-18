namespace OpenKustoExplorer.Application.Connections;

/// <summary>
/// Identifies the provider that owns a Kusto database target.
/// </summary>
public enum KustoDataSourceKind
{
    /// <summary>
    /// The database is hosted by an Azure Data Explorer cluster.
    /// </summary>
    Adx,

    /// <summary>
    /// The database is hosted by OKE's virtual Localhost cluster.
    /// </summary>
    Localhost,
}
