namespace HarvestThis.Core.Sources;

/// <summary>
/// A search engine as reached from the Edge address bar. <see cref="UrlTemplate"/> has {0} for the
/// escaped query and {1} for a per-search client id. <see cref="PrimaryWeight"/> is the rough
/// market share, used to pick an install's primary engine.
/// </summary>
public sealed record SearchEngine(string Name, string UrlTemplate, double PrimaryWeight)
{
    public static readonly SearchEngine Google = new(
        "google", "https://www.google.com/search?q={0}&oq={0}&sourceid=chrome&ie=UTF-8", 0.65);

    public static readonly SearchEngine Bing = new(
        "bing", "https://www.bing.com/search?q={0}&form=QBLH&cvid={1}", 0.25);

    public static readonly SearchEngine Yahoo = new(
        "yahoo", "https://search.yahoo.com/search?p={0}&fr=yfp-t", 0.10);

    /// <summary>
    /// Engines that build ad profiles. DuckDuckGo is left out: it doesn't profile, so decoys there do
    /// nothing, and its HTML endpoint is a well-known scraper signature.
    /// </summary>
    public static readonly IReadOnlyList<SearchEngine> Defaults = [Google, Bing, Yahoo];

    public Uri BuildUrl(string query, Guid clientId) =>
        new(string.Format(null, UrlTemplate, Uri.EscapeDataString(query), clientId.ToString("N").ToUpperInvariant()));
}
