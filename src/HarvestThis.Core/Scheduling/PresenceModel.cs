namespace HarvestThis.Core.Scheduling;

/// <summary>Shape of a simulated day. <see cref="Off"/> gives a flat rate (useful in tests).</summary>
public sealed record PresenceOptions
{
    public static readonly PresenceOptions Off = new()
    {
        Diurnal = false,
        DayVariationSigma = 0,
        CurveJitter = 0,
        MeanAwayBlocks = 0,
        MaxAwayBlocks = 0,
        SleepInChance = 0,
        EdgeRamp = TimeSpan.Zero,
    };

    /// <summary>Follow a daily rhythm: quieter mornings, lunch and evening peaks, a later and flatter weekend.</summary>
    public bool Diurnal { get; init; } = true;

    /// <summary>Lognormal sigma of the per-day volume multiplier (mean ~1, clamped to 0.5–1.6).</summary>
    public double DayVariationSigma { get; init; } = 0.3;

    /// <summary>Per-day lognormal jitter of each hour's weight, so no two days share a curve.</summary>
    public double CurveJitter { get; init; } = 0.15;

    /// <summary>Mean of the Poisson-distributed number of away blocks per day.</summary>
    public double MeanAwayBlocks { get; init; } = 3;

    public int MaxAwayBlocks { get; init; } = 5;

    /// <summary>Median away-block length (lognormal, resampled into [MinAway, MaxAway]).</summary>
    public TimeSpan AwayMedian { get; init; } = TimeSpan.FromMinutes(50);

    public double AwaySigma { get; init; } = 0.5;

    public TimeSpan MinAway { get; init; } = TimeSpan.FromMinutes(20);

    public TimeSpan MaxAway { get; init; } = TimeSpan.FromMinutes(180);

    /// <summary>Chance on a weekend that the day starts with a 30–120 minute lie-in.</summary>
    public double SleepInChance { get; init; } = 0.6;

    /// <summary>Activity ramps linearly over this long at the window and away-block edges, so there is no step.</summary>
    public TimeSpan EdgeRamp { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Soft ceiling on the rate multiplier. Busy moments are smoothly compressed towards it so the
    /// scheduler's hard 2× hourly cap is rarely reached (a flat-top at exactly 2× is a tell).
    /// </summary>
    public double MaxFactor { get; init; } = 1.8;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(DayVariationSigma);
        ArgumentOutOfRangeException.ThrowIfNegative(CurveJitter);
        ArgumentOutOfRangeException.ThrowIfNegative(MeanAwayBlocks);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxAwayBlocks);
        ArgumentOutOfRangeException.ThrowIfNegative(AwaySigma);
        ArgumentOutOfRangeException.ThrowIfLessThan(MinAway, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MinAway, MaxAway);
        ArgumentOutOfRangeException.ThrowIfLessThan(AwayMedian, MinAway);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(AwayMedian, MaxAway);
        ArgumentOutOfRangeException.ThrowIfLessThan(SleepInChance, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(SleepInChance, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(EdgeRamp, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxFactor, 1.2);
    }
}

/// <summary>
/// One active window's plan: a volume multiplier for the day, a few "away" blocks with no activity,
/// and a diurnal curve. The daily *mean* rate matches the intensity: away time and curve shape are
/// renormalized so the day's expected total equals rate × window length × day multiplier (up to
/// the soft ceiling). Pure: time zone and randomness are passed in.
/// </summary>
public sealed class DayPlan
{
    // Relative activity by local hour (0-23), interpolated between hours.
    private static readonly double[] WeekdayWeights =
    [
        0.5, 0.5, 0.5, 0.5, 0.5, 0.5, 0.6, 0.8, 0.9, 1.0, 1.0, 1.1,
        1.4, 1.3, 1.0, 0.95, 0.95, 1.0, 1.2, 1.5, 1.6, 1.5, 1.1, 0.8,
    ];

    // Weekends: later ramp-up, broad midday, a softer evening peak.
    private static readonly double[] WeekendWeights =
    [
        0.5, 0.5, 0.5, 0.5, 0.5, 0.5, 0.4, 0.5, 0.7, 0.9, 1.1, 1.2,
        1.3, 1.3, 1.2, 1.1, 1.1, 1.1, 1.2, 1.4, 1.5, 1.4, 1.2, 0.9,
    ];

