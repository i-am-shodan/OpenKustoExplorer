using CommunityToolkit.Mvvm.ComponentModel;
using OpenKustoExplorer.Application.Agents;
using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Domain.Schema;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>
/// Presents an explicit table/time mapping without guessing an event timestamp column.
/// </summary>
public sealed class KustoAgentTableScopeViewModel : ObservableObject
{
    private bool isSelected;
    private string? selectedTimestampColumn;

    /// <summary>
    /// Initializes a new instance of the <see cref="KustoAgentTableScopeViewModel"/> class.
    /// </summary>
    /// <param name="target">The schema's explicit target.</param>
    /// <param name="table">The table to offer for approval.</param>
    public KustoAgentTableScopeViewModel(KustoDataSourceTarget target, KustoTableSchema table)
    {
        Target = target;
        TableName = table.Name;
        TimestampColumns = Array.AsReadOnly(table.Columns.Where(column => column.Type == KustoScalarType.DateTime)
            .Select(column => column.Name).ToArray());
    }

    /// <summary>Gets the target to approve.</summary>
    public KustoDataSourceTarget Target { get; }

    /// <summary>Gets the exact table name.</summary>
    public string TableName { get; }

    /// <summary>Gets the unambiguous target/table display text.</summary>
    public string DisplayName => $"{Target}/{TableName}";

    /// <summary>Gets datetime columns available for explicit selection.</summary>
    public IReadOnlyList<string> TimestampColumns { get; }

    /// <summary>Gets or sets a value indicating whether the table is approved for this run.</summary>
    public bool IsSelected { get => isSelected; set => SetProperty(ref isSelected, value); }

    /// <summary>Gets or sets the independently selected event-time column.</summary>
    public string? SelectedTimestampColumn { get => selectedTimestampColumn; set => SetProperty(ref selectedTimestampColumn, value); }

    /// <summary>Creates the validated selected table scope.</summary>
    /// <returns>The immutable mapping, or an error if no datetime column was chosen.</returns>
    public KustoAgentTableScope Capture()
    {
        if (SelectedTimestampColumn is null || !TimestampColumns.Contains(SelectedTimestampColumn, StringComparer.Ordinal))
        {
            throw new InvalidOperationException($"Select an event-time column for {DisplayName}.");
        }

        return new KustoAgentTableScope(Target, TableName, SelectedTimestampColumn);
    }
}
