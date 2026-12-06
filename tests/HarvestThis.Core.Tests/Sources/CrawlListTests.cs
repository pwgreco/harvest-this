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
            "peta.org", "nytimes.com", "theguardian.com", "dhs.gov", "bbb.org", "seniorliving.org",
        ];
        var crawl = new CrawlList(Safety);
        var hosts = Categories.All.SelectMany(crawl.For).Select(u => CrawlList.SiteOf(u.Host)).ToHashSet();
        foreach (var site in sensitive)
        {
            Assert.DoesNotContain(hosts, h => h == site || h.EndsWith("." + site, StringComparison.Ordinal));
        }
    }
}