    private const double Knee = 1.2;

    private readonly double[] _weights; // flat when not diurnal
    private readonly TimeZoneInfo _zone;
    private readonly double _maxFactor;
    private readonly TimeSpan _ramp;
    private readonly double _scale;

    private DayPlan(
        DateTimeOffset start,
        DateTimeOffset end,
        double dayMultiplier,
        IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> away,
        double[] weights,
        TimeZoneInfo zone,
        double maxFactor,
        TimeSpan ramp)
    {
        Start = start;
        End = end;
        DayMultiplier = dayMultiplier;
        Away = away;
        _weights = weights;
        _zone = zone;
        _maxFactor = maxFactor;
        _ramp = ramp;
        _scale = SolveScale();
    }

    public DateTimeOffset Start { get; }

    public DateTimeOffset End { get; }

    public double DayMultiplier { get; }

    public IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> Away { get; }

    public static DayPlan Create(DateTimeOffset start, DateTimeOffset end, PresenceOptions options, Random random) =>
        Create(start, end, options, random, TimeZoneInfo.Utc);

    public static DayPlan Create(DateTimeOffset start, DateTimeOffset end, PresenceOptions options, Random random, TimeZoneInfo zone)
    {
        var sigma = options.DayVariationSigma;
        var multiplier = sigma <= 0 ? 1.0
            : Math.Clamp(Math.Exp((sigma * StandardNormal(random)) - (sigma * sigma / 2)), 0.5, 1.6);

        var localStart = TimeZoneInfo.ConvertTime(start, zone);
        var weekend = localStart.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        var weights = new double[24];
        for (var h = 0; h < 24; h++)
        {
            var baseWeight = !options.Diurnal ? 1.0 : weekend ? WeekendWeights[h] : WeekdayWeights[h];
            weights[h] = options.CurveJitter <= 0 ? baseWeight
                : baseWeight * Math.Exp(options.CurveJitter * StandardNormal(random));
        }

        var away = new List<(DateTimeOffset Start, DateTimeOffset End)>();

        // Away blocks only in windows long enough to keep plenty of present time.
        if (options.MaxAwayBlocks > 0 && end - start >= TimeSpan.FromHours(4))
        {
            if (weekend && random.NextDouble() < options.SleepInChance)
            {
                away.Add((start, start + TimeSpan.FromMinutes(30 + (90 * random.NextDouble()))));
            }

            var count = Math.Min(Poisson(options.MeanAwayBlocks, random), options.MaxAwayBlocks);
            var placed = 0;
            for (var attempt = 0; placed < count && attempt < 50; attempt++)
            {
                var duration = AwayDuration(options, random);
                var earliest = start + TimeSpan.FromMinutes(30);
                var latest = end - TimeSpan.FromMinutes(30) - duration;
                if (latest <= earliest)
                {
                    continue;
                }

                var blockStart = AwayStart(earliest, latest, localStart, random);
                var block = (Start: blockStart, End: blockStart + duration);
                if (away.All(b => block.End + TimeSpan.FromMinutes(20) <= b.Start || block.Start >= b.End + TimeSpan.FromMinutes(20)))
                {
                    away.Add(block);
                    placed++;
                }
            }

            away.Sort((a, b) => a.Start.CompareTo(b.Start));
        }

        return new DayPlan(start, end, multiplier, away, weights, zone, options.MaxFactor, options.EdgeRamp);
    }

    /// <summary>
    /// The same day with a new end time (the user changed only the end hour): keeps the multiplier,
    /// curve and the away blocks that still fit, so the change doesn't re-roll the day.
    /// </summary>
    public DayPlan WithEnd(DateTimeOffset end)
    {
        var away = Away.Where(b => b.End <= end).ToList();
        return new DayPlan(Start, end, DayMultiplier, away, _weights, _zone, _maxFactor, _ramp);
    }

    public bool IsAway(DateTimeOffset t) => Away.Any(b => t >= b.Start && t < b.End);

    /// <summary>When the current away block ends, if <paramref name="t"/> is in one.</summary>
    public DateTimeOffset? AwayUntil(DateTimeOffset t) =>
        Away.Where(b => t >= b.Start && t < b.End).Select(b => (DateTimeOffset?)b.End).FirstOrDefault();

