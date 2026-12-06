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
/// working. It holds decoy actions only, never the user's real activity (guardrail 6). It doesn't
/// touch disk itself: the Tray saves each <see cref="Recorded"/> entry to the encrypted state.db
/// and calls <see cref="Restore"/> at startup.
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

    /// <summary>Raised with each new entry (for persistence). Same threading rules as <see cref="Changed"/>.</summary>
    public event Action<ActivityEntry>? Recorded;

    /// <summary>Increments on every change, so readers can skip work when nothing changed.</summary>
    public long Version => Interlocked.Read(ref _version);

    /// <summary>Wires this log to an engine's events.</summary>
    public void Attach(NoiseEngine engine)
    {
        engine.ActionCompleted += (action, result) =>
        {
            Record(action, result.Outcome);
            foreach (var page in result.FollowedPages ?? [])
            {
                // Each page a browser decoy clicked through to is its own visit.
                Record(new NoiseAction(NoiseKind.Visit, page, action.SourceName, PersonaId: action.PersonaId), ExecutionOutcome.Success);
            }

            foreach (var host in result.PrefetchedHosts ?? [])
            {
                // DNS prefetch hints on those pages (module 5): logged as lookups by the "dns" module.
                Record(new NoiseAction(NoiseKind.Dns, new Uri($"https://{host}/"), DnsPrefetch.ModuleName, PersonaId: action.PersonaId), ExecutionOutcome.Success);
            }
        };
        engine.Faulted += RecordFault;
    }

    public void Record(NoiseAction action, ExecutionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(action);
        var entry = new ActivityEntry(_time.GetLocalNow(), action.SourceName, action.Kind, action.Query, action.Target.Host, outcome);
        lock (_lock)
        {
            RollDayLocked();
            AddLocked(entry);
        }

        Interlocked.Increment(ref _version);
        Raise(Recorded, entry);
        RaiseChanged();
    }

    /// <summary>
    /// Loads entries saved by an earlier run (any order); call it before recording starts. Pass all
    /// of today's entries for correct totals: only the newest <c>capacity</c> stay listed. Today's entries count towards today's
    /// totals. Doesn't raise <see cref="Recorded"/>, so they aren't saved twice.
    /// </summary>
    public void Restore(IEnumerable<ActivityEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_lock)
        {
            RollDayLocked();
            foreach (var entry in entries.OrderBy(e => e.At))
            {
                AddLocked(entry);
            }
        }

        Interlocked.Increment(ref _version);
        RaiseChanged();
    }

    private void AddLocked(ActivityEntry entry)
    {
        _recent.AddFirst(entry);
        if (_recent.Count > _capacity)
        {
            _recent.RemoveLast();
        }

        if (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(entry.At, _time.LocalTimeZone).DateTime) != _day)
        {
            return; // an older day: listed, but not in today's totals
        }

        switch (entry.Outcome)
        {
            case ExecutionOutcome.Success: _succeeded++; break;
            case ExecutionOutcome.Throttled: _throttled++; break;
            case ExecutionOutcome.Blocked: _blocked++; break;
            default: _failed++; break;
        }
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

    private static void Raise(Action<ActivityEntry>? handlers, ActivityEntry entry)
    {
        foreach (var handler in handlers?.GetInvocationList().Cast<Action<ActivityEntry>>() ?? [])
        {
            try
            {
                handler(entry);
            }
#pragma warning disable CA1031 // A failing save must not break the engine thread.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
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

    private DateOnly TodayDate() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).DateTime);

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
