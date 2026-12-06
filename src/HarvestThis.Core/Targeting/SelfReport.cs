// Layer 1 ported from fauxx's SelfReportLayer and DemographicDistanceMap
// (https://github.com/digital-grease/fauxx), copyright the fauxx authors, AGPL-3.0. See THIRD_PARTY_NOTICES.md.

namespace HarvestThis.Core.Targeting;

/// <summary>
/// What the user chose to tell the app about themselves, all optional, so decoys can steer
/// away from it (targeting layer 1). Only age range, kind of work, region, interests and gender
/// (male or female, as in fauxx; owner decision 2026-12-06): never gender identity, ethnicity,
/// religion, sexuality, disability or politics (guardrail 5). Stored encrypted in state.db and
/// never sent anywhere. Gender only selects distance rules; personas never get one.
/// </summary>
public sealed record SelfReport(string? AgeRange, string? Profession, string? Region, IReadOnlyList<Category> Interests, string? Gender = null)
{
    public static readonly IReadOnlyList<string> AgeRanges = ["AGE_18_24", "AGE_25_34", "AGE_35_44", "AGE_45_54", "AGE_55_64", "AGE_65_PLUS"];

    public static readonly IReadOnlyList<string> Professions =
        ["STUDENT", "TEACHER", "ENGINEER", "HEALTHCARE", "LEGAL", "FINANCE_PROF", "RETAIL", "TRADES", "CREATIVE", "RETIRED", "HOMEMAKER", "OTHER"];

    public static readonly IReadOnlyList<string> Regions =
        ["US_NORTHEAST", "US_SOUTHEAST", "US_MIDWEST", "US_SOUTHWEST", "US_WEST", "CANADA", "UK", "WESTERN_EUROPE", "EASTERN_EUROPE", "ASIA_PACIFIC", "LATIN_AMERICA", "MIDDLE_EAST_AFRICA", "OTHER"];

    public static readonly IReadOnlyList<string> Genders = ["FEMALE", "MALE"];

    public bool IsEmpty => AgeRange is null && Profession is null && Region is null && Gender is null && Interests.Count == 0;

    /// <summary>A copy with unknown values dropped (e.g. from an older or edited database).</summary>
    public SelfReport Sanitized() => new(
        AgeRanges.Contains(AgeRange) ? AgeRange : null,
        Professions.Contains(Profession) ? Profession : null,
        Regions.Contains(Region) ? Region : null,
        [.. Interests.Distinct()],
        Genders.Contains(Gender) ? Gender : null);
}

/// <summary>
/// Targeting layer 1: categories close to the user (by the distance rules, or named as their
/// interests) are suppressed to <see cref="Close"/>; categories distant from them are boosted to
/// <see cref="Distant"/>; the rest stay 1. Softer than fauxx's 0.15: the decoys should still look
/// like a whole person, not the exact complement of the user. Without a self-report every category is 1. Rules come from fauxx
/// (<c>Data/distance_rules.txt</c>).
/// </summary>
public static class SelfReportLayer
{
    public const double Close = 0.3;
    public const double Distant = 2.5;

    private static readonly IReadOnlyList<Rule> Rules = LoadRules(EmbeddedData.ReadLines("distance_rules.txt"));

    public static IReadOnlyDictionary<Category, double> WeightsFor(SelfReport? report) => WeightsFor(report, Rules);

    internal static IReadOnlyDictionary<Category, double> WeightsFor(SelfReport? report, IReadOnlyList<Rule> rules)
    {
        if (report is null || report.IsEmpty)
        {
            return Categories.All.ToDictionary(c => c, _ => 1.0);
        }

        var close = new HashSet<Category>(report.Interests);
        var distant = new HashSet<Category>();
        foreach (var rule in rules.Where(r => r.Matches(report)))
        {
            close.UnionWith(rule.Close);
            distant.UnionWith(rule.Distant);
        }

        // Close wins: never boost something the user is.
        return Categories.All.ToDictionary(c => c, c => close.Contains(c) ? Close : distant.Contains(c) ? Distant : 1.0);
    }

    internal static IReadOnlyList<Rule> LoadRules(IEnumerable<string> lines)
    {
        var rules = new List<Rule>();
        foreach (var line in lines)
        {
            var f = line.Split('|');
            if (f.Length != 6)
            {
                continue;
            }

            rules.Add(new Rule(Empty(f[0]), Empty(f[1]), Empty(f[2]), Empty(f[3]), Parse(f[4]), Parse(f[5])));
        }

        return rules;

        static string? Empty(string s) => s.Length == 0 ? null : s;
        static IReadOnlyList<Category> Parse(string s) =>
            [.. s.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(n => Categories.TryParseDataName(n, out var c) ? (Category?)c : null).OfType<Category>()];
    }

    /// <summary>A rule applies when every field it names matches the report.</summary>
    internal sealed record Rule(string? AgeRange, string? Profession, string? Region, string? Gender, IReadOnlyList<Category> Close, IReadOnlyList<Category> Distant)
    {
        public bool Matches(SelfReport report) =>
            (AgeRange is null || AgeRange == report.AgeRange)
            && (Profession is null || Profession == report.Profession)
            && (Region is null || Region == report.Region)
            && (Gender is null || Gender == report.Gender)
            && (AgeRange ?? Profession ?? Region ?? Gender) is not null; // a rule with no conditions never applies
    }
}
