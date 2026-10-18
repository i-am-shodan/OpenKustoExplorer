using OpenKustoExplorer.Application.Connections;

namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Describes one KQL query against a local database.
/// </summary>
public sealed class KustoLocalQueryRequest
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocalQueryRequest"/> class.
    /// </summary>
    /// <param name="databaseName">The case-sensitive local database name.</param>
    /// <param name="queryText">The KQL query text.</param>
    public KustoLocalQueryRequest(string databaseName, string queryText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);

        DatabaseName = databaseName;
        QueryText = queryText;
        Target = KustoDataSourceTarget.CreateLocalhost(databaseName);
    }

    /// <summary>
    /// Gets the case-sensitive local database name.
    /// </summary>
    public string DatabaseName { get; }

    /// <summary>
    /// Gets the KQL query text.
    /// </summary>
    public string QueryText { get; }

    /// <summary>
    /// Gets the explicit virtual Localhost database target.
    /// </summary>
    public KustoDataSourceTarget Target { get; }
}
