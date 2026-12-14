using System.Collections.ObjectModel;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Graph;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>
/// Captures a goal and its independently approved immutable run configuration.
/// </summary>
public sealed class KustoAgentRunRequest
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentRunRequest"/> class.
    /// </summary>
    /// <param name="goal">The user-supplied investigation or artifact goal.</param>
    /// <param name="grant">The host-approved run scope.</param>
    /// <param name="providerKind">The pinned AI provider.</param>
    /// <param name="model">The pinned model or deployment.</param>
    /// <param name="runId">An existing run identifier when explicitly resuming.</param>
    /// <param name="clientCapabilities">The exact separately approved local-context action identifiers.</param>
    /// <param name="extensions">The exact enabled extension definitions independently selected for the run.</param>
    /// <param name="publicResearchBrief">The separately approved public-only research brief; null disables ordinary web tools.</param>
    /// <param name="keepHistory">Whether approved sensitive evidence may be retained for explicit resume.</param>
    /// <param name="resume">Whether the user explicitly resumes this exact owner checkpoint in fresh role sessions.</param>
    /// <param name="graphScope">The independently captured named graph, generation and observation revision.</param>
    public KustoAgentRunRequest(
        string goal,
        KustoAgentRunGrant grant,
        KustoAIProviderKind providerKind,
        string model,
        Guid? runId = null,
        IEnumerable<string>? clientCapabilities = null,
        IEnumerable<KustoAgentExtensionSelection>? extensions = null,
        string? publicResearchBrief = null,
        bool keepHistory = false,
        bool resume = false,
        GraphWriteTarget? graphScope = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(goal);
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (goal.Length > 16_384)
        {
            throw new ArgumentException("The agent goal exceeds its input limit.", nameof(goal));
        }

        if (model.Length > 256)
        {
            throw new ArgumentException("The agent model exceeds its input limit.", nameof(model));
        }

        if (!Enum.IsDefined(providerKind))
        {
            throw new ArgumentOutOfRangeException(nameof(providerKind));
        }

        if (runId == Guid.Empty)
        {
            throw new ArgumentException("A resumed run must have a nonempty identifier.", nameof(runId));
        }

        RunId = runId ?? Guid.NewGuid();
        Goal = goal.Trim();
        Grant = grant;
        ProviderKind = providerKind;
        Model = model.Trim();
        ClientCapabilities = CaptureCapabilities(clientCapabilities);
        Extensions = CaptureExtensions(extensions);
        if (publicResearchBrief?.Length > 2_048)
        {
            throw new ArgumentException("The public research brief exceeds its limit.", nameof(publicResearchBrief));
        }

        PublicResearchBrief = string.IsNullOrWhiteSpace(publicResearchBrief) ? null : publicResearchBrief.Trim();
        if (resume && !keepHistory)
        {
            throw new ArgumentException("Explicit resume requires an independently retained run checkpoint.", nameof(resume));
        }

        KeepHistory = keepHistory;
        Resume = resume;
        if (graphScope is GraphWriteTarget target && (target.GraphId == Guid.Empty || target.ExpectedGenerationId == Guid.Empty || target.ExpectedIngestionCount is null))
        {
            throw new ArgumentException("An Agent graph scope requires an exact named graph, generation and observation revision.", nameof(graphScope));
        }

        GraphScope = graphScope;
    }

    /// <summary>Gets the stable run identifier.</summary>
    public Guid RunId { get; }

    /// <summary>Gets the user's goal.</summary>
    public string Goal { get; }

    /// <summary>Gets the independently approved run scope.</summary>
    public KustoAgentRunGrant Grant { get; }

    /// <summary>Gets the pinned provider.</summary>
    public KustoAIProviderKind ProviderKind { get; }

    /// <summary>Gets the pinned model.</summary>
    public string Model { get; }

    /// <summary>Gets exact approved local-context action identifiers, not general tool authority.</summary>
    public IReadOnlyList<string> ClientCapabilities { get; }

    /// <summary>Gets exact reviewed extension definitions, never clients, credentials, or imported authority.</summary>
    public IReadOnlyList<KustoAgentExtensionSelection> Extensions { get; }

    /// <summary>Gets the independently approved public-only brief; it does not declassify workspace or query data.</summary>
    public string? PublicResearchBrief { get; }

    /// <summary>Gets a value indicating whether approved sensitive run evidence may be retained for resume.</summary>
    public bool KeepHistory { get; }

    /// <summary>Gets a value indicating whether the user explicitly requested fresh-session resume.</summary>
    public bool Resume { get; }

    /// <summary>Gets the original graph context pin even when no graph proposal has been staged.</summary>
    public GraphWriteTarget? GraphScope { get; }

    private static ReadOnlyCollection<string> CaptureCapabilities(IEnumerable<string>? clientCapabilities)
    {
        string[] capabilities = clientCapabilities?.Distinct(StringComparer.Ordinal).ToArray() ?? [];
        if (capabilities.Length > 16 || capabilities.Any(capability => string.IsNullOrWhiteSpace(capability) || capability.Length > 80))
        {
            throw new ArgumentException("The local context capabilities are invalid.", nameof(clientCapabilities));
        }

        return Array.AsReadOnly(capabilities);
    }

    private static ReadOnlyCollection<KustoAgentExtensionSelection> CaptureExtensions(IEnumerable<KustoAgentExtensionSelection>? extensions)
    {
        KustoAgentExtensionSelection[] selected = extensions?.Take(17).ToArray() ?? [];
        if (selected.Length > 16 || selected.Any(extension => extension is null || extension.Id.Length is 0 or > 160
                || extension.ContentHash.Length != 64 || !extension.ContentHash.All(char.IsAsciiHexDigit))
            || selected.Select(extension => extension.Id).Distinct(StringComparer.Ordinal).Count() != selected.Length)
        {
            throw new ArgumentException("The selected extension identities are invalid or collide.", nameof(extensions));
        }

        return Array.AsReadOnly(selected);
    }
}
