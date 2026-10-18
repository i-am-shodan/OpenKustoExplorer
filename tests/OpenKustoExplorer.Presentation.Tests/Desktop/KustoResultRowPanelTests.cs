using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using OpenKustoExplorer.Application.Execution;
using OpenKustoExplorer.Desktop.Controls;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Desktop;

/// <summary>
/// Verifies proportional result-row layout behavior.
/// </summary>
public sealed class KustoResultRowPanelTests
{
    /// <summary>
    /// Verifies cell navigation retains the column and stays inside displayed table bounds.
    /// </summary>
    /// <param name="row">The starting displayed row.</param>
    /// <param name="column">The starting column.</param>
    /// <param name="key">The navigation key.</param>
    /// <param name="entireTable">Whether navigation targets the whole table.</param>
    /// <param name="expectedRow">The expected displayed row.</param>
    /// <param name="expectedColumn">The expected column.</param>
    [Theory]
    [InlineData(1, 1, Key.Right, false, 1, 2)]
    [InlineData(1, 2, Key.Right, false, 1, 2)]
    [InlineData(1, 1, Key.Left, false, 1, 0)]
    [InlineData(1, 0, Key.Left, false, 1, 0)]
    [InlineData(1, 2, Key.Up, false, 0, 2)]
    [InlineData(0, 2, Key.Up, false, 0, 2)]
    [InlineData(1, 2, Key.Down, false, 2, 2)]
    [InlineData(2, 2, Key.Down, false, 2, 2)]
    [InlineData(1, 1, Key.Home, false, 1, 0)]
    [InlineData(1, 1, Key.End, false, 1, 2)]
    [InlineData(1, 1, Key.Home, true, 0, 0)]
    [InlineData(1, 1, Key.End, true, 2, 2)]
    public void NavigationStaysWithinCellBounds(
        int row,
        int column,
        Key key,
        bool entireTable,
        int expectedRow,
        int expectedColumn)
    {
        Assert.Equal(
            (expectedRow, expectedColumn),
            KustoResultGrid.GetNavigationTarget(row, column, 3, 3, key, entireTable));
    }

    /// <summary>
    /// Verifies empty tables and unrelated keys do not create an active cell.
    /// </summary>
    [Fact]
    public void EmptyOrUnsupportedNavigationHasNoTarget()
    {
        Assert.Null(KustoResultGrid.GetNavigationTarget(0, 0, 0, 3, Key.Right));
        Assert.Null(KustoResultGrid.GetNavigationTarget(0, 0, 3, 0, Key.Right));
        Assert.Null(KustoResultGrid.GetNavigationTarget(0, 0, 3, 3, Key.C));
    }

    /// <summary>
    /// Verifies result-cell automation exposes coordinates and a read-only full value.
    /// </summary>
    [Fact]
    public void CellAutomationExposesCoordinatesAndReadOnlyValue()
    {
        KustoResultRowViewModel row = new(
            new KustoResultRow(["Alice"]),
            4,
            [new KustoResultColumn("Name", "string")]);
        KustoResultCell cell = new() { DataContext = row.Cells[0] };
        AutomationPeer peer = Assert.IsAssignableFrom<AutomationPeer>(
            ControlAutomationPeer.CreatePeerForElement(cell));
        IValueProvider provider = Assert.IsAssignableFrom<IValueProvider>(peer);

        Assert.True(cell.Focusable);
        Assert.Equal(AutomationControlType.DataItem, peer.GetAutomationControlType());
        Assert.Contains("Row 5, Name: Alice", peer.GetName(), StringComparison.Ordinal);
        Assert.Contains("column 1 of 1", peer.GetName(), StringComparison.Ordinal);
        Assert.Equal("Alice", provider.Value);
        Assert.True(provider.IsReadOnly);
        Assert.Throws<InvalidOperationException>(() => provider.SetValue("Bob"));
    }

