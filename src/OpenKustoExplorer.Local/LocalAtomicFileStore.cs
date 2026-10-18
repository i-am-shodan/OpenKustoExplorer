using System.Text.Json;

namespace OpenKustoExplorer.Local;

/// <summary>
/// Writes Localhost workspace files atomically and preserves malformed input.
/// </summary>
internal static class LocalAtomicFileStore
{
    /// <summary>
    /// Reads a file or preserves malformed content and returns a clean default.
    /// </summary>
    /// <typeparam name="T">The persisted value type.</typeparam>
    /// <param name="filePath">The absolute source path.</param>
    /// <param name="readContent">Reads the complete value.</param>
    /// <param name="createDefault">Creates a clean value when no readable file exists.</param>
    /// <returns>The persisted or clean value.</returns>
    internal static T ReadOrDefault<T>(
        string filePath,
        Func<Stream, T> readContent,
        Func<T> createDefault)
    {
        if (!File.Exists(filePath))
        {
            return createDefault();
        }

        try
        {
            using FileStream stream = File.OpenRead(filePath);
            return readContent(stream);
        }
        catch (Exception exception) when (exception is JsonException
            or InvalidDataException
            or ArgumentException
            or FormatException
            or OverflowException)
        {
            PreserveUnreadable(filePath);
            return createDefault();
        }
    }

    /// <summary>
    /// Writes complete content to a temporary file before atomically replacing the destination.
    /// </summary>
    /// <param name="filePath">The absolute destination path.</param>
    /// <param name="writeContent">Writes the complete staged content.</param>
    internal static void Write(string filePath, Action<Stream> writeContent)
    {
        string directoryPath = Path.GetDirectoryName(filePath)
            ?? throw new InvalidOperationException($"The path '{filePath}' has no directory.");
        Directory.CreateDirectory(directoryPath);
        string temporaryPath = $"{filePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (FileStream stream = File.Create(temporaryPath))
            {
                writeContent(stream);
                stream.Flush(true);
            }

            File.Move(temporaryPath, filePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static void PreserveUnreadable(string filePath)
    {
        try
        {
            string backupPath = $"{filePath}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}.bak";
            File.Move(filePath, backupPath, true);
        }
        catch (IOException)
        {
            // Preserving a locked malformed file is best effort.
        }
        catch (UnauthorizedAccessException)
        {
            // Preserving malformed content is optional when the location is not writable.
        }
    }
}
