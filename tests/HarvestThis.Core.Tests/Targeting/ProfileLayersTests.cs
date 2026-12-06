using HarvestThis.Core.Targeting;
using Microsoft.Extensions.Time.Testing;

namespace HarvestThis.Core.Tests.Targeting;

public class ProfileLayersTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Self_report_absent_or_empty_is_neutral()
    {
        Assert.All(SelfReportLayer.WeightsFor(null).Values, w => Assert.Equal(1.0, w));
        Assert.All(SelfReportLayer.WeightsFor(new SelfReport(null, null, null, [])).Values, w => Assert.Equal(1.0, w));
    }

    [Fact]
    public void Self_reported_interests_are_suppressed_and_rules_boost_distant_categories()
    {
        var weights = SelfReportLayer.WeightsFor(new SelfReport("AGE_18_24", "STUDENT", null, [Category.Cooking]));
        Assert.Equal(SelfReportLayer.Close, weights[Category.Cooking]);
        Assert.Equal(SelfReportLayer.Close, weights[Category.Gaming]); // a rule's close category
        Assert.Equal(SelfReportLayer.Distant, weights[Category.Retirement]);
    }

    [Fact]
    public void Close_wins_over_distant_and_rules_need_every_named_field()
    {
        var rules = SelfReportLayer.LoadRules(
        [
            "AGE_25_34||||GAMING|TRAVEL",
            "AGE_25_34|TEACHER|||TRAVEL|PETS",
            "||||MUSIC|PETS", // no conditions: never applies
            "AGE_25_34|||MUSIC|PETS", // old five-field format: skipped
            "bad line",
        ]);
        Assert.Equal(3, rules.Count);
        var engineer = SelfReportLayer.WeightsFor(new SelfReport("AGE_25_34", "ENGINEER", null, []), rules);
        Assert.Equal(SelfReportLayer.Distant, engineer[Category.Travel]);
        Assert.Equal(1.0, engineer[Category.Pets]);
        Assert.Equal(1.0, engineer[Category.Music]);
        var teacher = SelfReportLayer.WeightsFor(new SelfReport("AGE_25_34", "TEACHER", null, []), rules);
        Assert.Equal(SelfReportLayer.Close, teacher[Category.Travel]); // close in one rule beats distant in another
    }

    [Fact]
    public void Distance_rules_all_load_and_gender_is_male_or_female()
    {
        var lines = EmbeddedData.ReadLines("distance_rules.txt").ToList();
        Assert.Equal(75, lines.Count);
        Assert.All(lines, l => Assert.Equal(6, l.Split('|').Length));
        Assert.All(lines, l => Assert.Contains(l.Split('|')[3], (string[])["", "MALE", "FEMALE"]));
        Assert.Equal(75, SelfReportLayer.LoadRules(lines).Count);
    }

    [Fact]
    public void Gender_selects_its_rules_alone_or_with_other_fields()
    {
        var rules = SelfReportLayer.LoadRules(
        [
            "|||FEMALE|CRAFTS|",
            "AGE_25_34|||MALE|SPORTS|BEAUTY",
        ]);
        var female = SelfReportLayer.WeightsFor(new SelfReport(null, null, null, [], "FEMALE"), rules);
        Assert.Equal(SelfReportLayer.Close, female[Category.Crafts]);
        Assert.Equal(1.0, female[Category.Sports]);

        var youngMale = SelfReportLayer.WeightsFor(new SelfReport("AGE_25_34", null, null, [], "MALE"), rules);
        Assert.Equal(SelfReportLayer.Close, youngMale[Category.Sports]);
        Assert.Equal(SelfReportLayer.Distant, youngMale[Category.Beauty]);
        Assert.Equal(1.0, youngMale[Category.Crafts]);

        var olderMale = SelfReportLayer.WeightsFor(new SelfReport("AGE_45_54", null, null, [], "MALE"), rules);
        Assert.All(olderMale.Values, w => Assert.Equal(1.0, w)); // the rule also needs the age range

        var unset = SelfReportLayer.WeightsFor(new SelfReport("AGE_25_34", null, null, []), rules);
        Assert.All(unset.Values, w => Assert.Equal(1.0, w)); // no gender: gender rules never apply
    }

    [Fact]
    public void Gender_alone_makes_a_self_report_non_empty()
    {
        Assert.False(new SelfReport(null, null, null, [], "MALE").IsEmpty);
        Assert.True(new SelfReport(null, null, null, []).IsEmpty);
    }

    [Fact]
    public void Self_report_sanitizes_unknown_values()
    {
        var clean = new SelfReport("AGE_200", "SPY", "US_WEST", [Category.Pets, Category.Pets], "NONBINARY").Sanitized();
        Assert.Equal((null, null, "US_WEST"), (clean.AgeRange, clean.Profession, clean.Region));
        Assert.Null(clean.Gender);
        Assert.Equal("FEMALE", new SelfReport(null, null, null, [], "FEMALE").Sanitized().Gender);
        Assert.Equal([Category.Pets], clean.Interests);
    }

    [Theory]
    [InlineData("Video Games", Category.Gaming)]
    [InlineData("video games", Category.Gaming)]
    [InlineData("Pets", Category.Pets)]
    [InlineData("Hiking Boots & Gear", Category.OutdoorRecreation)]
    [InlineData("Education & Training", Category.Academic)]
    [InlineData("Home Improvement Supplies", Category.HomeImprovement)]
    [InlineData("Auto Parts", Category.Automotive)]
    [InlineData("Technology News", Category.Technology)]
    public void Maps_platform_labels(string label, Category expected) =>
        Assert.Equal(expected, CategoryMapper.Map(label));

    [Fact]
    public void Sensitive_labels_map_to_null()
    {
        foreach (var label in new[] { "Astrology", "Armed Forces", "Dating Services", "Health Insurance", "Baby Products", "Political News", "Personal Loans", "Zzyzx", "Autism Support", "Autoimmune Conditions", "Homeless Shelters", "Bankruptcy", "Weight Loss" })
        {
            Assert.Null(CategoryMapper.Map(label));
        }

        Assert.NotEqual(Category.Automotive, CategoryMapper.Map("Skin Care"));
    }

    [Fact]
    public void Parses_pasted_labels()
    {
        var labels = AdProfileImport.ParseLabels("- Video Games\n2. Hiking; Pets, pets\n\n• Cooking\n" + new string('x', 120));
        Assert.Equal(["Video Games", "Hiking", "Pets", "Cooking"], labels);
        Assert.Equal(AdProfileImport.MaxLines, AdProfileImport.ParseLabels(string.Join('\n', Enumerable.Range(0, 500).Select(i => $"label {i}"))).Count);
    }

    [Fact]
    public void Snapshot_needs_at_least_one_category()
    {
        Assert.Null(AdProfileImport.Snapshot("Manage privacy\nAbout these ads", "Google", Now));
        var snapshot = AdProfileImport.Snapshot("Video Games\nHiking\nAstrology\nPregnancy", "Google", Now)!;
        Assert.Equal([Category.Gaming, Category.OutdoorRecreation], snapshot.Categories);
        Assert.Equal(["Video Games", "Hiking"], snapshot.Labels); // sensitive labels are never kept
    }

    private static AdProfileSnapshot Snap(string platform, int daysAgo, params Category[] categories) =>
        new(Now.AddDays(-daysAgo), platform, [.. categories.Select(c => c.ToString())], categories);

    [Fact]
    public void Ad_profile_layer_suppresses_confirmed_boosts_absent_and_presses_sticky_harder()
    {
        Assert.All(AdProfileLayer.WeightsFor([], Now).Values, w => Assert.Equal(1.0, w));

        var weights = AdProfileLayer.WeightsFor(
        [
            Snap("Google", 40, Category.Gaming, Category.Travel),
            Snap("Google", 1, Category.Gaming, Category.Pets),
            Snap("Meta", 2, Category.Fashion),
        ], Now);
        Assert.Equal(AdProfileLayer.StickyConfirmed, weights[Category.Gaming]);
        Assert.Equal(AdProfileLayer.Confirmed, weights[Category.Pets]);
        Assert.Equal(AdProfileLayer.Confirmed, weights[Category.Fashion]);
        Assert.Equal(AdProfileLayer.Absent, weights[Category.Travel]); // only the latest import per platform counts
        Assert.Equal(AdProfileLayer.Absent, weights[Category.Music]);
    }

    [Fact]
    public void Stale_imports_are_ignored()
    {
        var weights = AdProfileLayer.WeightsFor([Snap("Google", 120, Category.Gaming)], Now);
        Assert.All(weights.Values, w => Assert.Equal(1.0, w));
    }

    [Fact]
    public void Imports_fade_out_instead_of_dropping_off_a_cliff()
    {
        Assert.Equal(AdProfileLayer.Confirmed, AdProfileLayer.WeightsFor([Snap("Google", 45, Category.Gaming)], Now)[Category.Gaming]);
        var fading = AdProfileLayer.WeightsFor([Snap("Google", 70, Category.Gaming)], Now);
        Assert.InRange(fading[Category.Gaming], AdProfileLayer.Confirmed + 0.01, 0.99);
        Assert.InRange(fading[Category.Music], 1.01, AdProfileLayer.Absent - 0.01);
        Assert.True(AdProfileLayer.Strength(TimeSpan.FromDays(89)) > 0);
        Assert.Equal(0, AdProfileLayer.Strength(TimeSpan.FromDays(90)));
    }

    [Fact]
    public void Two_imports_minutes_apart_are_not_sticky()
    {
        var weights = AdProfileLayer.WeightsFor(
        [
            new AdProfileSnapshot(Now.AddMinutes(-1), "Google", ["Video Games"], [Category.Gaming]),
            new AdProfileSnapshot(Now, "Google", ["Video Games"], [Category.Gaming]),
        ], Now);
        Assert.Equal(AdProfileLayer.Confirmed, weights[Category.Gaming]);

        // An older import from at least a day before still counts, past the quick re-paste.
        weights = AdProfileLayer.WeightsFor(
        [
            Snap("Google", 10, Category.Gaming),
            new AdProfileSnapshot(Now.AddMinutes(-1), "Google", ["Video Games"], [Category.Gaming]),
            new AdProfileSnapshot(Now, "Google", ["Video Games"], [Category.Gaming]),
        ], Now);
        Assert.Equal(AdProfileLayer.StickyConfirmed, weights[Category.Gaming]);
    }

    [Fact]
    public void History_keeps_recent_imports_per_platform()
    {
        var many = Enumerable.Range(0, AdProfileHistory.PerPlatform + 5).Select(i => Snap("Google", i, Category.Gaming)).ToList();
        var meta = Snap("Meta", 100, Category.Fashion);
        var old = Snap("Microsoft", 200, Category.Pets);
        var kept = AdProfileHistory.Keep([.. many, meta, old], Now);
        Assert.Equal(AdProfileHistory.PerPlatform, kept.Count(s => s.Platform == "Google"));
        Assert.Contains(meta, kept); // many Google imports never push out Meta's only one
        Assert.DoesNotContain(old, kept);
        Assert.True(kept.Zip(kept.Skip(1)).All(p => p.First.At <= p.Second.At));
    }

    [Fact]
    public void Combined_user_layers_are_clamped_jittered_and_spare_the_personas_interests()
    {
        var persona = new Persona("p1", "t", "AGE_25_34", "ENGINEER", "US_WEST", [Category.Gaming], DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue);
        Assert.Equal(1.0, TargetingEngine.UserFactor(1.0, persona, Category.Travel)); // neutral stays neutral
        Assert.Equal(TargetingEngine.MinUserFactor, TargetingEngine.UserFactor(0.3 * 0.1, null, Category.Travel));
        Assert.Equal(TargetingEngine.MaxUserFactor, TargetingEngine.UserFactor(2.5 * 2.0, null, Category.Travel));
        Assert.Equal(TargetingEngine.PersonaInterestFloor, TargetingEngine.UserFactor(0.3 * 0.1, persona, Category.Gaming));

        var jitters = Categories.All.Select(c => TargetingEngine.Jitter(persona, c)).ToList();
        Assert.All(jitters, j => Assert.InRange(j, TargetingEngine.JitterMin, TargetingEngine.JitterMax));
        Assert.True(jitters.Distinct().Count() > 20);
        Assert.Equal(jitters[0], TargetingEngine.Jitter(persona, Categories.All[0])); // stable
        Assert.Equal(1.0, TargetingEngine.Jitter(null, Category.Gaming));
    }

    [Fact]
    public void A_fully_filled_profile_keeps_the_persona_believable()
    {
        var time = new FakeTimeProvider(Now);
        var inputs = new TargetingInputs
        {
            SelfReport = new SelfReport("AGE_25_34", "ENGINEER", "US_WEST", [Category.Technology, Category.Gaming]),
            Snapshots = [Snap("Google", 30, Category.Technology, Category.Gaming, Category.Fitness), Snap("Google", 1, Category.Technology, Category.Gaming, Category.Fitness, Category.Food)],
        };
        var persona = new Persona("p1", "tech_worker", "AGE_35_44", "FINANCE_PROF", "US_SOUTH", [Category.Technology, Category.Science], DateTimeOffset.UnixEpoch, DateTimeOffset.MaxValue);
        var rotation = new PersonaRotation(new PersonaGenerator(), time, new Random(1), restored: persona);
        var weights = new TargetingEngine(rotation, time, inputs: inputs).Current().Weights;
        var neutral = new TargetingEngine(rotation, time).Current().Weights;

        // The persona still browses what it likes, and no category is empty or dominant.
        Assert.True(weights[Category.Technology] > neutral[Category.Technology] * 0.3);
        Assert.All(weights.Values, w => Assert.InRange(w, TargetingEngine.MinShare * 0.99, 0.35));
    }

    [Fact]
    public void Engine_multiplies_in_layers_1_and_2_and_updates_when_inputs_change()
    {
        var time = new FakeTimeProvider(Now);
        var inputs = new TargetingInputs();
        var engine = new TargetingEngine(null, time, inputs: inputs);
        var before = engine.Current().Weights;

        inputs.SelfReport = new SelfReport(null, null, null, [Category.Cooking]);
        var afterSelf = engine.Current().Weights;
        Assert.True(afterSelf[Category.Cooking] < before[Category.Cooking] * 0.4);

        inputs.Snapshots = [Snap("Google", 1, Category.Travel)];
        var afterImport = engine.Current().Weights;
        Assert.True(afterImport[Category.Travel] < afterSelf[Category.Travel] * 0.2);
        Assert.InRange(afterImport.Values.Sum(), 0.999, 1.001);

        time.Advance(TimeSpan.FromDays(100)); // the import ages out
        Assert.True(engine.Current().Weights[Category.Travel] > afterImport[Category.Travel]);
    }

    [Fact]
    public void Profile_text_is_plain()
    {
        Assert.Equal("25–34", ProfileText.Age("AGE_25_34"));
        Assert.Equal("65 or older", ProfileText.Age("AGE_65_PLUS"));
        Assert.Equal("Finance", ProfileText.Profession("FINANCE_PROF"));
        Assert.Equal("US Northeast", ProfileText.Region("US_NORTHEAST"));
        Assert.Equal("Home improvement", ProfileText.Category(Category.HomeImprovement));
        Assert.StartsWith("3 lines, 2 categories: ", ProfileText.ImportPreview("Video Games\nHiking\nAstrology"), StringComparison.Ordinal);
        Assert.Contains("none match", ProfileText.ImportPreview("About these ads\nLearn more"), StringComparison.Ordinal);
    }
}
