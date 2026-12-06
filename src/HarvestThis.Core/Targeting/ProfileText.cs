using System.Globalization;

namespace HarvestThis.Core.Targeting;

/// <summary>Plain-language labels for the profile window. Pure.</summary>
public static class ProfileText
{
    public static string Age(string code) => code switch
    {
        "AGE_65_PLUS" => "65 or older",
        _ when code.StartsWith("AGE_", StringComparison.Ordinal) && code.Split('_') is [_, var from, var to] => $"{from}–{to}",
        _ => code,
    };

    public static string Profession(string code) => code switch
    {
        "FINANCE_PROF" => "Finance",
        "HEALTHCARE" => "Healthcare",
        "TRADES" => "Skilled trades",
        "HOMEMAKER" => "Homemaker",
        _ => Title(code),
    };

    public static string Region(string code) => code switch
    {
        "UK" => "UK",
        "MIDDLE_EAST_AFRICA" => "Middle East and Africa",
        _ when code.StartsWith("US_", StringComparison.Ordinal) => "US " + Title(code[3..]),
        _ => Title(code),
    };

    public static string Gender(string code) => Title(code);

    public static string Category(Category category) => Title(category.DataName());

    /// <summary>What a paste would import: "9 lines, 5 categories: Cooking, Pets, …", or why nothing would.</summary>
    public static string ImportPreview(string text)
    {
        var labels = AdProfileImport.ParseLabels(text);
        if (labels.Count == 0)
        {
            return "Paste the list of interests or categories here.";
        }

        var categories = labels.Select(CategoryMapper.Map).OfType<Category>().Distinct().Select(Category).ToList();
        return categories.Count == 0
            ? $"{labels.Count} lines, but none match a decoy category. Is this the right part of the page?"
            : $"{labels.Count} lines, {categories.Count} {(categories.Count == 1 ? "category" : "categories")}: {string.Join(", ", categories)}";
    }

    /// <summary>One line per import, newest first: "6 Dec 2026, Google: 7 categories".</summary>
    public static string Snapshot(AdProfileSnapshot snapshot, TimeZoneInfo zone) =>
        string.Create(CultureInfo.CurrentCulture, $"{TimeZoneInfo.ConvertTime(snapshot.At, zone):d MMM yyyy}, {snapshot.Platform}: {snapshot.Categories.Count} {(snapshot.Categories.Count == 1 ? "category" : "categories")}");

    /// <summary>
    /// Plain-language effect lines for the profile window: one per platform, then a caveat.
    /// "Google, 12 Nov to 6 Dec: 2 new (Fashion, Pets), 1 gone (Gaming); 60% the same. Your interests listed: 2, now 1."
    /// </summary>
    public static IReadOnlyList<string> Effect(IReadOnlyList<PlatformEffect> effects, TimeZoneInfo zone, DateTimeOffset asOf)
    {
        ArgumentNullException.ThrowIfNull(effects);
        if (effects.Count == 0)
        {
            return ["Import an ad profile to start measuring. Import again in a few weeks to see what changed."];
        }

        var lines = new List<string>();
        foreach (var e in effects)
        {
            if (e.State != EffectState.Available)
            {
                lines.Add(ReferenceEquals(e.Baseline, e.Latest)
                    ? $"{e.Platform}: one import so far. Import again in a few weeks to compare."
                    : $"{e.Platform}: imports so far are less than a day apart. Import again in a few weeks to compare.");
                continue;
            }

            var span = string.Create(CultureInfo.CurrentCulture, $"{TimeZoneInfo.ConvertTime(e.Baseline!.At, zone):d MMM} to {TimeZoneInfo.ConvertTime(e.Latest!.At, zone):d MMM}");
            var change = e.Added.Count == 0 && e.Removed.Count == 0
                ? "no change"
                : string.Join(", ", new[] { Changed(e.Added, "new"), Changed(e.Removed, "gone") }.Where(s => s.Length > 0));
            var line = string.Create(CultureInfo.CurrentCulture, $"{e.Platform}, {span}: {change}; {e.Overlap:P0} the same.");
            if (e.OwnBefore is { } before && e.OwnNow is { } now && before + now > 0)
            {
                line += $" Your interests listed: {before}, now {now}.";
            }

            if (asOf - e.Latest.At > AdProfileLayer.MaxAge)
            {
                line += " The latest import is over 90 days old: import again for a current picture.";
            }

            lines.Add(line);
        }

        lines.Add("Platforms also change on their own, so treat this as a sign of movement, not proof.");
        return lines;
    }

    private static string Changed(IReadOnlyList<Category> categories, string word) =>
        categories.Count == 0 ? string.Empty : $"{categories.Count} {word} ({string.Join(", ", categories.Select(Category))})";

    private static string Title(string code)
    {
        var words = code.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()).ToArray();
        return words.Length == 0 ? code : string.Join(' ', [char.ToUpperInvariant(words[0][0]) + words[0][1..], .. words[1..]]);
    }
}
