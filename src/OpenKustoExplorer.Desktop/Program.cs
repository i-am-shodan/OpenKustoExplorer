using Avalonia;
using Microsoft.Extensions.DependencyInjection;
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
                    // Dispose asynchronously so IAsyncDisposable singletons release SDK sessions and child processes.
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

    private static ServiceCollection CreateServices()
    {
        DeleteLegacyRecordedSessionFiles();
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
        services.AddSingleton<IKustoApplicationUpdateService, GitHubKustoApplicationUpdateService>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton(serviceProvider =>
            new MainWindow(
                serviceProvider.GetRequiredService<MainWindowViewModel>(),
                serviceProvider.GetRequiredService<AppearanceSettings>(),
                serviceProvider.GetRequiredService<IKustoIdentityService>(),
                serviceProvider.GetRequiredService<IKustoApplicationUpdateService>()));

        return services;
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
