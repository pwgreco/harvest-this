// Ported from fauxx (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0.
// See THIRD_PARTY_NOTICES.md.

namespace HarvestThis.Core.Targeting;

/// <summary>
/// Builds personas from fauxx's hand-authored templates (<c>persona_templates.txt</c>). A template
/// gives the demographics and 2–3 core interests; 0–2 more interests are drawn weighted by base
/// popularity, so personas built from one template still differ. Lifetimes are uniform over
/// 30–90 days, redrawn for every persona, so there is no modal rotation interval to key on.
/// A candidate too similar (over 60% trait overlap) to the previous persona is rejected.
/// </summary>
public sealed class PersonaGenerator
{
    internal static readonly TimeSpan MinLifetime = TimeSpan.FromDays(30);
    internal static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(90);
    internal const double MaxOverlap = 0.6;
    internal const int MaxInterests = 5;
    private const int MaxAttempts = 10;

    private readonly List<Template> _templates;
    private readonly IReadOnlyDictionary<Category, double> _popularity;

    public PersonaGenerator(IEnumerable<string>? templateLines = null, IReadOnlyDictionary<Category, double>? popularity = null)
    {
        _templates = (templateLines ?? EmbeddedData.ReadLines("persona_templates.txt"))
            .Select(Template.Parse)
            .OfType<Template>()
            .ToList();
        ArgumentOutOfRangeException.ThrowIfZero(_templates.Count);
        _popularity = popularity ?? CategoryPopularity.Weights;
    }

    public Persona Generate(DateTimeOffset now, Random random, Persona? previous = null)
    {
        Persona? candidate = null;
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            candidate = Build(now, random);
            if (previous is null || candidate.OverlapWith(previous) <= MaxOverlap)
            {
                return candidate;
            }
        }

        return candidate!;
    }

    /// <summary>
    /// A saved persona the user switched back to: same id and traits (so the same browser profile
    /// and habits), with a fresh 30–90 day lifetime from <paramref name="now"/>.
    /// </summary>
    public static Persona Renew(Persona persona, DateTimeOffset now, Random random)
    {
        ArgumentNullException.ThrowIfNull(persona);
        return persona with { ActiveUntil = now + Lifetime(random) };
    }

    private static TimeSpan Lifetime(Random random) => MinLifetime + ((MaxLifetime - MinLifetime) * random.NextDouble());

    private Persona Build(DateTimeOffset now, Random random)
    {
        var template = _templates[random.Next(_templates.Count)];
        var interests = template.Interests.Take(MaxInterests).ToList();
        var target = Math.Min(MaxInterests, interests.Count + random.Next(0, 3));
        var pool = Categories.All.Where(c => !interests.Contains(c)).ToList();
        while (interests.Count < target && pool.Count > 0)
        {
            var pick = Weighted.Pick(random, pool, c => _popularity.GetValueOrDefault(c, 1.0));
            interests.Add(pick);
            pool.Remove(pick);
        }

        var lifetime = Lifetime(random);
        Span<byte> id = stackalloc byte[16];
        random.NextBytes(id);
        return new Persona(
            new Guid(id).ToString("N"),
            template.Archetype,
            template.AgeRange,
            template.Profession,
            template.Region,
            interests,
            now,
            now + lifetime);
    }

    private sealed record Template(string Archetype, string AgeRange, string Profession, string Region, IReadOnlyList<Category> Interests)
    {
        public static Template? Parse(string line)
        {
            var parts = line.Split('|');
            if (parts.Length != 5)
            {
                return null;
            }

            var interests = parts[4].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(n => Categories.TryParseDataName(n, out var c) ? (Category?)c : null)
                .OfType<Category>()
                .Distinct()
                .ToList();
            return interests.Count == 0 ? null : new Template(parts[0], parts[1], parts[2], parts[3], interests);
        }
    }
}
