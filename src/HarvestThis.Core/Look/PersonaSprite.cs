using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Look;

/// <summary>A small pixel image: row-major ARGB, 0 is transparent.</summary>
public sealed record SpriteImage(int Width, int Height, IReadOnlyList<uint> Argb)
{
    public uint this[int x, int y] => Argb[(y * Width) + x];
}

/// <summary>
/// Draws a persona as a 16×24 pixel figure for the tray UI, the same every time for the same persona.
/// The figure is always fully suited: helmet and visor, gloves, boots, all in neon and neutral colours,
/// so it never shows skin, a face, or anything that reads as race or gender (guardrail 5). What
/// varies: helmet, visor and suit cut (seeded by the id, nudged by age range), colours (by the id),
/// a prop for the profession, and accessories for the first two interests. Pure.
/// </summary>
public static class PersonaSprite
{
    public const int Width = 16;
    public const int Height = 24;

    // Palette slots.
    private const byte Clear = 0;
    private const byte Outline = 1;
    private const byte Suit = 2;
    private const byte SuitShade = 3;
    private const byte Trim = 4;
    private const byte Visor = 5;
    private const byte Metal = 6;
    private const byte Shine = 7;
    private const byte Dark = 8;
    private const byte Prop = 9;

    /// <summary>Full-strength neon colours: suits use them darkened, trim, visor and props at full.</summary>
    internal static readonly uint[] Neons =
    [
        0xFF00F0FF, // cyan
        0xFFFF2A6D, // hot magenta
        0xFFF9F002, // electric yellow
        0xFF9D4EDD, // violet
        0xFF39FF14, // acid green
        0xFFFF6B1A, // sodium orange
        0xFF2D7FF9, // electric blue
        0xFFFF00A0, // pink
    ];

    internal const uint OutlineColor = 0xFF0B0B14;
    internal const uint MetalColor = 0xFF5A5F73;
    internal const uint ShineColor = 0xFFE8F6FF;
    internal const uint DarkColor = 0xFF1C1C2B;
    internal const double SuitDarken = 0.45;
    internal const double ShadeDarken = 0.28;

    // Left halves (8 columns), mirrored to 16. Characters: '.' clear, 'o' outline, 'p' suit,
    // 's' suit shade, 'a' trim, 'v' visor, 'm' metal, 'h' shine, 'd' dark.
    private const int HoodIndex = 2;

    private static readonly string[][] Helmets =
    [
        [ // round
            "........",
            ".....ooo",
            "....oppp",
            "...opphp",
            "...opppp",
            "...opppp",
            "...ossss",
            "....osss",
            ".....ooo",
            "......om",
        ],
        [ // crest
            ".......a",
            ".....oaa",
            "....oppa",
            "...opphp",
            "...opppp",
            "...opppp",
            "...ossss",
            "....osss",
            ".....ooo",
            "......om",
        ],
        [ // hood
            "........",
            "....oooo",
            "...odddd",
            "..oddppp",
            "..odpppp",
            "..odpppp",
            "..odssss",
            "..oddsss",
            "...odooo",
            "....odom",
        ],
        [ // angular
            "........",
            "....oooo",
            "...ommpp",
            "...omphp",
            "...opppp",
            "...opppp",
            "...omsss",
            "...oosss",
            ".....ooo",
            "......om",
        ],
    ];

    // Visor rows 4 and 5 (and 6 for the grille), written from column 3 to 7 of the left half.
    private static readonly string[][] Visors =
    [
        ["ovvvv", "ovvvv"],              // band
        ["opvvp", "opvvp"],              // twin lenses
        ["opppp", "ovvvv"],              // slit
        ["ovvvv", "ovvvv", "osmsm"],     // band with a mouth grille
    ];

