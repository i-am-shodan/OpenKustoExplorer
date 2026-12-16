using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Maps Localhost persisted Kusto scalar names to their CLR representations.
/// </summary>
internal static class KustoLocalTypeNames
{
    /// <summary>
    /// Gets the canonical Kusto scalar name for a supported CLR type.
    /// </summary>
    /// <param name="type">The CLR scalar type.</param>
    /// <returns>The canonical Kusto type name.</returns>
    internal static string GetName(Type type)
    {
        Type scalarType = Nullable.GetUnderlyingType(type) ?? type;
        return Type.GetTypeCode(scalarType) switch
        {
            TypeCode.Boolean => "bool",
            TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Byte or TypeCode.SByte or TypeCode.Int32 => "int",
            TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 => "long",
            TypeCode.Single or TypeCode.Double => "real",
            TypeCode.Decimal => "decimal",
            TypeCode.DateTime => "datetime",
            TypeCode.String or TypeCode.Char => "string",
            _ when scalarType == typeof(Guid) => "guid",
            _ when scalarType == typeof(TimeSpan) => "timespan",
            _ when typeof(JsonNode).IsAssignableFrom(scalarType) || scalarType == typeof(JsonElement) => "dynamic",
            _ => throw new InvalidDataException($"The local Kusto type '{scalarType.FullName}' is not supported."),
        };
    }

    /// <summary>
    /// Gets the CLR representation for a persisted Kusto scalar name.
    /// </summary>
    /// <param name="typeName">The canonical Kusto type name.</param>
    /// <returns>The supported CLR scalar type.</returns>
    internal static Type GetDataType(string typeName)
    {
        return typeName switch
        {
            "bool" => typeof(bool),
            "int" => typeof(int),
            "long" => typeof(long),
            "real" => typeof(double),
            "decimal" => typeof(decimal),
            "datetime" => typeof(DateTime),
            "string" => typeof(string),
            "guid" => typeof(Guid),
            "timespan" => typeof(TimeSpan),
            "dynamic" => typeof(JsonNode),
            _ => throw new InvalidDataException($"The local Kusto type name '{typeName}' is not supported."),
        };
    }
}
