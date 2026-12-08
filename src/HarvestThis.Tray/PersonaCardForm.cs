using System.Drawing.Drawing2D;
using HarvestThis.Core.Activity;
using HarvestThis.Core.Look;
using HarvestThis.Core.Targeting;

namespace HarvestThis.Tray;

/// <summary>
/// The persona card: a borderless neon panel above the tray with the persona's sprite, handle and
/// traits typed out like a terminal readout, with scanlines and glitch bursts. Shown when a persona
/// takes over, or from the menu. It never takes focus (so there's no keyboard close); a click closes
/// it, and it closes itself after a while unless the pointer is on it. Purely cosmetic: it reads the persona, nothing else.
/// </summary>
internal sealed class PersonaCardForm : Form
{
    private const int CardWidth = 440;
    private const int CardHeight = 236;
    private const int SpriteScale = 7;
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Intro = TimeSpan.FromMilliseconds(700);

    private readonly string _headline;
    private readonly string _handle;
    private readonly IReadOnlyList<(string Label, string Value)> _rows;
    private readonly Bitmap _sprite;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 40 };
    private readonly Random _random = new();
    private readonly DateTime _shownAt = DateTime.UtcNow;
    private DateTime _glitchUntil;
    private int _typed;
    private bool _wasGlitching = true;

    public PersonaCardForm(Persona persona, bool isNew)
    {
        _headline = isNew ? "// NEW DECOY IDENTITY ONLINE" : "// ACTIVE DECOY IDENTITY";
        _handle = PersonaHandle.For(persona);
        _rows = StatusText.PersonaCard(persona, TimeZoneInfo.Local);
        _sprite = CyberTheme.SpriteBitmap(PersonaSprite.For(persona), SpriteScale);
        _glitchUntil = _shownAt + Intro;

        Text = CyberTheme.Title("identity");
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        BackColor = CyberTheme.Void;
        var scale = DeviceDpi / 96f;
        ClientSize = new Size((int)(CardWidth * scale), (int)(CardHeight * scale));
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);

        Click += (_, _) => Close();
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TOOLWINDOW = 0x00000080; // keep it out of Alt+Tab
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    private int TotalChars => _handle.Length + _rows.Sum(r => r.Value.Length);

    private void Tick()
    {
        var now = DateTime.UtcNow;
        if (now - _shownAt > Lifetime && !Bounds.Contains(Cursor.Position))
        {
            Close();
            return;
        }

        var typing = _typed < TotalChars;
        _typed = Math.Min(TotalChars, _typed + 3);
        if (now > _glitchUntil && _random.Next(60) == 0)
        {
            _glitchUntil = now + TimeSpan.FromMilliseconds(120 + _random.Next(160)); // a burst now and then
        }

        // Repaint only while something moves, plus one frame after a glitch ends to clean it up.
        var glitching = now < _glitchUntil;
        if (typing || glitching || _wasGlitching)
        {
            Invalidate();
        }

        _wasGlitching = glitching;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.ScaleTransform(DeviceDpi / 96f, DeviceDpi / 96f);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        var glitching = DateTime.UtcNow < _glitchUntil;

        // Perspective-free city grid.
        using (var grid = new Pen(Color.FromArgb(28, CyberTheme.Violet)))
        {
            for (var x = 0; x < CardWidth; x += 16)
            {
                g.DrawLine(grid, x, 0, x, CardHeight);
            }

            for (var gy = 0; gy < CardHeight; gy += 16)
            {
                g.DrawLine(grid, 0, gy, CardWidth, gy);
            }
        }

        // Sprite on a lit plinth, with a chromatic ghost while glitching.
        var spriteRect = new Rectangle(20, 36, _sprite.Width, _sprite.Height);
        using (var glow = new SolidBrush(Color.FromArgb(40, CyberTheme.Text)))
        {
            g.FillEllipse(glow, spriteRect.Left - 6, spriteRect.Bottom - 10, spriteRect.Width + 12, 16);
        }

        if (glitching)
        {
            DrawTinted(g, spriteRect with { X = spriteRect.X - 3 }, CyberTheme.Magenta);
            DrawTinted(g, spriteRect with { X = spriteRect.X + 3 }, CyberTheme.Text);
            DrawSliced(g, spriteRect);
        }
        else
        {
            g.DrawImage(_sprite, spriteRect);
        }

        // Readout.
        var left = spriteRect.Right + 24;
        DrawLabel(g, _headline, CyberTheme.MonoBold, new Rectangle(14, 10, CardWidth - 28, 20), CyberTheme.Amber);
        var remaining = _typed;
        var handle = Take(_handle, ref remaining);
        var handleOffset = glitching ? _random.Next(-2, 3) : 0;
        if (glitching)
        {
            DrawLabel(g, handle, CyberTheme.Display, new Rectangle(left - 2 + handleOffset, 40, CardWidth - left, 32), CyberTheme.Text);
        }

        DrawLabel(g, handle, CyberTheme.Display, new Rectangle(left + handleOffset, 40, CardWidth - left, 32), CyberTheme.Magenta);
        var y = 80;
        foreach (var (label, value) in _rows)
        {
            DrawLabel(g, "> " + label, CyberTheme.Mono, new Rectangle(left, y, 84, 18), CyberTheme.Dim);
            var shown = Take(value, ref remaining);
            var cursor = remaining == 0 && shown.Length < value.Length && (Environment.TickCount64 / 300) % 2 == 0 ? "█" : string.Empty;
            DrawLabel(g, shown + cursor, CyberTheme.Mono, new Rectangle(left + 84, y, CardWidth - left - 96, 18), CyberTheme.Text);
            y += 22;
        }

        DrawLabel(g, "synthetic decoy · not a real person · click to dismiss", CyberTheme.Mono,
            new Rectangle(14, CardHeight - 24, CardWidth - 28, 18), CyberTheme.Dim);

        // Scanlines, then the neon frame.
        using (var scan = new Pen(Color.FromArgb(70, 0, 0, 0)))
        {
            for (var sy = 0; sy < CardHeight; sy += 3)
            {
                g.DrawLine(scan, 0, sy, CardWidth, sy);
            }
        }

        using var outer = new Pen(CyberTheme.Magenta, 2);
        g.DrawRectangle(outer, 1, 1, CardWidth - 2, CardHeight - 2);
        using var inner = new Pen(Color.FromArgb(120, CyberTheme.Text));
        g.DrawRectangle(inner, 5, 5, CardWidth - 11, CardHeight - 11);
        using var corner = new SolidBrush(CyberTheme.Amber);
        g.FillRectangle(corner, 0, 0, 14, 4);
        g.FillRectangle(corner, CardWidth - 14, CardHeight - 4, 14, 4);
    }

    /// <summary>
    /// Text at a rectangle in 96-DPI card units. TextRenderer draws through GDI, which ignores the
    /// Graphics scale transform, so the rectangle is scaled here; font sizes are in points and already
    /// follow the DPI.
    /// </summary>
    private void DrawLabel(Graphics g, string text, Font font, Rectangle at, Color color)
    {
        var scale = DeviceDpi / 96f;
        var scaled = new Rectangle((int)(at.X * scale), (int)(at.Y * scale), (int)(at.Width * scale), (int)(at.Height * scale));
        TextRenderer.DrawText(g, text, font, scaled, color,
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    private static string Take(string text, ref int remaining)
    {
        var n = Math.Min(text.Length, remaining);
        remaining -= n;
        return text[..n];
    }

    private void DrawTinted(Graphics g, Rectangle rect, Color tint)
    {
        using var attributes = new System.Drawing.Imaging.ImageAttributes();
        attributes.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(
        [
            [0, 0, 0, 0, 0],
            [0, 0, 0, 0, 0],
            [0, 0, 0, 0, 0],
            [0, 0, 0, 0.55f, 0],
            [tint.R / 255f, tint.G / 255f, tint.B / 255f, 0, 1],
        ]));
        g.DrawImage(_sprite, rect, 0, 0, _sprite.Width, _sprite.Height, GraphicsUnit.Pixel, attributes);
    }

    /// <summary>The sprite cut into horizontal bands, some shoved sideways: a signal tear.</summary>
    private void DrawSliced(Graphics g, Rectangle rect)
    {
        var y = 0;
        while (y < _sprite.Height)
        {
            var band = Math.Min(_sprite.Height - y, SpriteScale * (1 + _random.Next(3)));
            var shift = _random.Next(4) == 0 ? _random.Next(-10, 11) : 0;
            g.DrawImage(_sprite, new Rectangle(rect.X + shift, rect.Y + y, _sprite.Width, band), 0, y, _sprite.Width, band, GraphicsUnit.Pixel);
            y += band;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _sprite.Dispose();
        }

        base.Dispose(disposing);
    }
}
