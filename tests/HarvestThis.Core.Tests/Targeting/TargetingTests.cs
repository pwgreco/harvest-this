using HarvestThis.Core.Activity;
using HarvestThis.Core.Targeting;
using Microsoft.Extensions.Time.Testing;

namespace HarvestThis.Core.Tests.Targeting;

public class TargetingTests
{
    private static FakeTimeProvider Clock() => new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Category_names_round_trip_with_fauxx_names()
    {
        Assert.Equal("HOME_IMPROVEMENT", Category.HomeImprovement.DataName());
        Assert.Equal("home improvement", Category.HomeImprovement.Label());
        Assert.True(Categories.TryParseDataName("OUTDOOR_RECREATION", out var c));
        Assert.Equal(Category.OutdoorRecreation, c);
        Assert.False(Categories.TryParseDataName("MEDICAL", out _));
        Assert.False(Categories.TryParseDataName("POLITICS", out _));
    }

    [Fact]
    public void Popularity_is_square_root_damped_averages_one_and_has_a_floor()
    {
        var weights = CategoryPopularity.Weights;
        Assert.Equal(Categories.All.Count, weights.Count);
        Assert.InRange(weights.Values.Average(), 0.95, 1.05);
        Assert.All(weights.Values, w => Assert.True(w >= CategoryPopularity.MinWeight));
        Assert.True(weights[Category.Entertainment] > weights[Category.Retirement] * 5, "popular categories lean higher");
        Assert.True(weights[Category.Entertainment] < weights[Category.Retirement] * 60, "but damped, not raw shares");
    }

    [Fact]
    public void Popularity_falls_back_to_even_without_data() =>
        Assert.All(CategoryPopularity.WeightsFrom(new Dictionary<Category, double>()).Values, w => Assert.Equal(1.0, w));

    [Fact]
    public void Generated_personas_are_plausible_and_live_30_to_90_days()
    {
        var generator = new PersonaGenerator();
        var now = Clock().GetUtcNow();
        for (var seed = 0; seed < 300; seed++)
        {
            var p = generator.Generate(now, new Random(seed));
            Assert.InRange(p.Interests.Count, 2, 5);
            Assert.Equal(p.Interests.Count, p.Interests.Distinct().Count());
            Assert.InRange(p.ActiveUntil - p.CreatedAt, PersonaGenerator.MinLifetime, PersonaGenerator.MaxLifetime);
            Assert.False(string.IsNullOrWhiteSpace(p.Archetype));
            Assert.StartsWith("AGE_", p.AgeRange, StringComparison.Ordinal);
            Assert.Equal(32, p.Id.Length);
        }
    }

    [Fact]
    public void Next_persona_differs_from_the_previous_one()
    {
        var generator = new PersonaGenerator();
        var now = Clock().GetUtcNow();
        var random = new Random(3);
        var previous = generator.Generate(now, random);
        for (var i = 0; i < 100; i++)
        {
            var next = generator.Generate(now, random, previous);
            Assert.True(next.OverlapWith(previous) <= PersonaGenerator.MaxOverlap || i < 0);
            previous = next;
        }
    }

    [Fact]
    public void Templates_with_unknown_categories_are_skipped_or_trimmed()
    {
        var generator = new PersonaGenerator(["a|AGE_18_24|STUDENT|UK|MEDICAL,GAMING", "broken line", "b|AGE_65_PLUS|RETIRED|UK|POLITICS"]);
        var p = generator.Generate(Clock().GetUtcNow(), new Random(1));
        Assert.Equal("a", p.Archetype);
        Assert.Contains(Category.Gaming, p.Interests);
    }

    [Fact]
    public void Rotation_keeps_a_persona_until_it_expires_then_rotates()
    {
        var time = Clock();
        var rotation = new PersonaRotation(new PersonaGenerator(), time, new Random(1));
        var first = rotation.Current;
        Persona? announced = null;
        rotation.Rotated += p => announced = p;

        time.Advance(TimeSpan.FromDays(29));
        Assert.Same(first, rotation.Current);
        Assert.Null(announced);

        time.Advance(first.ActiveUntil - time.GetUtcNow());
        var second = rotation.Current;
        Assert.NotEqual(first.Id, second.Id);
        Assert.Same(second, announced);
    }

