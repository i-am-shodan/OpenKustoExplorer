using OpenKustoExplorer.Application.Connections;

namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Identifies one KQL request and its target cluster and database.
/// </summary>
public sealed class KustoQueryRequest
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoQueryRequest"/> class.
    /// </summary>
    /// <param name="clusterUri">The absolute HTTPS cluster URI.</param>
    /// <param name="databaseName">The target database name.</param>
    /// <param name="queryText">The KQL text to execute.</param>
    public KustoQueryRequest(Uri clusterUri, string databaseName, string queryText)
        : this(clusterUri, databaseName, queryText, [])
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoQueryRequest"/> class with typed query parameters.
    /// </summary>
    /// <param name="clusterUri">The absolute HTTPS cluster URI.</param>
    /// <param name="databaseName">The target database name.</param>
    /// <param name="queryText">The KQL text to execute.</param>
    /// <param name="parameters">The typed request parameter values.</param>
    public KustoQueryRequest(
        Uri clusterUri,
        string databaseName,
        string queryText,
        IEnumerable<KustoQueryParameter> parameters)
    {
        ArgumentNullException.ThrowIfNull(clusterUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        ArgumentNullException.ThrowIfNull(parameters);

        if (!clusterUri.IsAbsoluteUri || clusterUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("The cluster URI must be an absolute HTTPS URI.", nameof(clusterUri));
        }

        ClusterUri = clusterUri;
        DatabaseName = databaseName;
        QueryText = queryText;
        Parameters = Array.AsReadOnly(parameters.ToArray());
        if (Parameters.Select(parameter => parameter.Name).Distinct(StringComparer.Ordinal).Count() != Parameters.Count)
        {
            throw new ArgumentException("Query parameter names must be unique.", nameof(parameters));
        }

        Target = KustoDataSourceTarget.CreateAdx(clusterUri, databaseName);
    }

    /// <summary>
    /// Gets the absolute HTTPS cluster URI.
    /// </summary>
    public Uri ClusterUri { get; }

    /// <summary>
    /// Gets the target database name.
    /// </summary>
    public string DatabaseName { get; }

    /// <summary>
    /// Gets the KQL text to execute.
    /// </summary>
    public string QueryText { get; }

    /// <summary>
    /// Gets the typed request parameter values.
    /// </summary>
    public IReadOnlyList<KustoQueryParameter> Parameters { get; }

    /// <summary>
    /// Gets the explicit ADX database target.
    /// </summary>
    public KustoDataSourceTarget Target { get; }
}
