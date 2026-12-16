using System.Collections.Frozen;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>Contains an immutable bounded text-only portable skill package, never executable scripts or grants.</summary>
public sealed class KustoAgentSkillPackage
{
    private static readonly FrozenSet<string> AllowedExtensions = new[] { ".md", ".txt", ".json", ".kql", ".yaml", ".yml", ".csv", ".xml" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Initializes a new instance of the <see cref="KustoAgentSkillPackage"/> class.</summary>
    /// <param name="id">The stable kebab-case skill directory/name checked by the framework importer.</param>
    /// <param name="files">Explicit relative paths and UTF-8 text; no directory scanning occurs.</param>
    public KustoAgentSkillPackage(string id, IEnumerable<KeyValuePair<string, string>> files)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(files);
        if (id.Length > 64 || id[0] == '-' || id[^1] == '-' || id.Contains("--", StringComparison.Ordinal)
            || id.Any(character => !char.IsAsciiLetterLower(character) && !char.IsAsciiDigit(character) && character != '-'))
        {
            throw new ArgumentException("Use the standard lower-case kebab-case skill name.", nameof(id));
        }

        Dictionary<string, string> captured = CaptureFiles(files);
        if (!captured.TryGetValue("SKILL.md", out string? skill) || !captured.Keys.Contains("SKILL.md", StringComparer.Ordinal)
            || Encoding.UTF8.GetByteCount(skill) > 32_768)
        {
            throw new ArgumentException("Include exactly one root SKILL.md of at most 32 KiB.", nameof(files));
        }

        Id = id;
        Files = captured.ToFrozenDictionary(StringComparer.Ordinal);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (KeyValuePair<string, string> file in Files.OrderBy(file => file.Key, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file.Key + "\0" + file.Value + "\0"));
        }

        ContentHash = Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>Gets the immutable source-qualified skill name.</summary>
    public string Id { get; }

    /// <summary>Gets reviewed relative text resources; script/hook paths cannot be present.</summary>
    public IReadOnlyDictionary<string, string> Files { get; }

    /// <summary>Gets the deterministic content hash invalidating previous package grants on any change.</summary>
    public string ContentHash { get; }

    /// <summary>Imports a bounded ZIP without extracting any filesystem paths.</summary>
    /// <param name="id">The explicit standard skill name.</param>
    /// <param name="archive">The compressed bytes, at most one MiB.</param>
    /// <returns>The immutable text-only package still requiring frontmatter and trust review.</returns>
    public static KustoAgentSkillPackage ReadZip(string id, ReadOnlyMemory<byte> archive)
    {
        if (archive.Length > 1024 * 1024)
        {
            throw new InvalidDataException("The compressed skill package exceeds its limit.");
        }

        using MemoryStream bytes = new(archive.ToArray());
        using ZipArchive zip = new(bytes, ZipArchiveMode.Read);
        if (zip.Entries.Count > 100)
        {
            throw new InvalidDataException("The skill archive has too many entries.");
        }

        Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/'))
            {
                continue;
            }

            ValidatePath(entry.FullName);
            expanded += entry.Length;
            if (entry.Length > 128 * 1024 || expanded > 1024 * 1024 || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000
                || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("Skill archives cannot contain links or oversized files.");
            }

            using Stream content = entry.Open();
            byte[] buffer = new byte[(int)entry.Length + 1];
            int count = content.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (count > entry.Length)
            {
                throw new InvalidDataException("A skill entry expanded beyond its declared limit.");
            }

            files.Add(entry.FullName, new UTF8Encoding(false, true).GetString(buffer, 0, count));
        }

        return new KustoAgentSkillPackage(id, files);
    }

    private static Dictionary<string, string> CaptureFiles(IEnumerable<KeyValuePair<string, string>> files)
    {
        Dictionary<string, string> captured = new(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        foreach (KeyValuePair<string, string> file in files.Take(101))
        {
            ValidatePath(file.Key);
            if (file.Value is null)
            {
                throw new ArgumentException("Skill resources must contain explicit text values.", nameof(files));
            }

            bytes += Encoding.UTF8.GetByteCount(file.Value);
            if (captured.Count >= 100 || bytes > 1024 * 1024 || file.Value.Length > 128 * 1024 || file.Value.Contains('\0', StringComparison.Ordinal))
            {
                throw new ArgumentException("The skill package exceeds its text/file limits.", nameof(files));
            }

            captured.Add(file.Key, file.Value);
        }

        return captured;
    }

    private static void ValidatePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string[] parts = path.Split('/');
        if (path.Length > 240 || path.Any(character => character is '\\' or ':' || char.IsControl(character))
            || parts.Length > 8 || parts.Any(part => part.Length == 0 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.'))
            || parts.Any(part => part.Equals("scripts", StringComparison.OrdinalIgnoreCase) || part.Equals("hooks", StringComparison.OrdinalIgnoreCase))
            || !AllowedExtensions.Contains(Path.GetExtension(path)))
        {
            throw new ArgumentException("Skill paths must be bounded relative text resources without traversal, links, scripts or hooks.", nameof(path));
        }
    }
}
