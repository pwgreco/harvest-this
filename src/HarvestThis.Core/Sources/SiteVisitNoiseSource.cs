using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Sources;

public enum VisitPurpose
{
    /// <summary>Module 3, cookie saturation: categorized sites, sometimes following a few same-site links.</summary>
    CookieSaturation,

    /// <summary>Module 2, ad pollution: page views of commercial pages so ad trackers log the visit. Never a click.</summary>
    AdPollution,
}

/// <summary>
/// Pages visited recently by any visit source, so "browse" and "ads" don't open the same page
/// minutes apart. Favourite sites are exempt: people go back to those. Thread-safe.
/// </summary>
public sealed class RecentVisits(int capacity = RecentVisits.DefaultCapacity)
{
    public const int DefaultCapacity = 120;

    private readonly Lock _lock = new();
    private readonly Queue<Uri> _order = new();
    private readonly HashSet<Uri> _set = [];

    public bool Contains(Uri url)
    {
        lock (_lock)
        {
            return _set.Contains(url);
        }
    }

    public void Add(Uri url)
    {
        lock (_lock)
        {
            if (_set.Add(url))
            {
                _order.Enqueue(url);
                if (_order.Count > capacity)
                {
                    _set.Remove(_order.Dequeue());
                }
            }
        }
    }
}

/// <summary>
/// A persona's favourite sites, derived from its id alone so every source agrees on them:
/// <see cref="PersonaHabits.FavoriteCount"/> sites drawn from the crawl list's pages in its
/// interest categories, popular sites more likely (weighted sampling without replacement, by the
/// square root of <see cref="SitePopularity.WeightOf"/>, so mid-ranked sites still make it), each
/// site once. Never a news site: a news favourite would mean the same section page again and again.
/// </summary>
public static class FavoriteSites
{
    public static Dictionary<Category, List<string>> Compute(Persona persona, CrawlList crawl, PersonaHabits habits)
    {
        ArgumentNullException.ThrowIfNull(persona);
        ArgumentNullException.ThrowIfNull(crawl);
        ArgumentNullException.ThrowIfNull(habits);
        var random = new Random(StableHash.Of("favorites|" + persona.Id));
        var popularity = crawl.Popularity;
        return persona.Interests
            .SelectMany(c => crawl.For(c).Where(u => !crawl.IsNewsHost(u.Host)).Select(u => (Category: c, Site: popularity.SiteOf(u.Host))))
            .Distinct()
            .OrderBy(x => x.Category)
            .ThenBy(x => x.Site, StringComparer.Ordinal)
            .Select(x => (x.Category, x.Site, Key: Math.Log(1 - random.NextDouble()) / Math.Sqrt(popularity.WeightOf(x.Site))))
            .ToList()
            .OrderByDescending(x => x.Key)
            .DistinctBy(x => x.Site) // a site in two interest categories counts once, in its best draw
            .Take(habits.FavoriteCount)
            .GroupBy(x => x.Category)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Site).ToList());
    }
}

/// <summary>
/// Visits pages from the curated <see cref="CrawlList"/>, aimed by the targeting weights, in the
/// persona's isolated browser profile. One action is one landing page.
/// <list type="bullet">
/// <item>Other visits draw a site by its real-web popularity (<see cref="SitePopularity"/>, no
/// site above 30% of its category), then one of its pages, so big sites come up often and small
/// ones rarely, as in real browsing.</item>
/// <item>Each persona has 5–15 favourite sites in its interests (<see cref="PersonaHabits"/>),
/// which get 30–60% of its visits in those categories, repeats allowed, as people return to
/// sites they like. Other pages aren't repeated while they're in <see cref="RecentVisits"/>.</item>
/// <item>For cookie saturation, a browser executor may follow up to three same-site links (each
/// rate-limited, never login, cart or checkout pages); how often is a persona habit. Never on a
/// news site (<see cref="CrawlList.MayReadOn"/>).</item>
/// <item>Ad pollution is page views only: ad scripts load as on any visit, and nothing is ever
/// clicked (guardrail 1).</item>
/// </list>
/// Pure: no I/O, randomness from the caller.
/// </summary>
public sealed class SiteVisitNoiseSource : INoiseSource
{
    internal const int MaxFollowLinks = 3;

    /// <summary>Most of a category's popularity draw that news section pages get together (news sites all rank high).</summary>
    internal const double MaxNewsShare = 0.12;

    // Advertiser-heavy categories, where a landing-page view feeds retargeting segments.
    internal static readonly HashSet<Category> CommercialCategories =
    [
        Category.Automotive, Category.Beauty, Category.Fashion, Category.Gaming, Category.HomeImprovement,
        Category.OutdoorRecreation, Category.Pets, Category.Technology, Category.Travel, Category.Food,
        Category.Fitness, Category.Crafts, Category.Music, Category.RealEstate,
    ];

