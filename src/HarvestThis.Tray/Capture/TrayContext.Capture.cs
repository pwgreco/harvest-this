using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using HarvestThis.Core.Look;
using HarvestThis.Core.Targeting;
using HarvestThis.Tray.Capture;

namespace HarvestThis.Tray;

/// <summary>
/// README captures, Debug builds only (excluded from Release in the csproj). Run as
/// <c>HarvestThis.exe --capture &lt;folder&gt; [--capture-wait &lt;seconds&gt;]</c>: the app runs normally,
/// then after the wait it opens its own menu, card and windows, saves screenshots and GIFs of exactly
/// their bounds (nothing else on screen), and exits. It doesn't change the persona. The profile
/// window is captured empty, never with the user's self-report.
/// </summary>
internal sealed partial class TrayContext
{
    private string? _captureDir;

    partial void StartCaptureIfRequested()
    {
        var args = Environment.GetCommandLineArgs();
        var at = Array.IndexOf(args, "--capture");
        if (at < 0 || at + 1 >= args.Length)
        {
            return;
        }

        _captureDir = args[at + 1];
        var waitAt = Array.IndexOf(args, "--capture-wait");
        var seconds = waitAt >= 0 && waitAt + 1 < args.Length && int.TryParse(args[waitAt + 1], out var s) ? s : 5;
        var timer = new System.Windows.Forms.Timer { Interval = Math.Max(1000, seconds * 1000) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            try
            {
                await CaptureAsync(_captureDir).ConfigureAwait(true);
            }
#pragma warning disable CA1031 // Dev tool: write any failure next to the captures, then exit.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                await File.WriteAllTextAsync(Path.Combine(_captureDir, "capture-error.txt"), ex.ToString()).ConfigureAwait(true);
            }

            ExitThread();
        };
        timer.Start();
    }

    private async Task CaptureAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        SaveSpriteGallery(Path.Combine(dir, "sprites.png"));

        // Tray menu, then the persona submenu.
        RefreshStatus();
        var menu = _icon.ContextMenuStrip!;
        var area = Screen.PrimaryScreen!.WorkingArea;
        menu.Show(new Point(area.Left + (area.Width / 3), area.Top + (area.Height / 6)));
        await Task.Delay(500).ConfigureAwait(true);
        var menuShot = Grab(menu.Bounds);
        Save(new Bitmap(menuShot), Path.Combine(dir, "tray-menu.png"));
        FillPersonaMenu();
        _personaItem.ShowDropDown();
        await Task.Delay(500).ConfigureAwait(true);
        // The submenu may open over the menu on a narrow screen: pair the menu as it was with the submenu.
        Save(Side(menuShot, Grab(_personaItem.DropDown.Bounds)), Path.Combine(dir, "persona-menu.png"));
        menu.Close();
        await Task.Delay(300).ConfigureAwait(true);

        // The identity card for the live persona.
        var frames = new List<(Bitmap, int)>();
        await RecordCardAsync(_personas.Current, isNew: true, TimeSpan.FromSeconds(4), frames).ConfigureAwait(true);
        Save(new Bitmap(frames[^1].Item1), Path.Combine(dir, "persona-card.png"));
        WriteGif(Path.Combine(dir, "persona-card.gif"), frames);

        // A switch, shown with saved personas only: a previous one's card, then the live one's.
        var previous = PersonaRotation.Choices(_personas.Current, SafeState(st => st.LoadPersonas()) ?? []).Skip(1).FirstOrDefault()
            ?? new PersonaGenerator().Generate(DateTimeOffset.Now, new Random(42), _personas.Current); // display only; never made live
        frames = [];
        await RecordCardAsync(previous, isNew: false, TimeSpan.FromSeconds(2.5), frames).ConfigureAwait(true);
        await RecordCardAsync(_personas.Current, isNew: true, TimeSpan.FromSeconds(4), frames).ConfigureAwait(true);
        WriteGif(Path.Combine(dir, "persona-switch.gif"), frames);

        // Windows.
        ShowActivity();
        await CaptureFormAsync(_activityForm!, Path.Combine(dir, "activity.png"), close: true).ConfigureAwait(true);
        using (var settings = new SettingsForm(_settings, ModuleNames()))
        {
            await CaptureFormAsync(settings, Path.Combine(dir, "settings.png"), close: true).ConfigureAwait(true);
        }

        using var profile = new ProfileForm(new TargetingInputs(), _ => { }, _ => { }, () => { }, TimeProvider.System, canStore: true);
        await CaptureFormAsync(profile, Path.Combine(dir, "profile-empty.png"), close: true).ConfigureAwait(true);
    }

    private async Task RecordCardAsync(Persona persona, bool isNew, TimeSpan length, List<(Bitmap, int)> frames)
    {
        ShowPersonaCard(isNew, persona);
        var card = _cardForm!;
        await Task.Delay(30).ConfigureAwait(true);
        var clock = Stopwatch.StartNew();
        var last = clock.Elapsed;
        while (clock.Elapsed < length)
        {
            await Task.Delay(50).ConfigureAwait(true);
            card.Update();
            var frame = Grab(card.Bounds);
            var now = clock.Elapsed;
            frames.Add((frame, (int)Math.Round((now - last).TotalMilliseconds / 10)));
            last = now;
        }

        card.Close();
    }

    private static async Task CaptureFormAsync(Form form, string path, bool close)
    {
        form.TopMost = true;
        form.StartPosition = FormStartPosition.CenterScreen;
        if (!form.Visible)
        {
            form.Show();
        }

        form.Activate();
        form.ActiveControl = null; // no focus highlight on the first field in the picture
        await Task.Delay(800).ConfigureAwait(true);
        Save(Grab(VisibleBounds(form)), path);
        if (close)
        {
            form.Close();
        }
    }

    /// <summary>Merges runs of identical frames (a finished card standing still) into one longer frame.</summary>
    private static void WriteGif(string path, List<(Bitmap Frame, int DelayCs)> frames)
    {
        var merged = new List<(Bitmap Frame, int DelayCs)>();
        byte[]? previous = null;
        foreach (var (frame, delay) in frames)
        {
            var bytes = Bytes(frame);
            if (previous is not null && bytes.AsSpan().SequenceEqual(previous) && merged[^1].Frame.Size == frame.Size)
            {
                merged[^1] = (merged[^1].Frame, merged[^1].DelayCs + delay);
                frame.Dispose();
                continue;
            }

            merged.Add((frame, delay));
            previous = bytes;
        }

        // Frames of different sizes (two cards) are drawn onto the first frame's size.
        var size = merged[0].Frame.Size;
        var normalized = merged.Select(m => (m.Frame.Size == size ? m.Frame : Resize(m.Frame, size), m.DelayCs)).ToList();
        normalized[^1] = (normalized[^1].Item1, normalized[^1].DelayCs + 150); // pause before looping
        GifWriter.Write(path, normalized);
        foreach (var (frame, _) in normalized)
        {
            frame.Dispose();
        }
    }

    private static Bitmap Resize(Bitmap frame, Size size)
    {
        var copy = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(copy);
        g.Clear(CyberTheme.Void);
        g.DrawImageUnscaled(frame, 0, 0);
        frame.Dispose();
        return copy;
    }

    private static byte[] Bytes(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[data.Stride * bitmap.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    /// <summary>Two captures side by side on the dark background, top-aligned, with a small gap.</summary>
    private static Bitmap Side(Bitmap left, Bitmap right)
    {
        const int Gap = 12;
        var joined = new Bitmap(left.Width + Gap + right.Width, Math.Max(left.Height, right.Height), PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(joined))
        {
            g.Clear(CyberTheme.Void);
            g.DrawImageUnscaled(left, 0, 0);
            g.DrawImageUnscaled(right, left.Width + Gap, 0);
        }

        left.Dispose();
        right.Dispose();
        return joined;
    }

    private static Bitmap Grab(Rectangle bounds)
    {
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        return bitmap;
    }

    private static void Save(Bitmap bitmap, string path)
    {
        using (bitmap)
        {
            bitmap.Save(path, ImageFormat.Png);
        }
    }

    /// <summary>Sample personas (seeded, not the user's) with their handles, for the README.</summary>
    private static void SaveSpriteGallery(string path)
    {
        const int Scale = 6;
        const int Columns = 4;
        var line = CyberTheme.MonoBold.Height + 4; // font heights follow the DPI
        var cellWidth = Math.Max(200, CyberTheme.CharsWide(20));
        var cellHeight = (PersonaSprite.Height * Scale) + 24 + (2 * line);
        var generator = new PersonaGenerator();
        var random = new Random(2077);
        var personas = new List<Persona>();
        Persona? last = null;
        for (var i = 0; i < 8; i++)
        {
            last = generator.Generate(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero), random, last);
            personas.Add(last);
        }

        using var bitmap = new Bitmap(cellWidth * Columns, cellHeight * 2, PixelFormat.Format24bppRgb); // no alpha: GDI text can't zero it
        using var g = Graphics.FromImage(bitmap);
        g.Clear(CyberTheme.Void);
        for (var i = 0; i < personas.Count; i++)
        {
            var x = i % Columns * cellWidth;
            var y = i / Columns * cellHeight;
            using var sprite = CyberTheme.SpriteBitmap(PersonaSprite.For(personas[i]), Scale);
            g.DrawImageUnscaled(sprite, x + ((cellWidth - sprite.Width) / 2), y + 12);
            TextRenderer.DrawText(g, PersonaHandle.For(personas[i]), CyberTheme.MonoBold,
                new Rectangle(x, y + sprite.Height + 18, cellWidth, line), CyberTheme.Magenta, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, ProfileText.Profession(personas[i].Profession).ToLowerInvariant(), CyberTheme.Mono,
                new Rectangle(x, y + sprite.Height + 18 + line, cellWidth, line), CyberTheme.Dim, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
        }

        bitmap.Save(path, ImageFormat.Png);
    }

    /// <summary>The window as drawn, without the invisible resize borders Windows 10/11 add around it.</summary>
    private static Rectangle VisibleBounds(Form form)
    {
        const int ExtendedFrameBounds = 9;
        return DwmGetWindowAttribute(form.Handle, ExtendedFrameBounds, out var r, Marshal.SizeOf<Rect>()) == 0
            ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom)
            : form.Bounds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out Rect value, int size);
}
