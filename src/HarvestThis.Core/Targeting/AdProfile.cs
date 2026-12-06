// Layer 2 ported from fauxx's AdversarialScraperLayer, CategoryMapper and
// MyAdCenterCategoryImporter (https://github.com/digital-grease/fauxx), copyright the fauxx
// authors, AGPL-3.0. See THIRD_PARTY_NOTICES.md.

using System.Text.RegularExpressions;

namespace HarvestThis.Core.Targeting;

/// <summary>
/// One import of what an ad platform says it has inferred about the user, e.g. the "categories
/// used to show you ads" list copied from Google's My Ad Center. Only labels that map to a decoy
/// category are kept (encrypted in state.db), so later imports can be compared; labels about
/// sensitive subjects are dropped at import and never stored. <see cref="Categories"/> is what
/// the kept labels map to.
/// </summary>
public sealed record AdProfileSnapshot(DateTimeOffset At, string Platform, IReadOnlyList<string> Labels, IReadOnlyList<Category> Categories);

/// <summary>Turns pasted ad-profile text into labels and categories. Pure.</summary>
public static class AdProfileImport
{
    public static readonly IReadOnlyList<string> Platforms = ["Google", "Meta", "Microsoft", "Amazon", "Other"];

    /// <summary>Longer lines are prose from around the list (headings, help), not labels.</summary>
    internal const int MaxLineLength = 80;

    /// <summary>Bounds the work a huge accidental paste can cause.</summary>
    internal const int MaxLines = 200;

    private static readonly Regex Separators = new("[\\n\\r\\t,;•·]+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex ListMarker = new("^(?:[-*–]+|\\d{1,3}[.)])\\s+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>One label per line, comma or semicolon; list markers stripped; blanks, long lines and duplicates dropped.</summary>
    public static IReadOnlyList<string> ParseLabels(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [.. Separators.Split(text)
            .Select(l => ListMarker.Replace(l.Trim(), string.Empty).Trim())
            .Where(l => l.Length > 0 && l.Length <= MaxLineLength)
            .DistinctBy(l => l.ToLowerInvariant())
            .Take(MaxLines)];
    }

    /// <summary>A snapshot of the pasted text, or null if no label maps to a category (most likely the wrong part of the page).</summary>
    public static AdProfileSnapshot? Snapshot(string text, string platform, DateTimeOffset at)
    {
        var mapped = ParseLabels(text).Select(l => (Label: l, Category: CategoryMapper.Map(l))).Where(x => x.Category is not null).ToList();
        var categories = mapped.Select(x => x.Category!.Value).Distinct().ToList();
        return categories.Count == 0 ? null : new AdProfileSnapshot(at, platform, [.. mapped.Select(x => x.Label)], categories);
    }
}

/// <summary>
/// Maps an ad platform's interest label ("Video Games", "Hiking") to a <see cref="Category"/>:
/// fauxx's lookup table first, then the category names as whole words, then keyword rules.
/// Labels about sensitive subjects (health, dating, parenting, politics, law...) map to nothing:
/// the app never targets those, so it neither boosts nor suppresses them.
/// </summary>
public static class CategoryMapper
{
    private static readonly Dictionary<string, Category?> Exact = Load(EmbeddedData.ReadLines("platform_category_map.txt"));

    private static readonly string[] SensitiveKeywords =
    [
        "health", "medical", "medicine", "doctor", "disease", "pharma", "pregnan", "baby", "babies",
        "parent", "child", "dating", "relationship", "wedding", "marriage", "breakup", "politic",
        "election", "religio", "church", "legal", "lawyer", "attorney", "military", "veteran",
        "astrology", "crystal", "holistic", "meditation", "loan", "debt", "gambl", "casino", "betting",
        "autis", "bankrupt", "disab", "cancer", "mental", "therap", "addict", "immigra", "sexual", "gay",
        "lgbt", "homeless", "foreclos", "diet", "weight loss", "fertility", "funeral", "insurance",
    ];

    // Short keywords match whole words (and plurals) only, never a word's start: "auto" is not "autism".
    private static readonly HashSet<string> WholeWordOnly = new(StringComparer.Ordinal) { "auto", "home", "bank", "tech", "stock", "food", "farm", "game", "sport", "film", "pet", "car", "dog", "cat", "gym", "tv" };

