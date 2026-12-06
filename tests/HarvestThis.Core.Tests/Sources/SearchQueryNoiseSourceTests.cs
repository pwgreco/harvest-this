using HarvestThis.Core.Safety;
using HarvestThis.Core.Sources;
using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Tests.Sources;

public class SearchQueryNoiseSourceTests
{
    private static readonly SearchEngine TestEngine = new("test", "https://search.example/?q={0}&cid={1}", 1);
    private static readonly SafetyFilter Safety = new();

    /// <summary>Fixed targeting for tests: optional persona, given or even weights.</summary>
    internal sealed class FixedTargeting(Persona? persona = null, IReadOnlyDictionary<Category, double>? weights = null, int year = 2026) : ITargeting
    {
        public Persona? Persona { get; set; } = persona;

        public TargetingSnapshot Current() =>
            new(Persona, weights ?? Categories.All.ToDictionary(c => c, _ => 1.0 / Categories.All.Count), year);
    }

    private static Persona MakePersona(string id, params Category[] interests) =>
        new(id, "test_archetype", "AGE_25_34", "ENGINEER", "US_WEST", interests, DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue);

    private static SearchQueryNoiseSource Make(
        int seed = 0,
        ITargeting? targeting = null,
        IReadOnlyDictionary<Category, IReadOnlyList<string>>? banks = null,
        IReadOnlyList<SearchEngine>? engines = null) =>
        new(new Random(seed), targeting ?? new FixedTargeting(), new QueryBank(Safety, banks), engines ?? [TestEngine]);

    [Fact]
    public void Same_seed_produces_same_sessions()
    {
        var a = Make().GenerateSession(new Random(42)).Actions;
        var b = Make().GenerateSession(new Random(42)).Actions;
        Assert.Equal(a, b);
    }

