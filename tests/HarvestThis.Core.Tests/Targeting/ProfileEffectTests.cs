using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Tests.Targeting;

public class ProfileEffectTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static AdProfileSnapshot Snap(string platform, double daysAgo, params Category[] categories) =>
        new(Now.AddDays(-daysAgo), platform, [.. categories.Select(c => c.ToString())], categories);

    [Fact]
    public void Nothing_imported_asks_for_an_import()
    {
        var effects = ProfileEffect.Compute([]);
        Assert.Empty(effects);
        Assert.Contains("Import an ad profile", Assert.Single(ProfileText.Effect(effects, TimeZoneInfo.Utc, Now)), StringComparison.Ordinal);
    }

    [Fact]
    public void One_import_or_imports_minutes_apart_are_collecting()
    {
        var one = ProfileEffect.Compute([Snap("Google", 3, Category.Gaming)]);
        Assert.Equal(EffectState.Collecting, Assert.Single(one).State);
        Assert.Contains("one import so far", ProfileText.Effect(one, TimeZoneInfo.Utc, Now)[0], StringComparison.Ordinal);

        var quick = ProfileEffect.Compute([Snap("Google", 0.01, Category.Gaming), Snap("Google", 0, Category.Pets)]);
        Assert.Equal(EffectState.Collecting, Assert.Single(quick).State);
        Assert.Contains("less than a day apart", ProfileText.Effect(quick, TimeZoneInfo.Utc, Now)[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Compares_the_earliest_and_latest_import_per_platform()
    {
        var effects = ProfileEffect.Compute(
        [
            Snap("Google", 30, Category.Gaming, Category.Technology, Category.Travel),
            Snap("Google", 15, Category.Music), // in between: ignored
            Snap("Google", 1, Category.Gaming, Category.Fashion, Category.Pets),
            Snap("Meta", 5, Category.Cooking),
        ], new SelfReport(null, null, null, [Category.Gaming, Category.Technology]));

        Assert.Equal(["Google", "Meta"], effects.Select(e => e.Platform));
        var google = effects[0];
        Assert.Equal(EffectState.Available, google.State);
        Assert.Equal([Category.Fashion, Category.Pets], google.Added.OrderBy(c => c));
        Assert.Equal([Category.Technology, Category.Travel], google.Removed.OrderBy(c => c));
        Assert.Equal(1 / 5.0, google.Overlap, 9);
        Assert.True(google.Drift > 0);
        Assert.Equal(2, google.OwnBefore);
        Assert.Equal(1, google.OwnNow);
        Assert.Equal(EffectState.Collecting, effects[1].State);

        var text = ProfileText.Effect(effects, TimeZoneInfo.Utc, Now);
        Assert.Equal(3, text.Count);
        Assert.Contains("2 new (Fashion, Pets)", text[0], StringComparison.Ordinal);
        Assert.Contains("2 gone (Technology, Travel)", text[0], StringComparison.Ordinal);
        Assert.Contains("Your interests listed: 2, now 1.", text[0], StringComparison.Ordinal);
        Assert.Contains("not proof", text[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Unchanged_profile_has_zero_drift_and_no_own_counts_without_a_self_report()
    {
        var effect = Assert.Single(ProfileEffect.Compute([Snap("Google", 20, Category.Gaming), Snap("Google", 1, Category.Gaming)]));
        Assert.Equal(EffectState.Available, effect.State);
        Assert.Empty(effect.Added);
        Assert.Empty(effect.Removed);
        Assert.Equal(1, effect.Overlap);
        Assert.Equal(0, effect.Drift, 9);
        Assert.Null(effect.OwnBefore);
        Assert.Contains("no change", ProfileText.Effect([effect], TimeZoneInfo.Utc, Now)[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Drift_grows_with_change_and_is_finite()
    {
        HashSet<Category> a = [Category.Gaming, Category.Technology];
        HashSet<Category> b = [Category.Gaming, Category.Fashion];
        HashSet<Category> c = [Category.Fashion, Category.Pets];
        Assert.True(ProfileEffect.Kl(c, a) > ProfileEffect.Kl(b, a));
        Assert.True(double.IsFinite(ProfileEffect.Kl(new HashSet<Category>(), a)));
        Assert.Equal(1, ProfileEffect.Jaccard(new HashSet<Category>(), new HashSet<Category>()));
    }

    [Fact]
    public void Text_skips_empty_interest_counts_and_flags_a_stale_latest_import()
    {
        var effects = ProfileEffect.Compute([Snap("Google", 150, Category.Gaming), Snap("Google", 100, Category.Pets)], new SelfReport(null, null, null, [Category.Cooking]));
        var line = ProfileText.Effect(effects, TimeZoneInfo.Utc, Now)[0];
        Assert.DoesNotContain("Your interests", line, StringComparison.Ordinal);
        Assert.Contains("over 90 days old", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Platforms_group_case_insensitively()
    {
        var effects = ProfileEffect.Compute([Snap("google", 10, Category.Gaming), Snap("Google", 1, Category.Pets)]);
        Assert.Equal(EffectState.Available, Assert.Single(effects).State);
    }
}
