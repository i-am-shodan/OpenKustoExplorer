using System.Text;

namespace OpenKustoExplorer.Agents;

/// <summary>Persists bounded Agent-owned text state using the repository's staged-write/atomic-replace pattern.</summary>
public sealed class KustoAgentFileStore
{
    private readonly string path;
    private readonly int maximumBytes;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentFileStore"/> class.</summary>
    /// <param name="path">The host-resolved owner path, never a browser/model supplied storage root.</param>
    /// <param name="maximumBytes">The explicit state payload limit.</param>
    public KustoAgentFileStore(string path, int maximumBytes = 32 * 1024 * 1024)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        this.path = Path.GetFullPath(path);
        this.maximumBytes = maximumBytes;
    }

    /// <summary>Reads bounded UTF-8 state without replacing malformed or unreadable content.</summary>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The state, or null when no state has been saved.</returns>
    public async Task<string?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16_384, FileOptions.Asynchronous);
        using StreamReader reader = new(new KustoAgentBoundedStream(stream, maximumBytes), new UTF8Encoding(false, true));
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Durably stages and atomically replaces complete state without exposing partial JSON.</summary>
    /// <param name="value">The bounded explicit state JSON.</param>
    /// <param name="cancellationToken">Cancels before the atomic commit.</param>
    /// <returns>A task that completes after the durable replacement.</returns>
    public async Task SaveAsync(string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (Encoding.UTF8.GetByteCount(value) > maximumBytes)
        {
            throw new InvalidDataException("The Agent state exceeds its storage limit.");
        }

        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16_384, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes(value), cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
