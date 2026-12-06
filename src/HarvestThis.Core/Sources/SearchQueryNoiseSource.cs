// Search refinement ideas and the query-bank approach come from fauxx
// (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0. See THIRD_PARTY_NOTICES.md.

using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Sources;

/// <summary>
/// Search sessions modeled on how people search, aimed by the <see cref="ITargeting"/> weights.
/// <list type="bullet">
/// <item>The install has one sticky primary engine (most sessions go there). It doesn't change
/// with the persona: a real person keeps their engine for years.</item>
/// <item>Categories come from a small working set drawn by target weight, with at least two of
/// the persona's interests in it, Zipf-weighted with the interests first. The set rotates every
/// 25–60 sessions and when the persona changes.</item>
/// <item>Queries start from a line in the category's bank (ported from fauxx), reshaped by
/// <see cref="QueryShaper"/> into what people type. The public corpus never goes out verbatim
/// as a rule. Follow-ups reformulate the opener or move to a related line, and carry the previous
/// results page as Referer. Exact queries don't repeat within the recent window.</item>
/// <item>About 45% of sessions end by opening an organic result from the last results page (a
/// browser executor does it, only on curated sites, never an ad: see <c>LinkPicker</c>).</item>
/// </list>
/// </summary>
/// <remarks>
/// Stateful but pure: no I/O, and all randomness comes from the supplied <see cref="Random"/>.
/// Only the engine thread should call <see cref="GenerateSession"/>.
/// </remarks>
public sealed class SearchQueryNoiseSource : INoiseSource
{
    internal const int WorkingSetSize = 4;
    internal const int MinInterestSlots = 2;
    internal const int MinSessionsPerWorkingSet = 25;
    internal const int MaxSessionsPerWorkingSet = 60;
    internal const int RecentQueryMemory = 400;
    internal const double PrimaryEngineShare = 0.85;
    internal const double ReformulateShare = 0.65;

    // Categories where shopping-style modifiers ("best", "reviews", "price") fit.
    private static readonly HashSet<Category> ShoppingCategories =
    [
        Category.Automotive, Category.Beauty, Category.Cooking, Category.Crafts, Category.Fashion,
        Category.Fitness, Category.Gaming, Category.HomeImprovement, Category.Music,
        Category.OutdoorRecreation, Category.Pets, Category.Technology, Category.Travel,
    ];

    private readonly ITargeting _targeting;
    private readonly QueryBank _bank;
    private readonly IReadOnlyList<SearchEngine> _engines;
    private readonly SearchEngine _primary;
    private readonly List<SearchEngine> _secondary;
    private readonly Queue<string> _recentQueries = new();
    private readonly HashSet<string> _recentSet = new(StringComparer.OrdinalIgnoreCase);
    private List<Category> _workingSet = [];
    private string? _workingSetPersona;
    private int _sessionsOnWorkingSet;
    private int _workingSetLength;

    /// <param name="installRandom">
    /// Picks this install's primary engine. Seed it with something stable per install so the
    /// engine survives restarts.
    /// </param>
    /// <param name="targeting">Persona and category weights.</param>
    /// <param name="bank">Queries per category.</param>
    /// <param name="engines">Engines to use; defaults to <see cref="SearchEngine.Defaults"/>.</param>
    public SearchQueryNoiseSource(Random installRandom, ITargeting targeting, QueryBank bank, IReadOnlyList<SearchEngine>? engines = null)
    {
        _targeting = targeting;
        _bank = bank;
        _engines = engines ?? SearchEngine.Defaults;
        ArgumentOutOfRangeException.ThrowIfZero(_engines.Count);
        _primary = Weighted.Pick(installRandom, _engines, e => e.PrimaryWeight);
        _secondary = _engines.Where(e => !ReferenceEquals(e, _primary)).ToList();
    }

    public string Name => "search";

    /// <summary>Search is most of a day's decoy sessions (visits and ad page views share the rest).</summary>
    public double Weight => 0.5;

    public SearchEngine PrimaryEngine => _primary;

    public NoiseSession GenerateSession(Random random)
    {
        var target = _targeting.Current();
        var engine = _secondary.Count == 0 || random.NextDouble() < PrimaryEngineShare
            ? _primary
            : _secondary[random.Next(_secondary.Count)];

        // 50% a single query, 35% one follow-up, 15% two follow-ups.
        var roll = random.NextDouble();
        var count = roll < 0.50 ? 1 : roll < 0.85 ? 2 : 3;

        var (category, opener) = NextCategoryWithFreshQuery(target, random);
        if (opener is not { } first)
        {
            return new NoiseSession(category.Label(), []); // every query was searched recently (tiny banks only)
        }

        var queries = new List<string> { first.Query };
        var current = first;
        while (queries.Count < count && FollowUp(category, current, target.Year, queries, random) is { } next)
        {
            queries.Add(next.Query);
            current = next;
        }

        // Almost everyone types in lower case; a few personas keep the corpus's capitals.
        if (target.Persona is not { } persona || StableHash.Of(persona.Id) % 25 != 0)
        {
            queries = queries.Select(q => q.ToLowerInvariant()).ToList();
        }

        var actions = new List<NoiseAction>(queries.Count);
        Uri? previous = null;
        var habits = PersonaHabits.For(target.Persona);
        var click = random.NextDouble() < habits.ClickChance;
        for (var i = 0; i < queries.Count; i++)
        {
            var query = queries[i];
            Remember(query);
            var url = engine.BuildUrl(query, NewGuid(random));
            var last = i == queries.Count - 1;
            actions.Add(new NoiseAction(
                NoiseKind.Search, url, Name, query, previous, ResultsDwell(random, habits.DwellScale), target.Persona?.Id,
                ClickResult: last && click));
            previous = url;
        }

        return new NoiseSession(category.Label(), actions);
    }

