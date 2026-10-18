using System.Text.Json.Serialization;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Provides trimming-safe JSON metadata for Localhost compatibility values.
/// </summary>
[JsonSourceGenerationOptions]
[JsonSerializable(typeof(string))]
internal sealed partial class KustoLocalJsonContext : JsonSerializerContext
{
}
