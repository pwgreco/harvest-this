namespace HarvestThis.Core.Scheduling;

/// <summary>How much decoy activity to generate. Rates follow fauxx.</summary>
public enum Intensity
{
    Low,
    Medium,
    High,
    Max,
}

public static class IntensityProfile
{
    /// <summary>Average number of decoy actions per hour.</summary>
    public static int ActionsPerHour(Intensity intensity) => intensity switch
    {
        Intensity.Low => 12,
        Intensity.Medium => 60,
        Intensity.High => 200,
        Intensity.Max => 500,
        _ => throw new ArgumentOutOfRangeException(nameof(intensity)),
    };

    /// <summary>Minimum pause before the engine switches to a new topic (a new session).</summary>
    public static TimeSpan TopicSwitchPause(Intensity intensity) => intensity switch
    {
        Intensity.Low or Intensity.Medium => TimeSpan.FromSeconds(30),
        Intensity.High => TimeSpan.FromSeconds(9),
        Intensity.Max => TimeSpan.FromSeconds(5),
        _ => throw new ArgumentOutOfRangeException(nameof(intensity)),
    };
}
