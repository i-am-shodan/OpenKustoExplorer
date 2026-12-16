using Avalonia.Controls;

namespace OpenKustoExplorer.Browser;

/// <summary>
/// Ensures a frame is drawn after every canvas resize so WebKit presents the resized workbench.
/// </summary>
/// <remarks>
/// Avalonia resizes the WebGL canvas at the start of the frame that renders the new size. WebKit does not
/// present a frame drawn in the same task as that resize, so an otherwise idle workbench stays blank until
/// unrelated input causes another frame. A brief imperceptible opacity change two animation frames later supplies it.
/// </remarks>
internal static class BrowserCanvasPresentation
{
    private const double PresentationNudgeOpacity = 0.9999;

    /// <summary>Redraws <paramref name="view"/> after each size change.</summary>
    /// <param name="view">The single-view browser root.</param>
    internal static void Attach(Control view)
    {
        ArgumentNullException.ThrowIfNull(view);
        bool nudging = false;
        view.SizeChanged += (_, _) =>
        {
            if (nudging || TopLevel.GetTopLevel(view) is not TopLevel topLevel)
            {
                return;
            }

            nudging = true;
            topLevel.RequestAnimationFrame(_ => topLevel.RequestAnimationFrame(_ =>
            {
                double opacity = view.Opacity;
                view.Opacity = PresentationNudgeOpacity;
                topLevel.RequestAnimationFrame(_ =>
                {
                    view.Opacity = opacity;
                    nudging = false;
                });
            }));
        };
    }
}
