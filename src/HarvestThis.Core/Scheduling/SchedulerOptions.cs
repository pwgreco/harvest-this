namespace HarvestThis.Core.Scheduling;

public sealed record SchedulerOptions
{
    /// <summary>Average gap between actions. Actual gaps are randomized around this.</summary>
    public TimeSpan MeanInterval { get; init; } = TimeSpan.FromMinutes(4);

    public TimeSpan MinInterval { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan MaxInterval { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Local-time hour when quiet hours start (no activity). Equal start/end disables quiet hours.</summary>
    public int QuietStartHour { get; init; } = 23;

    public int QuietEndHour { get; init; } = 7;

    public int DailyBudget { get; init; } = 150;
}
