using System.Text.RegularExpressions;
using HarvestThis.Core.Look;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Tests.Look;

public partial class PersonaLookTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static IEnumerable<Persona> Generated(int count)
    {
        var generator = new PersonaGenerator();
        var random = new Random(7);
        Persona? previous = null;
        for (var i = 0; i < count; i++)
        {
            previous = generator.Generate(T0, random, previous);
            yield return previous;
        }
    }

    private static Persona Make(string id, string profession, string age, params Category[] interests) =>
        new(id, "a", age, profession, "US_WEST", interests, T0, T0.AddDays(40));

    [GeneratedRegex("^[A-Z]+_[A-Z]+-[0-9A-F]{2}$")]
    private static partial Regex HandleShape();

    [Fact]
    public void Handles_are_stable_and_shaped_like_callsigns()
    {
        var persona = Generated(1).Single();
        var handle = PersonaHandle.For(persona);
        Assert.Matches(HandleShape(), handle);
        Assert.Equal(handle, PersonaHandle.For(persona with { ActiveUntil = T0.AddDays(80) })); // a renewed persona keeps it
        Assert.Equal(handle, PersonaHandle.For(persona.Id));
    }

    [Fact]
    public void Handles_vary_between_personas()
    {
        var handles = Generated(200).Select(PersonaHandle.For).ToList();
        Assert.True(handles.Distinct().Count() >= 195, "collisions should be rare");
    }

    [Fact]
    public void Handle_words_are_unique_capitals_and_pass_the_safety_filter()
    {
        var filter = new SafetyFilter();
        foreach (var words in new[] { PersonaHandle.PrefixWords, PersonaHandle.SuffixWords })
        {
            Assert.True(words.Count >= 30);
            Assert.Equal(words.Count, words.Distinct().Count());
            Assert.All(words, w =>
            {
                Assert.Matches("^[A-Z]{2,8}$", w);
                Assert.True(filter.IsAllowedText(w.ToLowerInvariant()), w);
            });
        }
    }

    [Fact]
    public void Sprites_are_deterministic_and_sized()
    {
        var persona = Generated(1).Single();
        var a = PersonaSprite.For(persona);
        var b = PersonaSprite.For(persona with { ActiveUntil = T0.AddDays(80) });
        Assert.Equal((PersonaSprite.Width, PersonaSprite.Height), (a.Width, a.Height));
        Assert.Equal(a.Width * a.Height, a.Argb.Count);
        Assert.Equal(a.Argb, b.Argb);
    }

    [Fact]
    public void Sprites_vary_between_personas()
    {
        var sprites = Generated(60).Select(p => string.Join(',', PersonaSprite.For(p).Argb)).ToList();
        Assert.True(sprites.Distinct().Count() >= 55);
    }

    [Fact]
    public void Sprites_use_only_neon_and_neutral_colours_never_skin_tones()
    {
        var allowed = new HashSet<uint> { 0, PersonaSprite.OutlineColor, PersonaSprite.MetalColor, PersonaSprite.ShineColor, PersonaSprite.DarkColor };
        foreach (var neon in PersonaSprite.Neons)
        {
            allowed.Add(neon);
            allowed.Add(PersonaSprite.Darken(neon, PersonaSprite.SuitDarken));
            allowed.Add(PersonaSprite.Darken(neon, PersonaSprite.ShadeDarken));
        }

        foreach (var persona in Generated(100))
        {
            var sprite = PersonaSprite.For(persona);
            Assert.All(sprite.Argb, c =>
            {
                Assert.Contains(c, allowed);
                Assert.False(SkinLike(c), $"skin-like colour {c:X8}");
            });
        }
    }

    [Fact]
    public void The_figure_is_fully_covered_head_to_boots()
    {
        var sprite = PersonaSprite.For(Generated(1).Single());
        int Opaque(int y) => Enumerable.Range(0, sprite.Width).Count(x => sprite[x, y] != 0);
        Assert.All(Enumerable.Range(2, PersonaSprite.Height - 2), y => Assert.True(Opaque(y) > 0, $"row {y} is empty"));
        Assert.True(Opaque(PersonaSprite.Height - 1) >= 8, "boots on the ground");
    }

    [Fact]
    public void Profession_and_interests_change_the_picture()
    {
        var engineer = PersonaSprite.For(Make("same", "ENGINEER", "AGE_25_34", Category.Cooking));
        var trades = PersonaSprite.For(Make("same", "TRADES", "AGE_25_34", Category.Cooking));
        var musician = PersonaSprite.For(Make("same", "ENGINEER", "AGE_25_34", Category.Music));
        Assert.NotEqual(engineer.Argb, trades.Argb);
        Assert.NotEqual(engineer.Argb, musician.Argb);
    }

    [Theory]
    [InlineData("AGE_18_24")]
    [InlineData("AGE_25_34")]
    [InlineData("AGE_45_54")]
    [InlineData("AGE_55_64")]
    [InlineData("AGE_65_PLUS")]
    [InlineData("SOMETHING_NEW")]
    public void Every_age_range_draws_a_whole_figure(string age)
    {
        for (var i = 0; i < 40; i++)
        {
            var sprite = PersonaSprite.For(Make("id" + i, "ENGINEER", age, Category.Cooking));
            Assert.True(Enumerable.Range(0, sprite.Width).Count(x => sprite[x, PersonaSprite.Height - 1] != 0) >= 8);
        }
    }

    [Theory]
    [InlineData("ENGINEER")]
    [InlineData("CREATIVE")]
    [InlineData("TRADES")]
    [InlineData("TEACHER")]
    [InlineData("STUDENT")]
    [InlineData("FINANCE_PROF")]
    [InlineData("LEGAL")]
    [InlineData("HEALTHCARE")]
    [InlineData("RETAIL")]
    [InlineData("RETIRED")]
    [InlineData("HOMEMAKER")]
    public void Every_profession_has_a_visible_prop(string profession)
    {
        // Same id, so the body is identical; only the prop may differ from the default light.
        var plain = PersonaSprite.For(Make("same", "OTHER", "AGE_25_34", Category.Cooking));
        var sprite = PersonaSprite.For(Make("same", profession, "AGE_25_34", Category.Cooking));
        var changed = Enumerable.Range(0, sprite.Argb.Count).Count(i => sprite.Argb[i] != plain.Argb[i]);
        Assert.InRange(changed, 2, 40);
    }

    [Fact]
    public void A_known_persona_keeps_its_exact_pixels()
    {
        // Pinned so a change to the seed, hash or shuffle (which would repaint every saved persona) is deliberate.
        var sprite = PersonaSprite.For(Make("0123456789abcdef0123456789abcdef", "ENGINEER", "AGE_25_34", Category.Music, Category.Pets));
        Assert.Equal(PinnedSpriteHash, StableHash.Of(string.Join(',', sprite.Argb)));
        Assert.Equal(PinnedHandle, PersonaHandle.For("0123456789abcdef0123456789abcdef"));
    }

    private const int PinnedSpriteHash = 133437464;
    private const string PinnedHandle = "ULTRA_KESTREL-B5";

    // Hue 5–50°, mid saturation, not dark: the band human skin tones fall in.
    private static bool SkinLike(uint argb)
    {
        if (argb == 0)
        {
            return false;
        }

        double r = ((argb >> 16) & 0xFF) / 255.0, g = ((argb >> 8) & 0xFF) / 255.0, b = (argb & 0xFF) / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        if (max < 0.2 || delta == 0)
        {
            return false;
        }

        var saturation = delta / max;
        var hue = max == r ? 60 * (((g - b) / delta) % 6) : max == g ? 60 * (((b - r) / delta) + 2) : 60 * (((r - g) / delta) + 4);
        hue = (hue + 360) % 360;
        return hue is >= 5 and <= 50 && saturation is >= 0.15 and <= 0.75;
    }
}
