using System.Globalization;
using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Look;

/// <summary>
/// A persona's display handle, such as <c>NEON_KESTREL-7F</c>: two words from curated lists and two
/// hex digits, all derived from the persona id, so a persona keeps its handle across restarts and
/// switches. Handles are deliberately unlike people's names (guardrail 4: personas are not people).
/// Pure; the handle is display-only and never sent anywhere.
/// </summary>
public static class PersonaHandle
{
    private static readonly Lazy<IReadOnlyList<string>> Prefixes = new(() => EmbeddedData.ReadLines("handle_prefixes.txt"));
    private static readonly Lazy<IReadOnlyList<string>> Suffixes = new(() => EmbeddedData.ReadLines("handle_suffixes.txt"));

    internal static IReadOnlyList<string> PrefixWords => Prefixes.Value;

    internal static IReadOnlyList<string> SuffixWords => Suffixes.Value;

    public static string For(Persona persona)
    {
        ArgumentNullException.ThrowIfNull(persona);
        return For(persona.Id);
    }

    public static string For(string personaId)
    {
        var prefix = PrefixWords[StableHash.Of("handle-a|" + personaId) % PrefixWords.Count];
        var suffix = SuffixWords[StableHash.Of("handle-b|" + personaId) % SuffixWords.Count];
        var tag = (StableHash.Of("handle-c|" + personaId) % 256).ToString("X2", CultureInfo.InvariantCulture);
        return $"{prefix}_{suffix}-{tag}";
    }
}
