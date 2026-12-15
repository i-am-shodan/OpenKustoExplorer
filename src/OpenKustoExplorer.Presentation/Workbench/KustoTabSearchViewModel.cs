using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>
/// Searches open query documents and delegates navigation to the workbench.
/// </summary>
public sealed class KustoTabSearchViewModel : ObservableObject, IDisposable
{
    private readonly ObservableCollection<KustoDocumentViewModel> documents;
    private readonly Action<KustoDocumentViewModel, int> navigate;
    private readonly HashSet<KustoDocumentViewModel> observedDocuments = [];
    private bool isOpen;
    private string searchText = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoTabSearchViewModel"/> class.
    /// </summary>
    /// <param name="documents">The live collection of open query documents.</param>
    /// <param name="navigate">Selects a document and places its caret at the supplied match offset.</param>
    public KustoTabSearchViewModel(
        ObservableCollection<KustoDocumentViewModel> documents,
        Action<KustoDocumentViewModel, int> navigate)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(navigate);
        this.documents = documents;
        this.navigate = navigate;
        Results = new ObservableCollection<KustoTabSearchResultViewModel>();
        SelectResultCommand = new RelayCommand<KustoTabSearchResultViewModel>(SelectResult);
        CloseCommand = new RelayCommand(Close);
        documents.CollectionChanged += OnDocumentsChanged;
        ObserveDocuments();
    }

    /// <summary>
    /// Gets the matching titles and text locations in document order.
    /// </summary>
    public ObservableCollection<KustoTabSearchResultViewModel> Results { get; }

    /// <summary>
    /// Gets or sets the case-insensitive search text.
    /// </summary>
    public string SearchText
    {
        get
        {
            return searchText;
        }

        set
        {
            if (SetProperty(ref searchText, value))
            {
                UpdateResults();
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether a nonempty search is active.
    /// </summary>
    public bool IsOpen
    {
        get => isOpen;
        private set => SetProperty(ref isOpen, value);
    }

    /// <summary>
    /// Gets the current match count for display.
    /// </summary>
    public string Summary => Results.Count == 1 ? "1 match" : $"{Results.Count:N0} matches";

    /// <summary>
    /// Gets a value indicating whether the search has matches.
    /// </summary>
    public bool HasResults => Results.Count > 0;

    /// <summary>
    /// Gets the command that navigates to a match and closes search.
    /// </summary>
    public IRelayCommand<KustoTabSearchResultViewModel> SelectResultCommand { get; }

    /// <summary>
    /// Gets the command that clears and closes search.
    /// </summary>
    public IRelayCommand CloseCommand { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        documents.CollectionChanged -= OnDocumentsChanged;
        foreach (KustoDocumentViewModel document in observedDocuments)
        {
            document.PropertyChanged -= OnDocumentChanged;
        }

        observedDocuments.Clear();
    }

    private static KustoTabSearchResultViewModel CreateTextResult(KustoDocumentViewModel document, int matchStart)
    {
        int lineStart = document.Text.LastIndexOf('\n', matchStart);
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        int lineEnd = document.Text.IndexOf('\n', matchStart);
        lineEnd = lineEnd < 0 ? document.Text.Length : lineEnd;
        int lineNumber = 1 + document.Text.AsSpan(0, matchStart).Count('\n');
        return new KustoTabSearchResultViewModel(
            document,
            matchStart,
            $"Line {lineNumber:N0}",
            document.Text[lineStart..lineEnd].Trim());
    }

    private void ObserveDocuments()
    {
        foreach (KustoDocumentViewModel document in observedDocuments)
        {
            document.PropertyChanged -= OnDocumentChanged;
        }

        observedDocuments.Clear();
        observedDocuments.UnionWith(documents);
        foreach (KustoDocumentViewModel document in observedDocuments)
        {
            document.PropertyChanged += OnDocumentChanged;
        }
    }

    private void OnDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs eventArguments)
    {
        ObserveDocuments();
        UpdateResults();
    }

    private void OnDocumentChanged(object? sender, PropertyChangedEventArgs eventArguments)
    {
        if (SearchText.Length > 0
            && eventArguments.PropertyName is nameof(KustoDocumentViewModel.Text) or nameof(KustoDocumentViewModel.Title))
        {
            UpdateResults();
        }
    }

    private void UpdateResults()
    {
        Results.Clear();
        string query = SearchText.Trim();
        if (query.Length > 0)
        {
            foreach (KustoDocumentViewModel document in documents)
            {
                AddDocumentResults(document, query);
            }
        }

        IsOpen = query.Length > 0;
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasResults));
    }

    private void AddDocumentResults(KustoDocumentViewModel document, string query)
    {
        if (document.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            Results.Add(new KustoTabSearchResultViewModel(document, 0, "Tab title", document.Title));
        }

        int searchStart = 0;
        int matchStart;
        while ((matchStart = document.Text.IndexOf(query, searchStart, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            Results.Add(CreateTextResult(document, matchStart));
            searchStart = matchStart + query.Length;
        }
    }

    private void SelectResult(KustoTabSearchResultViewModel? result)
    {
        if (result is not null)
        {
            navigate(result.Document, result.MatchStart);
            Close();
        }
    }

    private void Close()
    {
        SearchText = string.Empty;
        IsOpen = false;
    }
}
