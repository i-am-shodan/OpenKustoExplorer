namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Describes one durable database in OKE's virtual Localhost cluster.
/// </summary>
public sealed class KustoLocalDatabaseInfo
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocalDatabaseInfo"/> class.
    /// </summary>
    /// <param name="name">The case-sensitive database name.</param>
    /// <param name="createdAtUtc">The database creation time.</param>
    /// <param name="tables">The durable tables in name order.</param>
    public KustoLocalDatabaseInfo(
        string name,
        DateTimeOffset createdAtUtc,
        IEnumerable<KustoLocalTableInfo> tables)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(tables);
        Name = name;
        CreatedAtUtc = createdAtUtc;
        Tables = Array.AsReadOnly(tables.ToArray());
    }

    /// <summary>
    /// Gets the case-sensitive database name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the database creation time.
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; }

    /// <summary>
    /// Gets the durable tables in name order.
    /// </summary>
    public IReadOnlyList<KustoLocalTableInfo> Tables { get; }
}
