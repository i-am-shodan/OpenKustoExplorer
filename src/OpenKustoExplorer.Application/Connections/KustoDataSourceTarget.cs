namespace OpenKustoExplorer.Application.Connections;

/// <summary>
/// Identifies one ADX or virtual Localhost database without using a fake network endpoint.
/// </summary>
public sealed class KustoDataSourceTarget : IEquatable<KustoDataSourceTarget>
{
    /// <summary>
    /// Gets the reserved virtual cluster name used in federated KQL.
    /// </summary>
    public const string LocalhostClusterName = "localhost";

    private KustoDataSourceTarget(
        KustoDataSourceKind kind,
        Uri? clusterUri,
        string databaseName)
    {
        Kind = kind;
        ClusterUri = clusterUri;
        DatabaseName = databaseName;
    }

    /// <summary>
    /// Gets the provider kind.
    /// </summary>
    public KustoDataSourceKind Kind { get; }

    /// <summary>
    /// Gets the absolute ADX HTTPS cluster URI, or <see langword="null"/> for Localhost.
    /// </summary>
    public Uri? ClusterUri { get; }

    /// <summary>
    /// Gets the case-sensitive database name.
    /// </summary>
    public string DatabaseName { get; }

    /// <summary>
    /// Gets the cluster host or reserved Localhost cluster name.
    /// </summary>
    public string ClusterName => Kind == KustoDataSourceKind.Localhost
        ? LocalhostClusterName
        : ClusterUri!.Host;

    /// <summary>
    /// Creates an Azure Data Explorer database target.
    /// </summary>
    /// <param name="clusterUri">The absolute HTTPS ADX cluster URI.</param>
    /// <param name="databaseName">The case-sensitive database name.</param>
    /// <returns>The validated ADX target.</returns>
    public static KustoDataSourceTarget CreateAdx(Uri clusterUri, string databaseName)
    {
        ArgumentNullException.ThrowIfNull(clusterUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        if (!clusterUri.IsAbsoluteUri || clusterUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("The cluster URI must be an absolute HTTPS URI.", nameof(clusterUri));
        }

        return new KustoDataSourceTarget(KustoDataSourceKind.Adx, clusterUri, databaseName);
    }

    /// <summary>
    /// Creates a database target in OKE's virtual Localhost cluster.
    /// </summary>
    /// <param name="databaseName">The case-sensitive database name.</param>
    /// <returns>The validated Localhost target.</returns>
    public static KustoDataSourceTarget CreateLocalhost(string databaseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        return new KustoDataSourceTarget(KustoDataSourceKind.Localhost, null, databaseName);
    }

    /// <inheritdoc />
    public bool Equals(KustoDataSourceTarget? other)
    {
        return other is not null
            && Kind == other.Kind
            && Equals(ClusterUri, other.ClusterUri)
            && string.Equals(DatabaseName, other.DatabaseName, StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as KustoDataSourceTarget);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        return HashCode.Combine(
            Kind,
            ClusterUri,
            StringComparer.Ordinal.GetHashCode(DatabaseName));
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return $"{ClusterName}/{DatabaseName}";
    }
}
