using HarvestThis.Core.Safety;
using HarvestThis.Core.Sources;
using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Tests.Sources;

public class CrawlListTests
{
    private static readonly SafetyFilter Safety = new();

    [Fact]
    public void Embedded_list_loads_https_pages_for_most_categories_and_all_pass_the_filter()
    {
        var crawl = new CrawlList(Safety);
        var populated = Categories.All.Count(c => crawl.For(c).Count > 0);
        Assert.True(populated >= 20, $"only {populated} categories have pages");
        foreach (var category in Categories.All)
        {
            foreach (var url in crawl.For(category))
            {
                Assert.Equal(Uri.UriSchemeHttps, url.Scheme);
                Assert.True(Safety.IsAllowed(new NoiseAction(NoiseKind.Visit, url, "test")), url.AbsoluteUri);
                Assert.DoesNotContain("health", url.Host, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void Skips_malformed_unsafe_and_non_https_lines()
    {
        var crawl = new CrawlList(Safety,
        [
            "COOKING https://www.seriouseats.com/bread",
            "COOKING http://insecure.com/",
            "NOT_A_CATEGORY https://a.com/",
            "COOKING",
            "COOKING https://www.webmd.com/diet",
            "COOKING https://casino-recipes.com/",
        ]);
        Assert.Equal([new Uri("https://www.seriouseats.com/bread")], crawl.For(Category.Cooking));
    }

    [Fact]
    public void Curated_hosts_match_www_and_subdomains_but_not_lookalikes()
    {
        var crawl = new CrawlList(Safety, ["COOKING https://www.seriouseats.com/bread"]);
        Assert.True(crawl.IsCuratedHost("seriouseats.com"));
        Assert.True(crawl.IsCuratedHost("www.seriouseats.com"));
        Assert.True(crawl.IsCuratedHost("recipes.seriouseats.com"));
        Assert.False(crawl.IsCuratedHost("notseriouseats.com"));
        Assert.False(crawl.IsCuratedHost("seriouseats.com.evil.net"));
        Assert.False(crawl.IsCuratedHost("com"));
    }

    [Fact]
    public void Crawl_list_has_none_of_the_known_sensitive_sites()
    {
        string[] sensitive =
        [
            "webmd.com", "cdc.gov", "nih.gov", "who.int", "equifax.com", "experian.com", "transunion.com",
            "lendingtree.com", "ancestry.com", "familysearch.org", "bfrb.org", "coinbase.com", "eff.org",
            "peta.org", "dhs.gov", "bbb.org", "seniorliving.org", "foxnews.com", "breitbart.com", "cnn.com",
        ];
        var crawl = new CrawlList(Safety);
        var hosts = Categories.All.SelectMany(crawl.For).Select(u => CrawlList.SiteOf(u.Host)).ToHashSet();
        foreach (var site in sensitive)
        {
            Assert.DoesNotContain(hosts, h => h == site || h.EndsWith("." + site, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void News_sites_are_listed_only_as_section_pages_and_are_read_only()
    {
        var crawl = new CrawlList(Safety);
        var newsPages = Categories.All.SelectMany(crawl.For).Where(u => crawl.IsNewsHost(u.Host)).ToList();
        Assert.True(newsPages.Count >= 30, $"only {newsPages.Count} news pages");
        Assert.All(newsPages, u =>
        {
            Assert.False(crawl.MayReadOn(u.Host), u.AbsoluteUri);
            Assert.True(crawl.MayOpenResult(u.Host), u.AbsoluteUri);
            Assert.True(u.AbsolutePath.Length > 1, $"{u} is a front page"); // sections only: front pages lead with politics
            Assert.DoesNotMatch("(?i)politic|election|opinion|world|nation|us-news|uk-news", u.AbsolutePath);
        });
        Assert.True(crawl.IsNewsHost("www.nytimes.com"));
        Assert.True(crawl.IsNewsHost("edition.bbc.co.uk"));
        Assert.False(crawl.IsNewsHost("seriouseats.com"));
    }

    [Fact]
    public void Read_on_is_curated_non_news_only_and_results_may_also_open_top_sites()
    {
        var crawl = new CrawlList(
            Safety,
            ["COOKING https://www.seriouseats.com/bread", "FOOD https://www.nytimes.com/section/food"],
            popularSites: ["en.wikipedia.org", "wikipedia.org", "reddit.com", "webmd.com", "casino.com", "blogspot.com"],
            newsHosts: ["nytimes.com"]);
        Assert.True(crawl.MayReadOn("www.seriouseats.com"));
        Assert.False(crawl.MayReadOn("www.nytimes.com")); // listed, but news
        Assert.False(crawl.MayReadOn("en.wikipedia.org")); // a top site, not curated
        Assert.True(crawl.MayOpenResult("en.wikipedia.org"));
        Assert.True(crawl.MayOpenResult("www.reddit.com"));
        Assert.True(crawl.MayOpenResult("www.nytimes.com"));
        Assert.False(crawl.MayOpenResult("www.webmd.com")); // the safety filter applies to the top-site list too
        Assert.False(crawl.MayOpenResult("casino.com"));
        Assert.False(crawl.MayOpenResult("notwikipedia.org"));
        Assert.True(crawl.MayOpenResult("wikipedia.org"));
        Assert.True(crawl.MayOpenResult("www.wikipedia.org"));
        Assert.False(crawl.MayOpenResult("example.com"));
        Assert.True(crawl.MayOpenResult("blogspot.com"));
        Assert.False(crawl.MayOpenResult("anyone.blogspot.com")); // top sites match exactly: tenants don't count
        Assert.False(crawl.MayOpenResult("old.reddit.com"));
    }

    [Fact]
    public void Read_only_curated_sites_are_opened_but_not_read_on()
    {
        var crawl = new CrawlList(
            Safety,
            ["FINANCE https://www.nerdwallet.com/banking", "COOKING https://www.seriouseats.com/bread"],
            popularSites: [],
            newsHosts: [],
            readOnlyHosts: ["nerdwallet.com"]);
        Assert.True(crawl.IsCuratedHost("www.nerdwallet.com"));
        Assert.True(crawl.MayOpenResult("www.nerdwallet.com"));
        Assert.False(crawl.MayReadOn("www.nerdwallet.com"));
        Assert.True(crawl.MayReadOn("www.seriouseats.com"));
        Assert.False(crawl.IsNewsHost("www.nerdwallet.com"));
    }

    [Fact]
    public void Embedded_read_only_sites_are_not_read_on()
    {
        var crawl = new CrawlList(Safety);
        foreach (var site in (string[])["forbes.com", "pbs.org", "nerdwallet.com", "sofi.com", "un.org", "ewg.org"])
        {
            Assert.False(crawl.MayReadOn("www." + site), site);
        }
    }

    [Fact]
    public void Embedded_top_sites_include_big_general_sites_but_no_sensitive_ones()
    {
        var crawl = new CrawlList(Safety);
        foreach (var site in (string[])["en.wikipedia.org", "www.reddit.com", "www.youtube.com", "www.amazon.com", "www.imdb.com"])
        {
            Assert.True(crawl.MayOpenResult(site), site);
        }

        string[] sensitive =
        [
            "pornhub.com", "xvideos.com", "onlyfans.com", "foxnews.com", "breitbart.com", "dailykos.com", "politico.com",
            "huffpost.com", "cnn.com", "webmd.com", "mayoclinic.org", "healthline.com", "goodrx.com", "draftkings.com",
            "bet365.com", "coinbase.com", "binance.com", "match.com", "tinder.com", "biblegateway.com", "jw.org",
            "ssa.gov", "nih.gov", "gov.uk", "army.mil", "bit.ly", "creditkarma.com", "experian.com",
            "x.com", "tiktok.com", "tumblr.com", "imgur.com", "archive.org", "anyone.blogspot.com", "someone.github.io",
            "care.com", "westernunion.com", "teenvogue.com",
        ];
        foreach (var site in sensitive)
        {
            Assert.False(crawl.MayOpenResult(site), site);
        }

        var lines = EmbeddedData.ReadLines("popular_sites.txt").ToList();
        Assert.InRange(lines.Count, 5_000, 10_000);
        Assert.Equal(lines.Count, lines.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
