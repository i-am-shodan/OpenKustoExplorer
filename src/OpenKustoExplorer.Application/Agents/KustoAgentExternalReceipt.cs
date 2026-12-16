namespace OpenKustoExplorer.Application.Agents;

/// <summary>Records one opaque connector invocation without secrets, argument values or unapproved output.</summary>
/// <param name="Id">The stable write-before-call receipt.</param>
/// <param name="ToolName">The exact namespaced tool identity.</param>
/// <param name="Provenance">The reviewed server/configuration/schema identity.</param>
/// <param name="InputHash">The deterministic hash of the separately reviewed exact JSON payload.</param>
/// <param name="StartedAtUtc">When dispatch was reserved.</param>
/// <param name="HasCompleted">Whether a complete local protocol receipt exists; remote downstream work remains opaque.</param>
public sealed record KustoAgentExternalReceipt(Guid Id, string ToolName, string Provenance, string InputHash, DateTimeOffset StartedAtUtc, bool HasCompleted);
