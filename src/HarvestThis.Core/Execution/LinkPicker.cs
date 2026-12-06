// Result-click and same-site link rules ported from fauxx's SerpLinkSelector and SameSiteLinks
// (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0. See THIRD_PARTY_NOTICES.md.

using System.Text.Json;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Execution;

/// <summary>
/// A link on a loaded page: its index in <c>document.links</c>, address and visible text, whether
/// the page marks it as an ad or sponsored (<paramref name="Ad"/>), and whether it sits in the
/// page's main content rather than its navigation (<paramref name="Content"/>).
/// </summary>
public sealed record PageLink(int Index, string Href, string Text, bool Ad = false, bool Content = false);

/// <summary>A link to open, and where it leads (for a search engine's redirect link, the result it wraps).</summary>
public sealed record LinkChoice(PageLink Link, Uri Destination);

/// <summary>
/// Chooses which link on a loaded page a browser decoy may open. Pure, so the guardrails are
/// unit-tested here and the WebView2 executor only does what this returns.
/// <list type="bullet">
/// <item><b>Result clicks</b> (<see cref="PickResult"/>): organic results only. Search-engine,
/// ad and app-store hosts are never candidates (guardrail 1). The site must be on the allow-list
/// (<see cref="Sources.CrawlList.MayOpenResult"/>: curated or a reviewed top site), and it must
/// pass the <see cref="SafetyFilter"/>. The pick leans
/// to the top results, like real click-through.</item>
/// <item><b>Same-site links</b> (<see cref="PickSameSite"/>): only from a site that may be read on
/// (<see cref="Sources.CrawlList.MayReadOn"/>: curated, never news), the same site only, http(s), not
/// yet visited. Never login, account, cart, checkout or other transactional pages (guardrail 3),
/// never a link whose text puts something in a cart, never a file download, and never anything
/// the filter blocks.</item>
/// </list>
/// </summary>
public static class LinkPicker
{
    /// <summary>Chance of moving past each organic result: about 55% of clicks go to the first.</summary>
    internal const double PositionAdvance = 0.45;

    private static readonly string[] EngineHostFamilies =
    [
        "google", "gstatic", "googleadservices", "googlesyndication", "doubleclick", "youtube",
        "bing", "microsoft", "msn", "live", "duckduckgo", "yahoo", "yimg", "yandex", "aol",
        "adnxs", "criteo", "taboola", "outbrain", "amazon-adsystem",
    ];

    private static readonly string[] AppStoreHosts =
    [
        "apps.apple.com", "itunes.apple.com", "play.google.com", "apps.microsoft.com",
        "appgallery.huawei.com", "galaxystore.samsung.com",
    ];

    // Path segments (whole, extension stripped) of pages a decoy never opens: accounts,
    // transactions, sign-ups, contact forms, and sites' own ad and click redirectors.
    private static readonly HashSet<string> SkippedPathWords = new(StringComparer.Ordinal)
    {
        "login", "log-in", "logon", "signin", "sign-in", "sign_in", "signup", "sign-up", "sign_up",
        "register", "registration", "account", "accounts", "myaccount", "my-account", "profile",
        "password", "logout", "log-out", "signout", "sign-out", "auth", "oauth", "sso", "cart",
        "basket", "bag", "checkout", "check-out", "order", "orders", "payment", "payments",
        "billing", "subscribe", "subscription", "subscriptions", "donate", "donation", "wishlist",
        "wish-list", "favorites", "compare", "unsubscribe", "contact", "contact-us", "feedback",
        "apply", "quote", "booking", "book-now", "reserve", "share", "print", "email", "cdn-cgi",
        "wp-admin", "wp-login", "admin", "user", "users", "members", "member",
        "sspa", "adredir", "adclick", "aclk", "sponsored", "click", "clicks", "redirect", "out",
        "go", "track", "tracking", "r", "ad", "ads",
    };

