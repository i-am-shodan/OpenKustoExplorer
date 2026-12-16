using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;

namespace OpenKustoExplorer.Presentation.Tests.Desktop;

/// <summary>
/// Runs real workbench controls on an isolated headless UI dispatcher.
/// </summary>
public sealed class WorkbenchTestApplication : Avalonia.Application
{
    /// <summary>
    /// Builds the headless application used by Avalonia interaction tests.
    /// </summary>
    /// <returns>The configured application builder.</returns>
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<WorkbenchTestApplication>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    /// <inheritdoc />
    public override void Initialize()
    {
        Styles.Add(new StyleInclude(new Uri("avares://OpenKustoExplorer.Avalonia/"))
        {
            Source = new Uri("avares://OpenKustoExplorer.Avalonia/WorkbenchStyles.axaml"),
        });
    }
}
