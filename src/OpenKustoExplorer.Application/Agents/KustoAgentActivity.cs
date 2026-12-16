namespace OpenKustoExplorer.Application.Agents;

/// <summary>
/// Contains a concise public run event, never hidden model reasoning or credentials.
/// </summary>
/// <param name="RunId">The originating run.</param>
/// <param name="Phase">The stable public activity kind.</param>
/// <param name="Message">The bounded display message.</param>
/// <param name="OccurredAtUtc">The event time.</param>
public sealed record KustoAgentActivity(Guid RunId, string Phase, string Message, DateTimeOffset OccurredAtUtc);
