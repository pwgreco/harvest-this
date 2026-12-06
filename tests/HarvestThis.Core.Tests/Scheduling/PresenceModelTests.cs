using HarvestThis.Core.Activity;
using HarvestThis.Core.Scheduling;

namespace HarvestThis.Core.Tests.Scheduling;

public class PresenceModelTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 15, 7, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = new(2026, 1, 15, 23, 0, 0, TimeSpan.Zero);

    private static double Integral(DayPlan plan)
    {
        double sum = 0;
        for (var t = plan.Start; t < plan.End; t += TimeSpan.FromMinutes(1))
        {
            sum += plan.Factor(t) / 60.0;
        }

        return sum; // in "hours at the mean rate"
    }

    [Fact]
    public void Expected_daily_total_matches_the_mean_rate_times_the_day_multiplier()
    {
        // Without the soft ceiling the renormalization is exact.
        for (var seed = 0; seed < 30; seed++)
        {
            var plan = DayPlan.Create(Start, End, new PresenceOptions { MaxFactor = 100 }, new Random(seed));
            var expectedHours = (End - Start).TotalHours * plan.DayMultiplier;
            Assert.InRange(Integral(plan), expectedHours * 0.97, expectedHours * 1.03);
        }
    }

    [Fact]
    public void With_the_soft_ceiling_days_still_average_close_to_the_intensity()
    {
        double achieved = 0, expected = 0;
        for (var seed = 0; seed < 300; seed++)
        {
            var start = Start.AddDays(seed % 7);
            var plan = DayPlan.Create(start, start.AddHours(16), new PresenceOptions(), new Random(seed));
            var day = Integral(plan);
            Assert.True(day <= 16 * plan.DayMultiplier * 1.03, "the ceiling only ever removes volume");
            achieved += day;
            expected += 16 * plan.DayMultiplier;
        }

        Assert.InRange(achieved / expected, 0.95, 1.01);
    }

    [Fact]
    public void Day_multiplier_varies_with_mean_near_one()
    {
        var multipliers = Enumerable.Range(0, 2000)
            .Select(seed => DayPlan.Create(Start, End, new PresenceOptions(), new Random(seed)).DayMultiplier)
            .ToList();
        Assert.InRange(multipliers.Average(), 0.95, 1.05);
        Assert.True(multipliers.Max() / multipliers.Min() > 2, "days should differ noticeably");
        Assert.InRange(multipliers.Min(), 0.5, 1.6);
        Assert.InRange(multipliers.Max(), 0.5, 1.6);
    }

    [Fact]
    public void Away_blocks_are_within_bounds_separate_and_silent()
    {
        var options = new PresenceOptions();
        for (var seed = 0; seed < 200; seed++)
        {
            var plan = DayPlan.Create(Start, End, options, new Random(seed));
            Assert.InRange(plan.Away.Count, 0, options.MaxAwayBlocks + 1); // +1: weekend lie-in
            foreach (var (s, e) in plan.Away)
            {
                Assert.InRange(e - s, TimeSpan.FromMinutes(20), options.MaxAway);
                Assert.True(s >= Start && e <= End);
                Assert.Equal(0, plan.Factor(s + ((e - s) / 2)));
                Assert.Equal(e, plan.AwayUntil(s));
            }

            for (var i = 1; i < plan.Away.Count; i++)
            {
                Assert.True(plan.Away[i].Start >= plan.Away[i - 1].End, "blocks must not overlap");
            }
        }
    }

    [Fact]
    public void Evenings_and_lunch_are_busier_than_early_morning()
    {
        var plan = DayPlan.Create(Start, End, PresenceOptions.Off with { Diurnal = true }, new Random(1));
        double At(int hour) => plan.Factor(Start.Date.AddHours(hour) is var d ? new DateTimeOffset(d, TimeSpan.Zero) : default);
        Assert.True(At(20) > At(8) * 1.5);
        Assert.True(At(12) > At(10));
    }

    [Fact]
    public void Off_gives_a_flat_rate()
    {
        var plan = DayPlan.Create(Start, End, PresenceOptions.Off, new Random(1));
        Assert.Empty(plan.Away);
        Assert.Equal(1.0, plan.DayMultiplier);
        Assert.Equal(1.0, plan.Factor(Start.AddHours(1)), 6);
        Assert.Equal(1.0, plan.Factor(Start.AddHours(13)), 6);
        Assert.Equal(0, plan.Factor(End));
    }

    [Fact]
    public void Short_windows_get_no_away_blocks() =>
        Assert.Empty(DayPlan.Create(Start, Start.AddHours(3), new PresenceOptions(), new Random(1)).Away);

    [Fact]
    public void Scheduler_reports_away_and_refuses_actions_during_a_break()
    {
        var time = TestClock.At(7);
        var scheduler = new NoiseScheduler(
            new SchedulerOptions { MaxStartJitter = TimeSpan.Zero, MaxEndJitter = TimeSpan.Zero },
            time,
            new Random(3));
        var block = scheduler.CurrentPlan!.Away[0];

        time.Advance(block.Start - time.GetLocalNow() + TimeSpan.FromMinutes(1));
        Assert.Equal(ScheduleState.Away, scheduler.State);
        Assert.False(scheduler.IsActiveTime());
        Assert.False(scheduler.TryConsume());
        Assert.Equal(block.End, scheduler.AwayUntil);

        time.Advance(block.End - time.GetLocalNow());
        Assert.Equal(ScheduleState.Active, scheduler.State);
    }

    [Fact]
    public void Simulated_days_are_spread_out_and_average_to_the_intensity()
    {
        // Count allowance consumed minute by minute over 20 days at Medium (60/h, 07-23 window).
        var time = TestClock.At(6);
        var scheduler = new NoiseScheduler(new SchedulerOptions(), time, new Random(11));
        var perDay = new List<int>();
        var hourly = new int[24];
        for (var day = 0; day < 20; day++)
        {
            var count = 0;
            for (var minute = 0; minute < 24 * 60; minute++)
            {
                time.Advance(TimeSpan.FromMinutes(1));
                while (scheduler.TryConsume())
                {
                    count++;
                    hourly[time.GetLocalNow().Hour]++;
                }
            }

            perDay.Add(count);
        }

        // Jittered window is ~14.75 h on average: ~885/day at 60/h.
        Assert.InRange(perDay.Average(), 885 * 0.8, 885 * 1.15);
        Assert.True(perDay.Max() - perDay.Min() > 150, "days should vary");
        // The 2x-rate hourly cap and away blocks soften the curve, but evenings must still be busier.
        var evening = (hourly[19] + hourly[20] + hourly[21]) / 3.0;
        Assert.True(evening > hourly[8] * 1.15, "evenings busier than mornings: " + string.Join(",", hourly));
        Assert.Equal(0, hourly[3]);
    }

    [Fact]
    public void Busy_moments_stay_under_the_hourly_cap()
    {
        for (var seed = 0; seed < 300; seed++)
        {
            var plan = DayPlan.Create(Start, End, new PresenceOptions(), new Random(seed));
            for (var t = plan.Start; t < plan.End; t += TimeSpan.FromMinutes(5))
            {
                Assert.True(plan.Factor(t) <= 1.8 + 1e-9, $"seed {seed} at {t:HH:mm}: {plan.Factor(t)}");
            }
        }
    }

    [Fact]
    public void Away_edges_ramp_instead_of_stepping()
    {
        var plan = Enumerable.Range(0, 100)
            .Select(seed => DayPlan.Create(Start, End, new PresenceOptions(), new Random(seed)))
            .First(p => p.Away.Count > 0);
        var (s, e) = plan.Away[0];
        Assert.True(plan.Factor(s - TimeSpan.FromMinutes(1)) < plan.Factor(s - TimeSpan.FromMinutes(9)));
        Assert.True(plan.Factor(e + TimeSpan.FromMinutes(1)) < plan.Factor(e + TimeSpan.FromMinutes(9)));
        Assert.True(plan.Factor(Start + TimeSpan.FromMinutes(1)) < plan.Factor(Start + TimeSpan.FromMinutes(15)));
    }

    [Fact]
    public void Away_blocks_have_varied_lengths_lean_toward_meals_and_some_days_have_few()
    {
        var plans = Enumerable.Range(0, 400)
            .Select(seed => DayPlan.Create(Start, End, new PresenceOptions(), new Random(seed)))
            .ToList();
        var blocks = plans.SelectMany(p => p.Away).ToList();
        var minutes = blocks.Select(b => (b.End - b.Start).TotalMinutes).ToList();
        Assert.Contains(minutes, m => m > 120);
        Assert.Contains(minutes, m => m < 30);
        Assert.Contains(plans, p => p.Away.Count <= 1);
        Assert.Contains(plans, p => p.Away.Count >= 5);

        // A 1.75 h lunch slot holds far more than its 1.75/15 share of block starts.
        var lunch = blocks.Count(b => b.Start.TimeOfDay >= TimeSpan.FromHours(11.75) && b.Start.TimeOfDay < TimeSpan.FromHours(13.5));
        Assert.True(lunch > blocks.Count * 0.2, $"{lunch} of {blocks.Count} starts at lunch");
    }

    [Fact]
    public void Weekends_start_later_than_weekdays()
    {
        var saturday = new DateTimeOffset(2026, 1, 17, 7, 0, 0, TimeSpan.Zero);
        double Morning(DateTimeOffset dayStart, int seed)
        {
            var plan = DayPlan.Create(dayStart, dayStart.AddHours(16), new PresenceOptions(), new Random(seed));
            double sum = 0;
            for (var t = dayStart; t < dayStart.AddHours(2); t += TimeSpan.FromMinutes(5))
            {
                sum += plan.Factor(t);
            }

            return sum;
        }

        var weekday = Enumerable.Range(0, 200).Average(seed => Morning(Start, seed));
        var weekend = Enumerable.Range(0, 200).Average(seed => Morning(saturday, seed));
        Assert.True(weekend < weekday * 0.7, $"weekend mornings {weekend:F1} vs weekday {weekday:F1}");
    }

    [Fact]
    public void Curve_differs_between_days()
    {
        var a = DayPlan.Create(Start, End, new PresenceOptions { MeanAwayBlocks = 0 }, new Random(1));
        var b = DayPlan.Create(Start, End, new PresenceOptions { MeanAwayBlocks = 0 }, new Random(2));
        DateTimeOffset At(int hour) => new(Start.Date.AddHours(hour), TimeSpan.Zero);
        var ratios = Enumerable.Range(9, 12).Select(h => a.Factor(At(h)) / b.Factor(At(h))).ToList();
        Assert.True(ratios.Max() / ratios.Min() > 1.05, "per-day curve jitter should change the shape, not only the level");
    }

    [Fact]
    public void Weights_follow_local_time_in_the_given_zone()
    {
        // 12:00 UTC is 07:00 in UTC-5: the zone must pick the morning weight, not lunch.
        var zone = TimeZoneInfo.CreateCustomTimeZone("test-5", TimeSpan.FromHours(-5), "test-5", "test-5");
        var start = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero);
        var options = PresenceOptions.Off with { Diurnal = true };
        var utc = DayPlan.Create(start, start.AddHours(24), options, new Random(1), TimeZoneInfo.Utc);
        var shifted = DayPlan.Create(start, start.AddHours(24), options, new Random(1), zone);
        var noon = start.AddHours(12);
        Assert.True(utc.Factor(noon) > shifted.Factor(noon) * 1.3);
    }

    [Fact]
    public void Changing_only_the_end_keeps_the_day()
    {
        var plan = DayPlan.Create(Start, End, new PresenceOptions(), new Random(5));
        var trimmed = plan.WithEnd(End.AddHours(-3));
        Assert.Equal(plan.DayMultiplier, trimmed.DayMultiplier);
        Assert.All(trimmed.Away, b => Assert.Contains(b, plan.Away));
        Assert.All(trimmed.Away, b => Assert.True(b.End <= trimmed.End));
        Assert.Equal(0, trimmed.Factor(End.AddHours(-2)));
    }

    [Fact]
    public void Scheduler_keeps_its_plan_until_the_window_changes()
    {
        var time = TestClock.At(9);
        var scheduler = new NoiseScheduler(new SchedulerOptions(), time, new Random(4));
        var plan = scheduler.CurrentPlan;
        for (var i = 0; i < 50; i++)
        {
            time.Advance(TimeSpan.FromMinutes(3));
            _ = scheduler.TryConsume();
            _ = scheduler.State;
            _ = scheduler.BreakAfterSession(3, TimeSpan.FromMinutes(1));
        }

        Assert.Same(plan, scheduler.CurrentPlan);

        Assert.True(scheduler.SetActiveHours(7, 21));
        Assert.Equal(plan!.DayMultiplier, scheduler.CurrentPlan!.DayMultiplier);
        Assert.Equal(plan.Start, scheduler.CurrentPlan.Start);
    }

    [Fact]
    public void Break_after_a_session_cut_short_by_an_away_block_is_not_inflated()
    {
        var time = TestClock.At(7);
        var scheduler = new NoiseScheduler(
            new SchedulerOptions { MaxStartJitter = TimeSpan.Zero, MaxEndJitter = TimeSpan.Zero },
            time,
            new Random(3));
        var block = scheduler.CurrentPlan!.Away[0];
        time.Advance(block.Start - time.GetLocalNow() + TimeSpan.FromMinutes(1));

        // Medium, 3 actions, neutral pacing: mean ~3 min, capped at ~5x. A 0.1 floor would allow hours.
        var longest = Enumerable.Range(0, 200).Max(_ => scheduler.BreakAfterSession(3, TimeSpan.FromSeconds(40)));
        Assert.True(longest < TimeSpan.FromMinutes(20), longest.ToString());
    }

    [Fact]
    public void Saved_allowance_does_not_fire_the_moment_a_break_ends()
    {
        var time = TestClock.At(7);
        var scheduler = new NoiseScheduler(
            new SchedulerOptions { MaxStartJitter = TimeSpan.Zero, MaxEndJitter = TimeSpan.Zero },
            time,
            new Random(3));
        var block = scheduler.CurrentPlan!.Away[0];

        // Idle (no consumption) up to the break, so the bucket is full, then step just past its end.
        time.Advance(block.Start - time.GetLocalNow() - TimeSpan.FromMinutes(1));
        _ = scheduler.State;
        time.Advance(block.End - time.GetLocalNow() + TimeSpan.FromSeconds(30));
        Assert.False(scheduler.TryConsume());
    }

    [Fact]
    public void Invalid_presence_options_are_rejected()
    {
        Assert.ThrowsAny<ArgumentException>(() => new NoiseScheduler(
            new SchedulerOptions { Presence = new PresenceOptions { MinAway = TimeSpan.FromHours(4) } },
            TestClock.At(9),
            new Random(1)));
        Assert.ThrowsAny<ArgumentException>(() => new NoiseScheduler(
            new SchedulerOptions { Presence = new PresenceOptions { MaxAwayBlocks = -1 } },
            TestClock.At(9),
            new Random(1)));
    }

    [Fact]
    public void Status_text_for_a_break()
    {
        var until = new DateTimeOffset(2026, 1, 15, 14, 20, 0, TimeSpan.Zero);
        Assert.Equal("Taking a break until 14:20", StatusText.State(false, ScheduleState.Away, true, until));
        Assert.Equal("Paused", StatusText.State(true, ScheduleState.Away, true, until));
        Assert.NotEqual(StatusText.State(false, ScheduleState.Active, true, null), StatusText.State(false, ScheduleState.OutsideHours, true, null));
    }
}
