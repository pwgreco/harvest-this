using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;

namespace HarvestThis.Core.Tests.Execution;

public class DnsNoiseTests
{
    private static readonly SafetyFilter Safety = new();
    private static readonly string[] AllowedSites = ["wikipedia.org", "rei.com", "allrecipes.com", "etsy.com", "seriouseats.com", "casino.com"];

    private static bool MayOpen(string host) => AllowedSites.Contains(LinkPicker.RegistrableDomain(host));

    private static PageLink L(int i, string href, bool content = false, bool ad = false) => new(i, href, "a link", ad, content);

    [Fact]
    public void Candidates_are_allow_listed_other_sites_main_content_first()
    {
        var candidates = DnsPrefetch.Candidates(new Uri("https://www.seriouseats.com/bread"),
        [
            L(0, "https://shop.seriouseats.com/cake"), // same site
            L(1, "https://www.etsy.com/shop"),
            L(2, "https://en.wikipedia.org/wiki/Bread", content: true),
            L(3, "https://www.rei.com/", ad: true), // an ad
            L(4, "https://www.google.com/search?q=x"), // engine
            L(5, "https://www.unknown-blog.net/"), // not allow-listed
            L(6, "mailto:x@rei.com"),
            L(7, "https://www.etsy.com/other"), // repeat
            L(8, "https://www.casino.com/"), // allow-listed here, but the safety filter blocks it
            L(9, "https://apps.apple.com/app/id1"), // app store
        ], Safety, MayOpen);
        Assert.Equal(["en.wikipedia.org", "www.etsy.com"], candidates);
    }

    [Fact]
    public void Pick_hints_one_to_three_prominent_sites_on_some_pages()
    {
        string[] candidates = ["a.rei.com", "b.etsy.com", "c.allrecipes.com", "d.wikipedia.org", "e.rei.com", "f.etsy.com", "g.wikipedia.org"];
        var random = new Random(1);
        var picks = Enumerable.Range(0, 2000).Select(_ => DnsPrefetch.Pick(candidates, random)).ToList();
        Assert.InRange(picks.Count(p => p.Count > 0) / 2000.0, DnsPrefetch.PageShare - 0.04, DnsPrefetch.PageShare + 0.04);
        Assert.All(picks, p =>
        {
            Assert.InRange(p.Count, 0, DnsPrefetch.MaxHosts);
            Assert.Equal(p.Count, p.Distinct().Count());
            Assert.DoesNotContain("g.wikipedia.org", p); // only the first few links are hinted
        });
        Assert.Contains(picks, p => p.Count == 1);
        Assert.Contains(picks, p => p.Count == DnsPrefetch.MaxHosts);
        Assert.Empty(DnsPrefetch.Pick([], random));
    }

    [Fact]
    public void Hint_script_adds_dns_prefetch_links_and_refuses_anything_but_host_names()
    {
        var script = DnsPrefetch.HintScript(["en.wikipedia.org", "www.etsy.com"]);
        Assert.Contains("dns-prefetch", script, StringComparison.Ordinal);
        Assert.Contains("[\"en.wikipedia.org\",\"www.etsy.com\"]", script, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => DnsPrefetch.HintScript(["evil.com'];alert(1);//"]));
        Assert.Throws<ArgumentException>(() => DnsPrefetch.HintScript(["https://x.com"]));
        Assert.Throws<ArgumentException>(() => DnsPrefetch.HintScript(["localhost"]));
        Assert.Throws<ArgumentException>(() => DnsPrefetch.HintScript(["a.com\n"]));
        Assert.Equal(2, DnsPrefetch.ParseAdded("2"));
        Assert.Equal(0, DnsPrefetch.ParseAdded("null"));
        Assert.Equal(0, DnsPrefetch.ParseAdded(null));
        Assert.Equal(0, DnsPrefetch.ParseAdded("-1"));
    }
}
