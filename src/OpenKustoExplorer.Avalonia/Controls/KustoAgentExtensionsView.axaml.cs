using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>Hosts shared explicit extension management; no model can invoke these user commands.</summary>
public sealed partial class KustoAgentExtensionsView : UserControl
{
    /// <summary>Initializes a new instance of the <see cref="KustoAgentExtensionsView"/> class.</summary>
    public KustoAgentExtensionsView() => AvaloniaXamlLoader.Load(this);

    private async void OnImportSkillClick(object? sender, RoutedEventArgs arguments)
    {
        if (DataContext is not KustoAgentExtensionsViewModel model || TopLevel.GetTopLevel(this) is not TopLevel top)
        {
            return;
        }

        try
        {
            IReadOnlyList<IStorageFile> selected = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import Agent skill",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Skill archive or instructions") { Patterns = ["*.zip", "SKILL.md"] }],
            });
            if (selected.Count == 0)
            {
                return;
            }

            using Stream stream = await selected[0].OpenReadAsync();
            byte[] bytes = new byte[(1024 * 1024) + 1];
            int count = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false);
            await model.ImportSkillFileAsync(selected[0].Name, bytes.AsMemory(0, count));
        }
        catch (Exception)
        {
            model.ReportImportFailure();
        }
    }

    private async void OnLoaded(object? sender, RoutedEventArgs arguments)
    {
        if (DataContext is KustoAgentExtensionsViewModel model && model.RefreshCommand.CanExecute(null))
        {
            await model.RefreshCommand.ExecuteAsync(null);
        }
    }
}