    /// <summary>
    /// Verifies routed arrow keys move the active cell rather than only the selected row.
    /// </summary>
    [Fact]
    public void RoutedNavigationRetainsActiveColumnAcrossRows()
    {
        KustoResultColumn[] columns =
        [
            new KustoResultColumn("Name", "string"),
            new KustoResultColumn("Value", "long"),
        ];
        KustoResultRowViewModel first = new(new KustoResultRow(["Alice", "42"]), 0, columns);
        KustoResultRowViewModel second = new(new KustoResultRow(["Bob", "43"]), 1, columns);
        KustoResultGrid grid = new() { ItemsSource = new[] { first, second }, SelectedIndex = 0 };
        KeyEventArgs moveRight = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right };
        KeyEventArgs moveDown = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down };

        grid.RaiseEvent(moveRight);
        Assert.Same(first.Cells[1], grid.CurrentCell);
        grid.RaiseEvent(moveDown);

        Assert.True(moveRight.Handled);
        Assert.True(moveDown.Handled);
        Assert.Equal(1, grid.SelectedIndex);
        Assert.Same(second.Cells[1], grid.CurrentCell);
    }

    /// <summary>
    /// Verifies the grid retains the framework's multiple-row selection automation pattern.
    /// </summary>
    [Fact]
    public void GridRetainsMultipleSelectionAutomation()
    {
        KustoResultGrid grid = new() { SelectionMode = SelectionMode.Multiple };
        AutomationPeer peer = Assert.IsAssignableFrom<AutomationPeer>(
            ControlAutomationPeer.CreatePeerForElement(grid));
        ISelectionProvider selection = Assert.IsAssignableFrom<ISelectionProvider>(peer);

        Assert.True(selection.CanSelectMultiple);
    }

    /// <summary>
    /// Verifies spare row width is distributed in proportion to content-fit column widths.
    /// </summary>
    [Fact]
    public void ArrangeDistributesSpareWidthProportionally()
    {
        KustoResultRowPanel panel = CreatePanel();

        panel.Measure(new Size(double.PositiveInfinity, 30));
        panel.Arrange(new Rect(0, 0, 600, 30));

        Assert.Equal(200, panel.Children[0].Bounds.Width, 3);
        Assert.Equal(400, panel.Children[1].Bounds.Width, 3);
    }

    /// <summary>
    /// Verifies content-fit column widths are retained when no spare row width is available.
    /// </summary>
    [Fact]
    public void ArrangeRetainsContentFitWidthsWithoutSpareSpace()
    {
        KustoResultRowPanel panel = CreatePanel();

        panel.Measure(new Size(double.PositiveInfinity, 30));
        panel.Arrange(new Rect(0, 0, 300, 30));

        Assert.Equal(100, panel.Children[0].Bounds.Width, 3);
        Assert.Equal(200, panel.Children[1].Bounds.Width, 3);
    }

    /// <summary>
    /// Verifies result cells expose their row and column relationship without an oversized value.
    /// </summary>
    [Fact]
    public void CellAutomationTextIncludesBoundedRowAndColumnContext()
    {
        string oversizedValue = new('x', 300);
        KustoResultRow row = new(["Alice", oversizedValue]);
        KustoResultColumn[] columns =
        [
            new KustoResultColumn("Name", "string"),
            new KustoResultColumn("Value", "string"),
        ];
        KustoResultRowViewModel viewModel = new(row, 4, columns);

        Assert.Equal("Row 5, Name: Alice", viewModel.Cells[0].AutomationText);
        Assert.StartsWith("Row 5, Value: ", viewModel.Cells[1].AutomationText, StringComparison.Ordinal);
        Assert.EndsWith("...", viewModel.Cells[1].AutomationText, StringComparison.Ordinal);
        Assert.True(viewModel.Cells[1].AutomationText.Length < oversizedValue.Length);
    }

    private static KustoResultRowPanel CreatePanel()
    {
        KustoResultColumn[] columns =
        [
            new KustoResultColumn("Name", "string"),
            new KustoResultColumn("Value", "long"),
        ];
        KustoResultRowViewModel row = new(
            new KustoResultRow(["Alice", "42"]),
            0,
            columns,
            [100, 200]);
        KustoResultRowPanel panel = new();

        foreach (KustoResultCellViewModel cell in row.Cells)
        {
            panel.Children.Add(new Border { DataContext = cell });
        }

        return panel;
    }
}
