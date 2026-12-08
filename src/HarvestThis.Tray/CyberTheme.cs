using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using HarvestThis.Core.Look;

namespace HarvestThis.Tray;

/// <summary>
/// The app's look: rain-slick night city. Near-black panels, neon cyan text, hot magenta accents,
/// sodium-yellow warnings, a terminal font, and glowing borders. All drawn with WinForms and GDI+;
/// no extra packages. <see cref="Apply"/> restyles a finished form's control tree.
/// </summary>
internal static partial class CyberTheme
{
    public static readonly Color Void = Color.FromArgb(0x07, 0x07, 0x0F);
    public static readonly Color Panel = Color.FromArgb(0x10, 0x10, 0x1C);
    public static readonly Color PanelHot = Color.FromArgb(0x24, 0x0B, 0x2E);
    public static readonly Color Text = Color.FromArgb(0x00, 0xF0, 0xFF);
    public static readonly Color Dim = Color.FromArgb(0x6B, 0x7A, 0x99);
    public static readonly Color Magenta = Color.FromArgb(0xFF, 0x2A, 0x6D);
    public static readonly Color Amber = Color.FromArgb(0xF9, 0xF0, 0x02);
    public static readonly Color Violet = Color.FromArgb(0x9D, 0x4E, 0xDD);

    // Declared before FontFamilyName: static initializers run in source order.
    private static readonly string[] PreferredFonts = ["Cascadia Mono", "Consolas", "Lucida Console"];
    private static readonly string FontFamilyName = PickFontFamily();
    public static readonly Font Mono = new(FontFamilyName, 9.75f);
    public static readonly Font MonoBold = new(FontFamilyName, 9.75f, FontStyle.Bold);
    public static readonly Font Display = new(FontFamilyName, 15f, FontStyle.Bold);

    private static string PickFontFamily()
    {
        using var installed = new InstalledFontCollection();
        var names = installed.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return PreferredFonts.FirstOrDefault(names.Contains) ?? FontFamily.GenericMonospace.Name;
    }

    /// <summary>Window title in the house style, e.g. "HARVEST//THIS :: SIGNAL LOG".</summary>
    public static string Title(string section) => $"HARVEST//THIS :: {section.ToUpperInvariant()}";

    /// <summary>Restyles a form and everything in it. Call at the end of the constructor.</summary>
    public static void Apply(Form form)
    {
        form.BackColor = Void;
        form.ForeColor = Text;
        form.Font = Mono;
        form.Icon = AppIcon(paused: false);
        form.HandleCreated += (_, _) => DarkTitleBar(form.Handle);
        foreach (Control child in form.Controls)
        {
            Style(child);
        }

        form.PerformLayout(); // fonts changed after the form was laid out: auto-sized labels need room again
    }

    /// <summary>Width of <paramref name="chars"/> characters of the terminal font, in device pixels.</summary>
    public static int CharsWide(int chars) => TextRenderer.MeasureText(new string('0', chars), Mono).Width;