    private readonly ITargeting _targeting;
    private readonly CrawlList _crawl;
    private readonly VisitPurpose _purpose;
    private readonly RecentVisits _recent;
    private string? _favoritesPersona;
    private Dictionary<Category, List<string>> _favorites = [];

    public SiteVisitNoiseSource(ITargeting targeting, CrawlList crawl, VisitPurpose purpose, RecentVisits? recent = null)
    {
        _targeting = targeting;
        _crawl = crawl;
        _purpose = purpose;
        _recent = recent ?? new RecentVisits();
    }

    public string Name => _purpose == VisitPurpose.AdPollution ? "ads" : "browse";

    /// <summary>Search is most of a day's activity; plain visits less, ad page views least.</summary>
    public double Weight => _purpose == VisitPurpose.AdPollution ? 0.15 : 0.35;

    public NoiseSession GenerateSession(Random random)
    {
        var target = _targeting.Current();
        var habits = PersonaHabits.For(target.Persona);
        var pool = Categories.All
            .Where(c => _crawl.For(c).Count > 0 && (_purpose != VisitPurpose.AdPollution || CommercialCategories.Contains(c)))
            .ToList();
        if (pool.Count == 0)
        {
            return new NoiseSession("none", []);
        }

        var category = Weighted.Pick(random, pool, c => target.Weights.GetValueOrDefault(c));
        var urls = _crawl.For(category);
        var popularity = _crawl.Popularity;
        Uri? url = null;
        if (FavoritesFor(target.Persona, habits).TryGetValue(category, out var favorites) && random.NextDouble() < habits.FavoriteShare)
        {
            var site = favorites[random.Next(favorites.Count)];
            var onSite = urls.Where(u => popularity.SiteOf(u.Host) == site).ToList();
            url = onSite[random.Next(onSite.Count)]; // a favourite may repeat
        }

        // By site popularity, then a page of that site evenly, so a site with many listed pages
        // isn't drawn more for it.
        var bySite = urls.GroupBy(u => popularity.SiteOf(u.Host)).Select(g => g.ToList()).ToList();
        var isNews = bySite.Select(pages => _crawl.IsNewsHost(pages[0].Host)).ToList();
        var shares = CapNewsShare(popularity.DrawWeights([.. bySite.Select(pages => popularity.SiteOf(pages[0].Host))]), isNews);
        var indices = Enumerable.Range(0, bySite.Count).ToList();
        for (var i = 0; i < 10 && url is null; i++)
        {
            var pages = bySite[Weighted.Pick(random, indices, s => shares[s])];
            var candidate = pages[random.Next(pages.Count)];
            if (!_recent.Contains(candidate))
            {
                url = candidate;
            }
        }

        url ??= urls[random.Next(urls.Count)]; // a small category, all seen lately: a repeat beats nothing

        _recent.Add(url);

        var action = new NoiseAction(
            NoiseKind.Visit,
            url,
            Name,
            Dwell: _purpose == VisitPurpose.AdPollution
                ? DwellTime.Sample(random, 15, 6, 45, habits.DwellScale)
                : DwellTime.Sample(random, 25, 10, 90, habits.DwellScale),
            PersonaId: target.Persona?.Id,
            FollowLinks: _purpose == VisitPurpose.CookieSaturation && _crawl.MayReadOn(url.Host) ? FollowCount(random, habits) : 0);
        return new NoiseSession(category.Label(), [action]);
    }

    /// <summary>Scales news sites down so together they get at most <see cref="MaxNewsShare"/>, and the rest share what's left.</summary>
    internal static IReadOnlyList<double> CapNewsShare(IReadOnlyList<double> shares, IReadOnlyList<bool> isNews)
    {
        var news = shares.Where((_, i) => isNews[i]).Sum();
        var other = 1 - news;
        if (news <= MaxNewsShare || other <= 0)
        {
            return shares; // within the cap, or only news to draw from
        }

        return [.. shares.Select((s, i) => isNews[i] ? s * MaxNewsShare / news : s * (1 - MaxNewsShare) / other)];
    }

    /// <summary>The persona's favourite sites per interest category, picked once from its id.</summary>
    internal IReadOnlyDictionary<Category, List<string>> FavoritesFor(Persona? persona, PersonaHabits habits)
    {
        if (persona is null)
        {
            return new Dictionary<Category, List<string>>();
        }

        if (_favoritesPersona != persona.Id)
        {
            _favorites = FavoriteSites.Compute(persona, _crawl, habits);
            _favoritesPersona = persona.Id;
        }

        return _favorites;
    }

    // The persona's single-page share read one page; otherwise 1 + geometric, at most three more.
    private static int FollowCount(Random random, PersonaHabits habits)
    {
        if (random.NextDouble() < habits.SinglePageShare)
        {
            return 0;
        }

        var n = 1;
        while (n < MaxFollowLinks && random.NextDouble() < 0.4)
        {
            n++;
        }

        return n;
    }
}
