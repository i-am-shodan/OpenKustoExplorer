using Microsoft.Agents.AI;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Agents;

/// <summary>
/// Uses the framework parser for reviewed standard packages, then freezes approved resources in memory.
/// </summary>
public sealed class KustoAgentSkillSource : AgentSkillsSource
{
    private readonly IReadOnlyList<KustoAgentSkillPackage> packages;
    private readonly SemaphoreSlim gate = new(1, 1);
    private AgentSkill[]? captured;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentSkillSource"/> class.</summary>
    /// <param name="packages">Only immutable reviewed packages selected for this owner/run.</param>
    public KustoAgentSkillSource(IEnumerable<KustoAgentSkillPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        KustoAgentSkillPackage[] selected = packages.Take(9).ToArray();
        if (selected.Length > 8 || selected.Select(package => package.Id).Distinct(StringComparer.Ordinal).Count() != selected.Length)
        {
            throw new ArgumentException("Select at most eight source-qualified noncolliding skill packages.", nameof(packages));
        }

        this.packages = Array.AsReadOnly(selected);
    }

    /// <inheritdoc />
    public override async Task<IList<AgentSkill>> GetSkillsAsync(AgentSkillsSourceContext context, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (captured is null)
            {
                List<AgentSkill> skills = [];
                foreach (KustoAgentSkillPackage package in packages)
                {
                    skills.Add(await ParseAndFreezeAsync(package, context, cancellationToken).ConfigureAwait(false));
                }

                captured = skills.ToArray();
            }

            return Array.AsReadOnly(captured);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            gate.Dispose();
        }

        base.Dispose(disposing);
    }

    private static async Task<AgentInlineSkill> ParseAndFreezeAsync(KustoAgentSkillPackage package, AgentSkillsSourceContext context, CancellationToken cancellationToken)
    {
        string root = Path.Combine(Path.GetTempPath(), "OKE-AgentSkills", Guid.NewGuid().ToString("N"));
        string skillPath = Path.Combine(root, package.Id);
        Directory.CreateDirectory(skillPath);
        try
        {
            foreach (KeyValuePair<string, string> file in package.Files)
            {
                string destination = Path.Combine(skillPath, file.Key.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await File.WriteAllTextAsync(destination, file.Value, cancellationToken).ConfigureAwait(false);
            }

            using AgentFileSkillsSource source = new(root, options: new AgentFileSkillsSourceOptions
            {
                AllowedResourceExtensions = [".md", ".txt", ".json", ".kql", ".yaml", ".yml", ".csv", ".xml"],
                AllowedScriptExtensions = [],
                ScriptFilter = _ => false,
                SearchDepth = 8,
            });
            IList<AgentSkill> parsed = await source.GetSkillsAsync(context, cancellationToken).ConfigureAwait(false);
            if (parsed.Count != 1 || parsed[0].Frontmatter.Name != package.Id)
            {
                throw new InvalidDataException("The reviewed skill needs valid standard frontmatter matching its package name.");
            }

            string content = await parsed[0].GetContentAsync(cancellationToken).ConfigureAwait(false);
            AgentInlineSkill frozen = new(parsed[0].Frontmatter, content);
            foreach (KeyValuePair<string, string> resource in package.Files.Where(file => file.Key != "SKILL.md"))
            {
                frozen.AddResource(resource.Key, resource.Value);
            }

            return frozen;
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
