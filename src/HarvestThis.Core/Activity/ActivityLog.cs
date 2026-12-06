using HarvestThis.Core.Execution;

namespace HarvestThis.Core.Activity;

/// <summary>One decoy action as shown to the user.</summary>
public sealed record ActivityEntry(
    DateTimeOffset At,
    string Source,
    NoiseKind Kind,
    string? Query,
    string Host,
    ExecutionOutcome Outcome);

/// <summary>Today's counts, by outcome.</summary>
public sealed record ActivityTotals(int Succeeded, int Throttled, int Blocked, int Failed)
{
    public int Total => Succeeded + Throttled + Blocked + Failed;
}

/// <summary>
/// In-memory record of recent decoy actions and today's totals, so the user can see the app
/// working. It holds decoy actions only, never the user's real activity (guardrail 6). It is not
/// written to disk: per the storage decision, a persisted action log must be encrypted (state.db, M5).
/// Thread-safe. The engine writes from a background thread and the UI reads snapshots.
/// </summary>
public sealed class ActivityLog
{
    public const int DefaultCapacity = 500;

    private readonly TimeProvider _time;
    private readonly int _capacity;
    private readonly LinkedList<ActivityEntry> _recent = new();
    private readonly Lock _lock = new();
    private DateOnly _day;
    private int _succeeded, _throttled, _blocked, _failed;
    private string? _lastFault;
    private DateTimeOffset? _lastFaultAt;
    private long _version;

    public ActivityLog(TimeProvider time, int capacity = DefaultCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _time = time;
        _capacity = capacity;
        _day = TodayDate();
    }

    /// <summary>Raised after every change. May fire on any thread; UI code must marshal. Handler exceptions are swallowed.</summary>
    public event Action? Changed;

    /// <summary>Increments on every change, so readers can skip work when nothing changed.</summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>Wires this log to an engine's events.</summary>
    public void Attach(NoiseEngine engine)
    {
        engine.ActionCompleted += (action, result) => Record(action, result.Outcome);
        engine.Faulted += RecordFault;
    }

    public void Record(NoiseAction action, ExecutionOutcome outcome)
    {
        lock (_lock)
        {
            RollDayLocked();
            _recent.AddFirst(new ActivityEntry(
                _time.GetLocalNow(), action.SourceName, action.Kind, action.Query, action.Target.Host, outcome));
            if (_recent.Count > _capacity)
            {
                _recent.RemoveLast();
            }

            switch (outcome)
            {
                case ExecutionOutcome.Success: _succeeded++; break;
                case ExecutionOutcome.Throttled: _throttled++; break;
                case ExecutionOutcome.Blocked: _blocked++; break;
                default: _failed++; break;
            }
        }

        Interlocked.Increment(ref _version);
        RaiseChanged();
    }

    /// <summary>Records an unexpected engine error, as its type and message only.</summary>
    public void RecordFault(Exception exception)
    {
        lock (_lock)
        {
            _lastFault = $"{exception.GetType().Name}: {exception.Message}";
            _lastFaultAt = _time.GetLocalNow();
        }

        Interlocked.Increment(ref _version);
        RaiseChanged();
    }

    /// <summary>Recent entries, newest first.</summary>
    public IReadOnlyList<ActivityEntry> Recent()
    {
        lock (_lock)
        {
            return [.. _recent];
        }
    }

    public ActivityTotals Today()
    {
        lock (_lock)
        {
            RollDayLocked();
            return new ActivityTotals(_succeeded, _throttled, _blocked, _failed);
        }
    }

    public ActivityEntry? Last()
    {
        lock (_lock)
        {
            return _recent.First?.Value;
        }
    }

    public (string Message, DateTimeOffset At)? LastFault()
    {
        lock (_lock)
        {
            return _lastFault is null ? null : (_lastFault, _lastFaultAt!.Value);
        }
    }

    private void RaiseChanged()
    {
        if (Changed is not { } handlers)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<Action>())
        {
            try
            {
                handler();
            }
#pragma warning disable CA1031 // One faulty subscriber must not break the writer (the engine thread) or other subscribers.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }

    private DateOnly TodayDate() => DateOnly.FromDateTime(_time.GetLocalNow().DateTime);

    private void RollDayLocked()
    {
        var today = TodayDate();
        if (today != _day)
        {
            _day = today;
            _succeeded = _throttled = _blocked = _failed = 0;
        }
    }
}
