using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Desktop.Charts;
using OpenKustoExplorer.Kusto.Execution;
using OpenKustoExplorer.Kusto.Language;
using OpenKustoExplorer.Local;

namespace OpenKustoExplorer.Architecture.Tests;

/// <summary>
/// Verifies that browser-delivered assemblies remain isolated from native host implementations.
/// </summary>
public sealed class BrowserDependencyTests
{
    /// <summary>
    /// Verifies the agent integration reuses the framework without acquiring host or UI implementations.
    /// </summary>
    [Fact]
    public void AgentRuntimeDoesNotReferenceHostImplementations()
    {
        string[] referencedAssemblyNames = typeof(KustoAgentFactory).Assembly
            .GetReferencedAssemblies()
            .Select(assemblyName => assemblyName.Name ?? string.Empty)
            .ToArray();

        Assert.Contains("Microsoft.Agents.AI", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Infrastructure", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Presentation", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Avalonia", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Desktop", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Browser", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Web", referencedAssemblyNames);
        Assert.DoesNotContain("GitHub.Copilot.SDK", referencedAssemblyNames);
    }

    /// <summary>
    /// Verifies that Desktop and Browser consume language intelligence from the shared Kusto assembly.
    /// </summary>
    [Fact]
    public void LanguageServiceBelongsToSharedKustoAssembly()
    {
        Assert.Same(typeof(KustoExecutionService).Assembly, typeof(KustoLanguageService).Assembly);
        string[] referencedTypeNames = GetReferencedTypeNames(GetBrowserAssemblyPath());
        Assert.Contains(typeof(KustoLanguageService).FullName, referencedTypeNames);
    }