    /// <summary>Rate multiplier at <paramref name="t"/>: 0 outside the window or while away.</summary>
    public double Factor(DateTimeOffset t) => SoftCap(_scale * RawShape(t));

    // Curve × edge ramp, before scaling. 0 outside the window or while away.
    private double RawShape(DateTimeOffset t)
    {
        if (t < Start || t >= End || IsAway(t))
        {
            return 0;
        }

        var ramp = 1.0;
        if (_ramp > TimeSpan.Zero)
        {
            var nearest = Math.Min((t - Start).Ticks, (End - t).Ticks);
            foreach (var (s, e) in Away)
            {
                nearest = Math.Min(nearest, t < s ? (s - t).Ticks : (t - e).Ticks);
            }

            ramp = Math.Min(1.0, (double)nearest / _ramp.Ticks);
        }

        var hour = TimeZoneInfo.ConvertTime(t, _zone).TimeOfDay.TotalHours;
        var h0 = (int)Math.Floor(hour) % 24;
        var h1 = (h0 + 1) % 24;
        var f = hour - Math.Floor(hour);
        return ramp * ((_weights[h0] * (1 - f)) + (_weights[h1] * f));
    }

    // Identity up to the knee, then smoothly approaches the ceiling (continuous slope at the knee).
    private double SoftCap(double raw)
    {
        if (raw <= Knee)
        {
            return raw;
        }

        var room = _maxFactor - Knee;
        return Knee + (room * Math.Tanh((raw - Knee) / room));
    }

    // Find the scale that makes the window's mean factor equal the day multiplier.
    private double SolveScale()
    {
        var samples = new List<double>();
        for (var t = Start; t < End; t += TimeSpan.FromMinutes(5))
        {
            samples.Add(RawShape(t));
        }

        var present = samples.Where(s => s > 0).ToList();
        if (present.Count == 0)
        {
            return 1;
        }

        var target = DayMultiplier * samples.Count; // sum of factors over all samples
        var scale = target / present.Sum();
        for (var i = 0; i < 8; i++)
        {
            var achieved = present.Sum(s => SoftCap(scale * s));
            if (achieved <= 0 || Math.Abs(achieved - target) < target * 0.001)
            {
                break;
            }

            scale *= target / achieved;
            scale = Math.Min(scale, 50); // when the ceiling makes the target unreachable, stop climbing
        }

        return scale;
    }

    private static TimeSpan AwayDuration(PresenceOptions options, Random random)
    {
        for (var i = 0; i < 20; i++)
        {
            var d = TimeSpan.FromTicks((long)(options.AwayMedian.Ticks * Math.Exp(options.AwaySigma * StandardNormal(random))));
            if (d >= options.MinAway && d <= options.MaxAway)
            {
                return d;
            }
        }

        return options.AwayMedian;
    }

    // Breaks cluster around meals: 35% near lunch, 20% near dinner, the rest anywhere.
    private static DateTimeOffset AwayStart(DateTimeOffset earliest, DateTimeOffset latest, DateTimeOffset localStart, Random random)
    {
        var roll = random.NextDouble();
        (double From, double To)? meal = roll < 0.35 ? (11.75, 13.5) : roll < 0.55 ? (17.75, 19.5) : null;
        if (meal is { } m)
        {
            var hour = m.From + ((m.To - m.From) * random.NextDouble());
            var candidate = new DateTimeOffset(localStart.Date, localStart.Offset).AddHours(hour);
            if (candidate < localStart)
            {
                candidate = candidate.AddDays(1);
            }

            if (candidate >= earliest && candidate <= latest)
            {
                return candidate;
            }
        }

        return earliest + ((latest - earliest) * random.NextDouble());
    }

    private static int Poisson(double mean, Random random)
    {
        if (mean <= 0)
        {
            return 0;
        }

        var limit = Math.Exp(-mean);
        var k = 0;
        var p = random.NextDouble();
        while (p > limit && k < 100)
        {
            k++;
            p *= random.NextDouble();
        }

        return k;
    }

    private static double StandardNormal(Random random)
    {
        var u1 = 1.0 - random.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * random.NextDouble());
    }
}
