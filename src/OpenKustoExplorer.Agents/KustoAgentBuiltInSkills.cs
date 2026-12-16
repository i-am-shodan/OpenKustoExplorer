using System.Collections.ObjectModel;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Agents;

/// <summary>Supplies version-pinned packaged workflow guidance without filesystem auto-discovery or scripts.</summary>
public static class KustoAgentBuiltInSkills
{
    private static readonly Lazy<ReadOnlyCollection<KustoAgentSkillPackage>> Captured = new(Load);

    /// <summary>Gets the bundled immutable dashboard, behavior, and graph packages.</summary>
    public static IReadOnlyList<KustoAgentSkillPackage> Packages => Captured.Value;

    private static ReadOnlyCollection<KustoAgentSkillPackage> Load()
    {
        string[] names = ["build-operational-dashboard", "investigate-behavior", "enrich-investigation-graph"];
        List<KustoAgentSkillPackage> packages = [];
        foreach (string name in names)
        {
            using Stream stream = typeof(KustoAgentBuiltInSkills).Assembly.GetManifestResourceStream("OKE.Skill." + name)
                ?? throw new InvalidOperationException("A bundled Agent skill resource is unavailable.");
            using StreamReader reader = new(stream);
            packages.Add(new KustoAgentSkillPackage(name, new Dictionary<string, string>(StringComparer.Ordinal) { ["SKILL.md"] = reader.ReadToEnd() }));
        }

        return packages.AsReadOnly();
    }
}
