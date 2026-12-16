namespace OpenKustoExplorer.Local;

/// <summary>
/// Represents a malformed or unreadable local data source.
/// </summary>
public sealed class KustoLocalImportException : IOException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocalImportException"/> class.
    /// </summary>
    /// <param name="message">The importer error.</param>
    public KustoLocalImportException(string message)
        : base(message)
    {
    }
}
