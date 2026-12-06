using HarvestThis.Core.Sources;

namespace HarvestThis.Core.Tests.Sources;

public class SitePopularityTests
{
    private static readonly SitePopularity Ranks = new(["big.com 10", "mid.com 5000", "small.org 400000", "bbc.co.uk 90", "bad line", "neg.com -3"]);

    [Fact]
    public void Site_is_the_longest_ranked_suffix_or_the_host_without_www()
    {
        Assert.Equal("bbc.co.uk", Ranks.SiteOf("www.bbc.co.uk"));
        Assert.Equal("bbc.co.uk", Ranks.SiteOf("news.bbc.co.uk"));
        Assert.Equal("big.com", Ranks.SiteOf("shop.big.com"));
        Assert.Equal("unknown.net", Ranks.SiteOf("www.unknown.net"));
        Assert.Null(Ranks.RankOf("neg.com"));
    }

    [Fact]
    public void Weight_falls_with_rank_with_a_cap_at_the_top_and_unranked_last()
    {
        Assert.Equal(Ranks.WeightOf("big.com"), Ranks.WeightOf("bbc.co.uk")); // both inside the cap
        Assert.True(Ranks.WeightOf("big.com") > Ranks.WeightOf("mid.com"));
        Assert.True(Ranks.WeightOf("mid.com") > Ranks.WeightOf("small.org"));
        Assert.True(Ranks.WeightOf("small.org") > Ranks.WeightOf("unknown.net"));
    }

    [Fact]
    public void Draw_weights_sum_to_one_and_no_site_passes_the_cap()
    {
        var shares = Ranks.DrawWeights(["big.com", "mid.com", "small.org", "unknown.net", "other.net"]);
        Assert.Equal(1.0, shares.Sum(), 9);
        Assert.All(shares, s => Assert.InRange(s, 0, SitePopularity.MaxSiteShare + 1e-9));
        Assert.Equal(SitePopularity.MaxSiteShare, shares[0], 9);
        Assert.True(shares[1] > shares[2] && shares[2] > shares[3]);
    }

    [Fact]
    public void Too_few_sites_for_the_cap_share_evenly_at_most()
    {
        var shares = SitePopularity.CapShares([100, 1], 0.3);
        Assert.Equal([0.5, 0.5], shares);
        Assert.Empty(SitePopularity.CapShares([], 0.3));
        Assert.Equal([1.0], SitePopularity.CapShares([0.001], 0.3));
    }

    [Fact]
    public void Embedded_ranks_cover_most_crawl_sites()
    {
        var ranks = new SitePopularity();
        var crawl = new CrawlList(new HarvestThis.Core.Safety.SafetyFilter(), popularity: ranks);
        var sites = HarvestThis.Core.Targeting.Categories.All.SelectMany(crawl.For).Select(u => ranks.SiteOf(u.Host)).Distinct().ToList();
        var ranked = sites.Count(s => ranks.RankOf(s) is not null);
        Assert.True(ranked > sites.Count * 0.8, $"{ranked} of {sites.Count} ranked");
    }
}
