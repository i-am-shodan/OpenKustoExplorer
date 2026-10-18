namespace OpenKustoExplorer.Application.Execution;

/// <summary>
/// Selects the explicit ADX table mutation generated for a materialized result.
/// </summary>
public enum KustoIngestCommandMode
{
    /// <summary>Appends rows to the ADX destination table.</summary>
    Append,

    /// <summary>Replaces the ADX destination table contents.</summary>
    Replace,
}
