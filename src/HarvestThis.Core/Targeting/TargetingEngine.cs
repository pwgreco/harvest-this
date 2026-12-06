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
/// fauxx's "Demographic Distancing Engine", layers 0 and 3 so far: weight = popularity × persona,
/// normalized to sum to 1 with every category kept at 0.1% or more. Layers 1 and 2 (self-report,
/// ad-profile import) come in M8. Without a rotation it serves layer 0 alone.
/// </summary>
public sealed class TargetingEngine : ITargeting
{
    internal const double MinShare = 0.001;

    private readonly PersonaRotation? _rotation;
    private readonly TimeProvider _time;
    private readonly IReadOnlyDictionary<Category, double> _popularity;
    private readonly Lock _lock = new();
    private TargetingSnapshot? _cached;

    public TargetingEngine(PersonaRotation? rotation, TimeProvider time, IReadOnlyDictionary<Category, double>? popularity = null)
    {
        _rotation = rotation;
        _time = time;
        _popularity = popularity ?? CategoryPopularity.Weights;
    }

    public TargetingSnapshot Current()
    {
        var persona = _rotation?.Current;
        var year = _time.GetLocalNow().Year;
        lock (_lock)
        {
            if (_cached is not null && ReferenceEquals(_cached.Persona, persona) && _cached.Year == year)
            {
                return _cached;
            }

            var persona3 = persona is null ? null : PersonaRotation.WeightsFor(persona);
            var combined = Categories.All.ToDictionary(
                c => c,
                c => _popularity.GetValueOrDefault(c, 1.0) * (persona3?.GetValueOrDefault(c, 1.0) ?? 1.0));
            _cached = new TargetingSnapshot(persona, Normalize(combined), year);
            return _cached;
        }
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
