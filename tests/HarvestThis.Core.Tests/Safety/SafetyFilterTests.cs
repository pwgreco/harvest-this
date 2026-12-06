using HarvestThis.Core;
using HarvestThis.Core.Safety;

namespace HarvestThis.Core.Tests.Safety;

public class SafetyFilterTests
{
    private static NoiseAction Search(string query, string url = "https://search.example/") =>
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

    [Fact]
    public void Allows_benign_query() =>
        Assert.True(new SafetyFilter().IsAllowed(Search("sourdough baking tips")));
}
