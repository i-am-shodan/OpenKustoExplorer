using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using OpenKustoExplorer.Agents;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Assistance;
using OpenKustoExplorer.Application.Automations;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Dashboards;
using OpenKustoExplorer.Application.Diagnostics;
using OpenKustoExplorer.Application.Documents;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Application.Graphs;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Application.Local;
using OpenKustoExplorer.Application.Sessions;
using OpenKustoExplorer.Application.Updates;
using OpenKustoExplorer.Desktop.Appearance;
using OpenKustoExplorer.Graph;
using OpenKustoExplorer.Graph.Query;
using OpenKustoExplorer.Infrastructure.Assistance;
using OpenKustoExplorer.Infrastructure.Automations;
using OpenKustoExplorer.Infrastructure.Connections;
using OpenKustoExplorer.Infrastructure.Dashboards;
using OpenKustoExplorer.Infrastructure.Documents;
using OpenKustoExplorer.Infrastructure.Execution;
using OpenKustoExplorer.Infrastructure.Graph;
using OpenKustoExplorer.Infrastructure.Updates;
using OpenKustoExplorer.Kusto.Language;
using OpenKustoExplorer.Local;
using OpenKustoExplorer.Portable.Graphs;
using OpenKustoExplorer.Portable.Sessions;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop;

