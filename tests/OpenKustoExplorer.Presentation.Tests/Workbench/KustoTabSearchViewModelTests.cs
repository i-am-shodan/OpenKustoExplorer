using System.Collections.ObjectModel;
using OpenKustoExplorer.Application.Documents;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Workbench;

/// <summary>
/// Verifies tab search without constructing the main workbench or its services.
/// </summary>
public sealed class KustoTabSearchViewModelTests
{
    /// <summary>
    /// Verifies matching, line previews, navigation, and clearing preserve existing search behavior.
    /// </summary>
    [Fact]
    public void SearchFindsTitlesAndTextAndNavigatesToTheExactMatch()
    {
        KustoDocumentViewModel first = CreateDocument("Storm dashboard", "StormEvents | take 5");
        KustoDocumentViewModel second = CreateDocument("Scratch", "print 1\n  let target = 'storm';  \nprint target");
        List<(Guid DocumentId, int Position)> navigations = [];
        using KustoTabSearchViewModel search = new(
            [first, second],
            (document, position) => navigations.Add((document.Id, position)));

        search.SearchText = " STORM ";

        Assert.True(search.IsOpen);
        Assert.True(search.HasResults);
        Assert.Equal("3 matches", search.Summary);
        Assert.Equal("Tab title", search.Results[0].LocationText);
        KustoTabSearchResultViewModel match = search.Results[2];
        Assert.Equal("Line 2", match.LocationText);
        Assert.Equal("let target = 'storm';", match.PreviewText);
        search.SelectResultCommand.Execute(match);

        Assert.Equal((second.Id, second.Text.IndexOf("storm", StringComparison.Ordinal)), Assert.Single(navigations));
        Assert.Empty(search.SearchText);
        Assert.Empty(search.Results);
        Assert.False(search.IsOpen);
        Assert.False(search.HasResults);
    }

    /// <summary>
    /// Verifies whitespace-only queries close the results surface.
    /// </summary>
    /// <param name="query">The empty query variant.</param>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptySearchClosesResults(string query)
    {
        using KustoTabSearchViewModel search = new([CreateDocument("Scratch", "needle")], (_, _) => { });
        search.SearchText = "needle";
        Assert.Equal("1 match", search.Summary);

        search.SearchText = query;

        Assert.False(search.IsOpen);
        Assert.False(search.HasResults);
        Assert.Empty(search.Results);
        Assert.Equal("0 matches", search.Summary);
    }

    /// <summary>
    /// Verifies collection replacement/reset and document edits keep results current without stale subscriptions.
    /// </summary>
    [Fact]
    public void ResultsFollowDocumentEditsReplacementAndReset()
    {
        KustoDocumentViewModel original = CreateDocument("Scratch", "print 1");
        ObservableCollection<KustoDocumentViewModel> documents = [original];
        using KustoTabSearchViewModel search = new(documents, (_, _) => { });
        search.SearchText = "needle";
        original.Text = "Needle";
        Assert.Single(search.Results);
        original.Title = "Needle notes";
        Assert.Equal(2, search.Results.Count);

        KustoDocumentViewModel replacement = CreateDocument("New tab", "needle");
        documents[0] = replacement;
        Assert.Equal("New tab", Assert.Single(search.Results).DocumentTitle);
        List<string?> notifications = [];
        search.PropertyChanged += (_, eventArguments) => notifications.Add(eventArguments.PropertyName);
        original.Text = "needle needle";
        Assert.Empty(notifications);

        documents.Clear();
        Assert.Empty(search.Results);
        notifications.Clear();
        replacement.Title = "Needle removed";
        Assert.Empty(notifications);
        documents.Add(CreateDocument("Added", "needle"));
        Assert.Equal("Added", Assert.Single(search.Results).DocumentTitle);
    }

    /// <summary>
    /// Verifies moving tabs preserves the visible result order.
    /// </summary>
    [Fact]
    public void ResultsFollowTabOrder()
    {
        ObservableCollection<KustoDocumentViewModel> documents =
            [CreateDocument("First", "needle"), CreateDocument("Second", "needle")];
        using KustoTabSearchViewModel search = new(documents, (_, _) => { });
        search.SearchText = "needle";

        documents.Move(1, 0);

        Assert.Equal(["Second", "First"], search.Results.Select(result => result.DocumentTitle));
    }

    /// <summary>
    /// Verifies repeated substring matches retain the existing nonoverlapping offsets.
    /// </summary>
    [Fact]
    public void TextMatchesDoNotOverlap()
    {
        using KustoTabSearchViewModel search = new([CreateDocument("Scratch", "aaaa")], (_, _) => { });

        search.SearchText = "aa";

        Assert.Equal([0, 2], search.Results.Select(result => result.MatchStart));
    }

    /// <summary>
    /// Verifies closing and selecting no result never invoke navigation.
    /// </summary>
    [Fact]
    public void CloseAndNullSelectionDoNotNavigate()
    {
        using KustoTabSearchViewModel search = new([], (_, _) => Assert.Fail("Unexpected navigation."));
        search.SearchText = "missing";

        search.SelectResultCommand.Execute(null);
        Assert.True(search.IsOpen);
        search.CloseCommand.Execute(null);

        Assert.False(search.IsOpen);
        Assert.Empty(search.SearchText);
    }

    /// <summary>
    /// Verifies disposal releases collection and document subscriptions.
    /// </summary>
    [Fact]
    public void DisposeStopsObservingDocuments()
    {
        KustoDocumentViewModel document = CreateDocument("Scratch", "needle");
        ObservableCollection<KustoDocumentViewModel> documents = [document];
        KustoTabSearchViewModel search = new(documents, (_, _) => { });
        search.SearchText = "needle";
        search.Dispose();
        List<string?> notifications = [];
        search.PropertyChanged += (_, eventArguments) => notifications.Add(eventArguments.PropertyName);

        document.Text = "changed";
        documents.Clear();
        search.Dispose();

        Assert.Empty(notifications);
    }

    private static KustoDocumentViewModel CreateDocument(string title, string text)
    {
        return new KustoDocumentViewModel(
            new KustoDocument(Guid.NewGuid(), title, text, 0, null, null),
            _ => { },
            _ => { },
            _ => { },
            _ => { });
    }
}
