namespace OpenKustoExplorer.Local;

/// <summary>
/// Represents a KQL parse, binding, or evaluation failure reported by the local engine.
/// </summary>
public sealed class KustoLocalQueryException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="KustoLocalQueryException"/> class.
    /// </summary>
    /// <param name="message">The local engine error.</param>
    public KustoLocalQueryException(string message)
        : base(message)
    {
    }
}
