using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Desktop.Controls;

/// <summary>Draws bounded time bins for one realized event group.</summary>
public sealed class KustoTimePivotTimeline : Control
{
    /// <summary>Identifies the event group property.</summary>
    public static readonly StyledProperty<KustoTimePivotRowViewModel?> RowProperty =
        AvaloniaProperty.Register<KustoTimePivotTimeline, KustoTimePivotRowViewModel?>(nameof(Row));

    /// <summary>Identifies the event-pivot state property.</summary>
    public static readonly StyledProperty<KustoTimePivotViewModel?> PivotProperty =
        AvaloniaProperty.Register<KustoTimePivotTimeline, KustoTimePivotViewModel?>(nameof(Pivot));

    /// <summary>Identifies the timeline redraw revision.</summary>
    public static readonly StyledProperty<int> RevisionProperty =
        AvaloniaProperty.Register<KustoTimePivotTimeline, int>(nameof(Revision));

    private int[] cachedCounts = [];
    private int cachedRevision = -1;
    private int inspectedBin;

    static KustoTimePivotTimeline() => AffectsRender<KustoTimePivotTimeline>(RowProperty, PivotProperty, RevisionProperty);

    /// <summary>Initializes a new instance of the <see cref="KustoTimePivotTimeline"/> class.</summary>
    public KustoTimePivotTimeline()
    {
        Focusable = true;
        MinHeight = 30;
        PointerPressed += OnTimelinePointerPressed;
        PointerMoved += OnTimelinePointerMoved;
        KeyDown += OnTimelineKeyDown;
    }

    /// <summary>Gets or sets the realized event group.</summary>
    public KustoTimePivotRowViewModel? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    /// <summary>Gets or sets the owning event-pivot state.</summary>
    public KustoTimePivotViewModel? Pivot
    {
        get => GetValue(PivotProperty);
        set => SetValue(PivotProperty, value);
    }

    /// <summary>Gets or sets the redraw revision.</summary>
    public int Revision
    {
        get => GetValue(RevisionProperty);
        set => SetValue(RevisionProperty, value);
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Pivot is not { } pivot || Row is not { } row || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        int[] counts = GetCounts(pivot, row);
        int maximum = Math.Max(1, counts.Max());
        double slot = Bounds.Width / counts.Length;
        IBrush background = ResolveBrush("SubtleSurfaceBrush", "#F2F4F6");
        IBrush accent = ResolveBrush("AccentBrush", "#3675C8");
        Pen divider = new(ResolveBrush("DecorativeDividerBrush", "#CED3D8"), 1);
        Pen selection = new(accent, 2);
        context.FillRectangle(background, new Rect(Bounds.Size));
        for (int bin = 0; bin < counts.Length; bin++)
        {
            double left = bin * slot;
            context.DrawLine(divider, new Point(left, 0), new Point(left, Bounds.Height));
            if (counts[bin] > 0)
            {
                double height = 5 + ((Bounds.Height - 10) * Math.Log(1 + counts[bin]) / Math.Log(1 + maximum));
                context.FillRectangle(accent, new Rect(left + 2, Bounds.Height - height - 2, Math.Max(1, slot - 4), height));
            }

            if (pivot.IsBinSelected(row, bin) || (IsFocused && bin == inspectedBin))
            {
                context.DrawRectangle(null, selection, new Rect(left + 1, 1, Math.Max(1, slot - 2), Bounds.Height - 2));
            }
        }
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RowProperty || change.Property == PivotProperty || change.Property == RevisionProperty)
        {
            cachedRevision = -1;
            AutomationProperties.SetName(this, Row?.AutomationText ?? "Event timeline");
        }
    }

    private void OnTimelinePointerPressed(object? sender, PointerPressedEventArgs arguments)
    {
        if (Pivot is { } pivot && Row is { } row && Bounds.Width > 0
            && arguments.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            Focus();
            inspectedBin = Math.Clamp((int)(arguments.GetPosition(this).X / Bounds.Width * pivot.BinCount), 0, pivot.BinCount - 1);
            pivot.SelectBin(row, inspectedBin, pivot.IsAdditiveSelection || (arguments.KeyModifiers & KeyModifiers.Control) != KeyModifiers.None);
            DescribeBin(pivot, row, inspectedBin);
            InvalidateVisual();
            arguments.Handled = true;
        }
    }

    private void OnTimelinePointerMoved(object? sender, PointerEventArgs arguments)
    {
        if (Pivot is { } pivot && Row is { } row && Bounds.Width > 0)
        {
            int bin = Math.Clamp((int)(arguments.GetPosition(this).X / Bounds.Width * pivot.BinCount), 0, pivot.BinCount - 1);
            DescribeBin(pivot, row, bin);
        }
    }

    private void OnTimelineKeyDown(object? sender, KeyEventArgs arguments)
    {
        if (Pivot is not { } pivot || Row is not { } row)
        {
            return;
        }

        switch (arguments.Key)
        {
            case Key.Left:
                inspectedBin = Math.Max(0, inspectedBin - 1);
                break;
            case Key.Right:
                inspectedBin = Math.Min(pivot.BinCount - 1, inspectedBin + 1);
                break;
            case Key.Home:
                inspectedBin = 0;
                break;
            case Key.End:
                inspectedBin = pivot.BinCount - 1;
                break;
            case Key.Enter:
            case Key.Space:
                pivot.SelectBin(row, Math.Min(inspectedBin, pivot.BinCount - 1), pivot.IsAdditiveSelection || (arguments.KeyModifiers & KeyModifiers.Control) != KeyModifiers.None);
                break;
            default:
                return;
        }

        DescribeBin(pivot, row, inspectedBin);
        InvalidateVisual();
        arguments.Handled = true;
    }

    private int[] GetCounts(KustoTimePivotViewModel pivot, KustoTimePivotRowViewModel row)
    {
        if (cachedRevision != Revision)
        {
            cachedCounts = pivot.GetBinCounts(row);
            cachedRevision = Revision;
        }

        return cachedCounts;
    }

    private void DescribeBin(KustoTimePivotViewModel pivot, KustoTimePivotRowViewModel row, int bin)
    {
        int bounded = Math.Clamp(bin, 0, pivot.BinCount - 1);
        double timestamp = pivot.WindowMinimum + ((pivot.WindowMaximum - pivot.WindowMinimum) * bounded / pivot.BinCount);
        string time = DateTimeOffset.FromUnixTimeMilliseconds((long)timestamp).ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
        string text = $"{row.Label}: {GetCounts(pivot, row)[bounded]:N0} events from {time}";
        ToolTip.SetTip(this, text);
        AutomationProperties.SetName(this, text);
    }

    private IBrush ResolveBrush(string key, string fallback) => TryGetResource(key, ActualThemeVariant, out object? resource) && resource is IBrush brush
        ? brush
        : new SolidColorBrush(Color.Parse(fallback));
}