    [Fact]
    public void Session_stays_on_one_category_and_engine_and_follow_ups_carry_referrer()
    {
        var banks = new Dictionary<Category, IReadOnlyList<string>>
        {
            [Category.Cooking] = ["home espresso", "sourdough starter", "cast iron care", "knife sharpening"],
            [Category.Pets] = ["birdwatching feeders", "cat scratching post", "dog leash training", "aquarium plants"],
        };
        var source = Make(banks: banks);
        var random = new Random(1);
        for (var i = 0; i < 200; i++)
        {
            var session = source.GenerateSession(random);
            if (session.Actions.Count == 0)
            {
                continue;
            }

            Assert.True(session.Topic is "cooking" or "pets", session.Topic);
            Assert.InRange(session.Actions.Count, 1, 3);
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
        var queries = Enumerable.Range(0, 300)
            .SelectMany(_ => source.GenerateSession(random).Actions)
            .Select(a => a.Query!)
            .Take(SearchQueryNoiseSource.RecentQueryMemory)
            .ToList();
        Assert.Equal(queries.Count, queries.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Categories_come_from_a_small_rotating_working_set()
    {
        var source = Make();
        var random = new Random(5);
        var firstBlock = Enumerable.Range(0, SearchQueryNoiseSource.MinSessionsPerWorkingSet)
            .Select(_ => source.GenerateSession(random).Topic).ToHashSet();
        Assert.InRange(firstBlock.Count, 2, SearchQueryNoiseSource.WorkingSetSize);

        var later = Enumerable.Range(0, 400).Select(_ => source.GenerateSession(random).Topic).ToHashSet();
        Assert.True(later.Count > SearchQueryNoiseSource.WorkingSetSize * 2, "working set should rotate");
    }

    [Fact]
    public void Categories_follow_the_target_weights()
    {
        var weights = Categories.All.ToDictionary(c => c, c => c == Category.Gaming ? 0.9 : 0.1 / (Categories.All.Count - 1));
        var source = Make(targeting: new FixedTargeting(weights: weights));
        var random = new Random(9);
        var topics = Enumerable.Range(0, 2000).Select(_ => source.GenerateSession(random).Topic).ToList();
        Assert.True(topics.Count(t => t == "gaming") > topics.Count * 0.3, "the dominant category should dominate");
    }

    [Fact]
    public void Actions_carry_the_persona_so_the_browser_uses_its_profile()
    {
        var source = Make(targeting: new FixedTargeting(MakePersona("p1", Category.Travel)));
        var actions = source.GenerateSession(new Random(1)).Actions;
        Assert.NotEmpty(actions);
        Assert.All(actions, a => Assert.Equal("p1", a.PersonaId));
    }

    [Fact]
    public void Working_set_resets_when_the_persona_changes()
    {
        var targeting = new FixedTargeting(MakePersona("a"));
        var source = Make(targeting: targeting);
        var random = new Random(2);
        _ = source.GenerateSession(random);
        targeting.Persona = MakePersona("b");
        var session = source.GenerateSession(random);
        Assert.All(session.Actions, a => Assert.Equal("b", a.PersonaId));
    }

    [Fact]
    public void Most_sessions_go_to_the_persona_primary_engine()
    {
        var source = Make(targeting: new FixedTargeting(MakePersona("stable-id")), engines: SearchEngine.Defaults);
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
    public void Primary_engine_belongs_to_the_install_not_the_persona()
    {
        var targeting = new FixedTargeting(MakePersona("first"));
        var source = Make(1, targeting, engines: SearchEngine.Defaults);
        var before = source.PrimaryEngine;
        targeting.Persona = MakePersona("second");
        Assert.Equal(before, source.PrimaryEngine);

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
        var source = Make(seed);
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
        var source = Make(7, engines: SearchEngine.Defaults);
        var random = new Random(7);
        for (var i = 0; i < 3000; i++)
        {
            foreach (var action in source.GenerateSession(random).Actions)
            {
                Assert.True(Safety.IsAllowed(action), $"Blocked: {action.Query}");
            }
        }
    }

    [Fact]
    public void Queries_are_well_formed()
    {
        var source = Make(8);
        var random = new Random(8);
        var queries = Enumerable.Range(0, 3000).SelectMany(_ => source.GenerateSession(random).Actions).Select(a => a.Query!).ToList();
        Assert.DoesNotContain(queries, q => q.Contains('$', StringComparison.Ordinal));
        Assert.DoesNotContain(queries, q => q.Contains("near me", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(queries, q => q.StartsWith("best best", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(queries, q => q.StartsWith("best how", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(queries, q => q.StartsWith("cheap what", StringComparison.OrdinalIgnoreCase));
        // Years only ever resolve to the current one.
        Assert.DoesNotContain(queries, q => System.Text.RegularExpressions.Regex.IsMatch(q, @"\b202[0-5]\b") && q.Contains("best", StringComparison.OrdinalIgnoreCase));
    }

    private static List<IReadOnlyList<NoiseAction>> Sessions(int seed, int count, ITargeting? targeting = null)
    {
        var source = Make(seed, targeting);
        var random = new Random(seed);
        return Enumerable.Range(0, count).Select(_ => source.GenerateSession(random).Actions).Where(a => a.Count > 0).ToList();
    }

    [Fact]
    public void Queries_are_short_like_typed_searches()
    {
        var words = Sessions(11, 3000).SelectMany(s => s).Select(a => a.Query!.Split(' ').Length).Order().ToList();
        Assert.InRange(words[words.Count / 2], 2, 4); // median
        Assert.True(words.Count(w => w > 7) < words.Count * 0.15, "few long, headline-like queries");
    }

    [Fact]
    public void The_public_corpus_rarely_goes_out_verbatim()
    {
        var lines = new HashSet<string>(
            Categories.All.SelectMany(c => new QueryBank(Safety).For(c)).Select(l => QueryBank.Resolve(l, 2026).Replace("?", "", StringComparison.Ordinal)),
            StringComparer.OrdinalIgnoreCase);
        var queries = Sessions(12, 3000).SelectMany(s => s).Select(a => a.Query!).ToList();
        var verbatim = queries.Count(lines.Contains) / (double)queries.Count;
        Assert.True(verbatim < 0.4, $"verbatim share {verbatim:P0}");
    }

    [Fact]
    public void Follow_ups_reformulate_instead_of_appending_suffixes()
    {
        var followUps = Sessions(13, 4000).SelectMany(s => s.Skip(1)).Select(a => a.Query!).ToList();
        Assert.NotEmpty(followUps);
        var suffixed = followUps.Count(q => q.EndsWith(" reddit", StringComparison.Ordinal) || q.EndsWith(" youtube", StringComparison.Ordinal));
        Assert.True(suffixed < followUps.Count * 0.15, $"{suffixed} of {followUps.Count} are reddit/youtube suffixes");
    }

    [Fact]
    public void Almost_all_queries_are_lower_case()
    {
        var queries = Sessions(14, 2000, new FixedTargeting(MakePersona("lowercase-persona"))).SelectMany(s => s).Select(a => a.Query!).ToList();
        Assert.True(queries.Count(q => q.Any(char.IsUpper)) < queries.Count * 0.03);
    }

    [Fact]
    public void The_persona_interests_lead_the_mix()
    {
        var persona = MakePersona("interest-persona", Category.Agriculture, Category.Crafts, Category.Science);
        var interestLabels = persona.Interests.Select(c => c.Label()).ToHashSet();
        var source = Make(15, new FixedTargeting(persona));
        var random = new Random(15);
        var topics = Enumerable.Range(0, 3000).Select(_ => source.GenerateSession(random).Topic).ToList();
        Assert.True(topics.Count(interestLabels.Contains) > topics.Count * 0.5, "interests should be most sessions");
    }

    [Fact]
    public void Shaper_cuts_headlines_to_keywords()
    {
        Assert.Equal("make french demi glace", QueryShaper.Keywords("how to make french demi glace at home"));
        Assert.Equal("pentatonic scale guitar", QueryShaper.Keywords("pentatonic scale guitar beginner guide"));
        Assert.Equal("best laptops 2026", QueryShaper.Keywords("best laptops 2026"));
        Assert.Equal("fiduciary", QueryShaper.Keywords("what is a fiduciary?"));
    }

    [Fact]
    public void Reformulations_differ_from_the_previous_query()
    {
        var random = new Random(16);
        for (var i = 0; i < 500; i++)
        {
            var next = QueryShaper.Reformulate("how to set up a mesh wifi system", "set up mesh wifi", i % 2 == 0, random);
            if (next is not null)
            {
                Assert.NotEqual("set up mesh wifi", next, StringComparer.OrdinalIgnoreCase);
                Assert.DoesNotContain("  ", next, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Year_token_resolves_to_the_current_year()
    {
        var banks = new Dictionary<Category, IReadOnlyList<string>> { [Category.Technology] = ["best laptops $YEAR$"] };
        var weights = Categories.All.ToDictionary(c => c, c => c == Category.Technology ? 1.0 : 0.0);
        var source = Make(targeting: new FixedTargeting(weights: weights, year: 2031), banks: banks);
        var session = source.GenerateSession(new Random(1));
        Assert.Contains("2031", session.Actions[0].Query, StringComparison.Ordinal);
    }

    [Fact]
    public void Shipped_banks_have_no_sensitive_stems()
    {
        // An independent check: deliberately not the SafetyFilter lists, so a gap there is caught here.
        var stems = new System.Text.RegularExpressions.Regex(
            @"\b(pregnan|newborn|infant|breastf|diabet|cancer|depress|suicid|therap|rehab|disabilit|disabled\b|church|bible|pray|islam|jewish|gay|lesbian|transgender|divorc|debt|loan|lawsuit|arrest|casino|gambl|nazi|hitler|kkk|porn|sexual|drugs?\b|widow|funeral|grief|acne|botox|keto|weight loss|trump\b|biden|democrat|republican|veteran)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var bank = new QueryBank(new SafetyFilter([]));
        var hits = Categories.All.SelectMany(c => bank.For(c).Where(q => stems.IsMatch(q)).Select(q => $"{c}: {q}")).ToList();
        Assert.True(hits.Count == 0, string.Join("\n", hits.Take(30)));
    }

    [Fact]
    public void Shipped_banks_cover_every_category_and_pass_the_safety_filter()
    {
        var bank = new QueryBank(new SafetyFilter([])); // no filtering: check the raw files
        foreach (var category in Categories.All)
        {
            var queries = bank.For(category);
            Assert.True(queries.Count >= 300, $"{category}: {queries.Count}");
            Assert.All(queries, q => Assert.True(Safety.IsAllowedText(QueryBank.Resolve(q, 2026)), $"{category}: {q}"));
        }
    }

    [Fact]
    public void Sessions_click_a_result_at_the_persona_rate_on_the_last_page_only()
    {
        var source = Make();
        var random = new Random(5);
        var clicks = 0;
        const int sessions = 2000;
        for (var i = 0; i < sessions; i++)
        {
            var actions = source.GenerateSession(random).Actions;
            Assert.All(actions.Take(actions.Count - 1), a => Assert.False(a.ClickResult));
            Assert.All(actions, a => Assert.Equal(0, a.FollowLinks));
            if (actions.Count > 0 && actions[^1].ClickResult)
            {
                clicks++;
            }
        }

        Assert.InRange(clicks / (double)sessions, PersonaHabits.Default.ClickChance - 0.05, PersonaHabits.Default.ClickChance + 0.05);
    }

    [Fact]
    public void Click_rate_follows_the_persona_habit()
    {
        foreach (var id in new[] { "p-one", "p-two", "p-three" })
        {
            var persona = MakePersona(id, Category.Cooking);
            var source = Make(targeting: new FixedTargeting(persona));
            var random = new Random(11);
            var clicks = Enumerable.Range(0, 1500).Count(_ => source.GenerateSession(random).Actions is [.., var last] && last.ClickResult);
            var expected = PersonaHabits.For(persona).ClickChance;
            Assert.InRange(clicks / 1500.0, expected - 0.05, expected + 0.05);
        }
    }
}
