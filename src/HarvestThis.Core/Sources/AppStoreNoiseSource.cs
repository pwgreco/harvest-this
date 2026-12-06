// Ported from fauxx's AppSignalModule (https://github.com/digital-grease/fauxx), copyright the
// fauxx authors, AGPL-3.0. See THIRD_PARTY_NOTICES.md.

using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Sources;

/// <summary>
/// Module 6, app signals: searches on the Microsoft Store's website for apps in a decoy
/// category ("meal planner", "fishing forecast"), the way someone browsing for an app would.
/// App-store searches are a strong interest signal. It only loads the results page: never
/// opens an app's page, never installs or "gets" anything, and never follows a link. Off by
/// default.
/// <list type="bullet">
/// <item>A session is one search, sometimes followed by a refinement ("meal planner" then
/// "meal planner free") or another phrase in the same category.</item>
/// <item>A persona's first store session, and some later ones, start on the store's home page,
/// which becomes the search's Referer: people rarely land on a search URL cold.</item>
/// <item>Phrases used in the last <see cref="RecentPhrases"/> searches are skipped.</item>
/// <item>Like fauxx, a quarter of off-interest searches move to one of the persona's
/// interests, since app searches are identity-heavy.</item>
/// </list>
/// Not thread-safe: the engine calls sources from its one loop. No I/O, randomness from the caller.
/// </summary>
public sealed class AppStoreNoiseSource : INoiseSource
{
    internal const double PersonaSwapShare = 0.25;
    internal const double SecondSearchChance = 0.3;
    internal const double RefinementShare = 0.6;
    internal const double HomeFirstChance = 0.3;
    internal const int RecentPhrases = 20;
    internal static readonly Uri Home = new("https://apps.microsoft.com/");
    internal static readonly Uri SearchBase = new("https://apps.microsoft.com/search");

    /// <summary>What people add when the first results aren't quite right.</summary>
    internal static readonly IReadOnlyList<string> Modifiers = ["free", "for windows", "offline", "simple", "best", "app", "pro", "for pc"];

    private readonly ITargeting _targeting;
    private readonly IReadOnlyDictionary<Category, IReadOnlyList<string>> _phrases;
    private readonly Queue<string> _recent = new();
    private string? _lastPersona = "";

    public AppStoreNoiseSource(ITargeting targeting, IEnumerable<string>? phraseLines = null)
    {
        _targeting = targeting;
        _phrases = Load(phraseLines ?? EmbeddedData.ReadLines("app_keywords.txt"));
        ArgumentOutOfRangeException.ThrowIfZero(_phrases.Count);
    }

    public string Name => "apps";

    /// <summary>People search an app store far less often than the web: a few times a week at most.</summary>
    public double Weight => 0.02;

    public NoiseSession GenerateSession(Random random)
    {
        var target = _targeting.Current();
        var habits = PersonaHabits.For(target.Persona);
        var pool = _phrases.Keys.ToList();
        var category = Weighted.Pick(random, pool, c => target.Weights.GetValueOrDefault(c));
        if (target.Persona is { } persona && !persona.Interests.Contains(category) && random.NextDouble() < PersonaSwapShare)
        {
            var interests = persona.Interests.Where(_phrases.ContainsKey).ToList();
            if (interests.Count > 0)
            {
                category = interests[random.Next(interests.Count)];
            }
        }

        var actions = new List<NoiseAction>();
        var newPersona = target.Persona?.Id != _lastPersona;
        _lastPersona = target.Persona?.Id;
        Uri? referrer = null;
        if (newPersona || random.NextDouble() < HomeFirstChance)
        {
            actions.Add(Visit(Home, null, null, DwellTime.Sample(random, 4, 2, 10, habits.DwellScale), target.Persona));
            referrer = Home;
        }

        var phrases = _phrases[category];
        var fresh = phrases.Where(p => !_recent.Contains(p)).ToList();
        var from = fresh.Count > 0 ? fresh : phrases;
        var first = from[random.Next(from.Count)];
        Remember(first);
        actions.Add(Search(first, referrer, random, habits, target.Persona));
        if (random.NextDouble() < SecondSearchChance)
        {
            var second = random.NextDouble() < RefinementShare ? Refine(first, random) : null;
            if (second is null)
            {
                var others = phrases.Where(p => p != first && !_recent.Contains(p)).ToList();
                second = others.Count == 0 ? null : others[random.Next(others.Count)];
            }

            if (second is not null)
            {
                Remember(second);
                actions.Add(Search(second, actions[^1].Target, random, habits, target.Persona));
            }
        }

        return new NoiseSession(category.Label(), actions);
    }

    /// <summary>The results page for a phrase. Language and region are left to the browser, as for a person.</summary>
    internal static Uri SearchUrl(string phrase) => new($"{SearchBase}?query={Uri.EscapeDataString(phrase).Replace("%20", "+", StringComparison.Ordinal)}");

    /// <summary>The phrase plus a modifier it doesn't already have, or null if it has one.</summary>
    internal static string? Refine(string phrase, Random random)
    {
        if (Modifiers.Any(m => phrase.EndsWith(" " + m, StringComparison.Ordinal)))
        {
            return null;
        }

        var options = Modifiers.Where(m => !phrase.Split(' ').Contains(m.Split(' ')[^1])).ToList();
        return options.Count == 0 ? null : $"{phrase} {options[random.Next(options.Count)]}";
    }

    private void Remember(string phrase)
    {
        _recent.Enqueue(phrase);
        while (_recent.Count > RecentPhrases)
        {
            _recent.Dequeue();
        }
    }

    private NoiseAction Search(string phrase, Uri? referrer, Random random, PersonaHabits habits, Persona? persona) =>
        Visit(SearchUrl(phrase), phrase, referrer, DwellTime.Sample(random, 6, 3, 25, habits.DwellScale), persona);

    private NoiseAction Visit(Uri target, string? query, Uri? referrer, TimeSpan dwell, Persona? persona) => new(
        NoiseKind.Visit,
        target,
        Name,
        Query: query,
        Referrer: referrer,
        Dwell: dwell,
        PersonaId: persona?.Id);

    private static Dictionary<Category, IReadOnlyList<string>> Load(IEnumerable<string> lines)
    {
        var map = new Dictionary<Category, List<string>>();
        foreach (var line in lines)
        {
            var bar = line.IndexOf('|', StringComparison.Ordinal);
            if (bar <= 0 || !Categories.TryParseDataName(line[..bar], out var category))
            {
                continue;
            }

            var phrase = line[(bar + 1)..].Trim();
            if (phrase.Length > 0)
            {
                (map.TryGetValue(category, out var list) ? list : map[category] = []).Add(phrase);
            }
        }

        return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value);
    }
}
