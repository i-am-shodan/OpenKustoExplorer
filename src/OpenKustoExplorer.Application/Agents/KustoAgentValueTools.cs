using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenKustoExplorer.Application.Agents;

/// <summary>
/// Processes retained string/JSON values with fixed operations rather than executing generated code.
/// </summary>
public static class KustoAgentValueTools
{
    /// <summary>Applies one explicitly named bounded string operation.</summary>
    /// <param name="value">The complete retained input.</param>
    /// <param name="operation">trim, lower, upper, split, join, replace, substring, regex, url_decode, or base64_decode.</param>
    /// <param name="argument">The operation argument.</param>
    /// <param name="replacement">The optional replacement text or substring length.</param>
    /// <returns>A bounded string or JSON array.</returns>
    public static string Transform(string value, string operation, string argument = "", string replacement = "")
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        if (value.Length > 256 * 1024 || argument.Length > 1_024 || replacement.Length > 4_096)
        {
            throw new InvalidOperationException("The value operation exceeds its input limit.");
        }

        string result = operation switch
        {
            "trim" => value.Trim(),
            "lower" => value.ToLowerInvariant(),
            "upper" => value.ToUpperInvariant(),
            "split" => Split(value, argument),
            "join" => Join(value, argument),
            "replace" when argument.Length > 0 => Replace(value, argument, replacement),
            "substring" => value.Substring(int.Parse(argument, CultureInfo.InvariantCulture), int.Parse(replacement, CultureInfo.InvariantCulture)),
            "regex" => WriteStrings(Regex.Matches(value, argument, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100))
                .Take(100).Select(match => match.Value)),
            "url_decode" => Uri.UnescapeDataString(value),
            "base64_decode" => new UTF8Encoding(false, true).GetString(Convert.FromBase64String(value)),
            _ => throw new InvalidOperationException("The requested string operation is not supported."),
        };
        return Bound(result);
    }

    /// <summary>Inspects JSON or extracts an explicit property/index path without expression evaluation.</summary>
    /// <param name="value">The complete retained JSON value.</param>
    /// <param name="path">A JSON array of property names or zero-based indices; empty inspects the root.</param>
    /// <returns>A bounded typed JSON value or root shape description.</returns>
    public static string InspectJson(string value, string path = "[]")
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > 256 * 1024 || path.Length > 4_096)
        {
            throw new InvalidOperationException("The JSON operation exceeds its input limit.");
        }

        using JsonDocument document = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 32 });
        using JsonDocument steps = JsonDocument.Parse(path, new JsonDocumentOptions { MaxDepth = 4 });
        if (steps.RootElement.ValueKind != JsonValueKind.Array || steps.RootElement.GetArrayLength() > 32)
        {
            throw new InvalidOperationException("Choose at most 32 explicit JSON path steps.");
        }

        JsonElement selected = document.RootElement;
        foreach (JsonElement step in steps.RootElement.EnumerateArray())
        {
            selected = step.ValueKind == JsonValueKind.Number
                ? selected[step.GetInt32()]
                : selected.GetProperty(step.GetString() ?? throw new InvalidOperationException("A JSON path step is missing."));
        }

        if (steps.RootElement.GetArrayLength() > 0)
        {
            return Bound(selected.GetRawText());
        }

        return selected.ValueKind switch
        {
            JsonValueKind.Object => WriteStrings(selected.EnumerateObject().Take(100).Select(property => property.Name)),
            JsonValueKind.Array => $"{{\"kind\":\"array\",\"length\":{selected.GetArrayLength().ToString(CultureInfo.InvariantCulture)}}}",
            _ => Bound(selected.GetRawText()),
        };
    }

    private static string Bound(string result) => result.Length <= 16_384
        ? result
        : throw new InvalidOperationException("The derived value exceeds its output limit; request a smaller projection.");

    private static string Split(string value, string separator)
    {
        string[] parts = value.Split(separator, 257, StringSplitOptions.None);
        return parts.Length <= 256
            ? WriteStrings(parts)
            : throw new InvalidOperationException("The split exceeds its item limit; choose a smaller retained slice.");
    }

    private static string Join(string value, string separator)
    {
        using JsonDocument document = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 4 });
        JsonElement array = document.RootElement;
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 256)
        {
            throw new InvalidOperationException("Join accepts at most 256 explicit JSON string values.");
        }

        string[] parts = array.EnumerateArray().Select(item => item.GetString() ?? throw new InvalidOperationException("Join does not coerce null values.")).ToArray();
        long length = parts.Sum(part => (long)part.Length) + ((long)Math.Max(0, parts.Length - 1) * separator.Length);
        return length <= 16_384
            ? string.Join(separator, parts)
            : throw new InvalidOperationException("The joined value exceeds its output limit.");
    }

    private static string Replace(string value, string search, string replacement)
    {
        int offset = 0;
        int count = 0;
        int match;
        while ((match = value.IndexOf(search, offset, StringComparison.Ordinal)) >= 0)
        {
            count++;
            offset = match + search.Length;
        }

        long length = value.Length + ((long)count * (replacement.Length - search.Length));
        return length <= 16_384
            ? value.Replace(search, replacement, StringComparison.Ordinal)
            : throw new InvalidOperationException("The replacement exceeds its output expansion limit.");
    }

    private static string WriteStrings(IEnumerable<string> values)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartArray();
            foreach (string value in values)
            {
                writer.WriteStringValue(value);
            }

            writer.WriteEndArray();
        }

        return Bound(Encoding.UTF8.GetString(stream.ToArray()));
    }
}
