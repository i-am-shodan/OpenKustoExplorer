using CommunityToolkit.Mvvm.Input;
using OpenKustoExplorer.Domain.Schema;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>
/// Presents one table and its columns in the active Kusto database schema tree.
/// </summary>
public sealed class SchemaTableViewModel
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SchemaTableViewModel"/> class.
    /// </summary>
    /// <param name="tableSchema">The immutable source table schema.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tableSchema"/> is <see langword="null"/>.</exception>
    public SchemaTableViewModel(KustoTableSchema tableSchema)
        : this(tableSchema, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SchemaTableViewModel"/> class with optional removal.
    /// </summary>
    /// <param name="tableSchema">The immutable source table schema.</param>
    /// <param name="removeAction">The optional Localhost table removal action.</param>
    internal SchemaTableViewModel(
        KustoTableSchema tableSchema,
        Action<SchemaTableViewModel>? removeAction)
    {
        ArgumentNullException.ThrowIfNull(tableSchema);

        Name = tableSchema.Name;
        Columns = Array.AsReadOnly(tableSchema.Columns.Select(column => new SchemaColumnViewModel(column)).ToArray());
        CanRemove = removeAction is not null;
        RemoveCommand = new RelayCommand(
            () => removeAction?.Invoke(this),
            () => CanRemove);
    }

    /// <summary>
    /// Gets the case-sensitive table name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the table columns shown in schema order.
    /// </summary>
    public IReadOnlyList<SchemaColumnViewModel> Columns { get; }

    /// <summary>
    /// Gets a value indicating whether this Localhost table can be removed.
    /// </summary>
    public bool CanRemove { get; }

    /// <summary>
    /// Gets the command that opens removal confirmation for this table.
    /// </summary>
    public IRelayCommand RemoveCommand { get; }
}
