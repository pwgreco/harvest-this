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

    private static string Title(string code)
    {
        var words = code.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => w.ToLowerInvariant()).ToArray();
        return words.Length == 0 ? code : string.Join(' ', [char.ToUpperInvariant(words[0][0]) + words[0][1..], .. words[1..]]);
    }
}
