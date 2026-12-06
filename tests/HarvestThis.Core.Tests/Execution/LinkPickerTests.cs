using System.Text;
using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;

namespace HarvestThis.Core.Tests.Execution;

public class LinkPickerTests
{
    private static readonly SafetyFilter Safety = new();
    private static readonly HashSet<string> Curated = ["seriouseats.com", "rei.com", "allrecipes.com"];

    private static bool IsCurated(string host) =>
        Curated.Contains(host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host);

    private static PageLink L(int i, string href, string text = "a link") => new(i, href, text);

    [Fact]
    public void Result_pick_never_returns_engine_ad_or_app_store_links()
    {
        var links = new[]
        {
            L(0, "https://www.googleadservices.com/pagead/aclk?sa=L&adurl=https://www.rei.com/"),
            L(1, "https://www.bing.com/aclk?ld=e8&u=aHR0cHM6Ly93d3cucmVpLmNvbS8"),
            L(2, "https://ad.doubleclick.net/ddm/clk/123"),
            L(3, "https://apps.apple.com/app/id1"),
            L(4, "https://www.google.com/search?q=more"),
            L(5, "https://r.search.yahoo.com/cbclk2/dWU9MQ/RU=https%3a%2f%2fwww.rei.com%2f/RK=2"),
        };
        for (var seed = 0; seed < 50; seed++)
        {
            Assert.Null(LinkPicker.PickResult(links, IsCurated, Safety, new Random(seed)));
        }
    }

    [Fact]
    public void Result_pick_requires_a_curated_site()
    {
        var links = new[] { L(0, "https://random-blog.net/sourdough"), L(1, "https://www.seriouseats.com/sourdough") };
        for (var seed = 0; seed < 50; seed++)
        {
            Assert.Equal(1, LinkPicker.PickResult(links, IsCurated, Safety, new Random(seed))!.Link.Index);
        }
    }

    [Fact]
    public void Result_pick_skips_blocked_topics_and_account_pages()
    {
        var links = new[]
        {
            L(0, "https://www.rei.com/account/login"),
            L(1, "https://www.allrecipes.com/casino-night-snacks"),
            L(2, "https://www.seriouseats.com/cart"),
        };
        Assert.Null(LinkPicker.PickResult(links, IsCurated, Safety, new Random(0)));
    }

    [Fact]
    public void Result_pick_leans_to_the_top_result()
    {
        var links = new[]
        {
            L(0, "https://www.seriouseats.com/a"), L(1, "https://www.rei.com/b"), L(2, "https://www.allrecipes.com/c"),
        };
        var counts = new int[3];
        var random = new Random(7);
        for (var i = 0; i < 4000; i++)
        {
            counts[LinkPicker.PickResult(links, IsCurated, Safety, random)!.Link.Index]++;
        }

        Assert.InRange(counts[0] / 4000.0, 0.50, 0.60);
        Assert.True(counts[0] > counts[1] && counts[1] > counts[2]);
    }

    [Fact]
    public void Result_pick_takes_one_link_per_site()
    {
        var links = new[] { L(0, "https://www.rei.com/a"), L(1, "https://rei.com/b"), L(2, "https://www.allrecipes.com/c") };
        var seen = Enumerable.Range(0, 200).Select(s => LinkPicker.PickResult(links, IsCurated, Safety, new Random(s))!.Link.Index).ToHashSet();
        Assert.DoesNotContain(1, seen);
    }

