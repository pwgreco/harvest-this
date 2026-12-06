using HarvestThis.Core.Safety;
using HarvestThis.Core.Sources;
using HarvestThis.Core.Targeting;
using static HarvestThis.Core.Tests.Sources.SearchQueryNoiseSourceTests;

namespace HarvestThis.Core.Tests.Sources;

public class SiteVisitNoiseSourceTests
{
    private static readonly SafetyFilter Safety = new();
    private static readonly CrawlList Crawl = new(Safety);
    private static readonly string[] PopularityHosts = ["big.com", "mid.com", "tiny1.com", "tiny2.com", "tiny3.com", "tiny4.com"];

    private static Persona MakePersona(string id, params Category[] interests) =>
        new(id, "t", "AGE_25_34", "ENGINEER", "US_WEST", interests, DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue);

    private static List<NoiseAction> Run(VisitPurpose purpose, int sessions, ITargeting? targeting = null, int seed = 1)
    {
        var source = new SiteVisitNoiseSource(targeting ?? new FixedTargeting(), Crawl, purpose);
        var random = new Random(seed);
        return Enumerable.Range(0, sessions).SelectMany(_ => source.GenerateSession(random).Actions).ToList();
    }

    [Fact]
    public void Names_match_the_modules()
    {
        Assert.Equal("browse", new SiteVisitNoiseSource(new FixedTargeting(), Crawl, VisitPurpose.CookieSaturation).Name);
        Assert.Equal("ads", new SiteVisitNoiseSource(new FixedTargeting(), Crawl, VisitPurpose.AdPollution).Name);
    }

    [Fact]
    public void Every_visit_is_one_safe_curated_page_with_a_dwell()
    {
        foreach (var purpose in new[] { VisitPurpose.CookieSaturation, VisitPurpose.AdPollution })
        {
            foreach (var action in Run(purpose, 300))
            {
                Assert.Equal(NoiseKind.Visit, action.Kind);
                Assert.True(Safety.IsAllowed(action), action.Target.AbsoluteUri);
                Assert.True(Crawl.IsCuratedHost(action.Target.Host));
                Assert.False(action.ClickResult);
                Assert.InRange(action.Dwell!.Value.TotalSeconds, 1.5, 90 * 3);
            }
        }
    }

    [Fact]
    public void Ad_pollution_is_page_views_of_commercial_categories_only()
    {
        var commercial = SiteVisitNoiseSource.CommercialCategories
            .SelectMany(c => Crawl.For(c)).ToHashSet();
        foreach (var action in Run(VisitPurpose.AdPollution, 400))
        {
            Assert.Contains(action.Target, commercial);
            Assert.Equal(0, action.FollowLinks);
            Assert.InRange(action.Dwell!.Value.TotalSeconds, 1.5, 45 * 3);
        }
    }

    [Fact]
    public void Cookie_saturation_sometimes_follows_up_to_three_links()
    {
        var follows = Run(VisitPurpose.CookieSaturation, 2000).Where(a => Crawl.MayReadOn(a.Target.Host)).Select(a => a.FollowLinks).ToList();
        Assert.All(follows, f => Assert.InRange(f, 0, SiteVisitNoiseSource.MaxFollowLinks));
        Assert.InRange(follows.Count(f => f == 0) / (double)follows.Count, 0.35, 0.45);
        Assert.Contains(3, follows);
        Assert.True(follows.Count(f => f == 1) > follows.Count(f => f == 2));
    }

    [Fact]
    public void Does_not_repeat_a_recent_page_across_visit_sources()
    {
        var recent = new RecentVisits();
        var browse = new SiteVisitNoiseSource(new FixedTargeting(), Crawl, VisitPurpose.AdPollution, recent);
        var ads = new SiteVisitNoiseSource(new FixedTargeting(), Crawl, VisitPurpose.AdPollution, recent);
        var random = new Random(4);
        var urls = Enumerable.Range(0, RecentVisits.DefaultCapacity / 2)
            .SelectMany(_ => browse.GenerateSession(random).Actions.Concat(ads.GenerateSession(random).Actions))
            .Select(a => a.Target)
            .ToList();
        Assert.Equal(urls.Count, urls.Distinct().Count());
    }

    [Fact]
    public void Visits_open_listed_pages_only()
    {
        var listed = Categories.All.SelectMany(Crawl.For).ToHashSet();
        Assert.All(Run(VisitPurpose.CookieSaturation, 300), a => Assert.Contains(a.Target, listed));
        Assert.All(Run(VisitPurpose.AdPollution, 300), a => Assert.Contains(a.Target, listed));
    }

