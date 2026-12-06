namespace HarvestThis.Core.Execution;

/// <summary>
/// Lets an executor that opens further pages inside one action (a result click, same-site links)
/// go through the same politeness rules as the engine: global and per-host spacing, the hourly
/// cap and backoff. <see cref="RateLimiter"/> implements it.
/// </summary>
public interface INavigationGate
{
    /// <summary>Takes a slot for <paramref name="host"/> if one is free now.</summary>
    bool TryAcquire(string host);

    /// <summary>How long until <paramref name="host"/> may be loaded; <see cref="TimeSpan.MaxValue"/> while it's backed off for long.</summary>
    TimeSpan TimeUntilAllowed(string host);

    /// <summary>Records how a page load went, so throttling or blocking backs the host off.</summary>
    void Report(string host, ExecutionResult result);
}
