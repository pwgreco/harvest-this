using HarvestThis.Core.Scheduling;

namespace HarvestThis.Core.Tests.Scheduling;

public class NoiseSchedulerTests
{
    /// <summary>Options without daily jitter, so window edges are exact.</summary>
    private static SchedulerOptions Exact(Intensity intensity = Intensity.Medium) =>
        new() { Intensity = intensity, MaxStartJitter = TimeSpan.Zero, MaxEndJitter = TimeSpan.Zero, Presence = PresenceOptions.Off };

    private static NoiseScheduler Make(Microsoft.Extensions.Time.Testing.FakeTimeProvider time, Intensity intensity = Intensity.Medium) =>
        new(Exact(intensity), time, new Random(0));

    [Theory]
    [InlineData(6, 59, false)]
    [InlineData(7, 0, true)]
    [InlineData(14, 0, true)]
    [InlineData(22, 57, true)]
    [InlineData(22, 58, false)] // last two minutes before 23:00
    [InlineData(23, 30, false)]
    [InlineData(3, 0, false)]
    public void Active_hours_default_to_7_to_23_with_end_margin(int hour, int minute, bool active) =>
        Assert.Equal(active, Make(TestClock.At(hour, minute)).IsActiveTime());

    [Fact]
    public void Active_hours_can_span_midnight()
    {
        var options = Exact() with { ActiveStartHour = 20, ActiveEndHour = 2 };
        Assert.True(new NoiseScheduler(options, TestClock.At(23), new Random(0)).IsActiveTime());
        Assert.True(new NoiseScheduler(options, TestClock.At(1), new Random(0)).IsActiveTime());
        Assert.False(new NoiseScheduler(options, TestClock.At(1, 58), new Random(0)).IsActiveTime()); // end margin
        Assert.False(new NoiseScheduler(options, TestClock.At(12), new Random(0)).IsActiveTime());
    }

    [Fact]
    public void End_margin_applies_when_window_ends_at_midnight()
    {
        var options = Exact() with { ActiveStartHour = 22, ActiveEndHour = 0 };
        Assert.True(new NoiseScheduler(options, TestClock.At(23, 57), new Random(0)).IsActiveTime());
        Assert.False(new NoiseScheduler(options, TestClock.At(23, 58), new Random(0)).IsActiveTime());
    }

    [Fact]
    public void Short_windows_scale_jitter_so_they_are_never_empty()
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var options = new SchedulerOptions { ActiveStartHour = 12, ActiveEndHour = 14, Presence = PresenceOptions.Off };
            var time = TestClock.At(12);
            var scheduler = new NoiseScheduler(options, time, new Random(seed));
            var activeMinutes = 0;
            for (var m = 0; m < 120; m++)
            {
                activeMinutes += scheduler.IsActiveTime() ? 1 : 0;
                time.Advance(TimeSpan.FromMinutes(1));
            }

