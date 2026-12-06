using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Sources;

namespace HarvestThis.Core;

/// <summary>
/// Background loop. For each session it picks a source and generates a session. Each action
/// then goes through the safety filter, the rate limiter, the scheduler's allowance and the
/// executor, with human-like gaps. After the session comes a rate-matched break.
/// </summary>
public sealed class NoiseEngine
{
    /// <summary>How long to sleep before rechecking while paused or outside active hours.</summary>
    internal static readonly TimeSpan IdlePoll = TimeSpan.FromSeconds(30);

    /// <summary>Longest wait for one host's rate limit inside a session; beyond this the action is skipped.</summary>
    internal static readonly TimeSpan MaxRateLimitWait = TimeSpan.FromSeconds(30);

    /// <summary>Sleeps are cut into chunks this long, so pause and intensity changes apply promptly.</summary>
    internal static readonly TimeSpan SleepChunk = TimeSpan.FromSeconds(5);

    private readonly IReadOnlyList<INoiseSource> _allSources;
    private volatile IReadOnlyList<INoiseSource> _sources;
    private readonly SafetyFilter _safety;
    private readonly NoiseScheduler _scheduler;
    private readonly RateLimiter _rateLimiter;
    private readonly INoiseExecutor _executor;
    private readonly TimeProvider _time;
    private readonly Random _random;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private volatile bool _isPaused;
    private volatile string? _holdReason;
    private CancellationTokenSource? _session;
    private int _controlVersion;

