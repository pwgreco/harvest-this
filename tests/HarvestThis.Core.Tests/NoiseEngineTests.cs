using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Sources;
using Microsoft.Extensions.Time.Testing;

namespace HarvestThis.Core.Tests;

public class NoiseEngineTests
{
    private sealed class FakeSource(params string[] queries) : INoiseSource
    {
        public string Name => "fake";

        public NoiseSession GenerateSession(Random random) => new(
            "topic",
            queries.Select(q => new NoiseAction(
                NoiseKind.Search, new Uri($"https://search.example/?q={Uri.EscapeDataString(q)}"), Name, q)).ToList());
    }

    private sealed class WeightedSource(string name, double weight) : INoiseSource
    {
        public string Name => name;

        public double Weight => weight;

        public NoiseSession GenerateSession(Random random) =>
            new("topic", [new NoiseAction(NoiseKind.Visit, new Uri($"https://{name}.example/"), name)]);
    }

    private sealed class RecordingExecutor(params ExecutionResult[] results) : INoiseExecutor
    {
        public List<NoiseAction> Executed { get; } = [];

        public Func<NoiseAction, ExecutionResult>? Override { get; set; }

        /// <summary>Runs while the action is "in flight", with the token the engine passed.</summary>
        public Func<CancellationToken, Task>? During { get; set; }