    /// <summary>
    /// Picks a category (Zipf over the working set) that still has a fresh query, falling back to
    /// the rest of the working set, and rotates the set early if all of it was searched recently.
    /// </summary>
    private (Category Category, (string Line, string Query)? Query) NextCategoryWithFreshQuery(TargetingSnapshot target, Random random)
    {
        if (_workingSet.Count == 0 || _sessionsOnWorkingSet >= _workingSetLength || _workingSetPersona != target.Persona?.Id)
        {
            RotateWorkingSet(target, random);
        }

        _sessionsOnWorkingSet++;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var first = Weighted.Pick(random, Enumerable.Range(0, _workingSet.Count).ToList(), k => 1.0 / (k + 1));
            var order = new[] { first }.Concat(Enumerable.Range(0, _workingSet.Count).Where(k => k != first));
            foreach (var k in order)
            {
                if (FreshQuery(_workingSet[k], target.Year, [], random) is { } query)
                {
                    return (_workingSet[k], query);
                }
            }

            RotateWorkingSet(target, random);
        }

        return (_workingSet[0], null);
    }

    private void RotateWorkingSet(TargetingSnapshot target, Random random)
    {
        var pool = Categories.All.Where(c => _bank.For(c).Count > 0).ToList();
        var set = new List<Category>();

        // At least two of the persona's interests, in a random order, lead the set (Zipf favours them).
        var interests = target.Persona?.Interests.Where(pool.Contains).ToList() ?? [];
        while (set.Count < MinInterestSlots && interests.Count > 0)
        {
            var pick = Weighted.Pick(random, interests, c => target.Weights.GetValueOrDefault(c));
            set.Add(pick);
            interests.Remove(pick);
            pool.Remove(pick);
        }

        while (set.Count < WorkingSetSize && pool.Count > 0)
        {
            var pick = Weighted.Pick(random, pool, c => target.Weights.GetValueOrDefault(c));
            set.Add(pick);
            pool.Remove(pick);
        }

        _workingSet = set.Count > 0 ? set : [Categories.All[0]];
        _workingSetPersona = target.Persona?.Id;
        _sessionsOnWorkingSet = 0;
        _workingSetLength = random.Next(MinSessionsPerWorkingSet, MaxSessionsPerWorkingSet + 1);
    }

    private (string Line, string Query)? FreshQuery(Category category, int year, List<string> already, Random random)
    {
        var bank = _bank.For(category);
        for (var i = 0; i < Math.Min(40, bank.Count * 2); i++)
        {
            var line = QueryBank.Resolve(bank[random.Next(bank.Count)], year);
            var query = QueryShaper.Shape(line, random);
            if (IsFresh(query, already))
            {
                return (line, query);
            }
        }

        return null;
    }

    /// <summary>A reformulation of the current query, or a related line from the same bank.</summary>
    private (string Line, string Query)? FollowUp(Category category, (string Line, string Query) current, int year, List<string> already, Random random)
    {
        if (random.NextDouble() < ReformulateShare)
        {
            for (var i = 0; i < 4; i++)
            {
                if (QueryShaper.Reformulate(current.Line, current.Query, ShoppingCategories.Contains(category), random) is { } query
                    && IsFresh(query, already))
                {
                    return (current.Line, query);
                }
            }
        }

        return FreshQuery(category, year, already, random);
    }

    private bool IsFresh(string query, List<string> already) =>
        !_recentSet.Contains(query) && !already.Contains(query, StringComparer.OrdinalIgnoreCase);

    private void Remember(string query)
    {
        if (_recentSet.Add(query))
        {
            _recentQueries.Enqueue(query);
            if (_recentQueries.Count > RecentQueryMemory)
            {
                _recentSet.Remove(_recentQueries.Dequeue());
            }
        }
    }

    /// <summary>Time spent looking at a results page: lognormal, median 8 s, resampled into 3–30 s.</summary>
    internal static TimeSpan ResultsDwell(Random random, double scale = 1.0) => DwellTime.Sample(random, 8, 3, 30, scale);

    private static Guid NewGuid(Random random)
    {
        Span<byte> bytes = stackalloc byte[16];
        random.NextBytes(bytes);
        return new Guid(bytes);
    }
}
