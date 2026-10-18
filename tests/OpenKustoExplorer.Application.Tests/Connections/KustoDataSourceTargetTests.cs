using OpenKustoExplorer.Application.Connections;

namespace OpenKustoExplorer.Application.Tests.Connections;

/// <summary>
/// Verifies provider-neutral Kusto database targets.
/// </summary>
public sealed class KustoDataSourceTargetTests
{
    /// <summary>
    /// Verifies ADX targets preserve their secure endpoint and database identity.
    /// </summary>
    [Fact]
    public void CreateAdxPreservesEndpointAndDatabase()
    {
        Uri clusterUri = new("https://help.kusto.windows.net");

        KustoDataSourceTarget target = KustoDataSourceTarget.CreateAdx(clusterUri, "Samples");

        Assert.Equal(KustoDataSourceKind.Adx, target.Kind);
        Assert.Equal(clusterUri, target.ClusterUri);
        Assert.Equal("help.kusto.windows.net", target.ClusterName);
        Assert.Equal("Samples", target.DatabaseName);
        Assert.Equal("help.kusto.windows.net/Samples", target.ToString());
    }

    /// <summary>
    /// Verifies Localhost targets use the reserved virtual cluster and no URI.
    /// </summary>
    [Fact]
    public void CreateLocalhostHasNoNetworkEndpoint()
    {
        KustoDataSourceTarget target = KustoDataSourceTarget.CreateLocalhost("Scratch");

        Assert.Equal(KustoDataSourceKind.Localhost, target.Kind);
        Assert.Null(target.ClusterUri);
        Assert.Equal(KustoDataSourceTarget.LocalhostClusterName, target.ClusterName);
        Assert.Equal("Scratch", target.DatabaseName);
        Assert.Equal("localhost/Scratch", target.ToString());
    }

    /// <summary>
    /// Verifies target equality retains case-sensitive Kusto database identity.
    /// </summary>
    [Fact]
    public void EqualityUsesCaseSensitiveDatabaseName()
    {
        KustoDataSourceTarget first = KustoDataSourceTarget.CreateLocalhost("Scratch");
        KustoDataSourceTarget same = KustoDataSourceTarget.CreateLocalhost("Scratch");
        KustoDataSourceTarget differentCase = KustoDataSourceTarget.CreateLocalhost("scratch");

        Assert.Equal(first, same);
        Assert.Equal(first.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(first, differentCase);
    }

    /// <summary>
    /// Verifies ADX targets retain the existing absolute HTTPS requirement.
    /// </summary>
    [Fact]
    public void CreateAdxRejectsNonHttpsEndpoint()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() =>
            KustoDataSourceTarget.CreateAdx(new Uri("http://help.kusto.windows.net"), "Samples"));

        Assert.Equal("clusterUri", exception.ParamName);
    }
}
