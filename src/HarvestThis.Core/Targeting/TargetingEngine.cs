// Ported from fauxx (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0.
// See THIRD_PARTY_NOTICES.md.

namespace HarvestThis.Core.Targeting;

/// <summary>What sources should aim at right now: the persona and a normalized category weight map.</summary>
/// <param name="Year">Current local year, for corpus entries that say "$YEAR$".</param>
public sealed record TargetingSnapshot(Persona? Persona, IReadOnlyDictionary<Category, double> Weights, int Year);

public interface ITargeting
{
    TargetingSnapshot Current();
}

/// <summary>
/// fauxx's "Demographic Distancing Engine": weight = popularity (layer 0) × self-report (layer 1)
/// × imported ad profiles (layer 2) × persona (layer 3), normalized to sum to 1 with every
/// category kept at <see cref="MinShare"/> or more. Layers 1 and 2 are neutral until the user
/// fills them in. Without a rotation there's no persona layer.
/// Unlike fauxx, the combined layers 1 and 2 are jittered per persona and clamped to
/// [<see cref="MinUserFactor"/>, <see cref="MaxUserFactor"/>], and never push a persona's own
/// interests below <see cref="PersonaInterestFloor"/>. Otherwise every persona would show the
/// same deep holes exactly where the user's interests are (readable as negative space), and
/// a persona would never browse what it claims to like.
/// </summary>
public sealed class TargetingEngine : ITargeting
{
    internal const double MinShare = 0.005;
    internal const double MinUserFactor = 0.25;
    internal const double MaxUserFactor = 3.0;
    internal const double PersonaInterestFloor = 0.5;
    internal const double JitterMin = 0.7;
    internal const double JitterMax = 1.4;

    private readonly PersonaRotation? _rotation;
    private readonly TimeProvider _time;
    private readonly IReadOnlyDictionary<Category, double> _popularity;
    private readonly TargetingInputs _inputs;
    private readonly Lock _lock = new();
    private TargetingSnapshot? _cached;
    private long _cachedInputs = -1;
    private DateOnly _cachedDay;

    public TargetingEngine(PersonaRotation? rotation, TimeProvider time, IReadOnlyDictionary<Category, double>? popularity = null, TargetingInputs? inputs = null)
    {
        _rotation = rotation;
        _time = time;
        _popularity = popularity ?? CategoryPopularity.Weights;
        _inputs = inputs ?? new TargetingInputs();
    }

    public TargetingSnapshot Current()
    {
        var persona = _rotation?.Current;
        var now = _time.GetUtcNow();
        // Imports fade by the day: recomputing at local midnight is precise enough.
        var today = DateOnly.FromDateTime(_time.GetLocalNow().DateTime);
        var inputsVersion = _inputs.Version;
        lock (_lock)
        {
            if (_cached is not null && ReferenceEquals(_cached.Persona, persona) && _cachedDay == today && _cachedInputs == inputsVersion)
            {
                return _cached;
            }

            var self1 = SelfReportLayer.WeightsFor(_inputs.SelfReport);
            var ads2 = AdProfileLayer.WeightsFor(_inputs.Snapshots, now);
            var persona3 = persona is null ? null : PersonaRotation.WeightsFor(persona);
            var combined = Categories.All.ToDictionary(
                c => c,
                c => _popularity.GetValueOrDefault(c, 1.0) * UserFactor(self1[c] * ads2[c], persona, c) * (persona3?.GetValueOrDefault(c, 1.0) ?? 1.0));
            _cached = new TargetingSnapshot(persona, Normalize(combined), today.Year);
            _cachedDay = today;
            _cachedInputs = inputsVersion;
            return _cached;
        }
    }

    /// <summary>Layers 1 and 2 combined for one category: jittered per persona, clamped, and floored for the persona's interests.</summary>
    internal static double UserFactor(double raw, Persona? persona, Category category)
    {
        if (raw == 1.0)
        {
            return 1.0; // neutral stays neutral: no inputs means no change
        }

        var factor = Math.Clamp(raw * Jitter(persona, category), MinUserFactor, MaxUserFactor);
        return persona is not null && persona.Interests.Contains(category) ? Math.Max(factor, PersonaInterestFloor) : factor;
    }

    /// <summary>A stable factor in [<see cref="JitterMin"/>, <see cref="JitterMax"/>) from the persona id and category (FNV-1a), 1 without a persona.</summary>
    internal static double Jitter(Persona? persona, Category category)
    {
        if (persona is null)
        {
            return 1.0;
        }

        var hash = 2166136261u;
        foreach (var ch in persona.Id + ":" + category.DataName())
        {
            hash = (hash ^ ch) * 16777619u;
        }

        return JitterMin + ((JitterMax - JitterMin) * (hash / (double)uint.MaxValue));
    }

    /// <summary>Scales to sum 1, then lifts every category to at least <see cref="MinShare"/> and rescales.</summary>
    internal static IReadOnlyDictionary<Category, double> Normalize(IReadOnlyDictionary<Category, double> weights)
    {
        var total = weights.Values.Where(w => w > 0 && double.IsFinite(w)).Sum();
        if (total <= 0)
        {
            return Categories.All.ToDictionary(c => c, _ => 1.0 / Categories.All.Count);
        }

        var floored = weights.ToDictionary(
            kv => kv.Key,
            kv => Math.Max(kv.Value > 0 && double.IsFinite(kv.Value) ? kv.Value / total : 0, MinShare));
        var sum = floored.Values.Sum();
        return floored.ToDictionary(kv => kv.Key, kv => kv.Value / sum);
    }
}
