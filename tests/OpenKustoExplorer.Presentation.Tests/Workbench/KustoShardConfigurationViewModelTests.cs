using System.Globalization;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Presentation.Workbench;

namespace OpenKustoExplorer.Presentation.Tests.Workbench;

/// <summary>
/// Verifies shard time-range defaults, quick selections, and picker editing.
/// </summary>
public sealed class KustoShardConfigurationViewModelTests
{
    private static readonly KustoDeclaredQueryParameter[] TimeParameters =
    [
        new("start", "datetime"),
        new("end", "datetime"),
    ];

    private static readonly DateTimeOffset Now = new(2026, 12, 14, 16, 2, 18, 214, TimeSpan.Zero);

    /// <summary>Verifies a query without an inferred lookback defaults to the last 30 days, aligned to the minute.</summary>
    [Fact]
    public void ResetDefaultsToLastThirtyDays()
    {
        KustoShardConfigurationViewModel configuration = new(new FixedTimeProvider(Now));

        configuration.Reset(TimeParameters, "Scratch");

        Assert.Equal("2026-11-14T16:02:00Z", configuration.StartUtcText);
        Assert.Equal("2026-12-14T16:02:00Z", configuration.EndUtcText);
        Assert.Equal("720 requests", configuration.PreviewText);
    }

    /// <summary>Verifies an inferred query lookback is kept instead of the 30-day default.</summary>
    [Fact]
    public void ResetKeepsSuggestedRange()
    {
        KustoShardConfigurationViewModel configuration = new(new FixedTimeProvider(Now));

        configuration.Reset(TimeParameters, "Scratch", Now.AddDays(-3), Now);

        Assert.Equal(TimeSpan.FromDays(3), Parse(configuration.EndUtcText) - Parse(configuration.StartUtcText));
        Assert.Equal(Now, Parse(configuration.EndUtcText));
    }

    /// <summary>Verifies quick selections end at the current minute.</summary>
    /// <param name="lookback">The invariant command parameter.</param>
    /// <param name="expectedStart">The expected inclusive start.</param>
    [Theory]
    [InlineData("1.00:00:00", "2026-12-13T16:02:00Z")]
    [InlineData("7.00:00:00", "2026-12-07T16:02:00Z")]
    [InlineData("90.00:00:00", "2026-09-15T16:02:00Z")]
    public void ApplyRecentRangeSetsLookbackEndingNow(string lookback, string expectedStart)
    {
        KustoShardConfigurationViewModel configuration = new(new FixedTimeProvider(Now));
        configuration.Reset(TimeParameters, "Scratch", Now.AddHours(-1), Now);

        configuration.ApplyRecentRangeCommand.Execute(lookback);

        Assert.Equal(expectedStart, configuration.StartUtcText);
        Assert.Equal("2026-12-14T16:02:00Z", configuration.EndUtcText);
    }

    /// <summary>Verifies date and time pickers edit UTC components independently and track typed text.</summary>
    [Fact]
    public void PickersEditUtcComponentsAndFollowTypedText()
    {
        KustoShardConfigurationViewModel configuration = new(new FixedTimeProvider(Now));
        configuration.Reset(TimeParameters, "Scratch");
        List<string?> changes = [];
        configuration.PropertyChanged += (_, eventArguments) => changes.Add(eventArguments.PropertyName);

        configuration.StartDate = new DateTime(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc);
        configuration.StartTime = new TimeSpan(6, 30, 0);
        configuration.EndDate = new DateTime(2026, 10, 21, 0, 0, 0, DateTimeKind.Utc);
        configuration.EndTime = TimeSpan.Zero;

        Assert.Equal("2026-10-20T06:30:00Z", configuration.StartUtcText);
        Assert.Equal("2026-10-21T00:00:00Z", configuration.EndUtcText);
        Assert.Contains(nameof(configuration.PreviewText), changes);

        configuration.StartUtcText = "2026-10-19T23:15:00+02:00";

        Assert.Equal(new DateTime(2026, 10, 19, 0, 0, 0, DateTimeKind.Utc), configuration.StartDate);
        Assert.Equal(new TimeSpan(21, 15, 0), configuration.StartTime);
        Assert.Contains(nameof(configuration.StartDate), changes);
        Assert.Contains(nameof(configuration.StartTime), changes);

        configuration.StartUtcText = "not a time";

        Assert.Null(configuration.StartDate);
        Assert.Null(configuration.StartTime);
    }

    private static DateTimeOffset Parse(string value)
        => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
