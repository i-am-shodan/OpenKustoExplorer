using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>Displays a shared, embedded bitmap captured from OKE's actual chart renderer.</summary>
public sealed class KustoVisualizationPreview : Image
{
    /// <summary>Identifies the chart kind whose preview is displayed.</summary>
    public static readonly StyledProperty<KustoVisualizationKind> KindProperty =
        AvaloniaProperty.Register<KustoVisualizationPreview, KustoVisualizationKind>(nameof(Kind), KustoVisualizationKind.TimeChart);

    private static readonly Dictionary<KustoVisualizationKind, Bitmap> Previews = [];

    /// <summary>Initializes a new instance of the <see cref="KustoVisualizationPreview"/> class.</summary>
    public KustoVisualizationPreview()
    {
        Stretch = Stretch.Uniform;
        Loaded += (_, _) => UpdateImage();
    }

    /// <summary>Gets or sets the chart whose embedded preview is displayed.</summary>
    public KustoVisualizationKind Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == KindProperty)
        {
            UpdateImage();
        }
    }

    private void UpdateImage()
    {
        if (!Previews.TryGetValue(Kind, out Bitmap? bitmap))
        {
            Uri uri = new($"avares://OpenKustoExplorer.Avalonia/Assets/Visualizations/{Kind.ToString().ToLowerInvariant()}.png");
            if (!AssetLoader.Exists(uri))
            {
                Source = null;
                return;
            }

            using Stream stream = AssetLoader.Open(uri);
            bitmap = new Bitmap(stream);
            Previews.Add(Kind, bitmap);
        }

        Source = bitmap;
    }
}
