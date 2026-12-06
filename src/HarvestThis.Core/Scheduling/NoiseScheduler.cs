namespace HarvestThis.Core.Scheduling;

/// <summary>
/// Decides when decoy actions may happen. Activity comes in sessions: a short burst on one topic,
/// then a break sized so the long-run average matches the <see cref="Intensity"/> rate.
/// A token bucket enforces the rate. It fills only during active time, saves at most one hour of
/// allowance, resets at the start of each active window, and so caps any clock hour at about
/// twice the rate. Each day's window start and end are jittered so the edges vary.
/// Within the window, a <see cref="DayPlan"/> shapes the rate: a diurnal curve, a per-day volume
/// multiplier and a few away blocks. Intensity is the daily mean, not a flat hourly rate.
/// The rates and caps follow fauxx's documented design.
/// </summary>
public sealed class NoiseScheduler
{
    private readonly SchedulerOptions _options;
    private readonly TimeProvider _time;
    private readonly Random _random;
    private readonly Lock _lock = new();

    private Intensity _intensity;
    private int _startHour;
    private int _endHour;
    private double _tokens;
    private DateTimeOffset _lastRefill;
    private DateTime _windowKey = DateTime.MinValue; // local wall-clock start, so DST shifts don't look like a new window
    private TimeSpan _startJitter;
    private TimeSpan _endJitter;
    private DateTimeOffset _hourStart;
    private int _usedThisHour;
    private DayPlan? _plan;

    public NoiseScheduler(SchedulerOptions options, TimeProvider time, Random random)
    {
        options.Validate();
        _options = options;
        _time = time;
        _random = random;
        _intensity = options.Intensity;
        _startHour = options.ActiveStartHour;
        _endHour = options.ActiveEndHour;
        _lastRefill = time.GetLocalNow();
        lock (_lock)
        {
            ActiveWindowLocked(_lastRefill); // register the current window so its allowance starts now
        }
    }

    public Intensity Intensity
    {
        get { lock (_lock) { return _intensity; } }
        set
        {
            lock (_lock)
            {
                Refill(_time.GetLocalNow());
                _intensity = value;
                _tokens = Math.Min(_tokens, Rate);
            }
        }
    }

    private int Rate => IntensityProfile.ActionsPerHour(_intensity);

    public (int Start, int End) ActiveHours
    {
        get { lock (_lock) { return (_startHour, _endHour); } }
    }