        public async Task<ExecutionResult> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken)
        {
            var result = Override?.Invoke(action)
                ?? (results.Length == 0 ? new ExecutionResult(ExecutionOutcome.Success) : results[Math.Min(Executed.Count, results.Length - 1)]);
            Executed.Add(action);
            if (During is { } during)
            {
                await during(cancellationToken);
            }

            return result;
        }
    }

    private sealed record Rig(NoiseEngine Engine, RecordingExecutor Executor, FakeTimeProvider Time, List<TimeSpan> Delays, RateLimiter Limiter)
    {
        public Action? OnDelay { get; set; }
    }

    /// <summary>Builds an engine whose delays advance the fake clock instantly.</summary>
    private static Rig Build(INoiseSource source, RecordingExecutor? executor = null, int hour = 12, Intensity intensity = Intensity.Max)
    {
        var time = TestClock.At(hour);
        var random = new Random(0);
        executor ??= new RecordingExecutor();
        var delays = new List<TimeSpan>();
        var limiter = new RateLimiter(time);
        Rig? rig = null;
        var options = new SchedulerOptions { Intensity = intensity, MaxStartJitter = TimeSpan.Zero, MaxEndJitter = TimeSpan.Zero, Presence = PresenceOptions.Off };
        var engine = new NoiseEngine(
            [source],
            new SafetyFilter(["casino"]),
            new NoiseScheduler(options, time, random),
            limiter,
            executor,
            time,
            random,
            delay: (d, _) =>
            {
                delays.Add(d);
                time.Advance(d);
                rig!.OnDelay?.Invoke();
                return Task.CompletedTask;
            });
        rig = new Rig(engine, executor, time, delays, limiter);
        return rig;
    }

    [Fact]
    public async Task Runs_a_whole_session_with_gaps_between_actions()
    {
        var rig = Build(new FakeSource("a", "b", "c"));
        rig.Time.Advance(TimeSpan.FromMinutes(5)); // build up allowance

        var pause = await rig.Engine.RunOnceAsync(CancellationToken.None);

        Assert.Equal(["a", "b", "c"], rig.Executor.Executed.Select(a => a.Query));
        Assert.Equal(2, rig.Delays.Count); // gaps between the 3 actions
        Assert.True(rig.Delays.Sum(d => d.TotalSeconds) >= 30, "per-host spacing (15 s) must separate same-host requests");
        Assert.True(pause >= IntensityProfile.TopicSwitchPause(Intensity.Max));
    }

    [Fact]
    public async Task Skips_blocked_actions_but_runs_the_rest()
    {
        var rig = Build(new FakeSource("casino", "knitting"));
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        await rig.Engine.RunOnceAsync(CancellationToken.None);
        Assert.Equal(["knitting"], rig.Executor.Executed.Select(a => a.Query));
    }

    [Fact]
    public async Task Does_nothing_while_paused_or_outside_active_hours()
    {
        var paused = Build(new FakeSource("a"));
        paused.Engine.IsPaused = true;
        Assert.Equal(NoiseEngine.IdlePoll, await paused.Engine.RunOnceAsync(CancellationToken.None));
        Assert.Empty(paused.Executor.Executed);

        var night = Build(new FakeSource("a"), hour: 3);
        Assert.Equal(NoiseEngine.IdlePoll, await night.Engine.RunOnceAsync(CancellationToken.None));
        Assert.Empty(night.Executor.Executed);
    }

    [Fact]
    public async Task Does_nothing_while_held_and_stops_a_session_when_a_hold_starts()
    {
        var held = Build(new FakeSource("a"));
        held.Engine.HoldReason = "on battery";
        Assert.False(held.Engine.IsPaused); // a hold never touches the user's Pause
        Assert.Equal(NoiseEngine.IdlePoll, await held.Engine.RunOnceAsync(CancellationToken.None));
        Assert.Empty(held.Executor.Executed);

        held.Engine.HoldReason = null;
        held.Time.Advance(TimeSpan.FromMinutes(5));
        await held.Engine.RunOnceAsync(CancellationToken.None);
        Assert.Single(held.Executor.Executed);

        var rig = Build(new FakeSource("a", "b", "c"));
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        rig.OnDelay = () => rig.Engine.HoldReason = "metered connection";
        await rig.Engine.RunOnceAsync(CancellationToken.None);
        Assert.Single(rig.Executor.Executed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_hold_or_pause_cancels_the_action_in_flight(bool hold)
    {
        var executor = new RecordingExecutor();
        var rig = Build(new FakeSource("a", "b"), executor);
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        var notified = 0;
        rig.Engine.ActionCompleted += (_, _) => notified++;
        executor.During = async token =>
        {
            if (hold)
            {
                rig.Engine.HoldReason = "on battery";
            }
            else
            {
                rig.Engine.IsPaused = true;
            }

            Assert.True(token.IsCancellationRequested);
            await Task.Delay(Timeout.Infinite, token); // a dwell or link chain still running
        };

        await rig.Engine.RunOnceAsync(CancellationToken.None); // returns: the session just ends
        Assert.Single(executor.Executed);
        Assert.Equal(0, notified);

        // The next session after the hold lifts gets a fresh token.
        executor.During = token =>
        {
            Assert.False(token.IsCancellationRequested);
            return Task.CompletedTask;
        };
        rig.Engine.HoldReason = null;
        rig.Engine.IsPaused = false;
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        await rig.Engine.RunOnceAsync(CancellationToken.None);
        Assert.Equal(3, executor.Executed.Count);
    }

    [Fact]
    public async Task App_shutdown_still_throws_out_of_a_session()
    {
        var executor = new RecordingExecutor { During = token => Task.Delay(Timeout.Infinite, token) };
        var rig = Build(new FakeSource("a"), executor);
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Engine.RunOnceAsync(cts.Token));
    }

    [Fact]
    public async Task Sleep_ends_early_when_a_hold_changes()
    {
        var rig = Build(new FakeSource("a"));
        var start = rig.Time.GetUtcNow();
        rig.OnDelay = () => rig.Engine.HoldReason = "on battery";
        await rig.Engine.SleepAsync(TimeSpan.FromMinutes(10), CancellationToken.None);
        Assert.True(rig.Time.GetUtcNow() - start < TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task Stops_session_when_allowance_runs_out()
    {
        var rig = Build(new FakeSource("a", "b", "c"), intensity: Intensity.Low);
        // Only the initial token; gaps of 6-45 s at 12/hour refill ~0.002-0.15 tokens.
        await rig.Engine.RunOnceAsync(CancellationToken.None);
        Assert.Single(rig.Executor.Executed);
    }

    [Fact]
    public async Task Throttled_host_ends_session_and_is_backed_off()
    {
        var rig = Build(new FakeSource("a", "b"), new RecordingExecutor(new ExecutionResult(ExecutionOutcome.Throttled)));
        rig.Time.Advance(TimeSpan.FromMinutes(5));

        await rig.Engine.RunOnceAsync(CancellationToken.None);
        Assert.Single(rig.Executor.Executed);

        rig.Time.Advance(TimeSpan.FromSeconds(30));
        await rig.Engine.RunOnceAsync(CancellationToken.None);
        Assert.Single(rig.Executor.Executed); // still backed off (2 min), wait > 30 s so skipped
    }

    [Fact]
    public async Task Long_run_rate_matches_intensity()
    {
        var rig = Build(new FakeSource("a", "b"), intensity: Intensity.Medium, hour: 8);
        var end = rig.Time.GetUtcNow() + TimeSpan.FromHours(10);
        while (rig.Time.GetUtcNow() < end)
        {
            var pause = await rig.Engine.RunOnceAsync(CancellationToken.None);
            rig.Time.Advance(pause);
        }

        Assert.InRange(rig.Executor.Executed.Count, 60 * 10 * 0.8, 60 * 10 * 1.05);
    }

    [Fact]
    public async Task Pause_during_a_gap_stops_the_next_request()
    {
        var rig = Build(new FakeSource("a", "b", "c"));
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        rig.OnDelay = () => rig.Engine.IsPaused = true;

        await rig.Engine.RunOnceAsync(CancellationToken.None);
        Assert.Single(rig.Executor.Executed);
    }

    [Fact]
    public async Task Blocked_host_and_redirect_target_are_backed_off_hard()
    {
        var rig = Build(
            new FakeSource("a"),
            new RecordingExecutor(new ExecutionResult(ExecutionOutcome.Blocked, null, "sorry.example")));
        rig.Time.Advance(TimeSpan.FromMinutes(5));

        await rig.Engine.RunOnceAsync(CancellationToken.None);
        Assert.True(rig.Limiter.TimeUntilAllowed("search.example") >= TimeSpan.FromMinutes(29));
        Assert.True(rig.Limiter.TimeUntilAllowed("sorry.example") >= TimeSpan.FromMinutes(29));
    }

    [Fact]
    public async Task Retry_after_from_server_is_honored()
    {
        var rig = Build(
            new FakeSource("a"),
            new RecordingExecutor(new ExecutionResult(ExecutionOutcome.Throttled, TimeSpan.FromHours(1))));
        rig.Time.Advance(TimeSpan.FromMinutes(5));

        await rig.Engine.RunOnceAsync(CancellationToken.None);
        Assert.True(rig.Limiter.TimeUntilAllowed("search.example") >= TimeSpan.FromMinutes(59));
    }

    [Fact]
    public async Task Run_loop_survives_executor_exceptions()
    {
        var rig = Build(new FakeSource("a"));
        var calls = 0;
        rig.Executor.Override = _ => ++calls == 1 ? throw new InvalidOperationException("boom") : new ExecutionResult(ExecutionOutcome.Success);
        var faults = new List<Exception>();
        rig.Engine.Faulted += faults.Add;

        using var cts = new CancellationTokenSource();
        rig.Engine.ActionCompleted += (_, _) => cts.Cancel(); // stop after the first successful action
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        await rig.Engine.RunAsync(cts.Token);

        Assert.Single(faults);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Throwing_subscriber_cannot_skip_backoff()
    {
        var rig = Build(new FakeSource("a"), new RecordingExecutor(new ExecutionResult(ExecutionOutcome.Throttled)));
        rig.Engine.ActionCompleted += (_, _) => throw new InvalidOperationException("ui teardown");
        rig.Time.Advance(TimeSpan.FromMinutes(5));

        await rig.Engine.RunOnceAsync(CancellationToken.None);
        Assert.True(rig.Limiter.TimeUntilAllowed("search.example") >= TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Activity_log_attached_to_engine_records_actions_and_faults()
    {
        var rig = Build(new FakeSource("a", "b"));
        var log = new HarvestThis.Core.Activity.ActivityLog(rig.Time);
        log.Attach(rig.Engine);
        rig.Time.Advance(TimeSpan.FromMinutes(5));

        await rig.Engine.RunOnceAsync(CancellationToken.None);
        Assert.Equal(["b", "a"], log.Recent().Select(e => e.Query));
        Assert.Equal(2, log.Today().Succeeded);

        rig.Executor.Override = _ => throw new InvalidOperationException("boom");
        using var cts = new CancellationTokenSource();
        log.Changed += () => cts.Cancel();
        await rig.Engine.RunAsync(cts.Token);
        Assert.Contains("boom", log.LastFault()!.Value.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Setting_unchanged_values_does_not_cut_sleep_short()
    {
        var rig = Build(new FakeSource("a"));
        var start = rig.Time.GetUtcNow();
        rig.OnDelay = () =>
        {
            rig.Engine.Intensity = rig.Engine.Intensity;
            rig.Engine.IsPaused = false;
            rig.Engine.SetEnabledSources(["fake"]);
        };

        await rig.Engine.SleepAsync(TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal(TimeSpan.FromMinutes(1), rig.Time.GetUtcNow() - start);
    }

    [Fact]
    public async Task Sleep_ends_early_when_intensity_changes()
    {
        var rig = Build(new FakeSource("a"));
        var start = rig.Time.GetUtcNow();
        rig.OnDelay = () =>
        {
            if (rig.Time.GetUtcNow() - start >= TimeSpan.FromSeconds(10))
            {
                rig.Engine.Intensity = Intensity.Low;
            }
        };

        await rig.Engine.SleepAsync(TimeSpan.FromMinutes(20), CancellationToken.None);
        Assert.True(rig.Time.GetUtcNow() - start <= TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Activity_log_records_each_prefetched_host_as_a_dns_lookup()
    {
        var executor = new RecordingExecutor(new ExecutionResult(
            ExecutionOutcome.Success, FollowedPages: [new Uri("https://www.rei.com/a")], PrefetchedHosts: ["en.wikipedia.org", "www.etsy.com"]));
        var rig = Build(new FakeSource("a"), executor);
        var log = new HarvestThis.Core.Activity.ActivityLog(rig.Time);
        log.Attach(rig.Engine);
        rig.Time.Advance(TimeSpan.FromMinutes(5));

        await rig.Engine.RunOnceAsync(CancellationToken.None);

        var dns = log.Recent().Where(e => e.Kind == NoiseKind.Dns).ToList();
        Assert.Equal(["www.etsy.com", "en.wikipedia.org"], dns.Select(e => e.Host)); // newest first
        Assert.All(dns, e => Assert.Equal(DnsPrefetch.ModuleName, e.Source));
        Assert.Equal(4, log.Recent().Count);
    }

    [Fact]
    public async Task Activity_log_records_each_followed_page_as_a_visit()
    {
        var executor = new RecordingExecutor(new ExecutionResult(
            ExecutionOutcome.Success, FollowedPages: [new Uri("https://www.rei.com/a"), new Uri("https://www.rei.com/b")]));
        var rig = Build(new FakeSource("a"), executor);
        var log = new HarvestThis.Core.Activity.ActivityLog(rig.Time);
        log.Attach(rig.Engine);
        rig.Time.Advance(TimeSpan.FromMinutes(5));

        await rig.Engine.RunOnceAsync(CancellationToken.None);

        var recent = log.Recent();
        Assert.Equal(3, recent.Count);
        Assert.Equal(["www.rei.com", "www.rei.com", "search.example"], recent.Select(e => e.Host));
        Assert.All(recent.Take(2), e =>
        {
            Assert.Equal(NoiseKind.Visit, e.Kind);
            Assert.Equal("fake", e.Source);
            Assert.Null(e.Query);
        });
        Assert.Equal(3, log.Today().Succeeded);
    }

    [Fact]
    public async Task Sessions_are_split_by_source_weight()
    {
        var time = TestClock.At(12);
        var engine = new NoiseEngine(
            [new WeightedSource("heavy", 0.8), new WeightedSource("light", 0.2)],
            new SafetyFilter(["casino"]),
            new NoiseScheduler(new SchedulerOptions { Intensity = Intensity.Max, Presence = PresenceOptions.Off }, time, new Random(0)),
            new RateLimiter(time) { GlobalMinSpacing = TimeSpan.Zero, PerHostMinSpacing = TimeSpan.Zero, PerHostHourlyCap = int.MaxValue },
            new RecordingExecutor(),
            time,
            new Random(1),
            delay: (d, _) => { time.Advance(d); return Task.CompletedTask; });
        var counts = new Dictionary<string, int>();
        engine.ActionCompleted += (a, _) => counts[a.SourceName] = counts.GetValueOrDefault(a.SourceName) + 1;
        for (var i = 0; i < 1000; i++)
        {
            time.Advance(TimeSpan.FromMinutes(5));
            await engine.RunOnceAsync(CancellationToken.None);
        }

        var heavy = counts.GetValueOrDefault("heavy") / (double)(counts.GetValueOrDefault("heavy") + counts.GetValueOrDefault("light"));
        Assert.InRange(heavy, 0.75, 0.85);
    }
}