    // Tokens (segments split on "-", "_" and ".") that mark a transactional page wherever they
    // appear: /shopping-cart, /customer_login, /view-cart.
    private static readonly HashSet<string> SkippedPathTokens = new(StringComparer.Ordinal)
    {
        "login", "logon", "signin", "signup", "logout", "signout", "register", "account", "myaccount",
        "password", "cart", "basket", "checkout", "payment", "billing", "subscribe", "donate",
        "wishlist", "unsubscribe", "oauth", "sso",
    };

    // Leftmost host labels of account and transaction subdomains: accounts.example.com.
    private static readonly HashSet<string> SkippedHostLabels = new(StringComparer.Ordinal)
    {
        "login", "accounts", "account", "auth", "sso", "id", "secure", "checkout", "cart", "my",
        "admin", "signin", "signup", "members", "pay", "payments", "billing", "order", "orders",
    };

    private static readonly string[] SkippedQueryKeys =
    [
        "add-to-cart", "add_to_cart", "addtocart", "action=add", "logout", "login", "redirect=",
        "return_to=", "returnurl=", "adurl=", "gclid", "msclkid", "ad_id", "adclick",
    ];

    private static readonly string[] CartTextWords =
    [
        "add to cart", "add to bag", "add to basket", "buy now", "checkout", "check out",
        "sign in", "log in", "sign up", "register", "subscribe", "donate", "order now", "sponsored",
    ];

    private static readonly string[] DownloadExtensions =
    [
        ".pdf", ".zip", ".exe", ".msi", ".dmg", ".apk", ".doc", ".docx", ".xls", ".xlsx", ".ppt",
        ".pptx", ".mp3", ".mp4", ".mov", ".avi", ".rar", ".7z", ".gz", ".iso", ".torrent", ".csv",
    ];

    /// <summary>
    /// Script that lists the page's links as JSON: <c>[{"i": index, "h": href, "t": text, "a": ad, "c": content}, ...]</c>,
    /// main-content links first (in page order), at most 80, text cut to 120 characters. A link is
    /// flagged as an ad if it or a near ancestor says so (<c>rel=sponsored</c>, <c>data-ad*</c>
    /// attributes, or an ad/sponsored class or id). Read-only: it changes nothing on the page.
    /// </summary>
    public const string CollectLinksScript =
        "(function(){" +
        "var re=/(^|[\\s_-])(ad|ads|adv|advert|advertisement|adslot|adunit|sponsor|sponsored|promoted|promo|tads|bottomads)([\\s_-]|$)/i;" +
        "var cam=/Ads?([A-Z_\\-\\s]|$)/;" +
        "function ad(e){if(/sponsored/i.test(e.getAttribute('rel')||''))return true;" +
        "for(var n=e,d=0;n&&n.nodeType===1&&d<8;n=n.parentElement,d++){" +
        "var c=(typeof n.className==='string'?n.className:'')+' '+(n.id||'');" +
        "if(re.test(c)||cam.test(c))return true;" +
        "for(var k=0;k<n.attributes.length;k++){if(n.attributes[k].name.indexOf('data-ad')===0||n.attributes[k].name==='data-text-ad')return true;}}" +
        "return false;}" +
        "var a=[],b=[],l=document.links;" +
        "for(var i=0;i<l.length&&i<400;i++){var h=l[i].href;if(!h||h.indexOf('http')!==0)continue;" +
        "var t=[l[i].innerText,l[i].getAttribute('aria-label'),l[i].title]" +
        ".filter(function(x){return x;}).join(' ').replace(/\\s+/g,' ').slice(0,120);" +
        "var c=!!(l[i].closest&&l[i].closest('main,article,[role=main],#search,#b_results,#web'));" +
        "(c?a:b).push({i:i,h:h,t:t,a:ad(l[i]),c:c});}" +
        "return a.concat(b).slice(0,80);})()";

    /// <summary>Script that clicks <c>document.links[index]</c> if it still points at its href (the fallback when a trusted click can't be made).</summary>
    public static string ClickScript(PageLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        var href = JsonSerializer.Serialize(link.Href);
        return $"(function(){{var l=document.links[{link.Index}];if(!l||l.href!=={href})return false;" +
            "l.removeAttribute('target');l.click();return true;})()";
    }

