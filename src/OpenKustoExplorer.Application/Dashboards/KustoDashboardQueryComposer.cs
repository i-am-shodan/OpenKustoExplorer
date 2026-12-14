using System.Globalization;

namespace OpenKustoExplorer.Application.Dashboards;

/// <summary>
/// Prepares the same explicit UTC dashboard variables for preview, validation, and live execution.
/// </summary>
public static class KustoDashboardQueryComposer
{
    /// <summary>
    /// Prepends fixed UTC declarations without guessing a timestamp column or modifying the body.
    /// </summary>
    /// <param name="queryText">The persisted widget query.</param>
    /// <param name="bounds">The resolved dashboard time range.</param>
    /// <returns>The complete executable widget query.</returns>
    public static string Compose(string queryText, KustoDashboardTimeRangeBounds bounds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        ArgumentNullException.ThrowIfNull(bounds);
        return string.Concat(
            "let _startTime = datetime(",
            bounds.StartUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture),
            ");\nlet _endTime = datetime(",
            bounds.EndUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture),
            ");\n",
            queryText);
    }
}
