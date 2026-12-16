namespace OpenKustoExplorer.Application.Agents;

/// <summary>Pins an explicitly selected enabled extension to the exact reviewed definition for one run.</summary>
/// <param name="Id">The source-qualified extension identifier.</param>
/// <param name="ContentHash">The exact selected definition or package hash.</param>
public sealed record KustoAgentExtensionSelection(string Id, string ContentHash);