    private static readonly string[][] Suits =
    [
        [ // jacket
            "....oooo",
            "..oooppp",
            ".oppppps",
            ".opposps",
            ".opposps",
            ".opposps",
            ".omoaaaa",
            "....oddd",
            "....oddo",
            "....oddo",
            "....oddo",
            "....odso",
            "...ommmo",
            "...ooooo",
        ],
        [ // shoulder armour
            "....oooo",
            "..oaaapp",
            ".oaaapps",
            ".opposps",
            ".opposps",
            ".opposps",
            ".omoaaaa",
            "....oddd",
            "....oddo",
            "....oddo",
            "....oddo",
            "....odso",
            "...ommmo",
            "...ooooo",
        ],
        [ // long coat
            "....oaao",
            "..oooppp",
            ".oppppps",
            ".opposps",
            ".opposps",
            ".oppospp",
            ".omoppap",
            "...opppp",
            "...opppo",
            "...ooooo",
            "....oddo",
            "....odso",
            "...ommmo",
            "...ooooo",
        ],
        [ // high collar
            "...oaaaa",
            "..ooaapp",
            ".oppppps",
            ".opposps",
            ".opposps",
            ".opposps",
            ".omoaaaa",
            "....oddd",
            "....oddo",
            "....oddo",
            "....oddo",
            "....odso",
            "...ommmo",
            "...ooooo",
        ],
    ];

    /// <summary>The persona's sprite. Same persona id and traits, same pixels.</summary>
    public static SpriteImage For(Persona persona)
    {
        ArgumentNullException.ThrowIfNull(persona);
        var random = new Random(StableHash.Of("sprite|" + persona.Id));
        var grid = new byte[Width * Height];

        var helmetIndex = PickHelmet(persona.AgeRange, random);
        var helmet = Helmets[helmetIndex];
        var suit = Suits[PickSuit(persona.AgeRange, random)];
        var visor = Visors[random.Next(Visors.Length)];
        StampMirrored(grid, helmet, 0);
        if (helmetIndex != HoodIndex)
        {
            StampMirrored(grid, visor, 4, column: 3); // the hood has its own face line
        }
        else
        {
            StampMirrored(grid, ["pvvv", "pvvv"], 4, column: 4);
        }

        StampMirrored(grid, suit, 10);

        var neons = Shuffled(random);
        var palette = new uint[10];
        palette[Outline] = OutlineColor;
        palette[Suit] = Darken(neons[0], SuitDarken);
        palette[SuitShade] = Darken(neons[0], ShadeDarken);
        palette[Trim] = neons[1];
        palette[Visor] = neons[2];
        palette[Metal] = MetalColor;
        palette[Shine] = ShineColor;
        palette[Dark] = DarkColor;
        palette[Prop] = neons[3];

        DrawProp(grid, persona.Profession);
        foreach (var interest in persona.Interests.Take(2))
        {
            DrawAccessory(grid, interest);
        }

        var argb = new uint[grid.Length];
        for (var i = 0; i < grid.Length; i++)
        {
            argb[i] = grid[i] == Clear ? 0 : palette[grid[i]];
        }

        return new SpriteImage(Width, Height, argb);
    }

    // Younger personas lean to crests, older ones to hoods and angular helmets: a nudge, not a rule.
    private static int PickHelmet(string ageRange, Random random) => ageRange switch
    {
        "AGE_18_24" => random.Next(3) == 0 ? random.Next(Helmets.Length) : 1,
        "AGE_55_64" or "AGE_65_PLUS" => random.Next(3) == 0 ? random.Next(Helmets.Length) : HoodIndex + random.Next(2),
        _ => random.Next(Helmets.Length),
    };

    // Older personas lean to the long coat.
    private static int PickSuit(string ageRange, Random random) => ageRange switch
    {
        "AGE_45_54" or "AGE_55_64" or "AGE_65_PLUS" => random.Next(2) == 0 ? 2 : random.Next(Suits.Length),
        _ => random.Next(Suits.Length),
    };

