using HarvestThis.Core;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Sources;

namespace HarvestThis.Core.Tests.Sources;

public class SearchQueryNoiseSourceTests
{
    private static readonly string[] Engines = ["https://search.example/?q={0}"];

    [Fact]
    public void Same_seed_produces_same_sequence()
    {
        var source = new SearchQueryNoiseSource(Engines);
        var a = Enumerable.Range(0, 20).Select(_ => source.Generate(new Random(42))).ToList();
        var b = Enumerable.Range(0, 20).Select(_ => source.Generate(new Random(42))).ToList();
        Assert.Equal(a, b);
    }

    [Fact]
    public void Produces_search_actions_with_escaped_query_in_url()
    {
        var source = new SearchQueryNoiseSource(Engines, topics: ["home espresso"]);
        var action = source.Generate(new Random(1));

        Assert.Equal(NoiseKind.Search, action.Kind);
        Assert.Contains("espresso", action.Query, StringComparison.Ordinal);
        Assert.Equal(action.Query, Uri.UnescapeDataString(action.Target.Query["?q=".Length..]));
    }

    [Fact]
    public void Default_corpus_output_always_passes_safety_filter()
    {
        var source = new SearchQueryNoiseSource(Engines);
        var filter = new SafetyFilter();
        var random = new Random(7);

        for (var i = 0; i < 2000; i++)
        {
            var action = source.Generate(random);
            Assert.True(filter.IsAllowed(action), $"Blocked: {action.Query}");
        }
    }

    [Fact]
    public void Output_is_varied()
    {
        var source = new SearchQueryNoiseSource(Engines);
        var random = new Random(3);
        var distinct = Enumerable.Range(0, 200).Select(_ => source.Generate(random).Query).Distinct().Count();
        Assert.True(distinct > 150, $"Only {distinct} distinct queries in 200");
    }
}
