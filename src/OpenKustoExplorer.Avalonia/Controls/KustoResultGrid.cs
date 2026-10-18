using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>
/// Adds cell-level keyboard navigation to the virtualized result-row list.
/// </summary>
public sealed class KustoResultGrid : ListBox
{
    private KustoResultCellViewModel? currentCell;
    private int currentColumnIndex;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoResultGrid"/> class.
    /// </summary>
    public KustoResultGrid()
    {
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
        GotFocus += OnGridGotFocus;
        AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Gets the active result cell for keyboard inspection and context actions.
    /// </summary>
    public KustoResultCellViewModel? CurrentCell
    {
        get
        {
            if (currentCell is { } activeCell && Items.Contains(activeCell.Row))
            {
                return activeCell;
            }

            return SelectedItem is KustoResultRowViewModel row && row.Cells.Count > 0
                ? row.Cells[Math.Clamp(currentColumnIndex, 0, row.Cells.Count - 1)]
                : null;
        }
    }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(ListBox);

    /// <summary>
    /// Calculates a bounded cell destination for a grid-navigation key.
    /// </summary>
    /// <param name="rowIndex">The current displayed row index.</param>
    /// <param name="columnIndex">The current column index.</param>
    /// <param name="rowCount">The number of displayed rows.</param>
    /// <param name="columnCount">The number of columns.</param>
    /// <param name="key">The navigation key.</param>
    /// <param name="entireTable">Whether Home or End targets the entire table.</param>
    /// <returns>The destination, or <see langword="null"/> for an empty grid or unsupported key.</returns>
    internal static (int Row, int Column)? GetNavigationTarget(
        int rowIndex,
        int columnIndex,
        int rowCount,
        int columnCount,
        Key key,
        bool entireTable = false)
    {
        if (rowCount <= 0 || columnCount <= 0)
        {
            return null;
        }

        int boundedRow = Math.Clamp(rowIndex, 0, rowCount - 1);
        int boundedColumn = Math.Clamp(columnIndex, 0, columnCount - 1);
        return key switch
        {
            Key.Left => (boundedRow, Math.Max(0, boundedColumn - 1)),
            Key.Right => (boundedRow, Math.Min(columnCount - 1, boundedColumn + 1)),
            Key.Up => (Math.Max(0, boundedRow - 1), boundedColumn),
            Key.Down => (Math.Min(rowCount - 1, boundedRow + 1), boundedColumn),
            Key.Home => (entireTable ? 0 : boundedRow, 0),
            Key.End => (entireTable ? rowCount - 1 : boundedRow, columnCount - 1),
            _ => null,
        };
    }

    private void OnGridGotFocus(object? sender, FocusChangedEventArgs eventArguments)
    {
        if (eventArguments.Source is KustoResultCell { DataContext: KustoResultCellViewModel cell })
        {
            currentCell = cell;
            currentColumnIndex = cell.ColumnIndex;
            if (SelectedItems?.Contains(cell.Row) != true)
            {
                SelectedItem = cell.Row;
            }
        }
        else if (eventArguments.Source is ListBoxItem { DataContext: KustoResultRowViewModel row }
            && row.Cells.Count > 0)
        {
            currentCell = row.Cells[Math.Clamp(currentColumnIndex, 0, row.Cells.Count - 1)];
            if (eventArguments.NavigationMethod == NavigationMethod.Tab)
            {
                FocusCell(Items.IndexOf(row), currentColumnIndex);
            }
        }
        else if (eventArguments.NavigationMethod == NavigationMethod.Tab
            && ReferenceEquals(eventArguments.Source, this))
        {
            FocusCell(Math.Max(0, SelectedIndex), currentColumnIndex);
        }
    }

    private void OnGridKeyDown(object? sender, KeyEventArgs eventArguments)
    {
        bool entireTable = eventArguments.KeyModifiers == KeyModifiers.Control
            && eventArguments.Key is Key.Home or Key.End;
        if ((eventArguments.KeyModifiers == KeyModifiers.None || entireTable)
            && Items.Count > 0
            && Items[0] is KustoResultRowViewModel firstRow
            && GetNavigationTarget(
                CurrentCell is { } activeCell ? Items.IndexOf(activeCell.Row) : SelectedIndex,
                currentColumnIndex,
                Items.Count,
                firstRow.Cells.Count,
                eventArguments.Key,
                entireTable) is { } target)
        {
            FocusCell(target.Row, target.Column);
            eventArguments.Handled = true;
        }
    }

    private void FocusCell(int rowIndex, int columnIndex)
    {
        if (rowIndex < 0 || rowIndex >= Items.Count
            || Items[rowIndex] is not KustoResultRowViewModel row
            || row.Cells.Count == 0)
        {
            return;
        }

        currentColumnIndex = Math.Clamp(columnIndex, 0, row.Cells.Count - 1);
        SelectedIndex = rowIndex;
        ScrollIntoView(rowIndex);
        KustoResultCellViewModel target = row.Cells[currentColumnIndex];
        currentCell = target;
        if (!FocusRealizedCell(rowIndex, target))
        {
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (ReferenceEquals(CurrentCell, target))
                    {
                        FocusRealizedCell(rowIndex, target);
                    }
                },
                DispatcherPriority.Loaded);
        }
    }

    private bool FocusRealizedCell(int rowIndex, KustoResultCellViewModel target)
    {
        KustoResultCell? cell = ContainerFromIndex(rowIndex)?.GetVisualDescendants()
            .OfType<KustoResultCell>()
            .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, target));
        if (cell is null)
        {
            return false;
        }

        cell.BringIntoView();
        return cell.Focus(NavigationMethod.Directional);
    }
}
