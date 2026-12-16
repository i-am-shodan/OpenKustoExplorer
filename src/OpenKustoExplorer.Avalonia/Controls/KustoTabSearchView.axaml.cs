using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>
/// Hosts cross-tab search input, results, and local keyboard interaction.
/// </summary>
public sealed partial class KustoTabSearchView : UserControl
{
    private readonly TextBox searchBox;
    private readonly Border resultsPanel;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoTabSearchView"/> class.
    /// </summary>
    public KustoTabSearchView()
    {
        AvaloniaXamlLoader.Load(this);
        searchBox = this.FindControl<TextBox>("TabSearchBox")
            ?? throw new InvalidOperationException("Tab search input is missing.");
        resultsPanel = this.FindControl<Border>("TabSearchResultsPanel")
            ?? throw new InvalidOperationException("Tab search results panel is missing.");
    }

    /// <summary>
    /// Occurs when selection or Escape should return focus to the owning editor.
    /// </summary>
    public event EventHandler? SearchCompleted;

    /// <summary>
    /// Focuses the search input and selects its current query.
    /// </summary>
    public void FocusSearch()
    {
        searchBox.Focus();
        searchBox.SelectAll();
    }

    /// <summary>
    /// Fits the input and results to the owning workbench viewport.
    /// </summary>
    /// <param name="width">The available workbench width.</param>
    /// <param name="useCompactLayout">Whether the compact workbench header is active.</param>
    public void SetViewportWidth(double width, bool useCompactLayout)
    {
        Width = useCompactLayout ? 220 : 320;
        resultsPanel.MaxWidth = double.IsFinite(width) ? Math.Max(0, width - 24) : 420;
    }

    private void OnSearchSelectionChanged(object? sender, SelectionChangedEventArgs eventArguments)
    {
        if (sender is ListBox { SelectedItem: KustoTabSearchResultViewModel result }
            && DataContext is KustoTabSearchViewModel search)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(DataContext, search))
                {
                    search.SelectResultCommand.Execute(result);
                    SearchCompleted?.Invoke(this, EventArgs.Empty);
                }
            });
        }
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs eventArguments)
    {
        if (DataContext is KustoTabSearchViewModel search && eventArguments.Key == Key.Escape)
        {
            search.CloseCommand.Execute(null);
            SearchCompleted?.Invoke(this, EventArgs.Empty);
            eventArguments.Handled = true;
        }
        else if (DataContext is KustoTabSearchViewModel searchViewModel
            && eventArguments.Key == Key.Enter
            && searchViewModel.Results.FirstOrDefault() is { } firstResult)
        {
            searchViewModel.SelectResultCommand.Execute(firstResult);
            SearchCompleted?.Invoke(this, EventArgs.Empty);
            eventArguments.Handled = true;
        }
    }
}