            Assert.True(activeMinutes >= 60, $"seed {seed}: only {activeMinutes} active minutes");
        }
    }

    [Fact]
    public void Active_hours_can_change_at_runtime()
    {
        var time = TestClock.At(20);
        var scheduler = Make(time);
        Assert.True(scheduler.IsActiveTime());

        scheduler.SetActiveHours(8, 18);
        Assert.False(scheduler.IsActiveTime());
        Assert.Equal((8, 18), scheduler.ActiveHours);

        scheduler.SetActiveHours(19, 2);
        Assert.True(scheduler.IsActiveTime());
        Assert.False(scheduler.SetActiveHours(19, 2)); // unchanged
        Assert.Throws<ArgumentOutOfRangeException>(() => scheduler.SetActiveHours(0, 24));
    }

    [Fact]
    public void Changing_only_the_end_hour_keeps_the_current_window_allowance()
    {
        var time = TestClock.At(10);
        var scheduler = Make(time, Intensity.Medium);
        time.Advance(TimeSpan.FromMinutes(30)); // ~30 actions saved

        Assert.True(scheduler.SetActiveHours(7, 22));
        var burst = 0;
        while (scheduler.TryConsume())
        {
            burst++;
        }

        Assert.InRange(burst, 29, 32);
    }

    [Fact]
    public void Invalid_hours_are_rejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new NoiseScheduler(new SchedulerOptions { ActiveEndHour = 24 }, TestClock.At(10), new Random(0)));

    [Fact]
    public void No_allowance_builds_up_before_the_window_opens()
    {
        var time = TestClock.At(6); // app starts before 07:00
        var scheduler = Make(time, Intensity.Max);
        time.Advance(TimeSpan.FromHours(1)); // 07:00

        var burst = 0;
        while (scheduler.TryConsume())
        {
            burst++;
        }

        Assert.Equal(1, burst);
    }

    [Fact]
    public void Inactive_part_of_a_midnight_spanning_window_earns_nothing()
    {
        var options = Exact() with { ActiveStartHour = 20, ActiveEndHour = 2 };
        var time = TestClock.At(1);
        var scheduler = new NoiseScheduler(options, time, new Random(0));
        scheduler.TryConsume();

        time.Advance(TimeSpan.FromHours(19)); // 20:00 same day: new window
        var burst = 0;
        while (scheduler.TryConsume())
        {
            burst++;
        }

        Assert.Equal(1, burst);
    }

    [Fact]
    public void Daily_jitter_varies_the_start_time_within_bounds()
    {
        var starts = new HashSet<TimeSpan>();
        for (var seed = 0; seed < 20; seed++)
        {
            var time = TestClock.At(7);
            var scheduler = new NoiseScheduler(new SchedulerOptions { Presence = PresenceOptions.Off }, time, new Random(seed));
            while (!scheduler.IsActiveTime())
            {
                time.Advance(TimeSpan.FromMinutes(1));
            }

            var start = time.GetLocalNow().TimeOfDay;
            Assert.InRange(start, TimeSpan.FromHours(7), TimeSpan.FromHours(8.5));
            starts.Add(start);
        }

        Assert.True(starts.Count > 10);
    }

    [Fact]
    public void Cannot_consume_outside_active_hours() =>
        Assert.False(Make(TestClock.At(3)).TryConsume());

    [Fact]
    public void First_action_is_allowed_immediately_but_no_burst()
    {
        var scheduler = Make(TestClock.At(10));
        Assert.True(scheduler.TryConsume());
        Assert.False(scheduler.TryConsume());
    }

    [Theory]
    [InlineData(Intensity.Low, 12)]
    [InlineData(Intensity.Medium, 60)]
    [InlineData(Intensity.High, 200)]
    [InlineData(Intensity.Max, 500)]
    public void Allowance_refills_at_the_intensity_rate(Intensity intensity, int perHour)
    {
        var time = TestClock.At(9);
        var scheduler = Make(time, intensity);
        scheduler.TryConsume(); // spend the initial token

        var consumed = 0;
        var step = TimeSpan.FromSeconds(1);
        for (var t = TimeSpan.Zero; t < TimeSpan.FromHours(3); t += step)
        {
            time.Advance(step);
            while (scheduler.TryConsume())
            {
                consumed++;
            }
        }

        Assert.InRange(consumed, (perHour * 3) - 2, (perHour * 3) + 1);
    }

    [Fact]
    public void Unused_allowance_is_capped_at_one_hour_and_hour_is_capped_at_twice_the_rate()
    {
        var time = TestClock.At(8);
        var scheduler = Make(time); // 60/hour
        time.Advance(TimeSpan.FromHours(3)); // idle: at most 60 saved

        var burst = 0;
        while (scheduler.TryConsume())
        {
            burst++;
        }

        Assert.Equal(60, burst);
    }

    [Fact]
    public void Allowance_resets_each_day()
    {
        var time = TestClock.At(21);
        var scheduler = Make(time);
        time.Advance(TimeSpan.FromHours(1)); // 22:00, a full hour saved

        time.Advance(TimeSpan.FromHours(10)); // 08:00 next day
        var burst = 0;
        while (scheduler.TryConsume())
        {
            burst++;
        }

        Assert.Equal(1, burst);
    }

    [Fact]
    public void Lowering_intensity_trims_saved_allowance()
    {
        var time = TestClock.At(8);
        var scheduler = Make(time, Intensity.Max);
        time.Advance(TimeSpan.FromHours(1));

        scheduler.Intensity = Intensity.Low;
        var burst = 0;
        while (scheduler.TryConsume())
        {
            burst++;
        }

        Assert.Equal(12, burst);
    }

    [Fact]
    public void Intra_session_gaps_stay_in_bounds()
    {
        var options = new SchedulerOptions();
        var scheduler = new NoiseScheduler(options, TestClock.At(10), new Random(5));
        var gaps = Enumerable.Range(0, 5000).Select(_ => scheduler.IntraSessionGap()).ToList();
        Assert.All(gaps, g => Assert.InRange(g, options.MinIntraSessionGap, options.MaxIntraSessionGap));

        // Resampled, not clamped: no pile-up at either bound.
        Assert.True(gaps.Count(g => g == options.MinIntraSessionGap || g == options.MaxIntraSessionGap) < 5);
    }

    [Theory]
    [InlineData(Intensity.Low)]
    [InlineData(Intensity.Medium)]
    [InlineData(Intensity.High)]
    public void Session_breaks_average_out_to_the_intensity_rate(Intensity intensity)
    {
        var scheduler = new NoiseScheduler(Exact(intensity), TestClock.At(10), new Random(9));
        var perAction = TimeSpan.FromHours(1) / IntensityProfile.ActionsPerHour(intensity);

        // Typical search session: 2 actions taking ~15 s.
        var breaks = Enumerable.Range(0, 20000)
            .Select(_ => scheduler.BreakAfterSession(2, TimeSpan.FromSeconds(15)))
            .ToList();

        var floor = IntensityProfile.TopicSwitchPause(intensity);
        Assert.All(breaks, b => Assert.True(b >= floor));
        var nearFloor = breaks.Count(b => b < floor + TimeSpan.FromSeconds(1)) / (double)breaks.Count;
        Assert.True(nearFloor < 0.1, $"{nearFloor:P0} of breaks within 1 s of the floor");
        var meanCycle = (breaks.Average(b => b.TotalSeconds) + 15) / 2; // seconds per action
        Assert.InRange(meanCycle, perAction.TotalSeconds * 0.8, perAction.TotalSeconds * 1.3);
    }
}
