using HarvestThis.Core.Activity;
using HarvestThis.Core.Execution;
using HarvestThis.Core.Scheduling;

namespace HarvestThis.Core.Tests.Activity;

public class StatusTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true, true, "Paused")]
    [InlineData(false, true, "Running")]
    [InlineData(false, false, "Sleeping (outside active hours)")]
    public void State_is_plain_language(bool paused, bool active, string expected) =>
        Assert.Equal(expected, StatusText.State(paused, active));

    [Fact]
    public void State_says_idle_when_no_modules_are_enabled() =>
        Assert.Equal("Idle (no modules enabled)", StatusText.State(false, true, hasModules: false));

    [Fact]
    public void Tooltip_fits_the_windows_limit_even_with_long_queries()
    {
        var last = new ActivityEntry(Now, "search", NoiseKind.Search, new string('x', 300), "www.google.com", ExecutionOutcome.Success);
        var tip = StatusText.Tooltip(false, true, Intensity.Medium, new ActivityTotals(99999, 0, 0, 0), last, Now);
        Assert.True(tip.Length <= StatusText.MaxTooltipLength);
        Assert.Contains("99999 decoys today", tip, StringComparison.Ordinal);
    }

    [Fact]
    public void Today_line_mentions_problems_only_when_present()
    {
        Assert.Equal("Today: 5 decoys sent", StatusText.TodayLine(new ActivityTotals(5, 0, 0, 0)));
        Assert.Equal("Today: 5 decoys sent (2 blocked, 1 throttled)", StatusText.TodayLine(new ActivityTotals(5, 1, 2, 0)));
    }

    [Fact]
    public void Last_line_names_the_site_and_age()
    {
        var last = new ActivityEntry(Now.AddMinutes(-3), "search", NoiseKind.Search, "birdwatching tips", "www.bing.com", ExecutionOutcome.Success);
        Assert.Equal("Last: \"birdwatching tips\" on bing, 3 min ago — ok", StatusText.LastLine(last, Now));
        Assert.Equal("Last: nothing yet", StatusText.LastLine(null, Now));
    }

    [Fact]
    public void Today_line_lists_all_problem_kinds() =>
        Assert.Equal(
            "Today: 1 decoys sent (2 blocked, 3 throttled, 4 failed)",
            StatusText.TodayLine(new ActivityTotals(1, 3, 2, 4)));

    [Fact]
    public void Last_line_is_truncated_and_falls_back_to_host()
    {
        var longQuery = new ActivityEntry(Now, "search", NoiseKind.Search, new string('q', 200), "www.google.com", ExecutionOutcome.Success);
        Assert.True(StatusText.LastLine(longQuery, Now).Length <= 100);

        var noQuery = new ActivityEntry(Now, "visit", NoiseKind.Visit, null, "example.com", ExecutionOutcome.Failed);
        Assert.Contains("\"example.com\"", StatusText.LastLine(noQuery, Now), StringComparison.Ordinal);
    }

    [Fact]
    public void Tooltip_without_activity_and_in_each_state()
    {
        Assert.StartsWith("harvest-this: Paused", StatusText.Tooltip(true, true, Intensity.Low, new ActivityTotals(0, 0, 0, 0), null, Now), StringComparison.Ordinal);
        var sleeping = StatusText.Tooltip(false, false, Intensity.Low, new ActivityTotals(0, 0, 0, 0), null, Now);
        Assert.StartsWith("harvest-this: Sleeping", sleeping, StringComparison.Ordinal);
        Assert.DoesNotContain("Last:", sleeping, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(30, "just now")]
    [InlineData(300, "5 min ago")]
    [InlineData(7300, "2 h ago")]
    public void Ago_is_human(int secondsAgo, string expected) =>
        Assert.Equal(expected, StatusText.Ago(Now.AddSeconds(-secondsAgo), Now));
}
