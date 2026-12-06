namespace HarvestThis.Core.Scheduling;

public sealed record SchedulerOptions
{
    public Intensity Intensity { get; init; } = Intensity.Medium;

    /// <summary>Local hour (0-23) when activity may start. Equal start/end means always active.</summary>
    public int ActiveStartHour { get; init; } = 7;

    /// <summary>Local hour (0-23) when activity stops. Can be lower than start to span midnight.</summary>
    public int ActiveEndHour { get; init; } = 23;

    /// <summary>No new actions this close to the end of active hours, as in fauxx.</summary>
    public TimeSpan EndOfDayMargin { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Each day's actual start is delayed by a random amount up to this, so start times vary.</summary>
    public TimeSpan MaxStartJitter { get; init; } = TimeSpan.FromMinutes(90);

    /// <summary>Each day's actual end is brought forward by a random amount up to this.</summary>
    public TimeSpan MaxEndJitter { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>Median gap between the actions inside one session (lognormal).</summary>
    public TimeSpan IntraSessionMedian { get; init; } = TimeSpan.FromSeconds(18);

    public double IntraSessionSigma { get; init; } = 0.6;

    public TimeSpan MinIntraSessionGap { get; init; } = TimeSpan.FromSeconds(8);

    public TimeSpan MaxIntraSessionGap { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>Daily rhythm, day-to-day variation and away blocks (owner decision: spread decoys like a real day).</summary>
    public PresenceOptions Presence { get; init; } = new();

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ActiveStartHour);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ActiveStartHour, 23);
        ArgumentOutOfRangeException.ThrowIfNegative(ActiveEndHour);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ActiveEndHour, 23);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(EndOfDayMargin, TimeSpan.FromHours(1));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MinIntraSessionGap, MaxIntraSessionGap);
        ArgumentNullException.ThrowIfNull(Presence);
        Presence.Validate();
    }
}