    [Fact]
    public void Engine_redirects_are_judged_by_the_result_they_wrap()
    {
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("https://www.rei.com/learn/expert-advice/backpacking.html"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var bing = new Uri($"https://www.bing.com/ck/a?!&&p=abc&u=a1{b64}&ntb=1");
        Assert.Equal("www.rei.com", LinkPicker.ResultDestination(bing)!.Host);

        var yahoo = new Uri("https://r.search.yahoo.com/_ylt=Awr/RV=2/RE=1/RO=10/RU=https%3a%2f%2fwww.seriouseats.com%2fbread%2f/RK=2/RS=x-");
        Assert.Equal(new Uri("https://www.seriouseats.com/bread/"), LinkPicker.ResultDestination(yahoo));

        var google = new Uri("https://www.google.com/url?q=https%3A%2F%2Fwww.allrecipes.com%2Frecipe%2F1&sa=U");
        Assert.Equal("www.allrecipes.com", LinkPicker.ResultDestination(google)!.Host);

        var pick = LinkPicker.PickResult([L(0, bing.AbsoluteUri)], IsCurated, Safety, new Random(0));
        Assert.Equal(0, pick!.Link.Index);
        Assert.Equal("www.rei.com", pick.Destination.Host);
    }

    [Fact]
    public void Undecodable_or_ad_engine_redirects_go_nowhere()
    {
        Assert.Null(LinkPicker.ResultDestination(new Uri("https://www.bing.com/ck/a?u=zz***")));
        Assert.Null(LinkPicker.ResultDestination(new Uri("https://www.bing.com/ck/a?p=1")));
        Assert.Null(LinkPicker.ResultDestination(new Uri("https://r.search.yahoo.com/cbclk/RU=https%3a%2f%2frei.com/RK=0")));
        Assert.Null(LinkPicker.ResultDestination(new Uri("https://www.google.com/url?q=javascript:alert(1)")));
        var plain = new Uri("https://www.rei.com/");
        Assert.Equal(plain, LinkPicker.ResultDestination(plain));
    }

    [Fact]
    public void Same_site_pick_stays_on_site_and_skips_visited_home_and_transactional_pages()
    {
        var current = new Uri("https://www.rei.com/learn/camping");
        var links = new[]
        {
            L(0, "https://www.othersite.com/page"),
            L(1, "https://www.rei.com/"),
            L(2, "https://www.rei.com/learn/camping#top"),
            L(3, "https://www.rei.com/checkout"),
            L(4, "https://www.rei.com/product/123", "Add to cart"),
            L(5, "https://www.rei.com/guide.pdf"),
            L(6, "https://www.rei.com/learn/hiking"),
            L(7, "https://rei.com/learn/visited/"),
            L(8, "https://www.rei.com/search?q=x&redirect=/account"),
            L(9, "mailto:help@rei.com"),
        };
        var visited = new HashSet<string> { LinkPicker.Normalize(new Uri("https://www.rei.com/learn/visited")) };
        for (var seed = 0; seed < 100; seed++)
        {
            var pick = LinkPicker.PickSameSite(links, current, visited, _ => true, Safety, new Random(seed));
            Assert.Equal(6, pick!.Link.Index);
        }
    }

    [Fact]
    public void Same_site_pick_follows_nothing_from_a_site_that_may_not_be_read_on()
    {
        var links = new[] { L(0, "https://www.nytimes.com/section/food/recipes"), L(1, "https://www.nytimes.com/2026/12/06/dining/bread.html") };
        var current = new Uri("https://www.nytimes.com/section/food");
        for (var seed = 0; seed < 20; seed++)
        {
            Assert.Null(LinkPicker.PickSameSite(links, current, new HashSet<string>(), _ => false, Safety, new Random(seed)));
            Assert.NotNull(LinkPicker.PickSameSite(links, current, new HashSet<string>(), _ => true, Safety, new Random(seed)));
        }
    }

    [Theory]
    [InlineData("https://shop.example.com/login")]
    [InlineData("https://shop.example.com/My-Account/orders")]
    [InlineData("https://shop.example.com/sign-in?next=/")]
    [InlineData("https://shop.example.com/basket")]
    [InlineData("https://shop.example.com/files/setup.EXE")]
    [InlineData("https://shop.example.com/item?add-to-cart=12")]
    [InlineData("https://shop.example.com/wp-login.php")]
    public void Transactional_and_download_links_are_skipped(string href) =>
        Assert.True(LinkPicker.IsSkipped(new Uri(href), "x"));

    [Theory]
    [InlineData("Buy now")]
    [InlineData("SIGN IN to continue")]
    [InlineData("Donate today")]
    public void Cart_like_link_text_is_skipped(string text) =>
        Assert.True(LinkPicker.IsSkipped(new Uri("https://shop.example.com/product/1"), text));

    [Fact]
    public void Content_pages_are_not_skipped() =>
        Assert.False(LinkPicker.IsSkipped(new Uri("https://www.rei.com/learn/expert-advice/tents.html"), "Choosing a tent"));

    [Fact]
    public void Parses_collected_links_and_tolerates_garbage()
    {
        var links = LinkPicker.ParseLinks("""[{"i":3,"h":"https://a.com/x","t":"Hello","a":false,"c":true},{"i":"bad"},{"i":4,"h":"https://a.com/y"},{"i":-1,"h":"https://a.com/z","a":false},5]""");
        // A link without a readable ad flag is treated as an ad: unknown is never clickable.
        Assert.Equal([new PageLink(3, "https://a.com/x", "Hello", Ad: false, Content: true), new PageLink(4, "https://a.com/y", "", Ad: true)], links);
        Assert.Empty(LinkPicker.ParseLinks(null));
        Assert.Empty(LinkPicker.ParseLinks("not json"));
        Assert.Empty(LinkPicker.ParseLinks("""{"i":1}"""));
        Assert.Empty(LinkPicker.ParseLinks("null"));
    }

    [Fact]
    public void Click_script_checks_the_href_and_escapes_it()
    {
        var script = LinkPicker.ClickScript(new PageLink(7, "https://a.com/x?q=\"');alert(1)//", "t"));
        Assert.Contains("document.links[7]", script, StringComparison.Ordinal);
        Assert.Contains("l.href!==", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\"');alert", script, StringComparison.Ordinal); // the quote is escaped
        Assert.Contains("removeAttribute('target')", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Same_site_ignores_www()
    {
        Assert.True(LinkPicker.IsSameSite(new Uri("https://www.rei.com/a"), new Uri("https://rei.com/b")));
        Assert.False(LinkPicker.IsSameSite(new Uri("https://www.rei.com/a"), new Uri("https://rei.co/b")));
    }

    [Fact]
    public void Ad_flagged_links_are_never_picked()
    {
        var ads = new[] { new PageLink(0, "https://www.rei.com/a", "Tents", Ad: true), new PageLink(1, "https://www.rei.com/b", "Packs", Ad: true) };
        Assert.Null(LinkPicker.PickResult(ads, IsCurated, Safety, new Random(0)));
        Assert.Null(LinkPicker.PickSameSite(ads, new Uri("https://www.rei.com/learn"), new HashSet<string>(), _ => true, Safety, new Random(0)));
    }

    [Fact]
    public void A_rejected_first_link_does_not_hide_a_later_one_from_the_same_site()
    {
        var links = new[] { L(0, "https://www.rei.com/account/orders"), L(1, "https://www.rei.com/learn/tents") };
        for (var seed = 0; seed < 30; seed++)
        {
            Assert.Equal(1, LinkPicker.PickResult(links, IsCurated, Safety, new Random(seed))!.Link.Index);
        }
    }

    [Fact]
    public void Result_rank_is_kept_and_uncurated_top_results_mean_no_click()
    {
        var links = new[]
        {
            L(0, "https://one.net/a"), L(1, "https://two.net/a"), L(2, "https://three.net/a"), L(3, "https://four.net/a"),
            L(4, "https://www.rei.com/a"),
        };
        var picks = Enumerable.Range(0, 2000).Select(s => LinkPicker.PickResult(links, IsCurated, Safety, new Random(s))).ToList();
        var clicked = picks.Count(p => p is not null) / 2000.0;
        Assert.InRange(clicked, 0.16, 0.25); // only when rank 3 or lower was chosen (0.45^2 = 0.2)
    }

    [Theory]
    [InlineData("https://shop.example.com/customer/login.php")]
    [InlineData("https://shop.example.com/signin.html")]
    [InlineData("https://shop.example.com/cart.aspx")]
    [InlineData("https://shop.example.com/shopping-cart")]
    [InlineData("https://shop.example.com/view_cart")]
    [InlineData("https://shop.example.com/checkout.html")]
    [InlineData("https://www.amazon.com/sspa/click?ie=UTF8&spc=abc")]
    [InlineData("https://www.yelp.com/adredir?ad_business_id=1")]
    [InlineData("https://www.site.com/go/partner")]
    [InlineData("https://www.site.com/product?gclid=abc")]
    [InlineData("https://accounts.rei.com/")]
    [InlineData("https://login.rei.com/start")]
    [InlineData("https://www.secure.rei.com/x")]
    public void Transactional_redirector_and_account_host_links_are_skipped(string href) =>
        Assert.True(LinkPicker.IsSkipped(new Uri(href), "x"));

    [Theory]
    [InlineData("https://www.rei.com/learn/accounting-for-gear")]
    [InlineData("https://www.seriouseats.com/how-to-make-bread")]
    [InlineData("https://cooking.example.com/recipes/2024/stew.html")]
    public void Ordinary_pages_are_not_skipped(string href) =>
        Assert.False(LinkPicker.IsSkipped(new Uri(href), "Read more"));

    [Theory]
    [InlineData("www.example.com", "example.com")]
    [InlineData("shop.example.co.uk", "example.co.uk")]
    [InlineData("example.com", "example.com")]
    [InlineData("a.b.example.org", "example.org")]
    public void Registrable_domain_is_approximated(string host, string expected) =>
        Assert.Equal(expected, LinkPicker.RegistrableDomain(host));

    [Fact]
    public void Same_site_or_subdomain_allows_a_sites_own_hosts_only()
    {
        Assert.True(LinkPicker.IsSameSiteOrSubdomain(new Uri("https://www.google.com/search"), new Uri("https://consent.google.com/ml")));
        Assert.False(LinkPicker.IsSameSiteOrSubdomain(new Uri("https://www.rei.com/"), new Uri("https://www.rei.com.evil.net/")));
    }

    [Fact]
    public void Trusted_click_point_parsing_and_script_checks_for_covering_elements()
    {
        Assert.Equal((10, 20), LinkPicker.ParsePoint("""{"x":10,"y":20}"""));
        Assert.Null(LinkPicker.ParsePoint("null"));
        Assert.Null(LinkPicker.ParsePoint("""{"x":-1,"y":2}"""));
        Assert.Null(LinkPicker.ParsePoint("""{"x":"1","y":2}"""));
        Assert.Null(LinkPicker.ParsePoint("garbage"));
        var script = LinkPicker.PrepareClickScript(new PageLink(2, "https://a.com/x", "t"));
        Assert.Contains("elementFromPoint", script, StringComparison.Ordinal);
        Assert.Contains("l.contains(e)", script, StringComparison.Ordinal);
        Assert.Contains("document.links[2]", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Collect_script_flags_ads_and_prefers_main_content() =>
        Assert.True(LinkPicker.CollectLinksScript.Contains("sponsored", StringComparison.Ordinal)
            && LinkPicker.CollectLinksScript.Contains("data-ad", StringComparison.Ordinal)
            && LinkPicker.CollectLinksScript.Contains("main,article", StringComparison.Ordinal));
}
