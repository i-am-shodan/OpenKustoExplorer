namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Describes one remote-only ADX expression staged as an internal Localhost table.
/// </summary>
public sealed class KustoFederatedRemoteLeg
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoFederatedRemoteLeg"/> class.
    /// </summary>
    /// <param name="stagedTableName">The collision-proof internal Localhost table name.</param>
    /// <param name="request">The remote-only ADX expression request.</param>
    public KustoFederatedRemoteLeg(string stagedTableName, KustoQueryRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedTableName);
        ArgumentNullException.ThrowIfNull(request);
        StagedTableName = stagedTableName;
        Request = request;
    }

    /// <summary>Gets the collision-proof internal Localhost table name.</summary>
    public string StagedTableName { get; }

    /// <summary>Gets the remote-only ADX expression request.</summary>
    public KustoQueryRequest Request { get; }
}
