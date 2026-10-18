using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Metadata;

namespace OpenKustoExplorer.Desktop;

/// <summary>
/// Keeps a centered dialog within its available viewport while preserving access to overflow content.
/// </summary>
public sealed class ResponsiveDialog : Border
{
    private readonly ScrollViewer viewport = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="ResponsiveDialog"/> class.
    /// </summary>
    public ResponsiveDialog()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(12);
        Child = viewport;
    }

    /// <summary>
    /// Gets or sets the dialog content inside the bounded scroll viewport.
    /// </summary>
    [Content]
    public Control? DialogContent
    {
        get => viewport.Content as Control;
        set => viewport.Content = value;
    }
}
