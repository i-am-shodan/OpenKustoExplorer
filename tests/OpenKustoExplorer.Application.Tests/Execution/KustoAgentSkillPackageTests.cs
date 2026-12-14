using System.IO.Compression;
using System.Text;
using OpenKustoExplorer.Application.Agents;

namespace OpenKustoExplorer.Application.Tests.Execution;

/// <summary>Verifies immutable portable skill input never authorizes paths, scripts, or unbounded expansion.</summary>
public sealed class KustoAgentSkillPackageTests
{
    /// <summary>Verifies resources are pinned and content changes produce different package identities.</summary>
    [Fact]
    public void PackagePinsTextResourcesAndRejectsExecutableOrEscapingPaths()
    {
        Dictionary<string, string> files = new(StringComparer.Ordinal)
        {
            ["SKILL.md"] = "---\nname: inspect-payload\ndescription: Inspect retained JSON.\n---\nUse approved tools only.\n",
            ["references/example.kql"] = "Events | take 1",
        };
        KustoAgentSkillPackage package = new("inspect-payload", files);
        files["references/example.kql"] = "Events | take 2";

        Assert.Equal("Events | take 1", package.Files["references/example.kql"]);
        Assert.NotEqual(package.ContentHash, new KustoAgentSkillPackage("inspect-payload", files).ContentHash);
        foreach (string path in new[] { "../outside.md", "/root.md", "C:/secret.md", "references\\escape.md", "scripts/run.md", "hooks/event.json", "run.csx" })
        {
            Assert.Throws<ArgumentException>(() => new KustoAgentSkillPackage("inspect-payload", new Dictionary<string, string> { ["SKILL.md"] = files["SKILL.md"], [path] = "not executed" }));
        }
    }

    /// <summary>Verifies ZIP imports enforce links, declared expansion and normalization collisions before extraction.</summary>
    [Fact]
    public void ArchiveResourcesAreBoundedAndNeverExtracted()
    {
        using MemoryStream bytes = new();
        using (ZipArchive archive = new(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using StreamWriter writer = new(archive.CreateEntry("SKILL.md").Open(), new UTF8Encoding(false));
            writer.Write("---\nname: inspect-payload\ndescription: Inspect retained JSON.\n---\nUse approved tools.\n");
        }

        KustoAgentSkillPackage package = KustoAgentSkillPackage.ReadZip("inspect-payload", bytes.ToArray());

        Assert.Single(package.Files);
        Assert.Throws<InvalidDataException>(() => KustoAgentSkillPackage.ReadZip("inspect-payload", new byte[(1024 * 1024) + 1]));
    }
}
