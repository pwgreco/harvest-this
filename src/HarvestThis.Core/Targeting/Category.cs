// Ported from fauxx (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0.
// See THIRD_PARTY_NOTICES.md.

namespace HarvestThis.Core.Targeting;

/// <summary>
/// Content categories decoys are drawn from, ported from fauxx's <c>CategoryPool</c>. fauxx's
/// MEDICAL, LEGAL, POLITICS, RELATIONSHIPS_DATING, WELLNESS_ALTERNATIVE and MILITARY_DEFENSE are
/// left out on purpose (guardrail 5: sensitive categories could hurt the user).
/// </summary>
public enum Category
{
    Academic,
    Agriculture,
    Automotive,
    Beauty,
    Business,
    Cooking,
    Crafts,
    Entertainment,
    Environment,
    Fashion,
    Finance,
    Fitness,
    Food,
    Gaming,
    History,
    HomeImprovement,
    Music,
    OutdoorRecreation,
    Pets,
    RealEstate,
    Retirement,
    Science,
    Sports,
    Technology,
    Travel,
}

public static class Categories
{
    public static IReadOnlyList<Category> All { get; } = Enum.GetValues<Category>();

    /// <summary>fauxx's name for the category (e.g. HOME_IMPROVEMENT), used in data files.</summary>
    public static string DataName(this Category category) =>
        string.Concat(category.ToString().Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + c : c.ToString())).ToUpperInvariant();

    /// <summary>Lower-case words for display (e.g. "home improvement").</summary>
    public static string Label(this Category category) => category.DataName().Replace('_', ' ').ToLowerInvariant();

    public static bool TryParseDataName(string name, out Category category)
    {
        foreach (var c in All)
        {
            if (string.Equals(c.DataName(), name, StringComparison.OrdinalIgnoreCase))
            {
                category = c;
                return true;
            }
        }

        category = default;
        return false;
    }
}
