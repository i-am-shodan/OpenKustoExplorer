using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using OpenKustoExplorer.Desktop.Editor;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>Hosts the chart gallery and syntax-highlighted example query without owning execution.</summary>
public sealed partial class KustoVisualizationWorkspaceView : UserControl
{
    private readonly TextEditor editor;
    private readonly KustoSyntaxColorizer colorizer;
    private KustoVisualizationWorkspaceViewModel? workspace;
    private bool returnFocusToPicker;

    /// <summary>Initializes a new instance of the <see cref="KustoVisualizationWorkspaceView"/> class.</summary>
    public KustoVisualizationWorkspaceView()
    {
        AvaloniaXamlLoader.Load(this);
        editor = this.FindControl<TextEditor>("ExampleEditor") ?? throw new InvalidOperationException("The example editor is unavailable.");
        colorizer = new KustoSyntaxColorizer(ResolveBrush);
        editor.TextArea.TextView.LineTransformers.Add(colorizer);
        DataContextChanged += OnWorkspaceChanged;
    }

    private void OnChartDoubleTapped(object? sender, TappedEventArgs arguments)
    {
        if (workspace is null || sender is not Control { DataContext: KustoVisualizationChoiceViewModel choice })
        {
            return;
        }

        workspace.SelectedChoice = choice;
        if (workspace.ApplyChartCommand.CanExecute(null))
        {
            workspace.ApplyChartCommand.Execute(null);
            arguments.Handled = true;
        }
    }

    private void OnWorkspaceChanged(object? sender, EventArgs arguments)
    {
        if (workspace is not null)
        {
            workspace.PropertyChanging -= OnWorkspacePropertyChanging;
            workspace.PropertyChanged -= OnWorkspacePropertyChanged;
        }

        workspace = DataContext as KustoVisualizationWorkspaceViewModel;
        if (workspace is not null)
        {
            workspace.PropertyChanging += OnWorkspacePropertyChanging;
            workspace.PropertyChanged += OnWorkspacePropertyChanged;
        }

        UpdateExample();
    }

    private void OnWorkspacePropertyChanging(object? sender, PropertyChangingEventArgs arguments)
    {
        if (arguments.PropertyName == nameof(KustoVisualizationWorkspaceViewModel.IsPickerVisible))
        {
            returnFocusToPicker = IsKeyboardFocusWithin;
        }
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs arguments)
    {
        if (arguments.PropertyName is nameof(KustoVisualizationWorkspaceViewModel.ExampleQuery) or nameof(KustoVisualizationWorkspaceViewModel.ExampleClassifications))
        {
            UpdateExample();
        }
        else if (arguments.PropertyName == nameof(KustoVisualizationWorkspaceViewModel.IsPickerVisible) && workspace?.IsPickerVisible == false && returnFocusToPicker)
        {
            KustoVisualizationWorkspaceViewModel current = workspace;
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(workspace, current) && workspace?.IsPickerVisible == false)
                {
                    this.FindControl<Button>("ChangeVisualizationButton")?.Focus();
                }
            });
        }
    }

    private void UpdateExample()
    {
        string text = workspace?.ExampleQuery ?? string.Empty;
        if (!string.Equals(editor.Text, text, StringComparison.Ordinal))
        {
            editor.Text = text;
        }

        colorizer.Update(workspace?.ExampleClassifications ?? []);
        editor.TextArea.TextView.Redraw();
    }

    private async void OnCopyExampleClick(object? sender, RoutedEventArgs arguments)
    {
        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (workspace is not null && clipboard is not null)
        {
            DataTransfer transfer = new();
            transfer.Add(DataTransferItem.CreateText(workspace.ExampleQuery));
            await clipboard.SetDataAsync(transfer);
            await clipboard.FlushAsync();
        }
    }

    private IBrush? ResolveBrush(string key) => TryGetResource(key, ActualThemeVariant, out object? resource) ? resource as IBrush : null;
}