    // Built once: the live import preview maps every label on each keystroke.
    private static readonly Regex WordSplit = new("[^\\p{L}]+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // A category's own name as whole words: "home improvement".
    private static readonly (Category Category, Regex Pattern)[] NamePatterns = [.. Categories.All.Select(c =>
        (c, new Regex($"(?<!\\p{{L}}){Regex.Escape(c.Label())}s?(?!\\p{{L}})", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))))];

    private static readonly (string[] Keywords, Category Category)[] Heuristics =
    [
        (["game", "gaming"], Category.Gaming),
        (["sport"], Category.Sports),
        (["fitness", "exercise", "workout", "gym"], Category.Fitness),
        (["travel", "vacation", "hotel", "flight"], Category.Travel),
        (["recipe", "cook", "baking", "kitchen"], Category.Cooking),
        (["food", "restaurant", "dining"], Category.Food),
        (["tech", "software", "computer", "electronics"], Category.Technology),
        (["fashion", "clothing", "apparel"], Category.Fashion),
        (["finance", "invest", "stock", "bank"], Category.Finance),
        (["auto", "car", "vehicle"], Category.Automotive),
        (["home", "garden", "house"], Category.HomeImprovement),
        (["music", "concert", "album"], Category.Music),
        (["beauty", "cosmetic", "makeup", "skincare", "skin care"], Category.Beauty),
        (["real estate", "property", "mortgage"], Category.RealEstate),
        (["retire", "pension"], Category.Retirement),
        (["farm", "agriculture", "crop"], Category.Agriculture),
        (["educat", "academic", "college", "university"], Category.Academic),
        (["pet", "dog", "cat"], Category.Pets),
        (["entertain", "movie", "film", "television", "tv"], Category.Entertainment),
        (["science", "research"], Category.Science),
        (["business", "entrepreneur", "startup"], Category.Business),
        (["hiking", "camping", "fishing", "outdoor", "hunting"], Category.OutdoorRecreation),
        (["craft", "knitting", "pottery", "quilt", "scrapbook"], Category.Crafts),
        (["history", "museum", "antique", "historical"], Category.History),
        (["climate", "sustainability", "conservation", "renewable", "environment"], Category.Environment),
    ];

    public static Category? Map(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        var text = label.Trim();
        if (Exact.TryGetValue(text, out var exact))
        {
            return exact;
        }

        var lower = text.ToLowerInvariant();
        var words = WordSplit.Split(lower).Where(w => w.Length > 0).ToList();
        if (SensitiveKeywords.Any(k => Has(lower, words, k)))
        {
            return null;
        }

        foreach (var (category, pattern) in NamePatterns)
        {
            if (pattern.IsMatch(lower))
            {
                return category;
            }
        }

        foreach (var (keywords, category) in Heuristics)
        {
            if (keywords.Any(k => Has(lower, words, k)))
            {
                return category;
            }
        }

        return null;
    }

    /// <summary>
    /// A keyword matches a whole word, its plural, or (four letters or more) a word's start:
    /// "educat" finds "education", but "car" doesn't find "Skin Care". With a space, a phrase.
    /// </summary>
    private static bool Has(string lower, List<string> words, string keyword) =>
        keyword.Contains(' ', StringComparison.Ordinal)
            ? lower.Contains(keyword, StringComparison.Ordinal)
            : words.Any(w => w == keyword || w == keyword + "s"
                || (keyword.Length >= 4 && !WholeWordOnly.Contains(keyword) && w.StartsWith(keyword, StringComparison.Ordinal)));

    private static Dictionary<string, Category?> Load(IEnumerable<string> lines)
    {
        var map = new Dictionary<string, Category?>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var bar = line.LastIndexOf('|');
            if (bar <= 0)
            {
                continue;
            }

            var name = line[(bar + 1)..];
            map[line[..bar]] = Categories.TryParseDataName(name, out var c) ? c : null; // "-": sensitive, never targeted
        }

        return map;
    }
}

/// <summary>
/// Which imports are worth keeping: those from the last <see cref="Retention"/>, and at most
/// <see cref="PerPlatform"/> per platform, so many imports from one platform never push out
/// another platform's only one. Used for both state.db and the in-memory list.
/// </summary>
public static class AdProfileHistory
{
    public const int PerPlatform = 20;
    public static readonly TimeSpan Retention = TimeSpan.FromDays(180);