    private static void Style(Control control)
    {
        var dim = control.ForeColor == Dim;
        switch (control)
        {
            case Button button:
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = Magenta;
                button.FlatAppearance.MouseOverBackColor = PanelHot;
                button.FlatAppearance.MouseDownBackColor = Magenta;
                button.BackColor = Panel;
                button.ForeColor = Magenta;
                button.Font = MonoBold;
                button.Text = button.Text.ToUpperInvariant();
                break;
            case CheckBox check:
                check.FlatStyle = FlatStyle.Flat;
                check.ForeColor = Text;
                break;
            case GroupBox group:
                group.ForeColor = Magenta;
                group.Font = MonoBold;
                group.Text = $"[ {group.Text.ToUpperInvariant()} ]";
                break;
            case ListView list:
                StyleList(list);
                break;
            case TextBox or ListBox or ComboBox or NumericUpDown:
                control.BackColor = Panel;
                control.ForeColor = Text;
                if (control is TextBox text)
                {
                    text.BorderStyle = BorderStyle.FixedSingle;
                }
                else if (control is ListBox box)
                {
                    box.BorderStyle = BorderStyle.FixedSingle;
                    if (box.MultiColumn && box.Items.Count > 0)
                    {
                        // ColumnWidth is in pixels and doesn't follow the font or DPI: fit the longest item plus its check box.
                        var widest = box.Items.Cast<object>().Max(i => TextRenderer.MeasureText(i.ToString() ?? string.Empty, Mono).Width);
                        box.ColumnWidth = widest + CharsWide(4);
                        box.Width = Math.Max(box.Width, (2 * box.ColumnWidth) + CharsWide(1)); // two columns in view
                    }
                }
                else if (control is ComboBox combo)
                {
                    combo.FlatStyle = FlatStyle.Flat;
                }

                break;
            default:
                control.BackColor = Void;
                control.ForeColor = Text;
                break;
        }

        // Labels and the rest that were dimmed on purpose stay dimmed.
        if (dim && control is not Button)
        {
            control.ForeColor = Dim;
        }

        foreach (Control child in control.Controls)
        {
            Style(child);
        }
    }

