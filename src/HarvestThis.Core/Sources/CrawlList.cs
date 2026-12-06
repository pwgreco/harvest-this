// Crawl list ported from fauxx (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0.
// See THIRD_PARTY_NOTICES.md.

using HarvestThis.Core.Safety;
using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Sources;

/// <summary>
/// Curated pages per category for visits (cookie saturation, ad pollution), ported from fauxx's
/// <c>crawl_urls.json</c> (<c>Data/crawl_urls.txt</c>). Re-filtered through
/// <see cref="SafetyFilter"/> on load. Its hosts are also the allow-list for search result clicks:
/// a visited site is itself a profile entry, so only reviewed sites are ever opened.
/// </summary>
public sealed class CrawlList
{
    private readonly Dictionary<Category, List<Uri>> _byCategory = [];
    private readonly HashSet<string> _hosts = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="lines">"CATEGORY url" lines. Null: the embedded list.</param>
    public CrawlList(SafetyFilter safety, IEnumerable<string>? lines = null)
    {
        ArgumentNullException.ThrowIfNull(safety);
        foreach (var line in lines ?? EmbeddedData.ReadLines("crawl_urls.txt"))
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

    public IReadOnlyList<Uri> For(Category category) => _byCategory.TryGetValue(category, out var list) ? list : [];

    /// <summary>Whether <paramref name="host"/> belongs to a site on the list (www. and subdomains count).</summary>
    public bool IsCuratedHost(string host)
    {
        var site = SiteOf(host);
        for (var d = site; d.Length > 0; d = d.IndexOf('.', StringComparison.Ordinal) is var i and >= 0 ? d[(i + 1)..] : string.Empty)
        {
            if (_hosts.Contains(d) && d.Contains('.', StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static string SiteOf(string host)
    {
        var h = host.Trim().TrimEnd('.').ToLowerInvariant();
        return h.StartsWith("www.", StringComparison.Ordinal) ? h[4..] : h;
    }
}
