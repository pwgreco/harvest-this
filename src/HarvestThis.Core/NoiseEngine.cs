using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Sources;

namespace HarvestThis.Core;

/// <summary>Background loop: source → safety filter → scheduler → rate limiter → executor.</summary>
public sealed class NoiseEngine(
    IReadOnlyList<INoiseSource> sources,
    SafetyFilter safety,
    NoiseScheduler scheduler,
    RateLimiter rateLimiter,
    INoiseExecutor executor,
    TimeProvider time,
    Random random)
{
    public bool IsPaused { get; set; }

    /// <summary>Raised after each attempted action, for UI status and local logging.</summary>
    public event Action<NoiseAction, ExecutionOutcome>? ActionCompleted;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(scheduler.NextDelay(), time, cancellationToken).ConfigureAwait(false);
            await TickAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>One iteration of the loop, without the wait. Returns the outcome, or null if nothing ran.</summary>
    internal async Task<ExecutionOutcome?> TickAsync(CancellationToken cancellationToken)
    {
        if (IsPaused || sources.Count == 0)
        {
            return null;
        }

        var action = sources[random.Next(sources.Count)].Generate(random);
        if (!safety.IsAllowed(action) || !rateLimiter.TryAcquire(action.Target.Host) || !scheduler.TryConsume())
        {
            return null;
        }

        var outcome = await executor.ExecuteAsync(action, cancellationToken).ConfigureAwait(false);
        if (outcome == ExecutionOutcome.Throttled)
        {
            rateLimiter.Penalize(action.Target.Host);
        }
        else if (outcome == ExecutionOutcome.Success)
        {
            rateLimiter.ReportSuccess(action.Target.Host);
        }

        ActionCompleted?.Invoke(action, outcome);
        return outcome;
    }
}
