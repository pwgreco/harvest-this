// Design ported from fauxx's PageDependencies (https://github.com/digital-grease/fauxx),
// copyright the fauxx authors, AGPL-3.0. See THIRD_PARTY_NOTICES.md.

namespace HarvestThis.Core.Execution;

/// <summary>
/// The other hosts each site's pages load (CDN, fonts, analytics, ad hosts), learned from the
/// decoy browser's own visits, so DNS noise can replay a site's lookups as one page-load-shaped
/// burst. A lone lookup of one name is easy to tell from browsing, and a site can even be picked
/// out of a burst by its dependency set (Herrmann, Maaß and Federrath, IFIP SEC 2014).
/// <para>Holds only hosts that decoy visits asked for, never the user's own browsing, and lives
/// in memory only. At most <see cref="MaxSites"/> sites (least recently used dropped first) and
/// <see cref="MaxHosts"/> hosts per site, merged across visits. Replays leave out a few hosts at
/// random. A site not visited yet gets typical hosts by how common each is.</para>
/// Thread-safe: the browser records from the UI thread, DNS noise reads from the engine thread.
/// </summary>
public sealed class PageDependencies
{
    public const int MaxSites = 300;
    public const int MaxHosts = 40;

    /// <summary>Default chance each learned host is left out of a replay, as cache and ad auctions vary real loads.</summary>
    public const double DefaultReplayDropout = 0.15;

    /// <summary>
    /// Third-party hosts that pages across the web commonly load: fonts, script CDNs, tag managers,
    /// analytics, consent banners and ad serving. All live hosts, so none answers NXDOMAIN.
    /// </summary>
    public static readonly IReadOnlyList<string> Typical =
    [
        // Fonts and script CDNs (asked for first, from the page head).
        "fonts.googleapis.com", "fonts.gstatic.com", "ajax.googleapis.com", "cdnjs.cloudflare.com",
        "cdn.jsdelivr.net", "use.typekit.net", "www.gstatic.com", "cdn.cookielaw.org", "consent.cookiebot.com",
        // Tag managers and analytics.
        "www.googletagmanager.com", "www.google-analytics.com", "static.cloudflareinsights.com",
        "static.hotjar.com", "connect.facebook.net",
        // Ad serving and embedded media (last).
        "securepubads.g.doubleclick.net", "pagead2.googlesyndication.com", "tpc.googlesyndication.com", "i.ytimg.com",
    ];

    // How often pages load each typical host (same order), so common ones come up more.
    private static readonly double[] TypicalShare =
    [
        0.70, 0.65, 0.25, 0.20, 0.20, 0.10, 0.30, 0.15, 0.10,
        0.60, 0.50, 0.15, 0.10, 0.25,
        0.25, 0.25, 0.20, 0.10,
    ];

    /// <summary>
    /// Script that lists the hosts the current page has fetched resources from, in the order first
    /// asked for, as JSON (at most 40). Read-only; uses the page's own Resource Timing entries.
    /// </summary>
    public const string ResourceHostsScript =
        "(function(){var s=[];var e=(window.performance&&performance.getEntriesByType)?performance.getEntriesByType('resource'):[];" +
        "for(var i=0;i<e.length&&s.length<40;i++){try{var h=new URL(e[i].name).hostname;if(h&&s.indexOf(h)<0)s.push(h);}catch(x){}}" +
        "return s;})()";

    private const int TypicalMin = 3;

    private readonly double _replayDropout;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<(string Site, IReadOnlyList<string> Hosts)>> _bySite = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Site, IReadOnlyList<string> Hosts)> _lru = new();

    public PageDependencies(double replayDropout = DefaultReplayDropout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(replayDropout, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(replayDropout, 1);
        _replayDropout = replayDropout;
    }

    /// <summary>Records that a visit to a page on <paramref name="pageHost"/> requested <paramref name="hosts"/>, in order.</summary>
    public void Record(string pageHost, IEnumerable<string> hosts)
    {
        ArgumentNullException.ThrowIfNull(pageHost);
        ArgumentNullException.ThrowIfNull(hosts);
        var page = Normalize(pageHost);
        var others = hosts.Select(Normalize).Where(h => h.Length > 0 && h != page).Distinct(StringComparer.Ordinal).Take(MaxHosts).ToList();
        if (page.Length == 0 || others.Count == 0)
        {
            return;
        }

        lock (_lock)
        {
            if (_bySite.TryGetValue(page, out var existing))
            {
                // Merge, keeping first-seen order: one cached or partial visit mustn't shrink the set.
                others = existing.Value.Hosts.Concat(others).Distinct(StringComparer.Ordinal).Take(MaxHosts).ToList();
                _lru.Remove(existing);
            }

            _bySite[page] = _lru.AddFirst((page, others));
            if (_bySite.Count > MaxSites)
            {
                _bySite.Remove(_lru.Last!.Value.Site);
                _lru.RemoveLast();
            }
        }
    }

    /// <summary>The hosts a page on <paramref name="host"/> loads besides its own, in request order; a few typical ones if it hasn't been visited.</summary>
    public IReadOnlyList<string> DependenciesOf(string host, Random random)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(random);
        IReadOnlyList<string>? known = null;
        lock (_lock)
        {
            if (_bySite.TryGetValue(Normalize(host), out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                known = node.Value.Hosts;
            }
        }

        if (known is not null)
        {
            return [.. known.Where(_ => random.NextDouble() >= _replayDropout)];
        }

        // Not visited yet: typical hosts, each by how often pages load it, in load order.
        var picked = Typical.Where((_, i) => random.NextDouble() < TypicalShare[i]).ToList();
        foreach (var fallback in Typical)
        {
            if (picked.Count >= TypicalMin)
            {
                break;
            }

            if (!picked.Contains(fallback))
            {
                picked.Add(fallback);
            }
        }

        return [.. Typical.Where(picked.Contains)];
    }

    /// <summary>Whether a page on <paramref name="host"/> has a learned set.</summary>
    public bool IsLearned(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        lock (_lock)
        {
            return _bySite.ContainsKey(Normalize(host));
        }
    }

    /// <summary>How many sites have learned sets (for tests and diagnostics).</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _bySite.Count;
            }
        }
    }

    /// <summary>Parses the result of <see cref="ResourceHostsScript"/>; anything malformed gives an empty list.</summary>
    public static IReadOnlyList<string> ParseHosts(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
            {
                return [];
            }

            return [.. doc.RootElement.EnumerateArray()
                .Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String)
                .Select(e => Normalize(e.GetString()!))
                .Where(h => h.Length is > 0 and <= 253 && Uri.CheckHostName(h) == UriHostNameType.Dns)];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    internal static string Normalize(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();
}