    [Fact]
    public void Rotation_restores_a_live_persona_and_replaces_an_expired_one()
    {
        var time = Clock();
        var saved = new PersonaGenerator().Generate(time.GetUtcNow(), new Random(2));
        Assert.Same(saved, new PersonaRotation(new PersonaGenerator(), time, new Random(1), saved).Current);

        time.Advance(TimeSpan.FromDays(91));
        Assert.NotEqual(saved.Id, new PersonaRotation(new PersonaGenerator(), time, new Random(1), saved).Current.Id);
    }

    [Fact]
    public void Rotate_now_replaces_and_announces()
    {
        var rotation = new PersonaRotation(new PersonaGenerator(), Clock(), new Random(1));
        var first = rotation.Current;
        var count = 0;
        rotation.Rotated += _ => count++;
        var next = rotation.RotateNow();
        Assert.NotEqual(first.Id, next.Id);
        Assert.Same(next, rotation.Current);
        Assert.Equal(1, count);
    }

    [Fact]
    public void Engine_weights_sum_to_one_lean_to_the_persona_and_keep_a_floor()
    {
        var time = Clock();
        var rotation = new PersonaRotation(new PersonaGenerator(), time, new Random(4));
        var engine = new TargetingEngine(rotation, time);
        var snapshot = engine.Current();
        Assert.Equal(1.0, snapshot.Weights.Values.Sum(), 6);
        Assert.All(snapshot.Weights.Values, w => Assert.True(w >= TargetingEngine.MinShare * 0.99));
        Assert.Equal(2026, snapshot.Year);

        var persona = snapshot.Persona!;
        var popularity = CategoryPopularity.Weights;
        var floor = snapshot.Weights.Values.Min();
        foreach (var interest in persona.Interests)
        {
            // Categories lifted to the floor no longer keep the plain ratio.
            foreach (var other in Categories.All.Where(c => !persona.Interests.Contains(c) && snapshot.Weights[c] > floor * 1.0001))
            {
                var ratio = snapshot.Weights[interest] / snapshot.Weights[other];
                var expected = popularity[interest] / popularity[other] * PersonaRotation.AlignedWeight / PersonaRotation.MisalignedWeight;
                Assert.Equal(expected, ratio, 3);
            }
        }

        Assert.Same(snapshot, engine.Current()); // cached while the persona is unchanged
    }

    [Fact]
    public void Persona_interests_get_most_of_the_mix()
    {
        var time = Clock();
        var shares = Enumerable.Range(0, 50).Select(seed =>
        {
            var snapshot = new TargetingEngine(new PersonaRotation(new PersonaGenerator(), time, new Random(seed)), time).Current();
            return snapshot.Persona!.Interests.Sum(i => snapshot.Weights[i]);
        }).ToList();
        Assert.InRange(shares.Average(), 0.25, 0.8);
    }

    [Fact]
    public void Without_a_persona_the_engine_serves_popularity_alone()
    {
        var snapshot = new TargetingEngine(null, Clock()).Current();
        Assert.Null(snapshot.Persona);
        Assert.True(snapshot.Weights[Category.Entertainment] > snapshot.Weights[Category.Retirement]);
    }

    [Fact]
    public void Normalize_handles_zero_and_invalid_weights()
    {
        var weights = Categories.All.ToDictionary(c => c, c => c == Category.Music ? double.NaN : 0.0);
        var normalized = TargetingEngine.Normalize(weights);
        Assert.Equal(1.0, normalized.Values.Sum(), 6);
    }

    [Fact]
    public void Persona_line_is_readable_and_short()
    {
        var persona = new Persona("x", "tech_worker", "AGE_25_34", "ENGINEER", "US_WEST",
            [Category.Technology, Category.Gaming, Category.Fitness], DateTimeOffset.UnixEpoch, new DateTimeOffset(2026, 3, 3, 12, 0, 0, TimeSpan.Zero));
        var line = StatusText.PersonaLine(persona);
        Assert.StartsWith($"Decoy persona: {HarvestThis.Core.Look.PersonaHandle.For("x")} · engineer, 25-34 (technology, gaming, fitness), until", line, StringComparison.Ordinal);
        Assert.DoesNotContain("tech_worker", line, StringComparison.Ordinal);
        Assert.True(line.Length <= 120);
    }

