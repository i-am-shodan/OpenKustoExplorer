namespace OpenKustoExplorer.Portable.Sessions;

/// <summary>
/// Loads and saves the versioned recorded-session metadata document.
/// </summary>
public interface IKustoRecordedSessionMetadataPersistence
{
    /// <summary>
    /// Loads the persisted metadata JSON, or <see langword="null"/> when none exists.
    /// </summary>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The persisted metadata JSON.</returns>
    public Task<string?> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the complete versioned metadata JSON.
    /// </summary>
    /// <param name="metadataJson">The complete metadata JSON.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>A task that completes when the metadata is durable.</returns>
    public Task SaveAsync(string metadataJson, CancellationToken cancellationToken = default);
}
