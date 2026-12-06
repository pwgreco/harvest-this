using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Settings;
using HarvestThis.Core.Sources;

namespace HarvestThis.Core.Tests.Settings;

public class SettingsApplierTests
{
    private sealed class FakeAutostart : IAutostart
    {
        public bool IsEnabled { get; private set; }

        public int Writes { get; private set; }

        public void SetEnabled(bool enabled)
        {
            IsEnabled = enabled;
            Writes++;
        }
    }

    private sealed class NamedSource(string name) : INoiseSource
    {
        public string Name => name;

        public NoiseSession GenerateSession(Random random) => new("t", []);
    }

    private sealed class NoopExecutor : INoiseExecutor
    {
        public Task<ExecutionResult> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken) =>
            Task.FromResult(new ExecutionResult(ExecutionOutcome.Success));
    }

    private static NoiseEngine Engine()
    {
        var time = TestClock.At(12);
        return new NoiseEngine(
            [new NamedSource("search"), new NamedSource("cookies")],
            new SafetyFilter([]),
            new NoiseScheduler(new SchedulerOptions(), time, new Random(0)),
            new RateLimiter(time),
            new NoopExecutor(),
            time,
            new Random(0));
    }

    [Fact]
    public void Applies_everything_to_the_engine()
    {
        var engine = Engine();
        SettingsApplier.Apply(
            new AppSettings { Intensity = Intensity.Low, ActiveStartHour = 9, ActiveEndHour = 17, EnabledModules = ["cookies"], Paused = true },
            engine,
            null);

        Assert.Equal(Intensity.Low, engine.Intensity);
        Assert.Equal((9, 17), engine.ActiveHours);
        Assert.Equal(["cookies"], engine.EnabledSources);
        Assert.True(engine.IsPaused);
        Assert.Equal(["search", "cookies"], engine.AvailableSources);
    }

    [Fact]
    public void Autostart_is_always_synced_so_stale_entries_get_repaired_or_removed()
    {
        var autostart = new FakeAutostart();
        var engine = Engine();
        SettingsApplier.Apply(new AppSettings { StartWithWindows = true }, engine, autostart);
        Assert.True(autostart.IsEnabled);
        SettingsApplier.Apply(new AppSettings { StartWithWindows = false }, engine, autostart);
        Assert.False(autostart.IsEnabled);
        Assert.Equal(2, autostart.Writes);
    }

    [Fact]
    public void Null_autostart_is_left_untouched() =>
        SettingsApplier.Apply(new AppSettings { StartWithWindows = true }, Engine(), null);

    [Fact]
    public void Pausing_happens_before_other_changes_and_resuming_after()
    {
        var engine = Engine();
        var order = new List<string>();
        var spy = new SpyAutostart(() => order.Add($"autostart paused={engine.IsPaused}"));

        SettingsApplier.Apply(new AppSettings { Paused = true, Intensity = Intensity.Low }, engine, spy);
        Assert.Equal(["autostart paused=True"], order);

        order.Clear();
        engine.IsPaused = true;
        SettingsApplier.Apply(new AppSettings { Paused = false, Intensity = Intensity.High }, engine, spy);
        Assert.False(engine.IsPaused);
        Assert.Equal(Intensity.High, engine.Intensity);
    }

    private sealed class SpyAutostart(Action onSet) : IAutostart
    {
        public bool IsEnabled => false;

        public void SetEnabled(bool enabled) => onSet();
    }

    [Fact]
    public void Enabled_sources_ignore_unknown_names_and_case()
    {
        var engine = Engine();
        engine.SetEnabledSources(["SEARCH", "nope"]);
        Assert.Equal(["search"], engine.EnabledSources);
    }

    [Fact]
    public async Task Disabling_all_modules_idles_the_engine()
    {
        var engine = Engine();
        engine.SetEnabledSources([]);
        Assert.Equal(NoiseEngine.IdlePoll, await engine.RunOnceAsync(CancellationToken.None));
    }
}