    private static void StyleList(ListView list)
    {
        list.BackColor = Panel;
        list.ForeColor = Text;
        list.BorderStyle = BorderStyle.FixedSingle;
        list.OwnerDraw = true;
        list.DrawColumnHeader += (_, e) =>
        {
            using var back = new SolidBrush(Void);
            e.Graphics.FillRectangle(back, e.Bounds);
            using var line = new Pen(Magenta);
            e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            TextRenderer.DrawText(e.Graphics, (e.Header?.Text ?? string.Empty).ToUpperInvariant(), MonoBold, e.Bounds, Magenta,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
        list.DrawItem += (_, e) => e.DrawDefault = true;
        list.DrawSubItem += (_, e) => e.DrawDefault = true;
    }

    /// <summary>Dark title bar and a magenta caption border (Windows 10 20H1+ / 11; ignored elsewhere).</summary>
    private static void DarkTitleBar(nint hwnd)
    {
        const int UseImmersiveDarkMode = 20;
        const int BorderColor = 34;
        const int CaptionColor = 35;
        const int TextColor = 36;
        static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);
        var on = 1;
        _ = DwmSetWindowAttribute(hwnd, UseImmersiveDarkMode, ref on, sizeof(int));
        var border = ColorRef(Magenta);
        _ = DwmSetWindowAttribute(hwnd, BorderColor, ref border, sizeof(int));
        var caption = ColorRef(Void);
        _ = DwmSetWindowAttribute(hwnd, CaptionColor, ref caption, sizeof(int));
        var text = ColorRef(Text);
        _ = DwmSetWindowAttribute(hwnd, TextColor, ref text, sizeof(int));
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    [LibraryImport("user32.dll")]
    private static partial int DestroyIcon(nint icon);

    private static Icon? _running;
    private static Icon? _paused;

    /// <summary>The tray and window icon: a glitched neon "H" in a dark tile. Built once, kept for the app's lifetime.</summary>
    public static Icon AppIcon(bool paused)
    {
        if (paused)
        {
            return _paused ??= DrawIcon(Dim, Color.FromArgb(0x3A, 0x3F, 0x55));
        }

        return _running ??= DrawIcon(Text, Magenta);
    }

    private static Icon DrawIcon(Color main, Color split)
    {
        using var bitmap = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.None;
            g.Clear(Color.Transparent);
            using var tile = new SolidBrush(Void);
            g.FillRectangle(tile, 1, 1, 30, 30);
            using var frame = new Pen(split, 2);
            g.DrawRectangle(frame, 2, 2, 27, 27);

            // The letter as pixel bars, drawn twice: an offset chromatic ghost, then the main stroke.
            void H(Color color, int dx)
            {
                using var brush = new SolidBrush(color);
                g.FillRectangle(brush, 8 + dx, 7, 4, 18);
                g.FillRectangle(brush, 20 + dx, 7, 4, 18);
                g.FillRectangle(brush, 8 + dx, 14, 16, 4);
            }

            H(split, -2);
            H(main, 1);

            // A glitch tear across the middle.
            using var tear = new SolidBrush(Void);
            g.FillRectangle(tear, 4, 20, 24, 1);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            _ = DestroyIcon(handle);
        }
    }

    /// <summary>The sprite as a bitmap, scaled up with hard pixel edges.</summary>
    public static Bitmap SpriteBitmap(SpriteImage sprite, int scale)
    {
        var bitmap = new Bitmap(sprite.Width * scale, sprite.Height * scale, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        for (var y = 0; y < sprite.Height; y++)
        {
            for (var x = 0; x < sprite.Width; x++)
            {
                var argb = sprite[x, y];
                if (argb == 0)
                {
                    continue;
                }

                using var brush = new SolidBrush(Color.FromArgb(unchecked((int)argb)));
                g.FillRectangle(brush, x * scale, y * scale, scale, scale);
            }
        }

        return bitmap;
    }

    /// <summary>A small menu thumbnail: the sprite at 1× centred in a square.</summary>
    public static Bitmap SpriteThumbnail(SpriteImage sprite)
    {
        var size = Math.Max(sprite.Width, sprite.Height);
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        using var sprite1 = SpriteBitmap(sprite, 1);
        g.DrawImageUnscaled(sprite1, (size - sprite.Width) / 2, (size - sprite.Height) / 2);
        return bitmap;
    }

    /// <summary>The tray menu's renderer: dark panels, magenta hover frame, neon separators and border.</summary>
    public static ToolStripRenderer MenuRenderer() => new NeonRenderer();

    private sealed class NeonRenderer() : ToolStripProfessionalRenderer(new NeonColors())
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? Dim : e.Item.Selected ? Amber : Text;
            e.TextFont = e.Item.Font.Bold ? MonoBold : Mono;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Magenta;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            using var brush = new SolidBrush(Magenta);
            e.Graphics.FillRectangle(brush, r.Left + (r.Width / 2) - 3, r.Top + (r.Height / 2) - 3, 6, 6);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            var y = e.Item.Height / 2;
            using var brush = new LinearGradientBrush(new Point(0, y), new Point(Math.Max(1, e.Item.Width), y), Magenta, Text);
            using var pen = new Pen(brush);
            e.Graphics.DrawLine(pen, 4, y, e.Item.Width - 4, y);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var outer = new Pen(Magenta);
            e.Graphics.DrawRectangle(outer, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
            using var inner = new Pen(Color.FromArgb(90, Text));
            e.Graphics.DrawRectangle(inner, 1, 1, e.AffectedBounds.Width - 3, e.AffectedBounds.Height - 3);
        }
    }

    private sealed class NeonColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Void;
        public override Color ImageMarginGradientBegin => Void;
        public override Color ImageMarginGradientMiddle => Void;
        public override Color ImageMarginGradientEnd => Void;
        public override Color MenuItemSelected => PanelHot;
        public override Color MenuItemSelectedGradientBegin => PanelHot;
        public override Color MenuItemSelectedGradientEnd => PanelHot;
        public override Color MenuItemBorder => Magenta;
        public override Color MenuItemPressedGradientBegin => PanelHot;
        public override Color MenuItemPressedGradientEnd => PanelHot;
        public override Color MenuBorder => Magenta;
        public override Color CheckBackground => Void;
        public override Color CheckSelectedBackground => PanelHot;
        public override Color CheckPressedBackground => PanelHot;
        public override Color SeparatorDark => Magenta;
        public override Color SeparatorLight => Void;
    }
}
