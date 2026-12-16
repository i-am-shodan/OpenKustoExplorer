using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>Hosts shared explicit retained-history inspection and resume controls.</summary>
public sealed partial class KustoAgentHistoryView : UserControl
{
    /// <summary>Initializes a new instance of the <see cref="KustoAgentHistoryView"/> class.</summary>
    public KustoAgentHistoryView() => AvaloniaXamlLoader.Load(this);

    private async void OnLoaded(object? sender, RoutedEventArgs arguments)
    {
        if (DataContext is KustoAgentHistoryViewModel model && model.RefreshCommand.CanExecute(null))
        {
            await model.RefreshCommand.ExecuteAsync(null);
        }
    }
}
