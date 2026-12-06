namespace HarvestThis.Core.Scheduling;

/// <summary>Decides when decoy actions may happen: human-like gaps, quiet hours, a daily budget.</summary>
public sealed class NoiseScheduler(SchedulerOptions options, TimeProvider time, Random random)
{
    private DateOnly _budgetDay;
    private int _usedToday;

    /// <summary>Exponentially distributed gap (memoryless, like human idle time), clamped to [Min, Max].</summary>
    public TimeSpan NextDelay()
    {
        var u = 1.0 - random.NextDouble(); // (0, 1]
        var delay = TimeSpan.FromTicks((long)(-Math.Log(u) * options.MeanInterval.Ticks));
        return TimeSpan.FromTicks(Math.Clamp(delay.Ticks, options.MinInterval.Ticks, options.MaxInterval.Ticks));
    }

    public bool IsQuietTime()
    {
        int start = options.QuietStartHour, end = options.QuietEndHour;
        if (start == end)
        {
            return false;
        }

        var hour = time.GetLocalNow().Hour;
        return start < end ? hour >= start && hour < end : hour >= start || hour < end;
    }

    /// <summary>Returns true and consumes one unit of budget if an action may run now.</summary>
    public bool TryConsume()
    {
        if (IsQuietTime())
        {
            return false;
        }

        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        if (today != _budgetDay)
        {
            _budgetDay = today;
            _usedToday = 0;
        }

        if (_usedToday >= options.DailyBudget)
        {
            return false;
        }

        _usedToday++;
        return true;
    }
}
