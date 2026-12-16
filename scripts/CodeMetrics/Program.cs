using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeMetrics;
using Microsoft.CodeAnalysis.MSBuild;

namespace OpenKustoExplorer.Tools.CodeMetrics;

/// <summary>
/// Measures compiler-aware complexity without emitting application assemblies.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args is ["--self-test"])
        {
            VerifyPolicy();
            return 0;
        }

        if (args.Length is not (3 or 4) || (args.Length == 4 && args[3] != "--update-baseline"))
        {
            throw new ArgumentException("Usage: CodeMetrics <repository> <baseline.json> <report-directory> [--update-baseline]", nameof(args));
        }

        string repositoryRoot = Path.GetFullPath(args[0]);
        Baseline? baseline = File.Exists(args[1]) ? ReadBaseline(args[1]) : null;
        if (baseline is null && args.Length != 4)
        {
            throw new InvalidOperationException("The complexity baseline is missing. Update it explicitly after reviewing the report.");
        }

        MSBuildLocator.RegisterDefaults();
        Measurement measurement = await MeasureAsync(repositoryRoot);
        if (args.Length == 4)
        {
            WriteBaseline(args[1], measurement.Members, baseline);
            baseline = ReadBaseline(args[1]);
        }

        IReadOnlyList<MemberMetric> violations = FindViolations(measurement.Members, baseline!);
        WriteReports(args[2], measurement, violations, baseline!);
        foreach (MemberMetric metric in violations)
        {
            await Console.Error.WriteLineAsync($"{metric.File}({metric.Line}): complexity {metric.Complexity} exceeds {GetMaximum(metric, baseline!)}: {metric.Member}");
        }

        Console.WriteLine($"Measured {measurement.Projects} projects, {measurement.SourceFiles} source files, and {measurement.Members.Count} members; {violations.Count} complexity regression(s).");
        return violations.Count == 0 ? 0 : 1;
    }

    private static async Task<Measurement> MeasureAsync(string repositoryRoot)
    {
        string solutionPath = Path.Combine(repositoryRoot, "OpenKustoExplorer.slnx");
        int expectedProjects = XDocument.Load(solutionPath).Descendants("Project")
            .Count(project => project.Attribute("Path")?.Value.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) == true);
        using MSBuildWorkspace workspace = MSBuildWorkspace.Create();
        Solution solution = await workspace.OpenSolutionAsync(solutionPath);
        if (expectedProjects == 0 || solution.ProjectIds.Count != expectedProjects)
        {
            throw new InvalidOperationException("The metrics workspace did not load every managed project.");
        }

        Dictionary<string, MemberMetric> members = new(StringComparer.Ordinal);
        HashSet<string> sourceFiles = new(StringComparer.Ordinal);
        foreach (Project project in solution.Projects)
        {
            foreach (Document document in project.Documents)
            {
                if (GetSourcePath(repositoryRoot, document.FilePath) is { } sourcePath)
                {
                    sourceFiles.Add(sourcePath);
                }
            }

            Compilation compilation = await project.GetCompilationAsync()
                ?? throw new InvalidOperationException($"Compilation unavailable: {project.Name}");
            Diagnostic[] errors = compilation.GetDiagnostics()
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
            if (errors.Length > 0)
            {
                throw new InvalidOperationException($"Cannot measure {project.Name}: {string.Join(Environment.NewLine, errors.Take(5).Select(error => error.ToString()))}");
            }

            CodeMetricsAnalysisContext context = new(compilation, CancellationToken.None, namedType => false);
            Visit(await CodeAnalysisMetricData.ComputeAsync(context), repositoryRoot, members);
            Console.WriteLine($"Measured {project.Name}");
        }

        if (sourceFiles.Count == 0 || members.Count == 0)
        {
            throw new InvalidOperationException("The metrics scan did not measure any repository source.");
        }

        return new Measurement(solution.ProjectIds.Count, sourceFiles.Count, members.Values
            .OrderByDescending(metric => metric.Complexity)
            .ThenBy(metric => metric.File, StringComparer.Ordinal)
            .ThenBy(metric => metric.Member, StringComparer.Ordinal).ToArray());
    }

    private static void Visit(
        CodeAnalysisMetricData metric,
        string repositoryRoot,
        Dictionary<string, MemberMetric> members)
    {
        if (metric.Symbol is IMethodSymbol symbol)
        {
            Location? location = symbol.Locations.FirstOrDefault(candidate => candidate.IsInSource);
            string? sourcePath = GetSourcePath(repositoryRoot, location?.SourceTree?.FilePath);
            if (sourcePath is not null && location is not null)
            {
                MemberMetric member = new(
                    sourcePath,
                    symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
                    location.GetLineSpan().StartLinePosition.Line + 1,
                    metric.CyclomaticComplexity);
                string key = GetKey(member);
                if (!members.TryGetValue(key, out MemberMetric? existing) || member.Complexity > existing.Complexity)
                {
                    members[key] = member;
                }
            }
        }

        foreach (CodeAnalysisMetricData child in metric.Children)
        {
            Visit(child, repositoryRoot, members);
        }
    }

    private static string? GetSourcePath(string repositoryRoot, string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }

        string relativePath = Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/');
        bool excluded = Path.IsPathRooted(relativePath)
            || relativePath.StartsWith("../", StringComparison.Ordinal)
            || relativePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
            || relativePath.Split('/').Any(segment => segment is "bin" or "obj");
        return excluded ? null : relativePath;
    }

    private static Baseline ReadBaseline(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        if (root.GetProperty("version").GetInt32() != 1)
        {
            throw new InvalidDataException("Unsupported complexity baseline version.");
        }

        int maximum = root.GetProperty("maximumComplexity").GetInt32();
        if (maximum < 1)
        {
            throw new InvalidDataException("The default complexity limit must be positive.");
        }

        Dictionary<string, Limit> limits = new(StringComparer.Ordinal);
        foreach (JsonElement element in root.GetProperty("members").EnumerateArray())
        {
            string file = element.GetProperty("file").GetString()
                ?? throw new InvalidDataException("A baseline source path is missing.");
            string member = element.GetProperty("member").GetString()
                ?? throw new InvalidDataException("A baseline member is missing.");
            string reason = element.GetProperty("reason").GetString()
                ?? throw new InvalidDataException("A baseline reason is missing.");
            int limit = element.GetProperty("maximumComplexity").GetInt32();
            if (string.IsNullOrWhiteSpace(reason) || limit < maximum
                || !limits.TryAdd($"{file}|{member}", new Limit(limit, reason)))
            {
                throw new InvalidDataException("Baseline limits must be unique, justified, and at least the default limit.");
            }
        }

        return new Baseline(maximum, limits);
    }

    private static MemberMetric[] FindViolations(IReadOnlyList<MemberMetric> members, Baseline baseline)
    {
        return members.Where(metric => metric.Complexity > GetMaximum(metric, baseline)).ToArray();
    }

    private static int GetMaximum(MemberMetric metric, Baseline baseline)
    {
        return baseline.Limits.TryGetValue(GetKey(metric), out Limit? limit) ? limit.Maximum : baseline.Maximum;
    }

    private static string GetKey(MemberMetric metric)
    {
        return $"{metric.File}|{metric.Member}";
    }

    private static void WriteBaseline(string path, IReadOnlyList<MemberMetric> members, Baseline? previous)
    {
        int maximum = previous?.Maximum ?? 15;
        using FileStream stream = File.Create(path);
        using Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteNumber("version", 1);
        writer.WriteNumber("maximumComplexity", maximum);
        writer.WriteStartArray("members");
        foreach (MemberMetric metric in members.Where(metric => metric.Complexity > maximum)
            .OrderBy(metric => metric.File, StringComparer.Ordinal)
            .ThenBy(metric => metric.Member, StringComparer.Ordinal))
        {
            string reason = previous is not null && previous.Limits.TryGetValue(GetKey(metric), out Limit? limit)
                ? limit.Reason
                : GetBaselineReason(metric.Member);
            writer.WriteStartObject();
            writer.WriteString("file", metric.File);
            writer.WriteString("member", metric.Member);
            writer.WriteNumber("maximumComplexity", metric.Complexity);
            writer.WriteString("reason", reason);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        stream.WriteByte((byte)'\n');
    }

    private static string GetBaselineReason(string member)
    {
        if (member.Contains("PublicAdxEndpointPolicy.IsPublicIpv4(", StringComparison.Ordinal))
        {
            return "Explicit nonpublic address exclusions are intentionally kept together for security review.";
        }

        return member.Contains("KustoGatewayEndpoints.ExecuteRecordingMutationAsync(", StringComparison.Ordinal)
            ? "Explicit operation dispatch keeps supported mutations and required-field validation auditable."
            : "Existing complexity at adoption; increases require review.";
    }

    private static void WriteReports(
        string directory,
        Measurement measurement,
        IReadOnlyList<MemberMetric> violations,
        Baseline baseline)
    {
        Directory.CreateDirectory(directory);
        using (FileStream stream = File.Create(Path.Combine(directory, "metrics.json")))
        using (Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("projects", measurement.Projects);
            writer.WriteNumber("sourceFiles", measurement.SourceFiles);
            writer.WriteNumber("memberCount", measurement.Members.Count);
            writer.WriteNumber("regressions", violations.Count);
            writer.WriteStartArray("members");
            foreach (MemberMetric metric in measurement.Members)
            {
                writer.WriteStartObject();
                writer.WriteString("file", metric.File);
                writer.WriteString("member", metric.Member);
                writer.WriteNumber("line", metric.Line);
                writer.WriteNumber("complexity", metric.Complexity);
                writer.WriteNumber("maximumComplexity", GetMaximum(metric, baseline));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        StringBuilder summary = new();
        summary.AppendLine("## C# Complexity");
        summary.AppendLine();
        summary.AppendLine(CultureInfo.InvariantCulture, $"Roslyn measured {measurement.Projects} projects, {measurement.SourceFiles} source files, and {measurement.Members.Count} members. Regressions: {violations.Count}.");
        summary.AppendLine();
        summary.AppendLine("| Member | Complexity | Limit | Source |");
        summary.AppendLine("| --- | ---: | ---: | --- |");
        foreach (MemberMetric metric in measurement.Members.Take(20))
        {
            string member = metric.Member.Replace("|", "\\|", StringComparison.Ordinal);
            summary.AppendLine(CultureInfo.InvariantCulture, $"| `{member}` | {metric.Complexity} | {GetMaximum(metric, baseline)} | {metric.File}:{metric.Line} |");
        }

        File.WriteAllText(Path.Combine(directory, "summary.md"), summary.ToString(), new UTF8Encoding(false));
    }

    private static void VerifyPolicy()
    {
        MemberMetric existing = new("src/Example.cs", "Example.Existing()", 10, 26);
        Baseline baseline = new(15, new Dictionary<string, Limit>(StringComparer.Ordinal)
        {
            [GetKey(existing)] = new(26, "Intentional explicit checks."),
        });
        Assert(FindViolations([existing], baseline).Length == 0, "An unchanged exception must pass.");
        Assert(FindViolations([existing with { Complexity = 27 }], baseline).Length == 1, "An increased exception must fail.");
        Assert(FindViolations([existing with { Complexity = 20 }], baseline).Length == 0, "A simplification must pass.");
        Assert(FindViolations([existing with { Member = "Example.New()", Complexity = 16 }], baseline).Length == 1, "A new complex member must fail.");
        Assert(FindViolations([existing with { Member = "Example.New()", Complexity = 15 }], baseline).Length == 0, "A new member at the limit must pass.");
        Assert(FindViolations([], baseline).Length == 0, "Removing an exception must pass.");
        Assert(GetKey(existing) == GetKey(existing with { Line = 99 }), "Moving a member must not invalidate its baseline.");
        Console.WriteLine("Complexity policy tests passed.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed record MemberMetric(string File, string Member, int Line, int Complexity);

    private sealed record Limit(int Maximum, string Reason);

    private sealed record Baseline(int Maximum, Dictionary<string, Limit> Limits);

    private sealed record Measurement(int Projects, int SourceFiles, IReadOnlyList<MemberMetric> Members);
}
