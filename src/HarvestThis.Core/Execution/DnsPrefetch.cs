using System.Text.Json;
using System.Text.RegularExpressions;
using HarvestThis.Core.Safety;

namespace HarvestThis.Core.Execution;

/// <summary>
/// Module 5, DNS noise, as a browser's DNS prefetching: right after a decoy page loads, the
/// browser executor adds <c>&lt;link rel="dns-prefetch"&gt;</c> hints to that page for 1–3 of the
/// other sites it links to, the way many real pages hint their outbound links. The decoy
/// browser's own resolver then looks them up: in parallel, at page time, from the browser
/// process, with its usual record types and its Secure DNS setting. Nothing connects. The
/// browser's real page loads already make their own lookups, so nothing else is faked.
/// <para>Only hosts a decoy could open itself are hinted: allow-listed (<c>mayOpen</c>), passing
/// <see cref="SafetyFilter.IsAllowedHost"/>, never a search engine, ad network or app store, and
/// never a link the page marks as an ad. Pure: the executor runs the script.</para>
/// </summary>
public static partial class DnsPrefetch
{
    /// <summary>The module's name in settings ("dns"): it switches the hints on and off.</summary>
    public const string ModuleName = "dns";

    /// <summary>Share of decoy pages that get hints; many real pages have none.</summary>
    public const double PageShare = 0.6;

    /// <summary>At most this many hinted sites per page.</summary>
    public const int MaxHosts = 3;

    /// <summary>
    /// Other-site hosts a decoy page links to that may be hinted, main-content links first,
    /// without repeats.
    /// </summary>
    public static IReadOnlyList<string> Candidates(Uri page, IEnumerable<PageLink> links, SafetyFilter safety, Func<string, bool> mayOpen)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(safety);
        ArgumentNullException.ThrowIfNull(mayOpen);
        var site = LinkPicker.RegistrableDomain(page.Host);
        return [.. links
            .OrderByDescending(l => l.Content) // stable: page order within each group
            .Where(l => !l.Ad)
            .Select(l => Uri.TryCreate(l.Href, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? u.IdnHost.ToLowerInvariant() : null)
            .OfType<string>()
            .Where(h => HostName().IsMatch(h)
                && LinkPicker.RegistrableDomain(h) != site
                && !LinkPicker.IsEngineAdOrStoreHost(h)
                && safety.IsAllowedHost(h)
                && mayOpen(h))
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The hosts to hint on this page: none for 1 − <see cref="PageShare"/> of pages, else 1–3 of the first candidates.</summary>
    public static IReadOnlyList<string> Pick(IReadOnlyList<string> candidates, Random random)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(random);
        if (candidates.Count == 0 || random.NextDouble() >= PageShare)
        {
            return [];
        }

        // Pages hint their prominent links: draw from the first few, not the whole page.
        var pool = candidates.Take(MaxHosts * 2).ToList();
        return [.. pool.OrderBy(_ => random.Next()).Take(random.Next(1, Math.Min(MaxHosts, pool.Count) + 1))];
    }

    /// <summary>
    /// Script that adds a dns-prefetch hint for each host to the page's head, and returns how many
    /// it added (0 on a page without a document element). Hosts must be plain names.
    /// </summary>
    public static string HintScript(IReadOnlyList<string> hosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        if (hosts.Any(h => !HostName().IsMatch(h)))
        {
            throw new ArgumentException("Not a plain host name.", nameof(hosts));
        }

        var list = JsonSerializer.Serialize(hosts);
        return "(function(){var p=document.head||document.documentElement;if(!p)return 0;" +
            $"var h={list};h.forEach(function(x){{var l=document.createElement('link');l.rel='dns-prefetch';l.href='//'+x;p.appendChild(l);}});" +
            "return h.length;})()";
    }

    /// <summary>How many hints <see cref="HintScript"/> says it added; 0 for anything else.</summary>
    public static int ParseAdded(string? result) =>
        int.TryParse(result, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;

    [GeneratedRegex("^(?=.{1,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\\.)+[a-z][a-z0-9-]{0,62}\\z")]
    private static partial Regex HostName();
}