    [Fact]
    public void Persona_choice_label_is_short_and_has_no_archetype()
    {
        var persona = new Persona("x", "tech_worker", "AGE_25_34", "ENGINEER", "US_WEST",
            [Category.Technology, Category.Gaming], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(40));
        Assert.Equal($"{HarvestThis.Core.Look.PersonaHandle.For("x")} · engineer, 25-34 (technology, gaming)", StatusText.PersonaChoice(persona));
    }

    [Fact]
    public void Persona_card_reads_out_the_traits_without_the_archetype()
    {
        var persona = new Persona("x", "tech_worker", "AGE_25_34", "ENGINEER", "US_WEST",
            [Category.Technology, Category.Gaming], new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 3, 12, 0, 0, TimeSpan.Zero));
        var card = StatusText.PersonaCard(persona, TimeZoneInfo.Utc);
        Assert.Equal(["PROFILE", "SIGNALS", "SECTOR", "ONLINE", "EXPIRES"], card.Select(r => r.Label));
        Assert.Equal("engineer, 25-34", card[0].Value);
        Assert.Equal("technology, gaming", card[1].Value);
        Assert.Equal("US West", card[2].Value);
        Assert.Contains("2026", card[4].Value, StringComparison.Ordinal);
        Assert.DoesNotContain(card, r => r.Value.Contains("tech_worker", StringComparison.Ordinal));
    }

    [Fact]
    public void Rotate_now_retires_the_old_persona_as_of_now()
    {
        var time = Clock();
        var rotation = new PersonaRotation(new PersonaGenerator(), time, new Random(1));
        var first = rotation.Current;
        Persona? retired = null;
        rotation.Retired += p => retired = p;
        time.Advance(TimeSpan.FromDays(3));
        rotation.RotateNow();
        Assert.NotNull(retired);
        Assert.Equal(first.Id, retired.Id);
        Assert.Equal(time.GetUtcNow(), retired.ActiveUntil);
        Assert.Equal(first.CreatedAt, retired.CreatedAt);
    }

    [Fact]
    public void Switch_to_a_saved_persona_renews_it_and_announces_both()
    {
        var time = Clock();
        var rotation = new PersonaRotation(new PersonaGenerator(), time, new Random(1));
        var first = rotation.Current;
        var second = rotation.RotateNow();
        var retiredSecond = second;
        time.Advance(TimeSpan.FromDays(10));
        var events = new List<string>();
        rotation.Retired += p => { events.Add("retired:" + p.Id); retiredSecond = p; };
        rotation.Rotated += p => events.Add("rotated:" + p.Id);

        // The first persona as saved: retired when RotateNow replaced it, now long expired.
        var saved = first with { ActiveUntil = first.CreatedAt };
        var live = rotation.SwitchTo(saved);

        Assert.Equal(first.Id, live.Id);
        Assert.Same(live, rotation.Current);
        Assert.Equal(first.Interests, live.Interests);
        Assert.InRange(live.ActiveUntil - time.GetUtcNow(), PersonaGenerator.MinLifetime, PersonaGenerator.MaxLifetime);
        Assert.Equal(["retired:" + second.Id, "rotated:" + first.Id], events);
        Assert.Equal(time.GetUtcNow(), retiredSecond.ActiveUntil);
        Assert.Same(live, rotation.Current); // not expired, so reading Current doesn't rotate again
    }

    [Fact]
    public void Switch_to_the_live_persona_changes_nothing()
    {
        var rotation = new PersonaRotation(new PersonaGenerator(), Clock(), new Random(1));
        var live = rotation.Current;
        var count = 0;
        rotation.Rotated += _ => count++;
        rotation.Retired += _ => count++;
        Assert.Same(live, rotation.SwitchTo(live with { ActiveUntil = DateTimeOffset.UnixEpoch }));
        Assert.Same(live, rotation.Current);
        Assert.Equal(0, count);
    }

    [Fact]
    public void Last_active_and_choices_follow_when_each_persona_was_live()
    {
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Persona Make(string id, int createdDay, int untilDay) =>
            new(id, "a", "AGE_25_34", "ENGINEER", "US_WEST", [Category.Technology], t0.AddDays(createdDay), t0.AddDays(untilDay));

        var oldest = Make("old", 0, 70);   // switched back to on day 20, live until day 70
        var middle = Make("mid", 5, 20);   // replaced on day 20
        var newest = Make("new", 10, 15);  // replaced on day 15
        Assert.Equal("old", PersonaRotation.LastActive([newest, middle, oldest])!.Id);
        Assert.Null(PersonaRotation.LastActive([]));

        var choices = PersonaRotation.Choices(oldest, [newest, middle, oldest, middle]);
        Assert.Equal(["old", "mid", "new"], choices.Select(p => p.Id));
    }

    [Fact]
    public void Switching_is_safe_from_two_threads()
    {
        var rotation = new PersonaRotation(new PersonaGenerator(), Clock(), new Random(1));
        var first = rotation.Current;
        var second = rotation.RotateNow();
        Parallel.For(0, 2000, i =>
        {
            var live = (i % 3) switch
            {
                0 => rotation.SwitchTo(first),
                1 => rotation.SwitchTo(second),
                _ => rotation.Current,
            };
            Assert.Contains(live.Id, new[] { first.Id, second.Id });
        });
    }
}