    private static void DrawProp(byte[] grid, string profession)
    {
        switch (profession)
        {
            case "ENGINEER": // holo tablet in hand
                Fill(grid, 13, 14, 3, 3, Prop);
                Set(grid, 14, 15, Shine);
                break;
            case "CREATIVE": // stylus
                Fill(grid, 14, 11, 1, 6, Metal);
                Set(grid, 14, 10, Prop);
                break;
            case "TRADES": // wrench
                Fill(grid, 14, 13, 1, 4, Metal);
                Set(grid, 13, 12, Metal);
                Set(grid, 15, 12, Metal);
                break;
            case "TEACHER" or "STUDENT": // data slate under the arm
                Fill(grid, 0, 13, 2, 4, Prop);
                Set(grid, 0, 14, Shine);
                break;
            case "FINANCE_PROF" or "LEGAL": // case
                Fill(grid, 13, 17, 3, 2, Metal);
                Set(grid, 14, 16, Outline);
                break;
            case "HEALTHCARE": // scanner with a lit tip
                Fill(grid, 14, 14, 1, 3, Metal);
                Set(grid, 14, 13, Prop);
                break;
            case "RETAIL": // barcode gun
                Fill(grid, 13, 14, 3, 1, Metal);
                Set(grid, 13, 15, Metal);
                Set(grid, 15, 14, Prop);
                break;
            case "RETIRED": // cane
                Fill(grid, 14, 16, 1, 8, Metal);
                Set(grid, 13, 16, Metal);
                break;
            case "HOMEMAKER": // steaming mug
                Fill(grid, 13, 16, 2, 2, Prop);
                Set(grid, 13, 15, Shine);
                break;
            default: // a floating light
                Set(grid, 14, 15, Prop);
                Set(grid, 14, 14, Shine);
                break;
        }
    }

    private static void DrawAccessory(byte[] grid, Category interest)
    {
        switch (interest)
        {
            case Category.Music or Category.Gaming or Category.Entertainment: // headphones
                Fill(grid, 2, 4, 1, 2, Trim);
                Fill(grid, 13, 4, 1, 2, Trim);
                break;
            case Category.Technology or Category.Science or Category.Academic: // antenna
                Fill(grid, 4, 0, 1, 3, Metal);
                Set(grid, 4, 0, Visor);
                break;
            case Category.Pets: // a little companion bot
                Fill(grid, 0, 19, 2, 2, Metal);
                Set(grid, 1, 19, Visor);
                break;
            case Category.OutdoorRecreation or Category.Travel or Category.Environment or Category.Agriculture: // scarf
                Fill(grid, 5, 10, 6, 1, Prop);
                Fill(grid, 4, 11, 1, 2, Prop);
                break;
            case Category.Fitness or Category.Sports: // arm bands
                Set(grid, 2, 14, Trim);
                Set(grid, 13, 14, Trim);
                break;
            default: // chest emblem
                Set(grid, 6, 13, Prop);
                break;
        }
    }

    private static void StampMirrored(byte[] grid, string[] rows, int top, int column = 0)
    {
        for (var r = 0; r < rows.Length; r++)
        {
            for (var c = 0; c < rows[r].Length; c++)
            {
                var x = column + c;
                var value = Code(rows[r][c]);
                if (value == Clear)
                {
                    continue;
                }

                Set(grid, x, top + r, value);
                Set(grid, Width - 1 - x, top + r, value);
            }
        }
    }

    private static byte Code(char c) => c switch
    {
        'o' => Outline,
        'p' => Suit,
        's' => SuitShade,
        'a' => Trim,
        'v' => Visor,
        'm' => Metal,
        'h' => Shine,
        'd' => Dark,
        _ => Clear,
    };

    private static void Fill(byte[] grid, int x, int y, int w, int h, byte value)
    {
        for (var dy = 0; dy < h; dy++)
        {
            for (var dx = 0; dx < w; dx++)
            {
                Set(grid, x + dx, y + dy, value);
            }
        }
    }

    private static void Set(byte[] grid, int x, int y, byte value)
    {
        if (x is >= 0 and < Width && y is >= 0 and < Height)
        {
            grid[(y * Width) + x] = value;
        }
    }

    private static uint[] Shuffled(Random random)
    {
        // Fisher-Yates over Random.Next, which is stable for a seed across .NET versions
        // (Random.Shuffle makes no such promise), so a persona keeps its colours after an upgrade.
        var copy = Neons.ToArray();
        for (var i = copy.Length - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (copy[i], copy[j]) = (copy[j], copy[i]);
        }

        return copy;
    }

    internal static uint Darken(uint argb, double factor)
    {
        var r = (byte)(((argb >> 16) & 0xFF) * factor);
        var g = (byte)(((argb >> 8) & 0xFF) * factor);
        var b = (byte)((argb & 0xFF) * factor);
        return 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b;
    }
}
