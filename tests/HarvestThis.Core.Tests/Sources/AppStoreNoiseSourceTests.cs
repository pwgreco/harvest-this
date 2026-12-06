using HarvestThis.Core.Safety;
using HarvestThis.Core.Sources;
using HarvestThis.Core.Targeting;
using FixedTargeting = HarvestThis.Core.Tests.Sources.SearchQueryNoiseSourceTests.FixedTargeting;

namespace HarvestThis.Core.Tests.Sources;

public class AppStoreNoiseSourceTests
{
    private static readonly SafetyFilter Safety = new();

    private static Persona MakePersona(params Category[] interests) =>
        new("p1", "t", "AGE_25_34", "ENGINEER", "US_WEST", interests, DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue);

    private static List<NoiseSession> Sessions(int count, ITargeting? targeting = null, int seed = 1)
    {
        var source = new AppStoreNoiseSource(targeting ?? new FixedTargeting());
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(_ => source.GenerateSession(random))];
    }

    [Fact]
    public void Every_category_has_safe_varied_phrases()
    {
        using var stream = typeof(AppStoreNoiseSource).Assembly.GetManifestResourceStream("HarvestThis.Core.Data.app_keywords.txt")!;
        using var reader = new StreamReader(stream);
        var lines = reader.ReadToEnd().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        var byCategory = lines.GroupBy(l => l[..l.IndexOf('|', StringComparison.Ordinal)]).ToDictionary(g => g.Key, g => g.Count());
        Assert.All(Categories.All, c => Assert.True(byCategory.GetValueOrDefault(c.DataName()) >= 8, c.ToString()));
        Assert.Equal(lines.Count, lines.Distinct().Count());
        Assert.Equal(Categories.All.Count, byCategory.Count); // no sensitive or unknown categories
        Assert.All(lines, l => Assert.True(Safety.IsAllowedText(l[(l.IndexOf('|', StringComparison.Ordinal) + 1)..]), l));
    }

    [Fact]
    public void Searches_only_the_store_results_page_and_passes_the_safety_filter()
    {
        var actions = Sessions(300).SelectMany(s => s.Actions).ToList();
        Assert.All(actions, a =>
        {
            Assert.Equal(NoiseKind.Visit, a.Kind);
            Assert.Equal("apps.microsoft.com", a.Target.Host);
            if (a.Target.AbsolutePath != "/") // the home page, or a search results page; never an app page
            {
                Assert.Equal("/search", a.Target.AbsolutePath);
                Assert.StartsWith("?query=", a.Target.Query, StringComparison.Ordinal);
            }

            Assert.Equal(0, a.FollowLinks); // never opens an app page or follows a link
            Assert.False(a.ClickResult);
            Assert.InRange(a.Dwell!.Value.TotalSeconds, 1.5, 76);
            Assert.True(Safety.IsAllowed(a), a.Target.ToString());
            Assert.Equal("apps", a.SourceName);
        });
        Assert.Equal("https://apps.microsoft.com/search?query=room+planner+3d", AppStoreNoiseSource.SearchUrl("room planner 3d").AbsoluteUri);
    }

    [Fact]
    public void Sessions_are_one_search_sometimes_two_and_some_start_at_home()
    {
        var sessions = Sessions(500);
        var searches = sessions.Select(s => s.Actions.Where(a => a.Query is not null).ToList()).ToList();
        Assert.All(searches, s => Assert.InRange(s.Count, 1, 2));
        Assert.InRange(searches.Count(s => s.Count == 2) / 500.0, 0.2, 0.4);

        var homeFirst = sessions.Where(s => s.Actions[0].Target == AppStoreNoiseSource.Home).ToList();
        Assert.Equal(AppStoreNoiseSource.Home, sessions[0].Actions[0].Target); // a persona's first store visit starts at home
        Assert.InRange(homeFirst.Count / 500.0, 0.2, 0.4);
        Assert.All(homeFirst, s => Assert.Equal(AppStoreNoiseSource.Home, s.Actions[1].Referrer));
        Assert.All(sessions, s => Assert.All(s.Actions.Zip(s.Actions.Skip(1)), p => Assert.Equal(p.First.Target, p.Second.Referrer)));

        var refinements = searches.Where(s => s.Count == 2 && s[1].Query!.StartsWith(s[0].Query! + " ", StringComparison.Ordinal)).ToList();
        Assert.InRange(refinements.Count / (double)searches.Count(s => s.Count == 2), 0.4, 0.8);
        Assert.All(searches.Where(s => s.Count == 2), s => Assert.NotEqual(s[0].Query, s[1].Query));
        Assert.True(searches.SelectMany(s => s).Select(a => a.Query).Distinct().Count() > 150); // not a few fixed URLs
    }

    [Fact]
    public void Recent_phrases_are_not_repeated()
    {
        var weights = Categories.All.ToDictionary(c => c, c => c == Category.Cooking ? 1.0 : 0.0);
        var queries = Sessions(4, new FixedTargeting(weights: weights)).SelectMany(s => s.Actions).Select(a => a.Query).OfType<string>().ToList();
        Assert.Equal(queries.Count, queries.Distinct().Count());
    }

    [Theory]
    [InlineData("meal planner")]
    [InlineData("vlc")]
    public void Refine_adds_one_modifier(string phrase)
    {
        var refined = AppStoreNoiseSource.Refine(phrase, new Random(3))!;
        Assert.StartsWith(phrase + " ", refined, StringComparison.Ordinal);
        Assert.Contains(refined[(phrase.Length + 1)..], AppStoreNoiseSource.Modifiers);
        Assert.Null(AppStoreNoiseSource.Refine("chess free", new Random(3))); // already refined
    }

    [Fact]
    public void Follows_the_targeting_weights_and_leans_to_persona_interests()
    {
        var weights = Categories.All.ToDictionary(c => c, c => c == Category.Pets ? 1.0 : 0.0);
        Assert.All(Sessions(50, new FixedTargeting(weights: weights)), s => Assert.Equal(Category.Pets.Label(), s.Topic));

        var persona = MakePersona(Category.Gaming);
        var sessions = Sessions(2000, new FixedTargeting(persona));
        var gaming = sessions.Count(s => s.Topic == Category.Gaming.Label()) / 2000.0;
        Assert.Equal(AppStoreNoiseSource.Home, sessions[0].Actions[0].Target);
        // Even weights give 1/25; a quarter of the other searches swap to the persona's interest.
        Assert.InRange(gaming, 0.2, 0.32);
        Assert.All(sessions.SelectMany(s => s.Actions), a => Assert.Equal("p1", a.PersonaId));
    }

    [Fact]
    public void Is_off_by_default() => Assert.DoesNotContain("apps", new HarvestThis.Core.Settings.AppSettings().EnabledModules);

    [Fact]
    public void Is_deterministic_for_a_seed() =>
        Assert.Equal(
            Sessions(20, seed: 7).SelectMany(s => s.Actions).Select(a => a.Target),
            Sessions(20, seed: 7).SelectMany(s => s.Actions).Select(a => a.Target));
}
