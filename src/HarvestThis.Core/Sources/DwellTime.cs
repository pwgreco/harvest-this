namespace HarvestThis.Core.Sources;

/// <summary>
/// How long a browser decoy stays on a page. Real reading time isn't one tidy curve: many views
/// bounce within seconds, most sit around a typical time, and a few run long. So this is a mix:
/// a quick bounce (1.5–5 s), a lognormal body around the median clamped to [min, max], and a
/// rare long read (max to 3 × max). The persona's <c>scale</c> stretches the whole thing.
/// </summary>
public static class DwellTime
{
    public const double BounceShare = 0.18;
    public const double LongShare = 0.04;

    public static TimeSpan Sample(Random random, double medianSeconds, double minSeconds, double maxSeconds, double scale = 1.0)
    {
        ArgumentNullException.ThrowIfNull(random);
        var roll = random.NextDouble();
        double seconds;
        if (roll < BounceShare)
        {
            seconds = 1.5 + (random.NextDouble() * (Math.Min(5.0, minSeconds) - 1.5));
            return TimeSpan.FromSeconds(Math.Max(1.5, seconds)); // a bounce is a bounce, whatever the persona
        }

        if (roll < BounceShare + LongShare)
        {
            seconds = maxSeconds * (1 + (2 * random.NextDouble()));
        }
        else
        {
            seconds = medianSeconds;
            for (var i = 0; i < 20; i++)
            {
                var u1 = 1.0 - random.NextDouble();
                var z = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * random.NextDouble());
                var candidate = medianSeconds * Math.Exp(0.6 * z);
                if (candidate >= minSeconds && candidate <= maxSeconds)
                {
                    seconds = candidate;
                    break;
                }
            }
        }

        return TimeSpan.FromSeconds(seconds * scale);
    }
}
