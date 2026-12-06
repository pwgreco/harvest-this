using System.Text;
using System.Text.RegularExpressions;

namespace HarvestThis.Core.Safety;

/// <summary>
/// Last line of defence for guardrails 1 and 5 (see CLAUDE.md): rejects actions touching
/// blocklisted topics or ad-click endpoints. Every generated action must pass through this.
/// Three lists: whole words (<c>blocklist.txt</c>), phrases matched as substrings
/// (<c>harmful_phrases.txt</c> from fauxx, <c>sensitive_phrases.txt</c>), and regular expressions
/// (<c>harmful_patterns.txt</c> from fauxx). Text is NFKC-normalized and zero-width characters
/// are removed before matching, so fullwidth or split-up spellings don't slip through.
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

    private static readonly char[] Separators = [' ', '+', '/', '?', '&', '=', '-', '_', '.', ',', '\t'];

    private readonly HashSet<string> _blockedDomains;
    private readonly Regex[] _hostPatterns;
    private readonly HashSet<string> _blockedTerms;
    private readonly string[] _phrases;
    private readonly Regex[] _patterns;

    /// <param name="blockedTerms">Whole-word terms. Null: the embedded lists (words, phrases and patterns).</param>
    public SafetyFilter(IEnumerable<string>? blockedTerms = null)
    {
        _blockedTerms = new HashSet<string>(
            (blockedTerms ?? EmbeddedData.ReadLines("blocklist.txt")).Select(Normalize),
            StringComparer.Ordinal);
        if (blockedTerms is null)
        {
            _blockedDomains = new HashSet<string>(
                EmbeddedData.ReadLines("blocked_domains.txt").Concat(EmbeddedData.ReadLines("sensitive_hosts.txt"))
                    .Select(d => d.ToLowerInvariant()),
                StringComparer.Ordinal);
            _hostPatterns = EmbeddedData.ReadLines("blocked_host_patterns.txt")
                .Concat(EmbeddedData.ReadLines("sensitive_host_patterns.txt"))
                .Select(p => new Regex(p, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
                .ToArray();
            _phrases = EmbeddedData.ReadLines("harmful_phrases.txt")
                .Concat(EmbeddedData.ReadLines("sensitive_phrases.txt"))
                .Select(p => Joined(Normalize(p)))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            _patterns = EmbeddedData.ReadLines("harmful_patterns.txt")
                .Select(p => new Regex(p, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
                .ToArray();
        }
        else
        {
            _blockedDomains = [];
            _hostPatterns = [];
            _phrases = [];
            _patterns = [];
        }
    }

    public bool IsAllowed(NoiseAction action)
    {
        var host = action.Target.Host;
        if (AdHostFragments.Any(f => host.Contains(f, StringComparison.OrdinalIgnoreCase)) || !IsAllowedHost(host))
        {
            return false;
        }

        if (AdPathFragments.Any(f => action.Target.AbsolutePath.Contains(f, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // Host labels count too: a redirect to casino.example.com must be caught even with an empty path.
        return IsAllowedText($"{action.Query} {action.Target.Host} {Uri.UnescapeDataString(action.Target.PathAndQuery)}");
    }

    /// <summary>
    /// False for blocked or sensitive sites (the host or any parent domain is listed), private or
    /// reserved addresses, any IPv6 literal (decoys only ever visit names), and any host with
    /// "health" in its name.
    /// </summary>
    private static readonly string[] PrivateSuffixes =
    [
        ".local", ".localhost", ".internal", ".lan", ".home", ".home.arpa", ".localdomain", ".corp",
        ".intranet", ".private", ".test", ".invalid", ".example",
    ];

    public bool IsAllowedHost(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var h = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (h.Length == 0 || h == "localhost" || h.Contains("health", StringComparison.Ordinal)
            || h.StartsWith('[') || h.Contains(':', StringComparison.Ordinal) || h.StartsWith("0.", StringComparison.Ordinal))
        {
            return false;
        }

        // Public names only: a single label gets the machine's DNS suffix appended (leaking the
        // home or work domain), and private suffixes name local devices and intranets.
        // (Dotted IPv4 addresses skip this check; the address patterns below judge them.)
        var tld = h[(h.LastIndexOf('.') + 1)..];
        var isIPv4 = h.Split('.') is { Length: 4 } parts && parts.All(p => p.Length is > 0 and <= 3 && p.All(char.IsAsciiDigit));
        if (_hostPatterns.Length > 0 // the built-in lists are loaded (custom-term filters skip host lists)
            && !isIPv4
            && (!h.Contains('.', StringComparison.Ordinal)
                || (!tld.All(char.IsAsciiLetter) && !tld.StartsWith("xn--", StringComparison.Ordinal))
                || PrivateSuffixes.Any(x => h.EndsWith(x, StringComparison.Ordinal))))
        {
            return false;
        }

        for (var d = h; d.Length > 0; d = d.IndexOf('.', StringComparison.Ordinal) is var i and >= 0 ? d[(i + 1)..] : string.Empty)
        {
            if (_blockedDomains.Contains(d))
            {
                return false;
            }
        }

        try
        {
            return !_hostPatterns.Any(p => p.IsMatch(h));
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>Checks free text (a query, a corpus line) against the word, phrase and pattern lists.</summary>
    public bool IsAllowedText(string text)
    {
        var normalized = Normalize(text);
        var words = normalized.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        if (words.Any(_blockedTerms.Contains))
        {
            return false;
        }

        var joined = " " + string.Join(' ', words) + " ";
        if (_phrases.Any(p => joined.Contains(p, StringComparison.Ordinal) || normalized.Contains(p, StringComparison.Ordinal)))
        {
            return false;
        }

        try
        {
            return !_patterns.Any(p => p.IsMatch(normalized));
        }
        catch (RegexMatchTimeoutException)
        {
            return false; // fail closed: an unmatchable pattern blocks rather than lets through
        }
    }

    private static string Joined(string phrase) =>
        string.Join(' ', phrase.Split(Separators, StringSplitOptions.RemoveEmptyEntries));

    private static string Normalize(string text)
    {
        string folded;
        try
        {
            folded = text.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            folded = text; // invalid UTF-16 (lone surrogate): match on the raw text
        }

        var sb = new StringBuilder(folded.Length);
        foreach (var c in folded)
        {
            if (c is '\u00ad' or '\u180e' or '\ufeff' || c is >= '\u200b' and <= '\u200f' || c is >= '\u202a' and <= '\u202e' || c is >= '\u2060' and <= '\u2064')
            {
                continue;
            }

            // Fullwidth ASCII (U+FF01-FF5E) folded by hand too: Normalize is a no-op under invariant globalization.
            var ch = c is >= '\uff01' and <= '\uff5e' ? (char)(c - 0xfee0) : c;
            sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.ToString();
    }
}