    /// <summary>
    /// Verifies that the shared Kusto protocol and execution layer remains host-independent.
    /// </summary>
    [Fact]
    public void SharedKustoDoesNotReferenceHostImplementations()
    {
        string[] referencedAssemblyNames = typeof(KustoExecutionService).Assembly
            .GetReferencedAssemblies()
            .Select(assemblyName => assemblyName.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain("OpenKustoExplorer.Agents", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Infrastructure", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Desktop", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Browser", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Web", referencedAssemblyNames);
        Assert.DoesNotContain("Lucide.Avalonia", referencedAssemblyNames);
        Assert.DoesNotContain("Microsoft.Identity.Client", referencedAssemblyNames);
        Assert.DoesNotContain("Microsoft.Identity.Web", referencedAssemblyNames);
    }

    /// <summary>
    /// Verifies that the shared Avalonia layer does not reference host-specific implementations.
    /// </summary>
    [Fact]
    public void SharedAvaloniaDoesNotReferenceHostImplementations()
    {
        string[] referencedAssemblyNames = typeof(KustoChart).Assembly
            .GetReferencedAssemblies()
            .Select(assemblyName => assemblyName.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain("OpenKustoExplorer.Agents", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Infrastructure", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Desktop", referencedAssemblyNames);
        Assert.DoesNotContain("Lucide.Avalonia", referencedAssemblyNames);
        Assert.DoesNotContain("Microsoft.Identity.Client", referencedAssemblyNames);
        Assert.DoesNotContain("Microsoft.Identity.Web", referencedAssemblyNames);
    }

    /// <summary>
    /// Verifies shared workbench sources are project-local and discovered without Desktop links.
    /// </summary>
    [Fact]
    public void SharedAvaloniaOwnsWorkbenchSources()
    {
        string repositoryRoot = GetRepositoryRoot();
        string sharedProjectPath = Path.Combine(
            repositoryRoot,
            "src",
            "OpenKustoExplorer.Avalonia",
            "OpenKustoExplorer.Avalonia.csproj");
        string projectText = File.ReadAllText(sharedProjectPath);

        Assert.DoesNotContain("OpenKustoExplorer.Desktop", projectText, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(
            repositoryRoot,
            "src",
            "OpenKustoExplorer.Avalonia",
            "WorkbenchView.axaml")));
        Assert.True(File.Exists(Path.Combine(
            repositoryRoot,
            "src",
            "OpenKustoExplorer.Avalonia",
            "WorkbenchView.axaml.cs")));
        Assert.False(File.Exists(Path.Combine(
            repositoryRoot,
            "src",
            "OpenKustoExplorer.Desktop",
            "MainWindow.axaml")));
    }

    /// <summary>
    /// Verifies that the browser host does not reference native or browser-incompatible implementations.
    /// </summary>
    [Fact]
    public void BrowserDoesNotReferenceNativeImplementations()
    {
        string browserAssemblyPath = GetBrowserAssemblyPath();
        Assert.True(File.Exists(browserAssemblyPath), $"Browser assembly was not built at '{browserAssemblyPath}'.");

        string[] referencedAssemblyNames = GetReferencedAssemblyNames(browserAssemblyPath);
        string[] referencedTypeNames = GetReferencedTypeNames(browserAssemblyPath);

        Assert.DoesNotContain("OpenKustoExplorer.Agents", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Infrastructure", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Local", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Desktop", referencedAssemblyNames);
        Assert.DoesNotContain("KustoLoco.Core", referencedAssemblyNames);
        Assert.DoesNotContain("KustoLoco.FileFormats", referencedAssemblyNames);
        Assert.DoesNotContain("Lucide.Avalonia", referencedAssemblyNames);
        Assert.Contains(
            "OpenKustoExplorer.Kusto.Gateway.V1.KustoGatewayClient",
            referencedTypeNames);
        Assert.Contains(
            "OpenKustoExplorer.Application.Sessions.IKustoRecordedSessionArchiveStore",
            referencedTypeNames);
        Assert.DoesNotContain(
            "OpenKustoExplorer.Portable.Sessions.KustoRecordedSessionMetadataStore",
            referencedTypeNames);
        Assert.DoesNotContain(
            "OpenKustoExplorer.Portable.Sessions.IKustoRecordedSessionMetadataPersistence",
            referencedTypeNames);
    }

    /// <summary>
    /// Verifies the local engine adapter depends inward on Application rather than host or UI assemblies.
    /// </summary>
    [Fact]
    public void LocalDoesNotReferenceHostImplementations()
    {
        string[] referencedAssemblyNames = typeof(KustoLocoLocalQueryEngine).Assembly
            .GetReferencedAssemblies()
            .Select(assemblyName => assemblyName.Name ?? string.Empty)
            .ToArray();

        Assert.Contains("OpenKustoExplorer.Application", referencedAssemblyNames);
        Assert.Contains("KustoLoco.Core", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Infrastructure", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Presentation", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Desktop", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Browser", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Web", referencedAssemblyNames);
        Assert.DoesNotContain("Avalonia", referencedAssemblyNames);
    }

    /// <summary>
    /// Verifies that the Blazor host does not reference native desktop implementations.
    /// </summary>
    [Fact]
    public void WebDoesNotReferenceNativeImplementations()
    {
        string webAssemblyPath = GetProjectAssemblyPath(
            "OpenKustoExplorer.Web",
            "net10.0");
        Assert.True(File.Exists(webAssemblyPath), $"Web assembly was not built at '{webAssemblyPath}'.");

        string[] referencedAssemblyNames = GetReferencedAssemblyNames(webAssemblyPath);

        Assert.DoesNotContain("OpenKustoExplorer.Infrastructure", referencedAssemblyNames);
        Assert.DoesNotContain("OpenKustoExplorer.Desktop", referencedAssemblyNames);
        Assert.DoesNotContain("Lucide.Avalonia", referencedAssemblyNames);
    }

    private static string[] GetReferencedAssemblyNames(string assemblyPath)
    {
        using FileStream assemblyStream = File.OpenRead(assemblyPath);
        using PEReader peReader = new(assemblyStream);
        MetadataReader metadataReader = peReader.GetMetadataReader();
        return metadataReader.AssemblyReferences
            .Select(referenceHandle => metadataReader.GetString(
                metadataReader.GetAssemblyReference(referenceHandle).Name))
            .ToArray();
    }

    private static string[] GetReferencedTypeNames(string assemblyPath)
    {
        using FileStream assemblyStream = File.OpenRead(assemblyPath);
        using PEReader peReader = new(assemblyStream);
        MetadataReader metadataReader = peReader.GetMetadataReader();
        return metadataReader.TypeReferences
            .Select(metadataReader.GetTypeReference)
            .Select(reference => $"{metadataReader.GetString(reference.Namespace)}.{metadataReader.GetString(reference.Name)}")
            .ToArray();
    }

    private static string GetBrowserAssemblyPath()
    {
        return GetProjectAssemblyPath(
            "OpenKustoExplorer.Browser",
            "net10.0-browser");
    }

    private static string GetProjectAssemblyPath(string projectName, string targetFramework)
    {
        DirectoryInfo testOutputDirectory = new(AppContext.BaseDirectory);
        string configuration = testOutputDirectory.Parent?.Name
            ?? throw new InvalidOperationException("The test build configuration could not be determined.");
        string repositoryRoot = GetRepositoryRoot();
        return Path.Combine(
            repositoryRoot,
            "src",
            projectName,
            "bin",
            configuration,
            targetFramework,
            $"{projectName}.dll");
    }

    private static string GetRepositoryRoot()
    {
        return Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    }
}
