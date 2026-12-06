namespace HarvestThis.Core.Sources;

/// <summary>
/// Search sessions modeled on how people search. Each install has a sticky primary engine (most
/// sessions go there). Topics come from a small rotating working set, Zipf-weighted, so the day
/// revisits a few interests instead of jumping randomly across the whole list. A session opens
/// with a short query and sometimes narrows it with one or two refinements. Refinements carry the
/// previous results page as Referer. Exact queries don't repeat within the recent-history window.
/// </summary>
/// <remarks>
/// Stateful but still pure: no I/O or clock, and all randomness comes from the supplied
/// <see cref="Random"/>. Only the engine thread should call it.
/// </remarks>
public sealed class SearchQueryNoiseSource : INoiseSource
{
    internal const int WorkingSetSize = 6;
    internal const int SessionsPerWorkingSet = 40;
    internal const int RecentQueryMemory = 400;
    internal const double PrimaryEngineShare = 0.85;

    // Openers: how a search usually starts. Repeats weight the bare topic.
    private static readonly string[] Openers =
    [
        "{0}", "{0}", "{0}", "{0}", "{0}",
        "best {0}",
        "{0} for beginners",
        "how to get into {0}",
        "history of {0}",
    ];

    // Refinements add specificity to the opener and work with any noun-phrase topic.
    private static readonly string[] Refinements =
    [
        "{0} tips",
        "{0} for beginners",
        "{0} guide",
        "{0} ideas",
        "{0} reddit",
        "{0} youtube",
        "{0} books",
        "{0} mistakes to avoid",
        "{0} explained",
        "{0} inspiration",
        "best {0} books",
        "{0} beginner guide",
    ];

    private readonly IReadOnlyList<string> _topics;
    private readonly IReadOnlyList<SearchEngine> _engines;
    private readonly SearchEngine _primary;
    private readonly List<SearchEngine> _secondary;
    private readonly Queue<string> _recentQueries = new();
    private readonly HashSet<string> _recentSet = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _workingSet = [];
    private int _sessionsOnWorkingSet;

    /// <param name="random">Picks this install's primary engine.</param>
    /// <param name="engines">Engines to use; defaults to <see cref="SearchEngine.Defaults"/>.</param>
    /// <param name="topics">Topics to draw from; defaults to the embedded Data/topics.txt.</param>
    public SearchQueryNoiseSource(Random random, IReadOnlyList<SearchEngine>? engines = null, IReadOnlyList<string>? topics = null)
    {
        _engines = engines ?? SearchEngine.Defaults;
        ArgumentOutOfRangeException.ThrowIfZero(_engines.Count);
        _topics = topics ?? EmbeddedData.ReadLines("topics.txt");
        ArgumentOutOfRangeException.ThrowIfZero(_topics.Count);
        _primary = PickWeighted(random, _engines, e => e.PrimaryWeight);
        _secondary = _engines.Where(e => !ReferenceEquals(e, _primary)).ToList();
    }

    public string Name => "search";

    public SearchEngine PrimaryEngine => _primary;

    public NoiseSession GenerateSession(Random random)
    {
        var engine = _secondary.Count == 0 || random.NextDouble() < PrimaryEngineShare
            ? _primary
            : _secondary[random.Next(_secondary.Count)];

        // 50% a single query, 35% one refinement, 15% two refinements.
        var roll = random.NextDouble();
        var count = roll < 0.50 ? 1 : roll < 0.85 ? 2 : 3;

        var queries = new List<string>(count);
        var (topic, opener) = NextTopicWithFreshOpener(random);
        if (opener is null)
        {
            return new NoiseSession(topic, []); // every topic was searched recently (tiny corpora only)
        }

        queries.Add(opener);
        while (queries.Count < count && PickFresh(random, Refinements, topic, queries) is { } refinement)
        {
            queries.Add(refinement);
        }

        var actions = new List<NoiseAction>(queries.Count);
        Uri? previous = null;
        foreach (var query in queries)
        {
            Remember(query);
            var url = engine.BuildUrl(query, NewGuid(random));
            actions.Add(new NoiseAction(NoiseKind.Search, url, Name, query, previous, ResultsDwell(random)));
            previous = url;
        }

        return new NoiseSession(topic, actions);
    }

    /// <summary>
    /// Picks a topic (Zipf over the working set) that still has a fresh opener. It falls back to the
    /// other working-set topics, then to refinement phrasings, and rotates the working set early if
    /// all of it was searched recently.
    /// </summary>
    private (string Topic, string? Opener) NextTopicWithFreshOpener(Random random)
    {
        if (_workingSet.Count == 0 || _sessionsOnWorkingSet >= SessionsPerWorkingSet)
        {
            RotateWorkingSet(random);
        }

        _sessionsOnWorkingSet++;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            // Zipf: the k-th topic of the working set has weight 1/k. Try the weighted pick first.
            var first = PickWeighted(random, Enumerable.Range(0, _workingSet.Count).ToList(), k => 1.0 / (k + 1));
            var order = new[] { first }.Concat(Enumerable.Range(0, _workingSet.Count).Where(k => k != first));
            foreach (var k in order)
            {
                var topic = _workingSet[k];
                if ((PickFresh(random, Openers, topic, []) ?? PickFresh(random, Refinements, topic, [])) is { } opener)
                {
                    return (topic, opener);
                }
            }

            RotateWorkingSet(random);
        }

        return (_workingSet[0], null);
    }

    private void RotateWorkingSet(Random random)
    {
        _workingSet = _topics.OrderBy(_ => random.Next()).Take(WorkingSetSize).ToList();
        _sessionsOnWorkingSet = 0;
    }

    private string? PickFresh(Random random, string[] templates, string topic, List<string> already)
    {
        foreach (var template in templates.OrderBy(_ => random.Next()))
        {
            var query = string.Format(null, template, topic);
            if (!_recentSet.Contains(query) && !already.Contains(query, StringComparer.OrdinalIgnoreCase))
            {
                return query;
            }
        }

        return null;
    }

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
    internal static TimeSpan ResultsDwell(Random random)
    {
        for (var i = 0; i < 20; i++)
        {
            var u1 = 1.0 - random.NextDouble();
            var z = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * random.NextDouble());
            var seconds = 8.0 * Math.Exp(0.6 * z);
            if (seconds is >= 3 and <= 30)
            {
                return TimeSpan.FromSeconds(seconds);
            }
        }

        return TimeSpan.FromSeconds(8);
    }

    private static Guid NewGuid(Random random)
    {
        Span<byte> bytes = stackalloc byte[16];
        random.NextBytes(bytes);
        return new Guid(bytes);
    }

    private static T PickWeighted<T>(Random random, IReadOnlyList<T> items, Func<T, double> weight)
    {
        var total = items.Sum(weight);
        var roll = random.NextDouble() * total;
        foreach (var item in items)
        {
            roll -= weight(item);
            if (roll < 0)
            {
                return item;
            }
        }

        return items[^1];
    }
}
