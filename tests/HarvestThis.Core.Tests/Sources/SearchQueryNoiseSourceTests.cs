using HarvestThis.Core.Safety;
using HarvestThis.Core.Sources;

namespace HarvestThis.Core.Tests.Sources;

public class SearchQueryNoiseSourceTests
{
    private static readonly SearchEngine TestEngine = new("test", "https://search.example/?q={0}&cid={1}", 1);

    private static SearchQueryNoiseSource Make(int seed = 0, IReadOnlyList<string>? topics = null, IReadOnlyList<SearchEngine>? engines = null) =>
        new(new Random(seed), engines ?? [TestEngine], topics);

    [Fact]
    public void Same_seed_produces_same_sessions()
    {
        var a = Make().GenerateSession(new Random(42)).Actions;
        var b = Make().GenerateSession(new Random(42)).Actions;
        Assert.Equal(a, b);
    }

    [Fact]
    public void Session_stays_on_one_topic_and_engine_and_refinements_carry_referrer()
    {
        var source = Make(topics: ["home espresso", "birdwatching"]);
        var random = new Random(1);
        for (var i = 0; i < 200; i++)
        {
            var session = source.GenerateSession(random);
            if (session.Actions.Count == 0)
            {
                continue; // topic exhausted in recent memory
            }

            Assert.InRange(session.Actions.Count, 1, 3);
            Assert.All(session.Actions, a => Assert.Contains(session.Topic, a.Query, StringComparison.Ordinal));
            Assert.Single(session.Actions.Select(a => a.Target.Host).Distinct());
            Assert.Null(session.Actions[0].Referrer);
            for (var k = 1; k < session.Actions.Count; k++)
            {
                Assert.Equal(session.Actions[k - 1].Target, session.Actions[k].Referrer);
            }
        }
    }

    [Fact]
    public void Queries_do_not_repeat_within_recent_memory()
    {
        var source = Make();
        var random = new Random(3);
        var queries = Enumerable.Range(0, 150)
            .SelectMany(_ => source.GenerateSession(random).Actions)
            .Select(a => a.Query!)
            .Take(SearchQueryNoiseSource.RecentQueryMemory)
            .ToList();
        Assert.Equal(queries.Count, queries.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Topics_come_from_a_small_rotating_working_set()
    {
        var source = Make();
        var random = new Random(5);
        var firstBlock = Enumerable.Range(0, SearchQueryNoiseSource.SessionsPerWorkingSet)
            .Select(_ => source.GenerateSession(random).Topic).ToHashSet();
        Assert.InRange(firstBlock.Count, 2, SearchQueryNoiseSource.WorkingSetSize);

        var later = Enumerable.Range(0, 400).Select(_ => source.GenerateSession(random).Topic).ToHashSet();
        Assert.True(later.Count > SearchQueryNoiseSource.WorkingSetSize * 3, "working set should rotate");
    }

    [Fact]
    public void Most_sessions_go_to_the_primary_engine()
    {
        var source = Make(engines: SearchEngine.Defaults);
        var random = new Random(4);
        var hosts = Enumerable.Range(0, 2000)
            .Select(_ => source.GenerateSession(random).Actions)
            .Where(a => a.Count > 0)
            .Select(a => a[0].Target.Host)
            .ToList();
        var primaryShare = hosts.Count(h => h == new Uri(source.PrimaryEngine.UrlTemplate).Host) / (double)hosts.Count;
        Assert.InRange(primaryShare, 0.80, 0.90);
        Assert.Equal(SearchEngine.Defaults.Count, hosts.Distinct().Count());
    }

    [Fact]
    public void Primary_engine_choice_follows_market_weights()
    {
        var picks = Enumerable.Range(0, 3000).Select(seed => Make(seed, engines: SearchEngine.Defaults).PrimaryEngine).ToList();
        Assert.InRange(picks.Count(e => e == SearchEngine.Google) / 3000.0, 0.58, 0.72);
    }

    [Fact]
    public void Urls_look_like_address_bar_searches()
    {
        var google = SearchEngine.Google.BuildUrl("home espresso", Guid.Empty);
        Assert.Contains("q=home%20espresso", google.Query, StringComparison.Ordinal);
        Assert.Contains("sourceid=chrome", google.Query, StringComparison.Ordinal);

        var bing = SearchEngine.Bing.BuildUrl("x", Guid.Parse("0123456789abcdef0123456789abcdef"));
        Assert.Contains("cvid=0123456789ABCDEF0123456789ABCDEF", bing.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Sessions_are_almost_never_empty(int seed)
    {
        var source = new SearchQueryNoiseSource(new Random(seed));
        var random = new Random(seed);
        var sessions = Enumerable.Range(0, 3000).Select(_ => source.GenerateSession(random)).ToList();
        Assert.True(sessions.Count(s => s.Actions.Count == 0) < 30, "empty sessions waste a whole break");
        Assert.InRange(sessions.Average(s => s.Actions.Count), 1.4, 1.8);
    }

    [Fact]
    public void Duplicate_engine_entries_do_not_throw()
    {
        var source = Make(engines: [SearchEngine.Google, SearchEngine.Google with { }, SearchEngine.Bing]);
        var random = new Random(1);
        for (var i = 0; i < 200; i++)
        {
            source.GenerateSession(random);
        }
    }

    [Fact]
    public void DuckDuckGo_is_not_a_default_engine() =>
        Assert.DoesNotContain(SearchEngine.Defaults, e => e.UrlTemplate.Contains("duckduckgo", StringComparison.Ordinal));

    [Fact]
    public void Default_corpus_output_always_passes_safety_filter()
    {
        var source = new SearchQueryNoiseSource(new Random(7));
        var filter = new SafetyFilter();
        var random = new Random(7);
        for (var i = 0; i < 2000; i++)
        {
            foreach (var action in source.GenerateSession(random).Actions)
            {
                Assert.True(filter.IsAllowed(action), $"Blocked: {action.Query}");
            }
        }
    }

    [Fact]
    public void No_broken_templates()
    {
        var source = new SearchQueryNoiseSource(new Random(8));
        var random = new Random(8);
        var queries = Enumerable.Range(0, 3000).SelectMany(_ => source.GenerateSession(random).Actions).Select(a => a.Query!).ToList();
        Assert.DoesNotContain(queries, q => q.EndsWith(" vs", StringComparison.Ordinal));
        Assert.DoesNotContain(queries, q => q.StartsWith("is ", StringComparison.Ordinal));
        Assert.DoesNotContain(queries, q => q.Contains("near me", StringComparison.Ordinal));
        Assert.DoesNotContain(queries, q => System.Text.RegularExpressions.Regex.IsMatch(q, @"\b20\d\d\b"));
    }
}
