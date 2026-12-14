using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenKustoExplorer.Presentation.Workbench;

/// <summary>Recognizes explicit bounded investigation periods without interpreting arbitrary prompt text as a time grant.</summary>
internal static partial class KustoAgentTimeRangeParser
{
    /// <summary>Reads an explicit relative duration or ISO date interval supplied by the user.</summary>
    /// <param name="text">The original prompt or a direct answer to the time question.</param>
    /// <param name="referenceUtc">The fixed reference end for relative periods.</param>
    /// <param name="isAnswer">Whether a bare duration is a direct answer rather than incidental prompt content.</param>
    /// <param name="range">The validated UTC interval, limited to thirty days.</param>
    /// <returns>Whether the text states a supported unambiguous period.</returns>
    internal static bool TryParse(string text, DateTimeOffset referenceUtc, bool isAnswer, out (DateTimeOffset StartUtc, DateTimeOffset EndUtc) range)
    {
        range = default;
        Match dates = DateRange().Match(text);
        if (dates.Success && DateTimeOffset.TryParse(dates.Groups["start"].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset start)
            && DateTimeOffset.TryParse(dates.Groups["end"].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset end))
        {
            return Validate(start.ToUniversalTime(), end.ToUniversalTime(), out range);
        }

        Match duration = Duration().Match(text);
        if (duration.Success && (isAnswer || duration.Groups["prefix"].Success))
        {
            if (duration.Index > 0 && text[duration.Index - 1] == '-')
            {
                return false;
            }

            double amount = ReadAmount(duration.Groups["amount"].Value);
            double hours = ToHours(amount, duration.Groups["unit"].Value);
            if (hours > 0 && hours <= 720)
            {
                return Validate(referenceUtc.AddHours(-hours), referenceUtc, out range);
            }
        }

        Match period = NamedPeriod().Match(text);
        if (period.Success)
        {
            double hours = ToHours(1, period.Groups["unit"].Value);
            return Validate(referenceUtc.AddHours(-hours), referenceUtc, out range);
        }

        return false;
    }

    private static bool Validate(DateTimeOffset start, DateTimeOffset end, out (DateTimeOffset StartUtc, DateTimeOffset EndUtc) range)
    {
        range = (start, end);
        return end > start && end - start <= TimeSpan.FromDays(30);
    }

    private static double ReadAmount(string value) => value.ToLowerInvariant() switch
    {
        "a" or "an" or "one" => 1,
        "two" => 2,
        "three" => 3,
        "four" => 4,
        "five" => 5,
        "six" => 6,
        "seven" => 7,
        "eight" => 8,
        "nine" => 9,
        "ten" => 10,
        "fourteen" => 14,
        "thirty" => 30,
        _ => double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double amount) ? amount : 0,
    };

    private static double ToHours(double amount, string unit) => unit.ToLowerInvariant()[0] switch
    {
        'm' => amount / 60,
        'h' => amount,
        'd' => amount * 24,
        'w' => amount * 168,
        _ => 0,
    };

    [GeneratedRegex(@"\b(?:from|between)\s+(?<start>\d{4}-\d{2}-\d{2}(?:T[\d:.]+Z)?)\s+(?:to|and|until)\s+(?<end>\d{4}-\d{2}-\d{2}(?:T[\d:.]+Z)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex DateRange();

    [GeneratedRegex(@"(?<prefix>\b(?:last|past|previous|within|over|for)\s+(?:the\s+)?)?(?<amount>\d+(?:\.\d+)?|a|an|one|two|three|four|five|six|seven|eight|nine|ten|fourteen|thirty)\s*(?<unit>minutes?|mins?|hours?|hrs?|days?|weeks?|[mhdw])\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex Duration();

    [GeneratedRegex(@"\b(?:last|past|previous)\s+(?<unit>hour|day|week)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex NamedPeriod();
}
