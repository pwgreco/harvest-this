// Popularity weighting ported from fauxx's SitePopularity (https://github.com/digital-grease/fauxx),
// copyright the fauxx authors, AGPL-3.0. See THIRD_PARTY_NOTICES.md.

using System.Globalization;

namespace HarvestThis.Core.Sources;

/// <summary>
/// How popular each crawl-list site is on the real web, from Majestic Million ranks
/// (<c>Data/crawl_site_ranks.txt</c>, built by <c>scripts/build-popular-sites.py</c>). People
/// visit a few big sites often and many small ones rarely, and a stream that draws sites evenly
/// is easy to tell from a real one. A site's weight falls with its rank as a power law,
/// <c>rank^-Alpha</c>; ranks above <see cref="RankCap"/> count as that, so the very biggest sites
/// can't swallow their category, and unranked sites count as <see cref="Unranked"/>. A draw then
/// holds each site to <see cref="MaxSiteShare"/> (<see cref="DrawWeights"/>). Pure lookup.
/// </summary>
public sealed class SitePopularity
{
    /// <summary>Power-law exponent: real traffic by rank is close to Zipf (1.0), softened for a small curated corpus.</summary>
    public const double Alpha = 0.7;

    /// <summary>Ranks above this count as this.</summary>
    public const int RankCap = 100;

    /// <summary>
    /// The rank given to a site not on the list. Not the bottom of the million: unranked crawl
    /// sites are curated niche sites, the long tail a real person has, and should still turn up.
    /// </summary>
    public const int Unranked = 500_000;

    /// <summary>Most of a draw one site may get, unless there are too few sites for that.</summary>
    public const double MaxSiteShare = 0.3;

    private readonly Dictionary<string, int> _ranks = new(StringComparer.Ordinal);

    /// <param name="lines">"domain rank" lines. Null: the embedded list.</param>
    public SitePopularity(IEnumerable<string>? lines = null)
    {
        foreach (var line in lines ?? EmbeddedData.ReadLines("crawl_site_ranks.txt"))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var rank) && rank > 0)
            {
                _ranks.TryAdd(parts[0].ToLowerInvariant(), rank);
            }
        }
    }

    /// <summary>The site a host belongs to: the longest suffix on the rank list, else the host without www.</summary>
    public string SiteOf(string host)
    {
        var h = CrawlList.SiteOf(host);
        for (var d = h; d.Contains('.', StringComparison.Ordinal); d = d[(d.IndexOf('.', StringComparison.Ordinal) + 1)..])
        {
            if (_ranks.ContainsKey(d))
            {
                return d;
            }
        }

        return h;
    }

    public int? RankOf(string site) => _ranks.TryGetValue(site, out var rank) ? rank : null;

    /// <summary>The relative weight of a site; only ratios between sites matter.</summary>
    public double WeightOf(string site) => Math.Pow(Math.Max(RankOf(site) ?? Unranked, RankCap), -Alpha);

    /// <summary>Each site's share of a draw, by <see cref="WeightOf"/>, none above <see cref="MaxSiteShare"/>.</summary>
    public IReadOnlyList<double> DrawWeights(IReadOnlyList<string> sites) => CapShares([.. sites.Select(WeightOf)], MaxSiteShare);

    /// <summary>
    /// Weights as shares summing to 1, none above <paramref name="maxShare"/> (or 1/count, if larger):
    /// sites that would exceed it are fixed at it, and the rest share what's left by weight.
    /// </summary>
    internal static IReadOnlyList<double> CapShares(IReadOnlyList<double> weights, double maxShare)
    {
        if (weights.Count == 0)
        {
            return [];
        }

        var w = weights.Select(x => Math.Max(x, 0)).ToArray();
        var cap = Math.Max(maxShare, 1.0 / w.Length);
        var isFixed = new bool[w.Length];
        var scale = 0.0;
        while (true)
        {
            var free = Enumerable.Range(0, w.Length).Where(i => !isFixed[i]).Sum(i => w[i]);
            if (free <= 0)
            {
                break;
            }

            scale = (1.0 - (isFixed.Count(f => f) * cap)) / free;
            var over = Enumerable.Range(0, w.Length).Where(i => !isFixed[i] && w[i] * scale > cap).ToList();
            if (over.Count == 0)
            {
                break;
            }

            over.ForEach(i => isFixed[i] = true);
        }

        return [.. Enumerable.Range(0, w.Length).Select(i => isFixed[i] ? cap : w[i] * scale)];
    }
}
