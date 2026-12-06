// Drift metric ported from fauxx's ProfileDriftMetric (https://github.com/digital-grease/fauxx),
// copyright the fauxx authors, AGPL-3.0. See THIRD_PARTY_NOTICES.md.

namespace HarvestThis.Core.Targeting;

/// <summary>Whether an effect can be shown for a platform yet.</summary>
public enum EffectState
{
    /// <summary>One import, or none at least <see cref="ProfileEffect.MinSpan"/> apart: import again later.</summary>
    Collecting,

    Available,
}

/// <summary>
/// How one platform's inferred interests changed between its earliest kept import
/// (<see cref="Baseline"/>) and its latest (<see cref="Latest"/>).
/// </summary>
/// <param name="Overlap">Jaccard similarity of the two category sets: 1 is unchanged, 0 is nothing in common.</param>
/// <param name="Drift">KL divergence of the latest from the baseline in nats, Laplace-smoothed (fauxx's measure). 0 is unchanged.</param>
/// <param name="OwnBefore">How many of the user's self-reported interests the baseline had (null without a self-report).</param>
/// <param name="OwnNow">How many of them the latest import has (null without a self-report).</param>
public sealed record PlatformEffect(
    string Platform,
    EffectState State,
    AdProfileSnapshot? Baseline,
    AdProfileSnapshot? Latest,
    IReadOnlyList<Category> Added,
    IReadOnlyList<Category> Removed,
    double Overlap,
    double Drift,
    int? OwnBefore,
    int? OwnNow);

/// <summary>
/// Effect measurement (M8b): compares each platform's imported ad profiles over time. A platform
/// that drops the user's real interests, or picks up decoy ones, is the signal that the decoys
/// are working. It's an indicator of movement, not proof: platforms also retrain on their own,
/// and the user's real browsing changes too. Pure.
/// </summary>
public static class ProfileEffect
{
    /// <summary>Imports closer together than this are one observation (as for sticky categories).</summary>
    public static readonly TimeSpan MinSpan = AdProfileLayer.StickyGap;

    /// <summary>One entry per platform with imports, by platform name; empty when nothing is imported.</summary>
    public static IReadOnlyList<PlatformEffect> Compute(IReadOnlyList<AdProfileSnapshot> snapshots, SelfReport? selfReport = null)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        var own = selfReport is null || selfReport.Interests.Count == 0 ? null : selfReport.Interests.ToHashSet();
        return [.. snapshots
            .GroupBy(s => s.Platform, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => ForPlatform(g.Key, [.. g.OrderBy(s => s.At)], own))];
    }

    private static PlatformEffect ForPlatform(string platform, List<AdProfileSnapshot> ordered, HashSet<Category>? own)
    {
        var baseline = ordered[0];
        var latest = ordered[^1];
        if (latest.At - baseline.At < MinSpan)
        {
            return new PlatformEffect(platform, EffectState.Collecting, baseline, latest, [], [], 1, 0, null, null);
        }

        var before = baseline.Categories.ToHashSet();
        var now = latest.Categories.ToHashSet();
        return new PlatformEffect(
            platform,
            EffectState.Available,
            baseline,
            latest,
            [.. Categories.All.Where(c => now.Contains(c) && !before.Contains(c))],
            [.. Categories.All.Where(c => before.Contains(c) && !now.Contains(c))],
            Jaccard(before, now),
            Kl(now, before),
            own?.Count(before.Contains),
            own?.Count(now.Contains));
    }

    internal static double Jaccard(IReadOnlySet<Category> a, IReadOnlySet<Category> b)
    {
        var union = a.Union(b).Count();
        return union == 0 ? 1 : a.Intersect(b).Count() / (double)union;
    }

    /// <summary>KL(current ‖ baseline) over all categories, each set smoothed with α = 0.5 so it stays finite.</summary>
    internal static double Kl(IReadOnlySet<Category> current, IReadOnlySet<Category> baseline)
    {
        const double Alpha = 0.5;
        var n = Categories.All.Count;
        double P(IReadOnlySet<Category> set, Category c) => ((set.Contains(c) ? 1 : 0) + Alpha) / (set.Count + (Alpha * n));
        return Categories.All.Sum(c =>
        {
            var p = P(current, c);
            return p * Math.Log(p / P(baseline, c));
        });
    }
}
