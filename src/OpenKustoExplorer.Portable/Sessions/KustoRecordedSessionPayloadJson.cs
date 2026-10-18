using System.Text;
using OpenKustoExplorer.Application.Sessions;

namespace OpenKustoExplorer.Portable.Sessions;

/// <summary>
/// Reads and writes one AOT-safe recorded-session payload for trusted application transports.
/// </summary>
public static class KustoRecordedSessionPayloadJson
{
    /// <summary>Serializes one complete recorded-session aggregate.</summary>
    /// <param name="session">The aggregate to serialize.</param>
    /// <returns>The versioned archive-compatible session JSON.</returns>
    public static string Serialize(KustoRecordedSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        using MemoryStream stream = new();
        KustoRecordedSessionArchiveJson.WriteSession(stream, session);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Deserializes one complete recorded-session aggregate.</summary>
    /// <param name="json">The archive-compatible session JSON.</param>
    /// <returns>The validated aggregate.</returns>
    public static KustoRecordedSession Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        using MemoryStream stream = new(Encoding.UTF8.GetBytes(json), writable: false);
        return KustoRecordedSessionArchiveJson.ReadSession(stream);
    }
}
