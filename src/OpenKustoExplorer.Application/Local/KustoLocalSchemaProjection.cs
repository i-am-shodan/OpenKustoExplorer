using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Domain.Schema;

namespace OpenKustoExplorer.Application.Local;

/// <summary>
/// Projects durable Localhost catalogue metadata into the same schema model used by ADX.
/// </summary>
public static class KustoLocalSchemaProjection
{
    /// <summary>
    /// Creates a schema without reading table rows or acquiring remote credentials.
    /// </summary>
    /// <param name="database">The durable database metadata.</param>
    /// <returns>The immutable schema used for validation and scope selection.</returns>
    public static KustoDatabaseSchema Create(KustoLocalDatabaseInfo database)
    {
        ArgumentNullException.ThrowIfNull(database);
        return new KustoDatabaseSchema(
            KustoDataSourceTarget.LocalhostClusterName,
            database.Name,
            database.Tables.Select(table => new KustoTableSchema(
                table.Name,
                table.Columns.Select(column => new KustoColumnSchema(column.Name, GetScalarType(column.TypeName))))));
    }

    private static KustoScalarType GetScalarType(string typeName) => typeName switch
    {
        "bool" => KustoScalarType.Bool,
        "datetime" => KustoScalarType.DateTime,
        "decimal" => KustoScalarType.FixedPoint,
        "dynamic" => KustoScalarType.Dynamic,
        "guid" => KustoScalarType.Identifier,
        "int" => KustoScalarType.WholeNumber,
        "long" => KustoScalarType.WideInteger,
        "real" => KustoScalarType.Real,
        "string" => KustoScalarType.Text,
        "timespan" => KustoScalarType.TimeSpan,
        _ => KustoScalarType.Text,
    };
}
