// Crawl list ported from fauxx (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0.
// See THIRD_PARTY_NOTICES.md.

using HarvestThis.Core.Safety;
using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Sources;

/// <summary>
/// The sites decoys may open, since a visited site is itself a profile entry:
/// <list type="bullet">
/// <item><b>Curated pages</b> per category for visits (cookie saturation, ad pollution), ported
/// from fauxx's <c>crawl_urls.json</c> (<c>Data/crawl_urls.txt</c>), plus non-political section
/// pages of mainstream news sites (<c>Data/news_pages.txt</c>).</item>
/// <item><b>News sites</b> (<c>Data/news_hosts.txt</c>) are read-only: a decoy opens the listed
/// page or a search result there and never follows a link from it, since any link on a news
/// site can lead to politics (<see cref="MayReadOn"/>). So are curated sites the top-sites review
/// flagged as news-like or close to money, debt or health (<c>Data/read_only_hosts.txt</c>).</item>
/// <item><b>Search result clicks</b> may go to a curated site or to one of the web's top sites
/// (<c>Data/popular_sites.txt</c>, Majestic Million, filtered and reviewed;
/// <see cref="MayOpenResult"/>), matched exactly (the domain or www.), so a tenant of a
/// multi-tenant host (<c>someone.blogspot.com</c>) never counts. Only curated sites that aren't
/// read-only are read on.</item>
/// </list>
/// Everything is re-filtered through <see cref="SafetyFilter"/> on load, and the filter checks
/// every page again when it's opened.
/// </summary>
public sealed class CrawlList
{
    private readonly Dictionary<Category, List<Uri>> _byCategory = [];
    private readonly HashSet<string> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _newsHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _readOnlyHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<HashSet<string>> _popular;

    /// <param name="lines">"CATEGORY url" lines. Null: the embedded crawl list and news pages.</param>
    /// <param name="popularSites">Top-site domains for result clicks. Null: the embedded list.</param>
    /// <param name="newsHosts">Read-only news domains. Null: the embedded list.</param>
    /// <param name="popularity">Site ranks for weighting visits. Null: the embedded ranks.</param>
    /// <param name="readOnlyHosts">Curated domains that are opened but never read on. Null: the embedded list.</param>
    public CrawlList(
        SafetyFilter safety,
        IEnumerable<string>? lines = null,
        IEnumerable<string>? popularSites = null,
        IEnumerable<string>? newsHosts = null,
        SitePopularity? popularity = null,
        IEnumerable<string>? readOnlyHosts = null)
    {
        ArgumentNullException.ThrowIfNull(safety);
        Popularity = popularity ?? new SitePopularity();
        foreach (var host in newsHosts ?? EmbeddedData.ReadLines("news_hosts.txt"))
        {
            _newsHosts.Add(SiteOf(host));
        }

        foreach (var host in readOnlyHosts ?? EmbeddedData.ReadLines("read_only_hosts.txt"))
        {
            _readOnlyHosts.Add(SiteOf(host));
        }

        _popular = new Lazy<HashSet<string>>(() => LoadPopular(safety, popularSites ?? EmbeddedData.ReadLines("popular_sites.txt")));
        foreach (var line in lines ?? EmbeddedData.ReadLines("crawl_urls.txt").Concat(EmbeddedData.ReadLines("news_pages.txt")))
        {
            var parts = line.Split(' ', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2
                || !Categories.TryParseDataName(parts[0], out var category)
                || !Uri.TryCreate(parts[1], UriKind.Absolute, out var url)
                || url.Scheme != Uri.UriSchemeHttps
                || !safety.IsAllowed(new NoiseAction(NoiseKind.Visit, url, "crawl")))
            {
                continue;
            }

            if (!_byCategory.TryGetValue(category, out var list))
            {
                _byCategory[category] = list = [];
            }

            list.Add(url);
            _hosts.Add(SiteOf(url.Host));
        }
    }

    /// <summary>Real-web popularity of the listed sites, for weighting visits.</summary>
    public SitePopularity Popularity { get; }

    public IReadOnlyList<Uri> For(Category category) => _byCategory.TryGetValue(category, out var list) ? list : [];

    /// <summary>Whether <paramref name="host"/> belongs to a site on the list (www. and subdomains count).</summary>
    public bool IsCuratedHost(string host) => OnList(host, _hosts);

    /// <summary>Whether <paramref name="host"/> is a read-only news site.</summary>
    public bool IsNewsHost(string host) => OnList(host, _newsHosts);

    /// <summary>Whether a search result on <paramref name="host"/> may be opened: a curated site, or a top site exactly.</summary>
    public bool MayOpenResult(string host) => IsCuratedHost(host) || _popular.Value.Contains(SiteOf(host));

    /// <summary>Whether a decoy may follow links from a page on <paramref name="host"/>: curated sites that aren't read-only.</summary>
    public bool MayReadOn(string host) => IsCuratedHost(host) && !IsNewsHost(host) && !OnList(host, _readOnlyHosts);

    /// <summary>Loads and filters the top-sites list now, so the first result click doesn't (call off the UI thread).</summary>
    public void Preload() => _ = _popular.Value;

    private static bool OnList(string host, HashSet<string> sites)
    {
        for (var d = SiteOf(host); d.Contains('.', StringComparison.Ordinal); d = d[(d.IndexOf('.', StringComparison.Ordinal) + 1)..])
        {
            if (sites.Contains(d))
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<string> LoadPopular(SafetyFilter safety, IEnumerable<string> domains)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var domain in domains)
        {
            var site = SiteOf(domain);
            if (site.Contains('.', StringComparison.Ordinal)
                && Uri.TryCreate("https://" + site + "/", UriKind.Absolute, out var url)
                && safety.IsAllowed(new NoiseAction(NoiseKind.Visit, url, "click")))
            {
                set.Add(site);
            }
        }

        return set;
    }

    internal static string SiteOf(string host)
    {
        var h = host.Trim().TrimEnd('.').ToLowerInvariant();
        return h.StartsWith("www.", StringComparison.Ordinal) ? h[4..] : h;
    }
}
