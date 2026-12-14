namespace OpenKustoExplorer.Application.Agents;

/// <summary>Describes one owner-scoped extension without credentials, live SDK clients, or implicit run authority.</summary>
/// <param name="Id">The source-qualified mcp/id or skill/id identifier.</param>
/// <param name="Name">The analyst-facing extension name.</param>
/// <param name="ContentHash">The exact immutable definition/package hash.</param>
/// <param name="IsEnabled">Whether the owner enabled the reviewed extension.</param>
/// <param name="IsTrusted">Whether the current definition has separate owner trust.</param>
/// <param name="IsReviewed">Whether capabilities were inspected and reviewed under the current definition.</param>
/// <param name="Detail">Bounded secret-free configuration and diagnostic/review text.</param>
public sealed record KustoAgentExtensionInfo(string Id, string Name, string ContentHash, bool IsEnabled, bool IsTrusted, bool IsReviewed, string Detail);
