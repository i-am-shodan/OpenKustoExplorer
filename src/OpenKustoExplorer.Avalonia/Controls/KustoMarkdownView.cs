using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>Renders bounded untrusted Markdown as native text, never HTML or automatic remote media.</summary>
public sealed class KustoMarkdownView : ContentControl
{
    /// <summary>Identifies the Markdown source text.</summary>
    public static readonly StyledProperty<string> TextProperty = AvaloniaProperty.Register<KustoMarkdownView, string>(nameof(Text), string.Empty);

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().DisableHtml().UsePipeTables().Build();
    private static readonly FontFamily CodeFont = new("Cascadia Code, JetBrains Mono, Noto Sans Mono, monospace");
    private bool renderQueued;

    /// <summary>Gets or sets Markdown source, including a response still being streamed.</summary>
    public string Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty && !renderQueued)
        {
            renderQueued = true;
            Dispatcher.UIThread.Post(Render, DispatcherPriority.Background);
        }
    }

    private static StackPanel RenderBlocks(ContainerBlock blocks, int depth = 0)
    {
        StackPanel panel = new() { Spacing = 7 };
        if (depth > 20)
        {
            return panel;
        }

        foreach (Block block in blocks.Take(256))
        {
            panel.Children.Add(RenderBlock(block, depth + 1));
        }

        return panel;
    }

    private static Control RenderBlock(Block block, int depth) => block switch
    {
        HeadingBlock heading => RenderHeading(heading),
        CodeBlock code => RenderCode(code),
        ListBlock list => RenderList(list, depth),
        QuoteBlock quote => new Border { Classes = { "agentMarkdownQuote" }, Child = RenderBlocks(quote, depth) },
        Table table => RenderTable(table, depth),
        ThematicBreakBlock => new Border { Classes = { "agentMarkdownDivider" }, Height = 1 },
        LeafBlock leaf => RenderText(leaf.Inline),
        ContainerBlock container => RenderBlocks(container, depth),
        _ => new TextBlock(),
    };

    private static SelectableTextBlock RenderHeading(HeadingBlock heading)
    {
        SelectableTextBlock text = RenderText(heading.Inline);
        text.FontWeight = FontWeight.SemiBold;
        text.FontSize = heading.Level <= 2 ? 17 : 14;
        text.Margin = new Thickness(0, 4, 0, 0);
        return text;
    }

    private static Border RenderCode(CodeBlock code)
    {
        StackPanel content = new() { Spacing = 5 };
        if (code is FencedCodeBlock fenced && !string.IsNullOrWhiteSpace(fenced.Info))
        {
            content.Children.Add(new TextBlock { Text = fenced.Info, FontSize = 11, Opacity = 0.7 });
        }

        content.Children.Add(new SelectableTextBlock { Text = code.Lines.ToString(), FontFamily = CodeFont, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        return new Border { Classes = { "agentMarkdownCode" }, Child = content };
    }

    private static StackPanel RenderList(ListBlock list, int depth)
    {
        StackPanel panel = new() { Spacing = 5 };
        int number = int.TryParse(list.OrderedStart, NumberStyles.None, CultureInfo.InvariantCulture, out int start) ? start : 1;
        foreach (ListItemBlock item in list.OfType<ListItemBlock>().Take(128))
        {
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 7 };
            row.Children.Add(new TextBlock { Text = list.IsOrdered ? (number++).ToString(CultureInfo.InvariantCulture) + "." : "-", MinWidth = 12 });
            Control body = RenderBlocks(item, depth);
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            panel.Children.Add(row);
        }

        return panel;
    }

    private static Grid RenderTable(Table table, int depth)
    {
        Grid grid = new() { ColumnSpacing = 8, RowSpacing = 5 };
        int columnCount = Math.Min(12, table.OfType<TableRow>().Select(row => row.Count).DefaultIfEmpty(0).Max());
        for (int column = 0; column < columnCount; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        }

        foreach (TableRow row in table.OfType<TableRow>().Take(64))
        {
            int rowIndex = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int column = 0; column < Math.Min(row.Count, columnCount); column++)
            {
                Control cell = RenderBlocks((TableCell)row[column], depth);
                if (row.IsHeader)
                {
                    cell.SetValue(TextBlock.FontWeightProperty, FontWeight.SemiBold);
                }

                Grid.SetRow(cell, rowIndex);
                Grid.SetColumn(cell, column);
                grid.Children.Add(cell);
            }
        }

        return grid;
    }

    private static SelectableTextBlock RenderText(ContainerInline? source)
    {
        SelectableTextBlock text = new() { TextWrapping = TextWrapping.Wrap };
        if (source is not null)
        {
            RenderInlines(source, text.Inlines!, 0);
        }

        return text;
    }

    private static void RenderInlines(ContainerInline source, InlineCollection target, int depth)
    {
        if (depth > 20)
        {
            return;
        }

        foreach (Markdig.Syntax.Inlines.Inline item in source)
        {
            switch (item)
            {
                case LiteralInline literal:
                    target.Add(new Run(literal.Content.ToString()));
                    break;
                case CodeInline code:
                    target.Add(new Run(code.Content) { FontFamily = CodeFont });
                    break;
                case LineBreakInline line:
                    target.Add(new Run(line.IsHard ? "\n" : " "));
                    break;
                case EmphasisInline emphasis:
                    Span span = new() { FontWeight = emphasis.DelimiterCount >= 2 ? FontWeight.Bold : FontWeight.Normal, FontStyle = emphasis.DelimiterCount == 1 ? FontStyle.Italic : FontStyle.Normal };
                    RenderInlines(emphasis, span.Inlines, depth + 1);
                    target.Add(span);
                    break;
                case LinkInline link:
                    target.Add(RenderLink(link, depth));
                    break;
                case ContainerInline container:
                    RenderInlines(container, target, depth + 1);
                    break;
            }
        }
    }

    private static Avalonia.Controls.Documents.Inline RenderLink(LinkInline link, int depth)
    {
        if (!link.IsImage && Uri.TryCreate(link.Url, UriKind.Absolute, out Uri? uri) && uri.Scheme is "https" or "http" && string.IsNullOrEmpty(uri.UserInfo))
        {
            HyperlinkButton button = new() { Content = RenderText(link), NavigateUri = uri, Padding = new Thickness(0), MinHeight = 0, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(button, uri.AbsoluteUri);
            return new InlineUIContainer(button);
        }

        Span text = new();
        RenderInlines(link, text.Inlines, depth + 1);
        return text;
    }

    private void Render()
    {
        renderQueued = false;
        string source = Text ?? string.Empty;
        Content = RenderBlocks(Markdown.Parse(source[..Math.Min(source.Length, 65_536)], Pipeline));
    }
}