    public NoiseEngine(
        IReadOnlyList<INoiseSource> sources,
        SafetyFilter safety,
        NoiseScheduler scheduler,
        RateLimiter rateLimiter,
        INoiseExecutor executor,
        TimeProvider time,
        Random random,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _allSources = sources;
        _sources = sources;
        _safety = safety;
        _scheduler = scheduler;
        _rateLimiter = rateLimiter;
        _executor = executor;
        _time = time;
        _random = random;
        _delay = delay ?? ((d, ct) => Task.Delay(d, time, ct));
    }

    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (_isPaused != value)
            {
                _isPaused = value;
                Interlocked.Increment(ref _controlVersion);
                if (value)
                {
                    CancelSession();
                }
            }
        }
    }

    /// <summary>
    /// Why the machine wants decoys held ("on battery"), or null. Like <see cref="IsPaused"/>, but set
    /// by machine conditions rather than the user, so it never changes the saved Pause setting.
    /// </summary>
    public string? HoldReason
    {
        get => _holdReason;
        set
        {
            if (_holdReason != value)
            {
                _holdReason = value;
                Interlocked.Increment(ref _controlVersion);
                if (value is not null)
                {
                    CancelSession();
                }
            }
        }
    }

    public Intensity Intensity
    {
        get => _scheduler.Intensity;
        set
        {
            if (_scheduler.Intensity != value)
            {
                _scheduler.Intensity = value;
                Interlocked.Increment(ref _controlVersion);
            }
        }
    }

    public bool IsActiveTime => _scheduler.IsActiveTime();

    public ScheduleState ScheduleState => _scheduler.State;

    public DateTimeOffset? AwayUntil => _scheduler.AwayUntil;

    /// <summary>Names of all sources the engine was built with.</summary>
    public IReadOnlyList<string> AvailableSources => _allSources.Select(s => s.Name).ToList();

    /// <summary>Names of the sources currently in use.</summary>
    public IReadOnlyList<string> EnabledSources => _sources.Select(s => s.Name).ToList();

    public (int Start, int End) ActiveHours => _scheduler.ActiveHours;

    public void SetActiveHours(int startHour, int endHour)
    {
        if (_scheduler.SetActiveHours(startHour, endHour))
        {
            Interlocked.Increment(ref _controlVersion);
        }
    }

    /// <summary>Restricts the engine to the named sources. Unknown names are ignored.</summary>
    public void SetEnabledSources(IEnumerable<string> names)
    {
        var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var next = _allSources.Where(s => set.Contains(s.Name)).ToList();
        if (!next.SequenceEqual(_sources))
        {
            _sources = next;
            Interlocked.Increment(ref _controlVersion);
        }
    }

    /// <summary>Raised after each attempted action, for UI status and local logging. May fire on any thread.</summary>
    public event Action<NoiseAction, ExecutionResult>? ActionCompleted;

    /// <summary>Raised when an iteration fails unexpectedly. The loop keeps running.</summary>
    public event Action<Exception>? Faulted;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TimeSpan pause;
            try
            {
                pause = await RunOnceAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A background loop must survive any single failure; it reports it instead.
            catch (Exception ex)
            {
                try
                {
                    Faulted?.Invoke(ex);
                }
                catch (Exception)
                {
                    // A faulty handler must not stop the engine.
                }

                pause = IdlePoll;
            }
#pragma warning restore CA1031

            try
            {
                await SleepAsync(pause, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>Sleeps in chunks; returns early if pause or intensity changed meanwhile.</summary>
    internal async Task SleepAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        var version = Volatile.Read(ref _controlVersion);
        var remaining = duration;
        while (remaining > TimeSpan.Zero && Volatile.Read(ref _controlVersion) == version)
        {
            var chunk = remaining < SleepChunk ? remaining : SleepChunk;
            await _delay(chunk, cancellationToken).ConfigureAwait(false);
            remaining -= chunk;
        }
    }

    /// <summary>Runs at most one session and returns how long to wait before the next one.</summary>
    internal async Task<TimeSpan> RunOnceAsync(CancellationToken cancellationToken)
    {
        var sources = _sources;
        if (_isPaused || _holdReason is not null || sources.Count == 0 || !_scheduler.IsActiveTime())
        {
            return IdlePoll;
        }

        var started = _time.GetUtcNow();
        var session = Targeting.Weighted.Pick(_random, sources, s => s.Weight).GenerateSession(_random);
        var executed = 0;

        // Pause or a hold cancels this token, so an in-flight page, dwell or link chain stops at
        // once rather than when the action ends (guardrail 7).
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Volatile.Write(ref _session, sessionCts);
        if (StopRequested(cancellationToken))
        {
            sessionCts.Cancel(); // paused or held between the check above and publishing the token
        }

        var token = sessionCts.Token;
        try
        {
            await RunSessionAsync(session, () => executed++, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Paused or held mid-action: the session just ends.
        }
        finally
        {
            Interlocked.CompareExchange(ref _session, null, sessionCts);
        }

        return _scheduler.BreakAfterSession(executed, _time.GetUtcNow() - started);
    }

    private async Task RunSessionAsync(NoiseSession session, Action countExecuted, CancellationToken cancellationToken)
    {
        var executed = 0; // this session's actions so far, for the in-session gaps
        foreach (var action in session.Actions)
        {
            if (!_safety.IsAllowed(action))
            {
                continue;
            }

            if (executed > 0)
            {
                await _delay(_scheduler.IntraSessionGap(), cancellationToken).ConfigureAwait(false);
            }

            var host = action.Target.Host;
            if (!_rateLimiter.TryAcquire(host))
            {
                var wait = _rateLimiter.TimeUntilAllowed(host);
                if (wait > MaxRateLimitWait)
                {
                    continue;
                }

                await _delay(wait, cancellationToken).ConfigureAwait(false);
                if (StopRequested(cancellationToken) || !_rateLimiter.TryAcquire(host))
                {
                    continue;
                }
            }

            // Re-check after every wait: a pause clicked during a gap must stop the next request.
            if (StopRequested(cancellationToken) || !_scheduler.TryConsume())
            {
                break;
            }

            var result = await _executor.ExecuteAsync(action, cancellationToken).ConfigureAwait(false);
            executed++;
            countExecuted();

            // Backoff bookkeeping happens before notifying subscribers, so UI code can never skip it.
            var stopSession = false;
            if (result.Outcome is ExecutionOutcome.Throttled or ExecutionOutcome.Blocked)
            {
                var blocked = result.Outcome == ExecutionOutcome.Blocked;
                _rateLimiter.Penalize(host, result.RetryAfter, blocked);
                if (result.RespondingHost is { } responder)
                {
                    _rateLimiter.Penalize(responder, result.RetryAfter, blocked);
                }

                stopSession = true;
            }
            else if (result.Outcome == ExecutionOutcome.Success)
            {
                _rateLimiter.ReportSuccess(host);
            }

            Notify(action, result);
            if (stopSession)
            {
                break;
            }
        }
    }

    private void CancelSession()
    {
        try
        {
            Volatile.Read(ref _session)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The session ended meanwhile: nothing to stop.
        }
    }

    private void Notify(NoiseAction action, ExecutionResult result)
    {
        try
        {
            ActionCompleted?.Invoke(action, result);
        }
#pragma warning disable CA1031 // Subscriber failures (e.g. UI teardown races) must not affect the engine.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            try
            {
                Faulted?.Invoke(ex);
            }
#pragma warning disable CA1031
            catch (Exception)
#pragma warning restore CA1031
            {
                // Ignore: nothing more we can do.
            }
        }
    }

    private bool StopRequested(CancellationToken cancellationToken) =>
        _isPaused || _holdReason is not null || cancellationToken.IsCancellationRequested;
}
