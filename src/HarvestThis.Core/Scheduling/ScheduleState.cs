namespace HarvestThis.Core.Scheduling;

public enum ScheduleState
{
    /// <summary>Inside active hours and present.</summary>
    Active,

    /// <summary>Inside active hours, but in one of the day's simulated breaks.</summary>
    Away,

    /// <summary>Outside active hours.</summary>
    OutsideHours,
}
