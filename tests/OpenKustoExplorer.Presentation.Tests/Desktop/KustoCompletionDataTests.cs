using Avalonia.Controls.Templates;
using Avalonia.Input;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Desktop.Editor;

namespace OpenKustoExplorer.Presentation.Tests.Desktop;

/// <summary>
/// Verifies Kusto completion insertion behavior in AvaloniaEdit.
/// </summary>
public sealed class KustoCompletionDataTests
{
    /// <summary>
    /// Verifies opening completion for a two-character prefix immediately selects the top filtered item.
    /// </summary>
    [Fact]
    public void InitialCompletionSelectsFirstFilteredItem()
    {
        CompletionList completionList = new()
        {
            Template = new FuncControlTemplate<CompletionList>((_, nameScope) =>
            {
                CompletionListBox listBox = new();
                nameScope.Register("PART_ListBox", listBox);
                return listBox;
            }),
        };
        completionList.ApplyTemplate();
        KustoCompletionData first = new(new KustoCompletion(
            "Table",
            "StormEvents",
            "StormEvents",
            string.Empty));
        completionList.CompletionData.Add(first);
        completionList.CompletionData.Add(new KustoCompletionData(new KustoCompletion(
            "Column",
            "State",
            "State",
            string.Empty)));

        KustoEditorController.SelectInitialCompletion(
            completionList,
            new TextDocument("St"),
            caretOffset: 2,
            editStart: 0);

        Assert.Same(first, completionList.SelectedItem);
        Assert.Equal(0, completionList.ListBox.SelectedIndex);

        int insertionRequestCount = 0;
        completionList.InsertionRequested += (_, _) => insertionRequestCount++;
        KeyEventArgs enter = new()
        {
            Key = Key.Enter,
            RoutedEvent = InputElement.KeyDownEvent,
        };
        completionList.HandleKey(enter);

        Assert.True(enter.Handled);
        Assert.Equal(1, insertionRequestCount);
    }

    /// <summary>
    /// Verifies SDK match text remains the filter key when display content is richer.
    /// </summary>
    [Fact]
    public void TextUsesCompletionMatchText()
    {
        KustoCompletionData completionData = new(
            new KustoCompletion(
                "DatabaseFunction",
                "RecentStorms(lookback)",
                "RecentStorms(",
                ")",
                matchText: "RecentStorms"));

        Assert.Equal("RecentStorms", completionData.Text);
    }

    /// <summary>
    /// Verifies paired completion text places the caret before the trailing text.
    /// </summary>
    [Fact]
    public void ApplyToDocumentPlacesCaretBetweenBeforeAndAfterText()
    {
        const string QueryPrefix = "let value = print";
        TextDocument document = new(QueryPrefix);
        AnchorSegment completionSegment = new(document, QueryPrefix.Length, 0);
        KustoCompletionData completionData = new(
            new KustoCompletion("Punctuation", "()", "(", ")"));

        int caretOffset = completionData.ApplyToDocument(document, completionSegment);

        Assert.Equal(QueryPrefix + "()", document.Text);
        Assert.Equal(QueryPrefix.Length + 1, caretOffset);
    }
}
