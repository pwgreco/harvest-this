namespace HarvestThis.Core.Safety;

/// <summary>
/// Last line of defence for guardrails 1 and 5 (see CLAUDE.md): rejects actions touching
/// blocklisted topics or ad-click endpoints. Every generated action must pass through this.
/// </summary>
public sealed class SafetyFilter
{
    private static readonly string[] AdHostFragments =
    [
        "doubleclick.net",
        "googleadservices.com",
        "googlesyndication.com",
        "adservice.google.",
        "bat.bing.com",
    ];

    private static readonly string[] AdPathFragments = ["/aclk", "/pagead/", "/adclick"];

    private readonly HashSet<string> _blockedTerms;

    public SafetyFilter(IEnumerable<string>? blockedTerms = null)
    {
        _blockedTerms = new HashSet<string>(
            blockedTerms ?? EmbeddedData.ReadLines("blocklist.txt"),
            StringComparer.OrdinalIgnoreCase);
    }

    public bool IsAllowed(NoiseAction action)
    {
        var host = action.Target.Host;
        if (AdHostFragments.Any(f => host.Contains(f, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (AdPathFragments.Any(f => action.Target.AbsolutePath.Contains(f, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // Host labels count too: a redirect to casino.example.com must be caught even with an empty path.
        var text = $"{action.Query} {action.Target.Host} {Uri.UnescapeDataString(action.Target.PathAndQuery)}";
        var words = text.Split(
            [' ', '+', '/', '?', '&', '=', '-', '_', '.', ','],
            StringSplitOptions.RemoveEmptyEntries);
        return !words.Any(_blockedTerms.Contains);
    }
}
