using HarvestThis.Core.Execution;
using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Sources;

/// <summary>
/// Module 5, DNS noise: names for the system resolver to look up, so the lookups an ISP or
/// network sees reflect decoy interests rather than only the user's real destinations. A
/// session is 2–5 sites in one category, like a short browse, spaced by the scheduler's
/// in-session gaps. Each action names one curated site; the executor looks it up and then the
/// hosts its pages load, as one page-load-shaped burst. Nothing connects to the site.
/// <list type="bullet">
/// <item>Sites follow the persona like visits do: its favourite sites get their share.</item>
/// <item>Once enough sites have learned dependency sets, those are preferred, since their
/// bursts match what the site really loads.</item>
/// <item>Sites visited or looked up recently are skipped (shared <see cref="RecentVisits"/>).</item>
/// </list>
/// Pure: no I/O, randomness from the caller.
/// </summary>
public sealed class DnsNoiseSource(ITargeting targeting, CrawlList crawl, PageDependencies? dependencies = null, RecentVisits? recent = null) : INoiseSource
{
    /// <summary>With this many learned sites, a lookup prefers them (<see cref="LearnedShare"/> of the time).</summary>
    internal const int LearnedThreshold = 20;
    internal const double LearnedShare = 0.7;

    private readonly RecentVisits _recent = recent ?? new RecentVisits();
    private string? _favoritesPersona;
    private Dictionary<Category, List<string>> _favorites = [];

    public string Name => "dns";

    /// <summary>A DNS session is several lookups, so it gets fewer sessions.</summary>
    public double Weight => 0.1;

    public NoiseSession GenerateSession(Random random)
    {
        var target = targeting.Current();
        var habits = PersonaHabits.For(target.Persona);
        var pool = Categories.All.Where(c => crawl.For(c).Count > 0).ToList();
        if (pool.Count == 0)
        {
            return new NoiseSession("none", []);
        }

        var category = Weighted.Pick(random, pool, c => target.Weights.GetValueOrDefault(c));
        var hosts = crawl.For(category).Select(u => u.Host).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var learned = dependencies is null ? [] : hosts.Where(dependencies.IsLearned).ToList();
        var favorites = target.Persona is { } persona && Favorites(persona, habits).TryGetValue(category, out var f) ? f : [];
        var count = random.Next(2, 6);
        var actions = new List<NoiseAction>(count);
        var chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < count; i++)
        {
            var host = PickHost(random, hosts, learned, favorites, habits, chosen);
            if (host is null)
            {
                break;
            }

            chosen.Add(host);
            var url = new Uri($"https://{host}/");
            _recent.Add(url);
            actions.Add(new NoiseAction(NoiseKind.Dns, url, Name, PersonaId: target.Persona?.Id));
        }

        return new NoiseSession(category.Label(), actions);
    }

    private string? PickHost(Random random, List<string> hosts, List<string> learned, List<string> favorites, PersonaHabits habits, HashSet<string> chosen)
    {
        if (favorites.Count > 0 && random.NextDouble() < habits.FavoriteShare)
        {
            var site = favorites[random.Next(favorites.Count)];
            var onSite = hosts.Where(h => CrawlList.SiteOf(h) == site && !chosen.Contains(h)).ToList();
            if (onSite.Count > 0)
            {
                return onSite[random.Next(onSite.Count)]; // favourites may repeat across sessions
            }
        }

        var from = learned.Count >= LearnedThreshold && random.NextDouble() < LearnedShare ? learned : hosts;
        for (var i = 0; i < 10; i++)
        {
            var candidate = from[random.Next(from.Count)];
            if (!chosen.Contains(candidate) && !_recent.Contains(new Uri($"https://{candidate}/")))
            {
                return candidate;
            }
        }

        var any = hosts.Where(h => !chosen.Contains(h)).ToList();
        return any.Count == 0 ? null : any[random.Next(any.Count)];
    }

    private Dictionary<Category, List<string>> Favorites(Persona persona, PersonaHabits habits)
    {
        if (_favoritesPersona != persona.Id)
        {
            _favorites = FavoriteSites.Compute(persona, crawl, habits);
            _favoritesPersona = persona.Id;
        }

        return _favorites;
    }
}
