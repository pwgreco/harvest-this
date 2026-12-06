using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Sources;
using Microsoft.Extensions.Time.Testing;

namespace HarvestThis.Core.Tests;

public class NoiseEngineTests
{
    private sealed class FakeSource(string query) : INoiseSource
    {
        public string Name => "fake";

        public NoiseAction Generate(Random random) =>
            new(NoiseKind.Search, new Uri($"https://search.example/?q={Uri.EscapeDataString(query)}"), Name, query);
    }

    private sealed class RecordingExecutor(ExecutionOutcome outcome) : INoiseExecutor
    {
        public List<NoiseAction> Executed { get; } = [];

        public Task<ExecutionOutcome> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken)
        {
            Executed.Add(action);
            return Task.FromResult(outcome);
        }
    }

    private static (NoiseEngine Engine, RecordingExecutor Executor, FakeTimeProvider Time) Build(
        string query, ExecutionOutcome outcome = ExecutionOutcome.Success)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        var random = new Random(0);
        var executor = new RecordingExecutor(outcome);
        var engine = new NoiseEngine(
            [new FakeSource(query)],
            new SafetyFilter(["casino"]),
            new NoiseScheduler(new SchedulerOptions(), time, random),
            new RateLimiter(time),
            executor,
            time,
            random);
        return (engine, executor, time);
    }

    [Fact]
    public async Task Executes_allowed_action()
    {
        var (engine, executor, _) = Build("knitting patterns");
        Assert.Equal(ExecutionOutcome.Success, await engine.TickAsync(CancellationToken.None));
        Assert.Single(executor.Executed);
    }

    [Fact]
    public async Task Never_executes_blocked_action()
    {
        var (engine, executor, _) = Build("casino");
        Assert.Null(await engine.TickAsync(CancellationToken.None));
        Assert.Empty(executor.Executed);
    }

    [Fact]
    public async Task Does_nothing_while_paused()
    {
        var (engine, executor, _) = Build("knitting patterns");
        engine.IsPaused = true;
        Assert.Null(await engine.TickAsync(CancellationToken.None));
        Assert.Empty(executor.Executed);
    }

    [Fact]
    public async Task Throttled_host_is_backed_off()
    {
        var (engine, executor, time) = Build("knitting patterns", ExecutionOutcome.Throttled);
        await engine.TickAsync(CancellationToken.None);

        time.Advance(TimeSpan.FromMinutes(1)); // normal per-host spacing has elapsed, backoff has not
        Assert.Null(await engine.TickAsync(CancellationToken.None));
        Assert.Single(executor.Executed);
    }
}
