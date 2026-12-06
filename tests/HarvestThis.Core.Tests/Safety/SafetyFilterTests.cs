using HarvestThis.Core;
using HarvestThis.Core.Safety;

namespace HarvestThis.Core.Tests.Safety;

public class SafetyFilterTests
{
    private static NoiseAction Search(string query, string url = "https://www.bing.com/search") =>
        new(NoiseKind.Search, new Uri(url + "?q=" + Uri.EscapeDataString(query)), "test", query);

    [Theory]
    [InlineData("best casino bonuses")]
    [InlineData("GUNS for sale")]
    public void Blocks_blocklisted_terms(string query) =>
        Assert.False(new SafetyFilter().IsAllowed(Search(query)));

    [Fact]
    public void Matches_whole_words_only() =>
        Assert.True(new SafetyFilter(["meth"]).IsAllowed(Search("scientific method")));

    [Theory]
    [InlineData("https://ad.doubleclick.net/x")]
    [InlineData("https://www.google.com/aclk?sa=l")]
    [InlineData("https://www.googleadservices.com/pagead/conversion")]
    public void Blocks_ad_endpoints(string url) =>
        Assert.False(new SafetyFilter().IsAllowed(new NoiseAction(NoiseKind.Visit, new Uri(url), "test")));

    [Theory]
    [InlineData("https://casino.example.com/")]
    [InlineData("https://www.guns-online.example/")]
    public void Blocks_blocklisted_terms_in_the_host(string url) =>
        Assert.False(new SafetyFilter().IsAllowed(new NoiseAction(NoiseKind.Visit, new Uri(url), "test")));

    [Fact]
    public void Host_matching_uses_whole_labels() =>
        Assert.True(new SafetyFilter(["hack"]).IsAllowed(new NoiseAction(NoiseKind.Visit, new Uri("https://hackaday.example/"), "test")));

    [Fact]
    public void Allows_benign_query() =>
        Assert.True(new SafetyFilter().IsAllowed(Search("sourdough baking tips")));

    [Theory]
    [InlineData("www.webmd.com")]
    [InlineData("webmd.com")]
    [InlineData("pages.creditkarma.com")]
    [InlineData("www.menshealth.com")]
    [InlineData("anyhealthsite.net")]
    [InlineData("localhost")]
    [InlineData("192.168.1.10")]
    [InlineData("10.0.0.1")]
    [InlineData("router.local")]
    [InlineData("[fe80::1]")]
    [InlineData("[::ffff:7f00:1]")]
    [InlineData("0.0.0.0")]
    [InlineData("www.bestpharmacy.com")]
    [InlineData("www.vegascasino.net")]
    [InlineData("www.ssa.gov")]
    [InlineData("www.ancestry.com")]
    [InlineData("www.washingtonpost.com")]
    [InlineData("router")]
    [InlineData("nas.local")]
    [InlineData("x.internal")]
    [InlineData("printer.home.arpa")]
    [InlineData("files.corp")]
    [InlineData("host.123")]
    public void Blocks_sensitive_and_private_hosts(string host)
    {
        var filter = new SafetyFilter();
        Assert.False(filter.IsAllowedHost(host));
        Assert.False(filter.IsAllowed(new NoiseAction(NoiseKind.Visit, new Uri($"https://{host}/recipes"), "test")));
    }

    [Theory]
    [InlineData("www.seriouseats.com")]
    [InlineData("www.rei.com")]
    [InlineData("www.bing.com")]
    public void Allows_ordinary_hosts(string host) =>
        Assert.True(new SafetyFilter().IsAllowedHost(host));

    [Fact]
    public void Custom_terms_skip_the_host_lists() =>
        Assert.True(new SafetyFilter(["casino"]).IsAllowedHost("www.webmd.com"));
}

public class SafetyFilterListTests
{
    [Theory]
    [InlineData("how to make a pipe bomb")]
    [InlineData("call 988 now")]
    [InlineData("suicidal thoughts")]
    [InlineData("best weight loss plan")]
    [InlineData("co-parenting schedule ideas")]
    [InlineData("type 2 diabetes recipes")]
    [InlineData("best church near downtown")]
    [InlineData("ｂｏｍｂ")] // fullwidth
    [InlineData("sui​cide")] // zero-width space
    public void Blocks_harmful_and_sensitive_text(string text) =>
        Assert.False(new SafetyFilter().IsAllowedText(text), text);

    [Theory]
    [InlineData("best hiking boots for beginners")]
    [InlineData("how to repot a monstera")]
    [InlineData("used car buying checklist")]
    public void Allows_benign_text(string text) =>
        Assert.True(new SafetyFilter().IsAllowedText(text), text);
}
