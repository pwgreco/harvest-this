// Ported from fauxx (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0.
// See THIRD_PARTY_NOTICES.md.

namespace HarvestThis.Core.Targeting;

/// <summary>
/// A synthetic persona: the coherent identity behind decoy activity for 30–90 days (fauxx's
/// <c>SyntheticPersona</c>). Only age range, profession, region and interests are modelled, never
/// sensitive attributes (guardrail 5). It is not a real person and has no name (guardrail 4); the UI
/// shows a generated handle instead (<see cref="Look.PersonaHandle"/>).
/// Field names follow fauxx's so a sync format could be added later.
/// </summary>
public sealed record Persona(
    string Id,
    string Archetype,
    string AgeRange,
    string Profession,
    string Region,
    IReadOnlyList<Category> Interests,
    DateTimeOffset CreatedAt,
    DateTimeOffset ActiveUntil)
{
    /// <summary>Share of trait values two personas have in common (age, profession, region, each interest).</summary>
    public double OverlapWith(Persona other)
    {
        var mine = Traits().ToHashSet(StringComparer.Ordinal);
        var theirs = other.Traits().ToHashSet(StringComparer.Ordinal);
        var union = mine.Union(theirs, StringComparer.Ordinal).Count();
        return union == 0 ? 0 : mine.Intersect(theirs, StringComparer.Ordinal).Count() / (double)union;
    }

    private IEnumerable<string> Traits() =>
        new[] { "age:" + AgeRange, "job:" + Profession, "region:" + Region }
            .Concat(Interests.Select(i => "interest:" + i));
}
