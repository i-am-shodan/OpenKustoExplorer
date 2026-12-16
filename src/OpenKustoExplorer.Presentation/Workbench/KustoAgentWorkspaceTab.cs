using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Execution;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>
/// Pins one approved tab's editor and retained primary execution independently of future UI changes.
/// </summary>
/// <param name="Id">The stable tab identifier.</param>
/// <param name="Title">The captured analyst-facing title.</param>
/// <param name="Text">The captured editor text, not the executed query.</param>
/// <param name="Target">The captured editor target.</param>
/// <param name="ExecutionId">The last completed execution identifier, or empty when unavailable.</param>
/// <param name="ExecutedTarget">The last completed query's actual target.</param>
/// <param name="ExecutedQuery">The last completed query's exact text.</param>
/// <param name="Table">The retained primary table, never a displayed/sorted grid projection.</param>
/// <param name="Completeness">The backend completeness retained after materialization.</param>
/// <param name="CaretPosition">The original proposal-application scope, independent of subsequent caret movement.</param>
public sealed record KustoAgentWorkspaceTab(
    Guid Id,
    string Title,
    string Text,
    KustoDataSourceTarget? Target,
    Guid ExecutionId,
    KustoDataSourceTarget? ExecutedTarget,
    string ExecutedQuery,
    KustoResultTable? Table,
    KustoQueryResultCompleteness Completeness,
    int CaretPosition = 0);