    /// <summary>
    /// Script that scrolls <c>document.links[index]</c> into view and returns a point on it, as
    /// <c>{"x": ..., "y": ...}</c> in viewport pixels, for a trusted mouse click. Returns null if the
    /// link changed, has no size, or something else (an overlay, a banner, an ad) covers that point,
    /// so a click there can only ever land on the chosen link.
    /// </summary>
    public static string PrepareClickScript(PageLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        var href = JsonSerializer.Serialize(link.Href);
        return $"(function(){{var l=document.links[{link.Index}];if(!l||l.href!=={href})return null;" +
            "l.removeAttribute('target');l.scrollIntoView({block:'center',inline:'nearest'});" +
            "var r=l.getBoundingClientRect();if(r.width<2||r.height<2)return null;" +
            "var x=r.left+r.width*(0.3+Math.random()*0.4),y=r.top+r.height*(0.35+Math.random()*0.3);" +
            "var e=document.elementFromPoint(x,y);if(!e||(e!==l&&!l.contains(e)))return null;" +
            "return {x:Math.round(x),y:Math.round(y)};})()";
    }

    /// <summary>Parses the result of <see cref="PrepareClickScript"/>; null if there's no safe point.</summary>
    public static (int X, int Y)? ParsePoint(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("x", out var x) && x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out var px) && px >= 0
                && root.TryGetProperty("y", out var y) && y.ValueKind == JsonValueKind.Number && y.TryGetInt32(out var py) && py >= 0
                ? (px, py)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Parses the result of <see cref="CollectLinksScript"/>; anything malformed gives an empty list.</summary>
    public static IReadOnlyList<PageLink> ParseLinks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var links = new List<PageLink>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind == JsonValueKind.Object
                    && e.TryGetProperty("i", out var i) && i.ValueKind == JsonValueKind.Number && i.TryGetInt32(out var index) && index >= 0
                    && e.TryGetProperty("h", out var h) && h.ValueKind == JsonValueKind.String)
                {
                    var text = e.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : string.Empty;
                    // Missing or malformed ad flag counts as an ad: unknown is never clickable.
                    var ad = !e.TryGetProperty("a", out var a) || a.ValueKind != JsonValueKind.False;
                    var content = e.TryGetProperty("c", out var c) && c.ValueKind == JsonValueKind.True;
                    links.Add(new PageLink(index, h.GetString()!, text, ad, content));
                }
            }

            return links;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// An organic result on an allow-listed site (<paramref name="mayOpen"/>), or null. Engines wrap results in their own redirect
    /// links (Bing <c>/ck/a</c>, Yahoo <c>/RU=</c>, Google <c>/url</c>); those are judged by the
    /// result they wrap, and only those exact forms are unwrapped, so ad redirects
    /// (<c>/aclk</c>, <c>cbclk</c>, ad-network hosts) never are. Links the page marks as ads are
    /// never candidates.
    /// <para>The click position follows the results' own order, the way real click-through falls
    /// off with rank: a rank is chosen among all organic results, and if that result isn't on a
    /// allow-listed site the next two are considered, else there's no click.</para>
    /// </summary>
    public static LinkChoice? PickResult(IReadOnlyList<PageLink> links, Func<string, bool> mayOpen, SafetyFilter safety, Random random)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(mayOpen);
        ArgumentNullException.ThrowIfNull(safety);
        ArgumentNullException.ThrowIfNull(random);
        var seenSites = new HashSet<string>(StringComparer.Ordinal);
        var organic = new List<(LinkChoice Choice, bool Curated)>();
        foreach (var link in links)
        {
            if (link.Ad || !TryWebUri(link.Href, out var href) || ResultDestination(href) is not { } uri)
            {
                continue;
            }

            var host = uri.Host.ToLowerInvariant();
            if (IsEngineOrAdHost(host) || IsAppStore(host) || IsSkipped(uri, link.Text)
                || !safety.IsAllowed(new NoiseAction(NoiseKind.Visit, uri, "click"))
                || !safety.IsAllowedText(link.Text)
                || !seenSites.Add(SiteOf(host))) // one result per site, counted only once it qualifies
            {
                continue;
            }

            organic.Add((new LinkChoice(link, uri), mayOpen(host)));
        }

        if (organic.Count == 0)
        {
            return null;
        }

        var rank = 0;
        while (rank < organic.Count - 1 && random.NextDouble() < PositionAdvance)
        {
            rank++;
        }

        for (var r = rank; r < Math.Min(organic.Count, rank + 3); r++)
        {
            if (organic[r].Curated)
            {
                return organic[r].Choice;
            }
        }

        return null;
    }

    /// <summary>
    /// A same-site link that hasn't been visited and is safe to open, or null. Never an ad. Links
    /// in the page's main content are three times as likely as navigation links, as a reader
    /// clicks on from what they were reading.
    /// </summary>
    public static LinkChoice? PickSameSite(IReadOnlyList<PageLink> links, Uri current, IReadOnlySet<string> visited, Func<string, bool> mayReadOn, SafetyFilter safety, Random random)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(visited);
        ArgumentNullException.ThrowIfNull(mayReadOn);
        ArgumentNullException.ThrowIfNull(safety);
        ArgumentNullException.ThrowIfNull(random);
        if (!mayReadOn(current.Host))
        {
            return null; // a news or uncurated site: open the page, follow nothing
        }

        var site = SiteOf(current.Host);
        var here = Normalize(current);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pool = new List<LinkChoice>();
        foreach (var link in links)
        {
            if (link.Ad || !TryWebUri(link.Href, out var uri) || SiteOf(uri.Host) != site)
            {
                continue;
            }

            var key = Normalize(uri);
            if (key == here || visited.Contains(key) || uri.AbsolutePath.Length <= 1 // not the home page again
                || IsSkipped(uri, link.Text)
                || !safety.IsAllowed(new NoiseAction(NoiseKind.Visit, uri, "browse"))
                || !safety.IsAllowedText(link.Text)
                || !seen.Add(key))
            {
                continue;
            }

            pool.Add(new LinkChoice(link, uri));
        }

        return pool.Count == 0 ? null : Weighted.Pick(random, pool, c => c.Link.Content ? 3.0 : 1.0);
    }

    /// <summary>
    /// Where a link really goes: the link itself, or for an engine's organic-result redirect, the
    /// result it wraps. Null for an engine redirect that can't be decoded.
    /// </summary>
    public static Uri? ResultDestination(Uri href)
    {
        ArgumentNullException.ThrowIfNull(href);
        var host = href.Host.ToLowerInvariant();
        string? wrapped = null;
        if ((host == "www.bing.com" || host == "bing.com") && href.AbsolutePath == "/ck/a")
        {
            // u=a1<base64url of the address>
            var u = QueryValue(href, "u");
            if (u is null || !u.StartsWith("a1", StringComparison.Ordinal))
            {
                return null;
            }

            wrapped = DecodeBase64Url(u[2..]);
        }
        else if (host == "r.search.yahoo.com")
        {
            // /_ylt=.../RV=2/RE=.../RO=10/RU=<escaped address>/RK=2/RS=...; ads use /cbclk instead.
            var path = href.AbsolutePath;
            var at = path.IndexOf("/RU=", StringComparison.Ordinal);
            if (at < 0 || path.Contains("cbclk", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var rest = path[(at + 4)..];
            var end = rest.IndexOf("/RK=", StringComparison.Ordinal);
            wrapped = Uri.UnescapeDataString(end < 0 ? rest : rest[..end]);
        }
        else if ((host == "www.google.com" || host == "google.com") && href.AbsolutePath == "/url")
        {
            wrapped = QueryValue(href, "q") ?? QueryValue(href, "url");
        }
        else
        {
            return href;
        }

        return wrapped is not null && TryWebUri(wrapped, out var destination) ? destination : null;
    }

    private static string? QueryValue(Uri uri, string key)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && pair[..eq] == key)
            {
                return Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            }
        }

        return null;
    }

    private static string? DecodeBase64Url(string value)
    {
        var b64 = value.Replace('-', '+').Replace('_', '/');
        b64 = b64.PadRight(b64.Length + ((4 - (b64.Length % 4)) % 4), '=');
        try
        {
            return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b64));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Address without fragment or trailing slash, lower-cased host: for "visited" checks.</summary>
    public static string Normalize(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var path = uri.AbsolutePath.TrimEnd('/');
        return $"{SiteOf(uri.Host)}{path}{uri.Query}";
    }

    /// <summary>Whether two addresses share a registrable domain (www.example.com and shop.example.com do).</summary>
    public static bool IsSameSiteOrSubdomain(Uri a, Uri b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return RegistrableDomain(a.Host) == RegistrableDomain(b.Host);
    }

    /// <summary>Whether two addresses are on the same site (host, ignoring a leading "www.").</summary>
    public static bool IsSameSite(Uri a, Uri b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return SiteOf(a.Host) == SiteOf(b.Host);
    }

    /// <summary>
    /// Whether a decoy must never open this address: an account, login, cart, checkout or other
    /// transactional page (by path segment, path token, host label or query), a site's own ad or
    /// click redirector, a file download, or a link whose text puts something in a cart.
    /// </summary>
    public static bool IsSkipped(Uri uri, string text)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(text);
        var labels = uri.Host.ToLowerInvariant().Split('.');
        if (labels.Length > 2 && SkippedHostLabels.Contains(labels[0] == "www" ? labels[1] : labels[0]))
        {
            return true;
        }

        var path = Uri.UnescapeDataString(uri.AbsolutePath).ToLowerInvariant();
        if (DownloadExtensions.Any(e => path.EndsWith(e, StringComparison.Ordinal)))
        {
            return true;
        }

        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var dot = segment.LastIndexOf('.');
            var bare = dot > 0 ? segment[..dot] : segment; // login.php, cart.aspx
            if (SkippedPathWords.Contains(segment) || SkippedPathWords.Contains(bare)
                || bare.Split('-', '_', '.').Any(SkippedPathTokens.Contains))
            {
                return true;
            }
        }

        var query = uri.Query.ToLowerInvariant();
        if (SkippedQueryKeys.Any(k => query.Contains(k, StringComparison.Ordinal)))
        {
            return true;
        }

        var t = text.ToLowerInvariant();
        return CartTextWords.Any(w => t.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>
    /// The registrable domain, approximately: the last two labels, or three under a two-letter
    /// country code's second level (example.co.uk). Used to tell a site's own redirects
    /// (www.example.com to shop.example.com) from a jump to another site.
    /// </summary>
    public static string RegistrableDomain(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var labels = host.Trim().TrimEnd('.').ToLowerInvariant().Split('.');
        if (labels.Length <= 2)
        {
            return string.Join('.', labels);
        }

        var take = labels[^1].Length == 2 && labels[^2] is "co" or "com" or "org" or "net" or "gov" or "ac" or "edu" ? 3 : 2;
        return string.Join('.', labels[^take..]);
    }

    /// <summary>A search engine, ad network or app store host: never opened, prefetched or clicked.</summary>
    internal static bool IsEngineAdOrStoreHost(string host) => IsEngineOrAdHost(host) || IsAppStore(host);

    private static bool IsEngineOrAdHost(string host) =>
        host.Split('.').Any(label => EngineHostFamilies.Contains(label));

    private static bool IsAppStore(string host) =>
        AppStoreHosts.Any(s => host == s || host.EndsWith("." + s, StringComparison.Ordinal));

    private static bool TryWebUri(string href, out Uri uri)
    {
        if (Uri.TryCreate(href, UriKind.Absolute, out var parsed) && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp))
        {
            uri = parsed;
            return true;
        }

        uri = null!;
        return false;
    }

    internal static string SiteOf(string host)
    {
        var h = host.ToLowerInvariant().TrimEnd('.');
        return h.StartsWith("www.", StringComparison.Ordinal) ? h[4..] : h;
    }
}
