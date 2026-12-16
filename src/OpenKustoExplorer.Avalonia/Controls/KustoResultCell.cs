using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>
/// Exposes a focusable, read-only result value to keyboard and automation clients.
/// </summary>
public sealed class KustoResultCell : Border
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoResultCell"/> class.
    /// </summary>
    public KustoResultCell()
    {
        Focusable = true;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Control);
        AddHandler(PointerPressedEvent, OnCellPointerPressed, RoutingStrategies.Tunnel);
    }

    /// <inheritdoc />
    protected override AutomationPeer OnCreateAutomationPeer()
    {
        return new ResultCellAutomationPeer(this);
    }

    private void OnCellPointerPressed(object? sender, PointerPressedEventArgs eventArguments)
    {
        Focus(NavigationMethod.Pointer);
    }

    private sealed class ResultCellAutomationPeer(KustoResultCell cell)
        : ControlAutomationPeer(cell), IValueProvider
    {
        bool IValueProvider.IsReadOnly => true;

        string? IValueProvider.Value => (cell.DataContext as KustoResultCellViewModel)?.Text;

        void IValueProvider.SetValue(string? value)
        {
            throw new InvalidOperationException("Query result values are read-only.");
        }

        protected override AutomationControlType GetAutomationControlTypeCore()
        {
            return AutomationControlType.DataItem;
        }

        protected override string GetNameCore()
        {
            return cell.DataContext is KustoResultCellViewModel value
                ? $"{value.AutomationText}, column {value.ColumnIndex + 1} of {value.Row.Cells.Count}"
                : base.GetNameCore() ?? string.Empty;
        }
    }
}