    [Fact]
    public void Persona_returns_to_a_few_favourite_sites_in_its_interests()
    {
        var weights = Categories.All.ToDictionary(c => c, c => c == Category.Cooking ? 1.0 : 0.0);
        var persona = MakePersona("fav-1", Category.Cooking, Category.Travel);
        var source = new SiteVisitNoiseSource(new FixedTargeting(persona, weights), Crawl, VisitPurpose.CookieSaturation);
        var habits = PersonaHabits.For(persona);
        var favorites = source.FavoritesFor(persona, habits);
        Assert.InRange(favorites.Values.Sum(v => v.Count), 1, habits.FavoriteCount);
        Assert.All(favorites.Keys, k => Assert.Contains(k, persona.Interests));
        Assert.Equal(favorites.Values.SelectMany(v => v), source.FavoritesFor(persona, habits).Values.SelectMany(v => v)); // stable

        if (favorites.TryGetValue(Category.Cooking, out var cookingFavorites))
        {
            var random = new Random(9);
            var hosts = Enumerable.Range(0, 600).SelectMany(_ => source.GenerateSession(random).Actions).Select(a => CrawlList.SiteOf(a.Target.Host)).ToList();
            var share = hosts.Count(cookingFavorites.Contains) / (double)hosts.Count;
            Assert.InRange(share, habits.FavoriteShare * 0.8, Math.Min(1, habits.FavoriteShare + 0.25));
        }
    }

    [Fact]
    public void Habits_differ_between_personas_and_stay_fixed_for_one()
    {
        var a = PersonaHabits.For(MakePersona("a"));
        var b = PersonaHabits.For(MakePersona("b"));
        Assert.Equal(a, PersonaHabits.For(MakePersona("a")));
        Assert.NotEqual(a, b);
        Assert.InRange(a.ClickChance, 0.55, 0.85);
        Assert.InRange(a.SinglePageShare, 0.25, 0.55);
        Assert.InRange(a.FavoriteCount, 5, 15);
        Assert.Equal(PersonaHabits.Default, PersonaHabits.For(null));
    }

    [Fact]
    public void Weights_give_search_most_sessions()
    {
        Assert.Equal(0.35, new SiteVisitNoiseSource(new FixedTargeting(), Crawl, VisitPurpose.CookieSaturation).Weight);
        Assert.Equal(0.15, new SiteVisitNoiseSource(new FixedTargeting(), Crawl, VisitPurpose.AdPollution).Weight);
    }

    [Fact]
    public void Follows_the_targeting_weights_and_persona()
    {
        var weights = Categories.All.ToDictionary(c => c, c => c == Category.Cooking ? 1.0 : 0.0);
        var persona = new Persona("p1", "t", "AGE_25_34", "ENGINEER", "US_WEST", [Category.Cooking], DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue);
        var cooking = Crawl.For(Category.Cooking).ToHashSet();
        var actions = Run(VisitPurpose.CookieSaturation, 30, new FixedTargeting(persona, weights));
        Assert.All(actions, a =>
        {
            Assert.Contains(a.Target, cooking);
            Assert.Equal("p1", a.PersonaId);
        });
    }

    [Fact]
    public void News_pages_are_opened_but_never_read_on()
    {
        var crawl = new CrawlList(Safety, ["COOKING https://www.nytimes.com/section/food", "COOKING https://www.seriouseats.com/bread"], newsHosts: ["nytimes.com"]);
        var source = new SiteVisitNoiseSource(new FixedTargeting(), crawl, VisitPurpose.CookieSaturation);
        var random = new Random(4);
        var actions = Enumerable.Range(0, 300).SelectMany(_ => source.GenerateSession(random).Actions).ToList();
        Assert.Contains(actions, a => a.Target.Host == "www.nytimes.com");
        Assert.All(actions.Where(a => a.Target.Host == "www.nytimes.com"), a => Assert.Equal(0, a.FollowLinks));
        Assert.Contains(actions, a => a.Target.Host == "www.seriouseats.com" && a.FollowLinks > 0);
    }