/// <summary>
/// Provides the process entry point for Open Kusto Explorer.
/// </summary>
internal static class Program
{
    /// <summary>Registers host-owned services without starting providers, opening stores or launching the workbench.</summary>
    /// <returns>The Desktop composition and singleton ownership graph.</returns>
    internal static ServiceCollection CreateServices()
    {
        ServiceCollection services = new();
        services.AddSingleton<KustoQueryService>();
        services.AddSingleton<IKustoQueryService>(serviceProvider => serviceProvider.GetRequiredService<KustoQueryService>());
        services.AddSingleton<IKustoGraphQueryService>(serviceProvider => serviceProvider.GetRequiredService<KustoQueryService>());
        services.AddSingleton<IKustoIdentityService>(serviceProvider => serviceProvider.GetRequiredService<KustoQueryService>());
        services.AddSingleton<IKustoCatalogService>(serviceProvider => serviceProvider.GetRequiredService<KustoQueryService>());
        services.AddSingleton<FileKustoLocalDatabaseStore>();
        services.AddSingleton<IKustoLocalDatabaseStore>(serviceProvider =>
            serviceProvider.GetRequiredService<FileKustoLocalDatabaseStore>());
        services.AddSingleton<KustoLocoLocalQueryService>(serviceProvider => new KustoLocoLocalQueryService(
            serviceProvider.GetRequiredService<IKustoLocalDatabaseStore>()));
        services.AddSingleton<IKustoLocalQueryService>(serviceProvider =>
            serviceProvider.GetRequiredService<KustoLocoLocalQueryService>());
        services.AddSingleton<IKustoLocalDataImporter, KustoLocoLocalDataImporter>();
        services.AddSingleton<KustoLocalWorkspaceService>();
        services.AddSingleton<IKustoLocalWorkspaceService>(serviceProvider =>
            new RecordingAwareKustoLocalWorkspaceService(
                serviceProvider.GetRequiredService<KustoLocalWorkspaceService>(),
                _ => Task.FromResult<IKustoRecordedSessionArchiveStore>(
                    serviceProvider.GetRequiredService<LocalhostKustoRecordedSessionStore>())));
        services.AddSingleton<IKustoFederatedQueryPlanner, KustoFederatedQueryPlanner>();
        services.AddSingleton<IKustoFederatedQueryService, KustoFederatedQueryService>();
        services.AddSingleton<IKustoShardedQueryService, KustoShardedQueryService>();
        services.AddSingleton<IKustoConnectionStore, FileKustoConnectionStore>();
        services.AddSingleton<IKustoExplorerImportService, KustoExplorerImportService>();
        services.AddSingleton<IKustoDocumentStore, FileKustoDocumentStore>();
        services.AddSingleton<IKustoDashboardStore, FileKustoDashboardStore>();
        services.AddSingleton<IKustoAutomationStore, FileKustoAutomationStore>();
        services.AddSingleton<SqliteGraphStore>();
        services.AddSingleton<IGraphStore>(serviceProvider => serviceProvider.GetRequiredService<SqliteGraphStore>());
        services.AddSingleton<IGraphQueryService>(serviceProvider => serviceProvider.GetRequiredService<SqliteGraphStore>());
        services.AddSingleton<IGraphLayoutService, MsaglGraphLayoutService>();
        services.AddSingleton<IKustoGraphIngestionService, KustoGraphIngestionService>();
        services.AddSingleton(serviceProvider => LocalhostKustoRecordedSessionStore
            .CreateAsync(
                serviceProvider.GetRequiredService<KustoLocalWorkspaceService>(),
                serviceProvider.GetRequiredService<TimeProvider>())
            .GetAwaiter()
            .GetResult());
        services.AddSingleton<IKustoRecordedSessionStore>(serviceProvider =>
            serviceProvider.GetRequiredService<LocalhostKustoRecordedSessionStore>());
        services.AddSingleton<IKustoRecordedSessionArchiveStore>(serviceProvider =>
            serviceProvider.GetRequiredService<LocalhostKustoRecordedSessionStore>());
        services.AddSingleton<KustoRecordedSessionArchiveService>();
        services.AddSingleton<IKustoRecordedSessionArchiveService>(serviceProvider =>
            serviceProvider.GetRequiredService<KustoRecordedSessionArchiveService>());
        services.AddSingleton<IKustoPredicateInterestExtractor, KustoPredicateInterestExtractor>();
        services.AddSingleton<IKustoRecordedRelationExtractor, KustoRecordedRelationExtractor>();
        services.AddSingleton<IKustoRecordedChainSearcher, KustoRecordedChainSearcher>();
        services.AddSingleton<IKustoRecordedRelationPlanner, KustoRecordedRelationPlanner>();
        services.AddSingleton<IKustoRecordedChainQueryGenerator, KustoRecordedChainQueryGenerator>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new WorkbenchHostCapabilities(
            OperatingSystem.IsWindows()
                ? KustoExplorerImportMode.LocalProfileDiscovery
                : KustoExplorerImportMode.Unavailable,
            supportsToastNotifications: true,
            supportsEmailNotifications: true,
            supportsApplicationLaunchNotifications: true,
            toastNotificationName: "Desktop toast",
            WorkbenchAIProviderOwnership.UserConfigured,
            managedAIProviderKind: null,
            managedAIProviderDisplayName: null,
            supportsMcp: true,
            WorkbenchIdentityMode.InteractiveMultipleAccounts,
            WorkbenchStorageManagementMode.LocalDataFolder,
            GraphStorageLimits.MaximumEntityCount,
            GraphStorageLimits.MaximumRelationshipCount,
            supportsWebhookNotifications: true));
        services.AddSingleton<AppearanceSettings>();
        services.AddSingleton<IKustoAIProviderConfiguration>(serviceProvider =>
            serviceProvider.GetRequiredService<AppearanceSettings>());
        services.AddSingleton<GitHubCopilotKustoService>();
        services.AddSingleton<IKustoCopilotService>(serviceProvider =>
            new ConfigurableKustoCopilotService(
                serviceProvider.GetRequiredService<IKustoAIProviderConfiguration>(),
                serviceProvider.GetRequiredService<GitHubCopilotKustoService>(),
                serviceProvider.GetRequiredService<IGraphStore>(),
                serviceProvider.GetRequiredService<IGraphQueryService>(),
                serviceProvider.GetRequiredService<IKustoRecordedSessionStore>(),
                serviceProvider.GetRequiredService<IKustoRecordedChainSearcher>(),
                serviceProvider.GetRequiredService<IKustoRecordedRelationPlanner>(),
                serviceProvider.GetRequiredService<IKustoRecordedChainQueryGenerator>()));
        services.AddSingleton<IKustoLanguageService, KustoLanguageService>();
        services.AddSingleton(_ =>
        {
            KustoAgentFileStore store = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenKustoExplorer", "agent-extensions.json"));
            return new KustoAgentExtensionService(
                true,
                store.LoadAsync,
                store.SaveAsync,
                (profile, executableHash, token) => profile.Transport == "http"
                    ? KustoAgentMcpConnection.ConnectRemoteAsync(profile, new KustoAgentNetworkPolicy(endpoint => endpoint == profile.Endpoint && endpoint.IsDefaultPort), Environment.GetEnvironmentVariable, cancellationToken: token)
                    : KustoAgentMcpConnection.ConnectStdioAsync(profile, true, executableHash ?? string.Empty, Environment.GetEnvironmentVariable, token));
        });
        services.AddSingleton<IKustoAgentExtensionService>(provider => provider.GetRequiredService<KustoAgentExtensionService>());
        services.AddSingleton(_ => new KustoAgentRunJournal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenKustoExplorer", "agent-runs")));
        services.AddSingleton<IKustoAgentHistory>(provider => provider.GetRequiredService<KustoAgentRunJournal>());
        services.AddSingleton<IKustoAgentService>(serviceProvider => new KustoDesktopAgentService(
            serviceProvider.GetRequiredService<IKustoAIProviderConfiguration>(),
            serviceProvider.GetRequiredService<GitHubCopilotKustoService>(),
            async (target, cancellationToken) => target.Kind == KustoDataSourceKind.Adx
                ? await serviceProvider.GetRequiredService<IKustoCatalogService>().GetDatabaseSchemaAsync(target.ClusterUri!, target.DatabaseName, cancellationToken)
                : KustoLocalSchemaProjection.Create((await serviceProvider.GetRequiredService<IKustoLocalDatabaseStore>().GetDatabasesAsync(cancellationToken))
                    .Single(database => database.Name == target.DatabaseName)),
            (target, query, cancellationToken) => target.Kind == KustoDataSourceKind.Adx
                ? serviceProvider.GetRequiredService<IKustoQueryService>().ExecuteAsync(new KustoQueryRequest(target.ClusterUri!, target.DatabaseName, query), cancellationToken)
                : serviceProvider.GetRequiredService<IKustoLocalQueryService>().ExecuteAsync(new KustoLocalQueryRequest(target.DatabaseName, query), cancellationToken),
            serviceProvider.GetRequiredService<KustoAgentExtensionService>(),
            serviceProvider.GetRequiredService<IKustoCatalogService>().GetDatabasesAsync,
            serviceProvider.GetRequiredService<KustoAgentRunJournal>()));
        services.AddSingleton<IKustoApplicationUpdateService, GitHubKustoApplicationUpdateService>();
        services.AddSingleton<Func<Guid, CancellationToken, Task<OpenKustoExplorer.Application.Agents.IKustoAgentGraphWorkspace>>>(
            provider => (runId, cancellationToken) => OpenKustoExplorer.Portable.Graphs.KustoAgentGraphWorkspace.CreateAsync(provider.GetRequiredService<IGraphStore>(), runId, cancellationToken));
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton(serviceProvider =>
            new MainWindow(
                serviceProvider.GetRequiredService<MainWindowViewModel>(),
                serviceProvider.GetRequiredService<AppearanceSettings>(),
                serviceProvider.GetRequiredService<IKustoIdentityService>(),
                serviceProvider.GetRequiredService<IKustoApplicationUpdateService>()));

        return services;
    }

