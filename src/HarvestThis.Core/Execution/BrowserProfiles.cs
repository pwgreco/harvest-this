using System.Text;

namespace HarvestThis.Core.Execution;

/// <summary>Maps persona ids to WebView2 profile names: isolated cookie jars and storage per persona.</summary>
public static class BrowserProfiles
{
    /// <summary>Profile used until personas exist (M5).</summary>
    public const string Default = "decoy-default";

    /// <summary>WebView2 profile names allow letters, digits, '#', '@', '$', '(', ')', '+', '-', '_', '~', '.', ' ', max 64.</summary>
    public static string NameFor(string? personaId)
    {
        if (string.IsNullOrWhiteSpace(personaId))
        {
            return Default;
        }

        var sb = new StringBuilder("decoy-");
        foreach (var c in personaId.Trim())
        {
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }

        return sb.Length <= 64 ? sb.ToString() : sb.ToString(0, 64);
    }

    /// <summary>Profile names for the given persona ids, compared case-insensitively like folder names on Windows.</summary>
    public static IReadOnlySet<string> NamesFor(IEnumerable<string?> personaIds) =>
        personaIds.Select(NameFor).ToHashSet(StringComparer.OrdinalIgnoreCase);
}
