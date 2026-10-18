using OpenKustoExplorer.Portable.Sessions;

namespace OpenKustoExplorer.Infrastructure.Tests.Sessions;

/// <summary>
/// Creates backend-neutral in-memory recording stores for tests.
/// </summary>
internal static class RecordedSessionTestStore
{
    /// <summary>
    /// Creates an empty portable recording store.
    /// </summary>
    /// <returns>The initialized store.</returns>
    internal static Task<KustoRecordedSessionMetadataStore> CreateAsync()
        => KustoRecordedSessionMetadataStore.CreateAsync(new MemoryMetadataPersistence());

    private sealed class MemoryMetadataPersistence : IKustoRecordedSessionMetadataPersistence
    {
        private string? json;

        public Task<string?> LoadAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(json);
        }

        public Task SaveAsync(string metadataJson, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            json = metadataJson;
            return Task.CompletedTask;
        }
    }
}
