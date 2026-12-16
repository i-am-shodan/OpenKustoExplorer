using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>Hosts the shared event timeline and its linked original result rows.</summary>
public sealed partial class KustoTimePivotView : UserControl
{
    /// <summary>Identifies the event-pivot state property.</summary>
    public static readonly StyledProperty<KustoTimePivotViewModel?> PivotProperty =
        AvaloniaProperty.Register<KustoTimePivotView, KustoTimePivotViewModel?>(nameof(Pivot));

    /// <summary>Initializes a new instance of the <see cref="KustoTimePivotView"/> class.</summary>
    public KustoTimePivotView()
    {
        AvaloniaXamlLoader.Load(this);
        SizeChanged += OnViewSizeChanged;
    }

    /// <summary>Gets or sets the event-pivot state.</summary>
    public KustoTimePivotViewModel? Pivot
    {
        get => GetValue(PivotProperty);
        set => SetValue(PivotProperty, value);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PivotProperty)
        {
            // Scope only the content: replacing this control's DataContext would re-evaluate and clear a bound Pivot.
            if (this.FindControl<Grid>("PivotRoot") is Grid root)
            {
                root.DataContext = Pivot;
            }

            Pivot?.SetViewportWidth(Math.Max(1, Bounds.Width - 150));
        }
    }

    private void OnViewSizeChanged(object? sender, SizeChangedEventArgs arguments) => Pivot?.SetViewportWidth(Math.Max(1, arguments.NewSize.Width - 150));

    private async void OnCopyValueClick(object? sender, RoutedEventArgs arguments) => await CopyAsync(false);

    private async void OnCopyRowsClick(object? sender, RoutedEventArgs arguments) => await CopyAsync(true);

    private async void OnResultsKeyDown(object? sender, KeyEventArgs arguments)
    {
        if (arguments.Key == Key.C && (arguments.KeyModifiers & KeyModifiers.Control) != KeyModifiers.None)
        {
            arguments.Handled = true;
            await CopyAsync(false);
        }
    }

    private async Task CopyAsync(bool copyRows)
    {
        KustoResultGrid? grid = this.FindControl<KustoResultGrid>("PivotResults");
        IClipboard? clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (grid is null || clipboard is null)
        {
            return;
        }

        string text = copyRows
            ? string.Join(Environment.NewLine, (grid.SelectedItems?.OfType<KustoResultRowViewModel>() ?? []).Select(row => string.Join('\t', row.Cells.Select(cell => cell.Text))))
            : grid.CurrentCell?.Text ?? string.Empty;
        DataTransfer transfer = new();
        transfer.Add(DataTransferItem.CreateText(text));
        await clipboard.SetDataAsync(transfer);
        await clipboard.FlushAsync();
    }
}
