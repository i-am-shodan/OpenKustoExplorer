using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace OpenKustoExplorer.Agents;

/// <summary>Roots application tool identifier metadata without enabling reflection serialization.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Guid))]
[JsonSerializable(typeof(string[]))]
internal sealed partial class KustoAgentToolJsonContext : JsonSerializerContext
{
    private static readonly Lazy<JsonSerializerOptions> ToolSerializerOptions = new(CreateOptions);

    /// <summary>Gets standard SDK tool options extended with the application's identifier metadata.</summary>
    internal static JsonSerializerOptions ToolOptions => ToolSerializerOptions.Value;

    private static JsonSerializerOptions CreateOptions()
    {
        JsonSerializerOptions options = new(AIJsonUtilities.DefaultOptions);
        options.TypeInfoResolverChain.Insert(0, Default);
        options.MakeReadOnly();
        return options;
    }
}