    [Fact]
    public void Popular_sites_are_visited_more_than_obscure_ones_but_none_takes_over()
    {
        var lines = PopularityHosts.SelectMany(h => Enumerable.Range(0, h == "tiny1.com" ? 6 : 1).Select(i => $"COOKING https://{h}/page{i}"));
        var crawl = new CrawlList(Safety, lines, popularity: new SitePopularity(["big.com 50", "mid.com 20000"]));
        var source = new SiteVisitNoiseSource(new FixedTargeting(), crawl, VisitPurpose.CookieSaturation, new RecentVisits(capacity: 1));
        var random = new Random(9);
        var counts = Enumerable.Range(0, 4000)
            .SelectMany(_ => source.GenerateSession(random).Actions)
            .GroupBy(a => a.Target.Host)
            .ToDictionary(g => g.Key, g => g.Count() / 4000.0);
        Assert.InRange(counts["big.com"], 0.25, 0.35); // capped at 30%
        Assert.True(counts["mid.com"] > counts["tiny2.com"] * 2);
        Assert.True(counts["tiny1.com"] < counts["tiny2.com"] * 2); // six listed pages don't make a site six times as likely
    }

    [Fact]
    public void News_share_of_a_draw_is_capped_and_the_rest_keep_their_proportions()
    {
        var shares = SiteVisitNoiseSource.CapNewsShare([0.3, 0.3, 0.2, 0.2], [true, true, false, false]);
        Assert.Equal(1.0, shares.Sum(), 9);
        Assert.Equal(SiteVisitNoiseSource.MaxNewsShare, shares[0] + shares[1], 9);
        Assert.Equal(shares[2], shares[3], 9);
        Assert.Equal([0.05, 0.95], SiteVisitNoiseSource.CapNewsShare([0.05, 0.95], [true, false])); // within the cap
        Assert.Equal([1.0], SiteVisitNoiseSource.CapNewsShare([1.0], [true])); // only news: nothing to move it to
    }

    [Fact]
    public void News_is_a_small_share_of_each_category_and_never_a_favourite()
    {
        var random = new Random(5);
        foreach (var category in (Category[])[Category.Sports, Category.Food, Category.Travel])
        {
            var weights = Categories.All.ToDictionary(c => c, c => c == category ? 1.0 : 0.0);
            var source = new SiteVisitNoiseSource(new FixedTargeting(null, weights), Crawl, VisitPurpose.CookieSaturation);
            var actions = Enumerable.Range(0, 2000).SelectMany(_ => source.GenerateSession(random).Actions).ToList();
            var news = actions.Count(a => Crawl.IsNewsHost(a.Target.Host)) / (double)actions.Count;
            Assert.InRange(news, 0.02, 0.18);
        }

        for (var i = 0; i < 200; i++)
        {
            var persona = MakePersona("p" + i, Category.Sports, Category.Food, Category.Travel, Category.Entertainment);
            var favorites = FavoriteSites.Compute(persona, Crawl, PersonaHabits.For(persona)).Values.SelectMany(s => s).ToList();
            Assert.DoesNotContain(favorites, s => Crawl.IsNewsHost(s));
            Assert.Equal(favorites.Count, favorites.Distinct().Count());
        }
    }

    [Fact]
    public void Empty_crawl_list_gives_empty_sessions()
    {
        var source = new SiteVisitNoiseSource(new FixedTargeting(), new CrawlList(Safety, []), VisitPurpose.CookieSaturation);
        Assert.Empty(source.GenerateSession(new Random(0)).Actions);
    }

    [Fact]
    public void Dwell_mixes_bounces_a_typical_body_and_rare_long_reads()
    {
        var random = new Random(3);
        var samples = Enumerable.Range(0, 5000).Select(_ => DwellTime.Sample(random, 25, 10, 90).TotalSeconds).ToList();
        Assert.All(samples, s => Assert.InRange(s, 1.5, 270));
        Assert.InRange(samples.Count(s => s < 5) / 5000.0, DwellTime.BounceShare - 0.03, DwellTime.BounceShare + 0.03);
        Assert.InRange(samples.Count(s => s > 90) / 5000.0, DwellTime.LongShare - 0.015, DwellTime.LongShare + 0.015);
        var body = samples.Where(s => s is >= 10 and <= 90).OrderBy(s => s).ToList();
        Assert.InRange(body[body.Count / 2], 22, 29);
        var scaled = DwellTime.Sample(new Random(3), 25, 10, 90, scale: 2);
        var unscaled = DwellTime.Sample(new Random(3), 25, 10, 90);
        Assert.True(scaled >= unscaled);
    }
}