    /// <summary>
    /// Changes active hours at runtime. Returns false if nothing changed. If only the end hour changes,
    /// the current window (allowance, hourly count, jitter) is kept. A new start hour starts a new window.
    /// </summary>
    public bool SetActiveHours(int startHour, int endHour)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startHour);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(startHour, 23);
        ArgumentOutOfRangeException.ThrowIfNegative(endHour);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(endHour, 23);
        lock (_lock)
        {
            if (startHour == _startHour && endHour == _endHour)
            {
                return false;
            }

            var startChanged = startHour != _startHour;
            _startHour = startHour;
            _endHour = endHour;
            if (startChanged)
            {
                _windowKey = DateTime.MinValue;
            }

            ActiveWindowLocked(_time.GetLocalNow());
            return true;
        }
    }

    public bool IsActiveTime() => State == ScheduleState.Active;

    public ScheduleState State
    {
        get
        {
            lock (_lock)
            {
                var now = _time.GetLocalNow();
                return ActiveWindowLocked(now) is null ? ScheduleState.OutsideHours
                    : _plan?.IsAway(now) == true ? ScheduleState.Away
                    : ScheduleState.Active;
            }
        }
    }

    /// <summary>When the current away block ends, or null if not away.</summary>
    public DateTimeOffset? AwayUntil
    {
        get
        {
            lock (_lock)
            {
                var now = _time.GetLocalNow();
                return ActiveWindowLocked(now) is null ? null : _plan?.AwayUntil(now);
            }
        }
    }

    /// <summary>The current day's plan (for diagnostics and tests).</summary>
    public DayPlan? CurrentPlan
    {
        get { lock (_lock) { return _plan; } }
    }

    /// <summary>Returns true and spends one action of allowance if an action may run now.</summary>
    public bool TryConsume()
    {
        lock (_lock)
        {
            var now = _time.GetLocalNow();
            if (!Refill(now) || _plan?.IsAway(now) == true)
            {
                return false;
            }

            if (now - _hourStart >= TimeSpan.FromHours(1) || now < _hourStart)
            {
                _hourStart = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Offset);
                _usedThisHour = 0;
            }

            if (_tokens < 1 || _usedThisHour >= 2 * Rate)
            {
                return false;
            }

            _tokens -= 1;
            _usedThisHour++;
            return true;
        }
    }

    /// <summary>Gap between actions inside one session: lognormal, resampled (not clamped) into bounds.</summary>
    public TimeSpan IntraSessionGap()
    {
        lock (_lock)
        {
            for (var i = 0; i < 20; i++)
            {
                var gap = LogNormal(_options.IntraSessionMedian, _options.IntraSessionSigma);
                if (gap >= _options.MinIntraSessionGap && gap <= _options.MaxIntraSessionGap)
                {
                    return gap;
                }
            }

            return _options.IntraSessionMedian;
        }
    }

    /// <summary>
    /// Break after a session of <paramref name="actions"/> actions that took <paramref name="elapsed"/>.
    /// The pause is the topic-switch floor plus an exponential, with the mean chosen so the
    /// long-run rate matches the intensity. Adding the floor, rather than clamping to it, avoids a
    /// detectable pile-up of breaks at exactly the floor.
    /// </summary>
    public TimeSpan BreakAfterSession(int actions, TimeSpan elapsed)
    {
        lock (_lock)
        {
            // Pace to the *current* rate (diurnal curve, day multiplier), floored so breaks stay finite.
            // A session cut short by an away block or the window end sees factor 0: pace neutrally then,
            // instead of a 10x-long break that would overshoot the end of the block.
            var factor = _plan?.Factor(_time.GetLocalNow()) ?? 1.0;
            if (factor <= 0)
            {
                factor = 1.0;
            }

            var perAction = TimeSpan.FromHours(1) / (Rate * Math.Max(factor, 0.1));
            var floor = IntensityProfile.TopicSwitchPause(_intensity);
            var mean = (perAction * Math.Max(actions, 1)) - elapsed;
            var extraMean = mean - floor;
            if (extraMean < floor / 2)
            {
                extraMean = floor / 2;
            }

            for (var i = 0; i < 20; i++)
            {
                var extra = Exponential(extraMean);
                if (extra <= extraMean * 5)
                {
                    return floor + extra;
                }
            }

            return floor + extraMean;
        }
    }

    private TimeSpan Exponential(TimeSpan mean)
    {
        var u = 1.0 - _random.NextDouble(); // (0, 1]
        return TimeSpan.FromTicks((long)(-Math.Log(u) * mean.Ticks));
    }

    private TimeSpan LogNormal(TimeSpan median, double sigma)
    {
        // Box-Muller standard normal.
        var u1 = 1.0 - _random.NextDouble();
        var u2 = _random.NextDouble();
        var z = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
        return TimeSpan.FromTicks((long)(median.Ticks * Math.Exp(sigma * z)));
    }

    /// <summary>Credits allowance for active time since the last refill. Returns whether now is active.</summary>
    private bool Refill(DateTimeOffset now)
    {
        var window = ActiveWindowLocked(now);
        if (window is not { } w)
        {
            _lastRefill = now;
            return false;
        }

        var from = _lastRefill > w.Start ? _lastRefill : w.Start;
        _lastRefill = now;

        // Coming back from a break starts with an empty bucket, so activity ramps back up instead of
        // firing the saved allowance the moment the break ends.
        foreach (var (awayStart, awayEnd) in _plan?.Away ?? [])
        {
            if (awayStart < now && awayEnd > from)
            {
                _tokens = 0;
                from = awayEnd;
            }
        }

        if (now > from)
        {
            _tokens = Math.Min(Rate, _tokens + Accrued(from, now));
        }

        return true;
    }

    /// <summary>Allowance earned between two instants: the integral of rate × plan factor, in ≤1-minute steps.</summary>
    private double Accrued(DateTimeOffset from, DateTimeOffset to)
    {
        if (_plan is null)
        {
            return (to - from).TotalHours * Rate;
        }

        double total = 0;
        var step = TimeSpan.FromMinutes(1);
        for (var t = from; t < to; t += step)
        {
            var slice = to - t < step ? to - t : step;
            total += slice.TotalHours * Rate * _plan.Factor(t + (slice / 2));
        }

        return total;
    }

    /// <summary>
    /// The jittered active window containing <paramref name="now"/>, or null. A new window resets the
    /// allowance to a single action, so the first action can happen right away but nothing bursts.
    /// </summary>
    private (DateTimeOffset Start, DateTimeOffset End)? ActiveWindowLocked(DateTimeOffset now)
    {
        int s = _startHour, e = _endHour;
        var midnight = new DateTimeOffset(now.Date, now.Offset);
        DateTimeOffset baseStart, baseEnd;
        if (s == e)
        {
            baseStart = midnight;
            baseEnd = midnight.AddDays(1);
        }
        else if (s < e)
        {
            baseStart = midnight.AddHours(s);
            baseEnd = midnight.AddHours(e);
        }
        else if (now.TimeOfDay >= TimeSpan.FromHours(s))
        {
            baseStart = midnight.AddHours(s);
            baseEnd = midnight.AddDays(1).AddHours(e);
        }
        else
        {
            baseStart = midnight.AddDays(-1).AddHours(s);
            baseEnd = midnight.AddHours(e);
        }

        if (now < baseStart || now >= baseEnd)
        {
            return null;
        }

        if (baseStart.DateTime != _windowKey)
        {
            _windowKey = baseStart.DateTime;
            var alwaysOn = s == e;

            // Scale jitter down for short windows so at least an hour always remains.
            var room = baseEnd - baseStart - _options.EndOfDayMargin - TimeSpan.FromHours(1);
            var jitterTotal = _options.MaxStartJitter + _options.MaxEndJitter;
            var scale = jitterTotal <= TimeSpan.Zero || room >= jitterTotal ? 1.0
                : Math.Max(0, room / jitterTotal);
            _startJitter = alwaysOn ? TimeSpan.Zero : _options.MaxStartJitter * scale * _random.NextDouble();
            _endJitter = alwaysOn ? TimeSpan.Zero : _options.MaxEndJitter * scale * _random.NextDouble();
            _tokens = 1;
            _lastRefill = now;
            _hourStart = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Offset);
            _usedThisHour = 0;
        }

        var start = baseStart + _startJitter;
        var end = baseEnd - _endJitter - (s == e ? TimeSpan.Zero : _options.EndOfDayMargin);
        // A plan lives for one window. Changing only the end hour trims the plan instead of re-rolling
        // the day; a new start (new window, or once a year a DST shift of an overnight window) re-rolls it.
        if (_plan is null || _plan.Start != start)
        {
            _plan = DayPlan.Create(start, end, _options.Presence, _random, _time.LocalTimeZone);
        }
        else if (_plan.End != end)
        {
            _plan = _plan.WithEnd(end);
        }

        return now >= start && now < end ? (start, end) : null;
    }
}