public class TargetingRobustnessTests
{
    [Fact]
    public void Weighted_pick_is_uniform_with_zero_weights_and_rejects_empty()
    {
        var random = new Random(1);
        var picks = Enumerable.Range(0, 3000).Select(_ => Weighted.Pick(random, [1, 2, 3], _ => 0.0)).ToList();
        for (var v = 1; v <= 3; v++)
        {
            Assert.InRange(picks.Count(p => p == v), 800, 1200);
        }
        Assert.Throws<ArgumentException>(() => Weighted.Pick(random, Array.Empty<int>(), _ => 1.0));
    }

    [Fact]
    public void Stable_hash_has_known_fnv1a_values()
    {
        Assert.Equal(0x640c292c, StableHash.Of("a")); // FNV-1a("a") = 0xe40c292c, top bit cleared
        Assert.Equal(unchecked((int)(2166136261u & 0x7fffffff)), StableHash.Of(string.Empty));
    }

    [Fact]
    public void Persona_templates_encode_no_sensitive_attribute()
    {
        string[] deny = ["pastor", "spiritual", "military", "veteran", "dating", "dater", "bride", "wellness", "activist", "parent", "church", "nurse"];
        foreach (var line in EmbeddedData.ReadLines("persona_templates.txt"))
        {
            Assert.DoesNotContain(deny, d => line.Split('|')[0].Contains(d, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void A_throwing_rotation_handler_does_not_break_callers()
    {
        var rotation = new PersonaRotation(new PersonaGenerator(), new Microsoft.Extensions.Time.Testing.FakeTimeProvider(), new Random(1));
        rotation.Rotated += _ => throw new InvalidOperationException("boom");
        var next = rotation.RotateNow();
        Assert.Same(next, rotation.Current);
    }

    [Fact]
    public void Rotation_is_safe_from_two_threads()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var rotation = new PersonaRotation(new PersonaGenerator(), time, new Random(1));
        Parallel.For(0, 2000, i =>
        {
            if (i % 50 == 0)
            {
                rotation.RotateNow();
            }
            else
            {
                Assert.NotNull(rotation.Current);
            }
        });
    }

    [Fact]
    public void Empty_banks_give_empty_sessions_without_looping()
    {
        var bank = new HarvestThis.Core.Sources.QueryBank(new HarvestThis.Core.Safety.SafetyFilter([]), new Dictionary<Category, IReadOnlyList<string>>());
        var source = new HarvestThis.Core.Sources.SearchQueryNoiseSource(new Random(1), new TargetingEngine(null, new Microsoft.Extensions.Time.Testing.FakeTimeProvider()), bank);
        Assert.Empty(source.GenerateSession(new Random(1)).Actions);
    }

    [Fact]
    public void Lone_surrogates_and_bidi_controls_do_not_break_the_filter()
    {
        var filter = new HarvestThis.Core.Safety.SafetyFilter();
        Assert.True(filter.IsAllowedText("hiking \ud800 boots"));
        Assert.False(filter.IsAllowedText("bo‮mb"));
    }
}
