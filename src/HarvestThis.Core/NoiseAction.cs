namespace HarvestThis.Core;

public enum NoiseKind
{
    Search,
    Visit,

    /// <summary>A DNS prefetch of a site a decoy page linked to (module 5), done by the decoy browser. No connection is made to the site.</summary>
    Dns,
}

/// <summary>One decoy action. Immutable; produced by an <see cref="Sources.INoiseSource"/>.</summary>
/// <param name="Referrer">Page this action navigates from, e.g. the previous results page for a refinement.</param>
/// <param name="Dwell">How long a browser executor stays on the page after it loads, as a person reading would.</param>
/// <param name="PersonaId">Whose isolated browser profile to use (null: the default decoy profile).</param>
/// <param name="FollowLinks">A browser executor may follow up to this many same-site links after the page loads (cookie saturation). Never login, account, cart or checkout pages.</param>
/// <param name="ClickResult">On a results page, a browser executor may open one organic result on an allow-listed site (curated or a reviewed top site). Never an ad.</param>
public sealed record NoiseAction(
    NoiseKind Kind,
    Uri Target,
    string SourceName,
    string? Query = null,
    Uri? Referrer = null,
    TimeSpan? Dwell = null,
    string? PersonaId = null,
    int FollowLinks = 0,
    bool ClickResult = false);