    [STAThread]
    private static int Main(string[] arguments)
    {
        KustoPerformanceTrace.RecordStartupMilestone("startup.main.entered");
        ServiceProvider? serviceProvider = null;
        int exitCode = 1;
        UnhandledExceptionEventHandler unhandledExceptionHandler = (_, eventArguments) =>
        {
            if (eventArguments.ExceptionObject is Exception exception)
            {
                CrashReportFallback.Show(exception);
            }
        };
        AppDomain.CurrentDomain.UnhandledException += unhandledExceptionHandler;

        try
        {
            ServiceCollection services;
            using (KustoPerformanceTrace.Measure("startup.services.register"))
            {
                DeleteLegacyRecordedSessionFiles();
                services = CreateServices();
            }

            using (KustoPerformanceTrace.Measure("startup.services.build"))
            {
                serviceProvider = services.BuildServiceProvider(
                    new ServiceProviderOptions
                    {
                        ValidateOnBuild = true,
                        ValidateScopes = true,
                    });
            }

            AppBuilder applicationBuilder;
            using (KustoPerformanceTrace.Measure("startup.avalonia.configure"))
            {
                applicationBuilder = BuildAvaloniaApp(serviceProvider);
            }

            exitCode = applicationBuilder.StartWithClassicDesktopLifetime(arguments);
        }
        catch (Exception exception)
        {
            CrashReportFallback.Show(exception);
        }
        finally
        {
            AppDomain.CurrentDomain.UnhandledException -= unhandledExceptionHandler;

            if (serviceProvider is not null)
            {
                try
                {
                    serviceProvider.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (Exception exception)
                {
                    CrashReportFallback.Show(exception);
                    exitCode = 1;
                }
            }

            KustoPerformanceTrace.Flush();
        }

        return exitCode;
    }

    private static void DeleteLegacyRecordedSessionFiles()
    {
        string applicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string databasePath = Path.Combine(applicationData, "OpenKustoExplorer", "recorded-sessions.db");
        foreach (string path in new[] { databasePath, $"{databasePath}-wal", $"{databasePath}-shm" })
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A locked legacy database does not block the new Localhost recording store.
            }
        }
    }

    private static AppBuilder BuildAvaloniaApp(IServiceProvider serviceProvider)
    {
        AppBuilder applicationBuilder = AppBuilder
            .Configure(() => new App(serviceProvider))
            .UsePlatformDetect()
            .LogToTrace();

        return applicationBuilder;
    }
}