    /// <summary>The kept snapshots (the same instances), oldest first.</summary>
    public static IReadOnlyList<AdProfileSnapshot> Keep(IEnumerable<AdProfileSnapshot> snapshots, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        return [.. snapshots
            .Where(s => now - s.At <= Retention)
            .GroupBy(s => s.Platform, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.OrderByDescending(s => s.At).Take(PerPlatform))
            .OrderBy(s => s.At)];
    }
}

/// <summary>
/// Targeting layer 2: categories an ad platform has already assigned to the user are suppressed
/// (<see cref="Confirmed"/>, or <see cref="StickyConfirmed"/> if they were also in an import from
/// that platform at least <see cref="StickyGap"/> earlier), and categories absent from every
/// recent import are boosted (<see cref="Absent"/>). Only each platform's latest import counts.
/// It has full effect for <see cref="FullStrengthAge"/>, then fades out by <see cref="MaxAge"/>,
/// so the decoy mix never changes in one step when an import gets old. Without imports every
/// category is 1. Softer than fauxx's 0.05/0.02/3.0: the targeting engine also clamps the
/// combined layers 1 and 2, so the user's categories never vanish from the decoys entirely.
/// </summary>
public static class AdProfileLayer
{
    public const double Confirmed = 0.2;
    public const double StickyConfirmed = 0.1;
    public const double Absent = 2.0;

    /// <summary>Two imports pasted minutes apart are one observation, not evidence a category stuck.</summary>
    public static readonly TimeSpan StickyGap = TimeSpan.FromDays(1);

    public static readonly TimeSpan FullStrengthAge = TimeSpan.FromDays(45);

    /// <summary>Imports are pasted by hand, so they stay useful longer than fauxx's 7-day scrapes.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(90);

    public static IReadOnlyDictionary<Category, double> WeightsFor(IReadOnlyList<AdProfileSnapshot> snapshots, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        var weights = Categories.All.ToDictionary(c => c, _ => 1.0);
        var confirmed = new HashSet<Category>();
        var strongest = 0.0;
        foreach (var platform in snapshots.GroupBy(s => s.Platform, StringComparer.OrdinalIgnoreCase))
        {
            var ordered = platform.OrderByDescending(s => s.At).ToList();
            var latest = ordered[0];
            var strength = Strength(now - latest.At);
            if (strength <= 0)
            {
                continue;
            }

            strongest = Math.Max(strongest, strength);
            var previous = ordered.Skip(1).FirstOrDefault(s => latest.At - s.At >= StickyGap);
            foreach (var category in latest.Categories)
            {
                confirmed.Add(category);
                var sticky = previous is not null && previous.Categories.Contains(category);
                var weight = Math.Pow(sticky ? StickyConfirmed : Confirmed, strength);
                weights[category] = Math.Min(weights[category], weight); // the strongest suppression wins
            }
        }

        if (confirmed.Count == 0)
        {
            return weights;
        }

        var absent = Math.Pow(Absent, strongest);
        foreach (var category in Categories.All.Where(c => !confirmed.Contains(c)))
        {
            weights[category] = absent;
        }

        return weights;
    }

    /// <summary>1 up to <see cref="FullStrengthAge"/>, then linearly down to 0 at <see cref="MaxAge"/>.</summary>
    internal static double Strength(TimeSpan age)
    {
        if (age <= FullStrengthAge)
        {
            return 1;
        }

        return Math.Clamp((MaxAge - age) / (MaxAge - FullStrengthAge), 0, 1);
    }
}

/// <summary>
/// What the user has told the app (layer 1) and the ad profiles they imported (layer 2), shared
/// by the Tray (which edits and saves them) and the targeting engine (which reads them).
/// Thread-safe; <see cref="Version"/> changes on every update.
/// </summary>
public sealed class TargetingInputs
{
    private readonly Lock _lock = new();
    private SelfReport? _selfReport;
    private IReadOnlyList<AdProfileSnapshot> _snapshots = [];
    private long _version;

    public long Version => Interlocked.Read(ref _version);

    public SelfReport? SelfReport
    {
        get
        {
            lock (_lock)
            {
                return _selfReport;
            }
        }

        set
        {
            lock (_lock)
            {
                _selfReport = value?.Sanitized();
                _version++;
            }
        }
    }

    public IReadOnlyList<AdProfileSnapshot> Snapshots
    {
        get
        {
            lock (_lock)
            {
                return _snapshots;
            }
        }

        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (_lock)
            {
                _snapshots = [.. value];
                _version++;
            }
        }
    }
}
