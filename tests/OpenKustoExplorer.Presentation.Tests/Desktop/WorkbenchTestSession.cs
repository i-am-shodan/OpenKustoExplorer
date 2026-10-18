using Avalonia.Headless;

namespace OpenKustoExplorer.Presentation.Tests.Desktop;

/// <summary>
/// Owns one UI dispatcher for the rendered-workbench test collection.
/// </summary>
public sealed class WorkbenchTestSession : IDisposable
{
    /// <summary>
    /// Gets the shared headless dispatcher session.
    /// </summary>
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(WorkbenchTestApplication));

    /// <inheritdoc />
    public void Dispose() => Session.Dispose();
}
