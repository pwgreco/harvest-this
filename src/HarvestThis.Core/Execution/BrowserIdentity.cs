using System.Globalization;

namespace HarvestThis.Core.Execution;

/// <summary>
/// Request headers that make plain-HTTP decoys look like a current Edge on the user's own Windows
/// machine. Without them, decoys are trivially filterable and may get the household IP flagged
/// as a bot. This is a stopgap until the WebView2 executor (M4) sends the real browser's headers.
/// Only low-entropy client hints are sent. Never send a platform or version that contradicts the host.
/// </summary>
public sealed record BrowserIdentity(int ChromiumMajor, string AcceptLanguage, bool Is64Bit = true)
{
    // Chromium ships a new major version every 4 weeks; 131 was released 2024-11-12.
    private static readonly DateOnly Anchor = new(2024, 11, 12);
    private const int AnchorMajor = 131;

    public string UserAgent =>
        $"Mozilla/5.0 (Windows NT 10.0; {(Is64Bit ? "Win64; x64" : "WOW64")}) AppleWebKit/537.36 " +
        $"(KHTML, like Gecko) Chrome/{ChromiumMajor}.0.0.0 Safari/537.36 Edg/{ChromiumMajor}.0.0.0";

    public string SecChUa =>
        $"\"Microsoft Edge\";v=\"{ChromiumMajor}\", \"Chromium\";v=\"{ChromiumMajor}\", \"Not_A Brand\";v=\"24\"";

    /// <summary>Parses the major version from a browser version string such as "131.0.2903.86" (null if unparseable).</summary>
    public static int? MajorFromVersionString(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var head = version.Trim().Split('.', ' ')[0];
        return int.TryParse(head, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var major) && major > 0
            ? major
            : null;
    }

    /// <summary>Estimates the current stable Chromium major from the date, so the UA does not go stale.</summary>
    public static int EstimateChromiumMajor(DateOnly today) =>
        AnchorMajor + Math.Max(0, (today.DayNumber - Anchor.DayNumber) / 28);

    /// <summary>Builds an Accept-Language value like "en-US,en;q=0.9" from a culture name.</summary>
    public static string AcceptLanguageFor(string cultureName)
    {
        if (string.IsNullOrEmpty(cultureName))
        {
            return "en-US,en;q=0.9";
        }

        var dash = cultureName.IndexOf('-', StringComparison.Ordinal);
        return dash < 0 ? cultureName : $"{cultureName},{cultureName[..dash]};q=0.9";
    }

    /// <param name="installedEdgeVersion">The WebView2/Edge runtime version on this machine, if known: it wins over the estimate.</param>
    public static BrowserIdentity ForHost(TimeProvider time, CultureInfo culture, string? installedEdgeVersion = null) => new(
        MajorFromVersionString(installedEdgeVersion) ?? EstimateChromiumMajor(DateOnly.FromDateTime(time.GetLocalNow().DateTime)),
        AcceptLanguageFor(culture.Name),
        Environment.Is64BitOperatingSystem);
}
