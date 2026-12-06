using HarvestThis.Core.Scheduling;
using Microsoft.Extensions.Time.Testing;

namespace HarvestThis.Core.Tests.Scheduling;

public class NoiseSchedulerTests
{
    private static FakeTimeProvider At(int hour)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 15, hour, 0, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        return time;
    }

    [Theory]
    [InlineData(23, true)]
    [InlineData(3, true)]
    [InlineData(7, false)]
    [InlineData(14, false)]
    public void Quiet_hours_wrap_midnight(int hour, bool quiet) =>
        Assert.Equal(quiet, new NoiseScheduler(new SchedulerOptions(), At(hour), new Random(0)).IsQuietTime());

    [Fact]
    public void Daily_budget_is_enforced_and_resets_next_day()
    {
        var time = At(10);
        var scheduler = new NoiseScheduler(new SchedulerOptions { DailyBudget = 3 }, time, new Random(0));

        Assert.Equal(3, Enumerable.Range(0, 10).Count(_ => scheduler.TryConsume()));

        time.Advance(TimeSpan.FromDays(1));
        Assert.True(scheduler.TryConsume());
    }

    [Fact]
    public void Delays_are_clamped_and_average_near_mean()
    {
        var options = new SchedulerOptions
        {
            MeanInterval = TimeSpan.FromMinutes(4),
            MinInterval = TimeSpan.FromSeconds(30),
            MaxInterval = TimeSpan.FromMinutes(30),
        };
        var scheduler = new NoiseScheduler(options, At(10), new Random(11));
        var delays = Enumerable.Range(0, 5000).Select(_ => scheduler.NextDelay()).ToList();

        Assert.All(delays, d => Assert.InRange(d, options.MinInterval, options.MaxInterval));
        Assert.InRange(delays.Average(d => d.TotalMinutes), 3.5, 4.5);
    }
}
