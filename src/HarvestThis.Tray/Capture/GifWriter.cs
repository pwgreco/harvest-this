using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace HarvestThis.Tray.Capture;

/// <summary>
/// Minimal animated GIF writer for the README captures (Debug builds only): looping, one local
/// 256-colour palette per frame (most frequent colours, the rest mapped to the nearest), LZW coded.
/// GDI+'s own GIF encoder writes neither frame delays nor a loop count, hence this.
/// </summary>
internal static class GifWriter
{
    public static void Write(string path, IReadOnlyList<(Bitmap Frame, int DelayCs)> frames)
    {
        using var stream = File.Create(path);
        using var w = new BinaryWriter(stream);
        var width = frames[0].Frame.Width;
        var height = frames[0].Frame.Height;
        w.Write("GIF89a"u8);
        w.Write((ushort)width);
        w.Write((ushort)height);
        w.Write((byte)0); // no global colour table
        w.Write((byte)0);
        w.Write((byte)0);

        // Loop forever (NETSCAPE2.0 application extension).
        w.Write([0x21, 0xFF, 0x0B]);
        w.Write("NETSCAPE2.0"u8);
        w.Write([0x03, 0x01, 0x00, 0x00, 0x00]);

        foreach (var (frame, delay) in frames)
        {
            var (palette, indices) = Quantize(frame);
            w.Write([0x21, 0xF9, 0x04, 0x04]); // graphic control: disposal "leave in place", no transparency
            w.Write((ushort)Math.Max(2, delay));
            w.Write([(byte)0, (byte)0]);

            w.Write((byte)0x2C);
            w.Write((ushort)0);
            w.Write((ushort)0);
            w.Write((ushort)frame.Width);
            w.Write((ushort)frame.Height);
            w.Write((byte)0x87); // local colour table, 256 entries
            for (var i = 0; i < 256; i++)
            {
                var c = i < palette.Count ? palette[i] : 0;
                w.Write((byte)(c >> 16));
                w.Write((byte)(c >> 8));
                w.Write((byte)c);
            }

            w.Write((byte)8);
            WriteSubBlocks(w, Lzw(indices));
        }

        w.Write((byte)0x3B);
    }

    private static int[] Pixels(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var pixels = new int[bitmap.Width * bitmap.Height];
            for (var y = 0; y < bitmap.Height; y++)
            {
                Marshal.Copy(data.Scan0 + (y * data.Stride), pixels, y * bitmap.Width, bitmap.Width);
            }

            return pixels;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static (List<int> Palette, byte[] Indices) Quantize(Bitmap bitmap)
    {
        var pixels = Pixels(bitmap);
        var counts = new Dictionary<int, int>();
        foreach (var p in pixels)
        {
            var rgb = p & 0xFFFFFF;
            counts[rgb] = counts.GetValueOrDefault(rgb) + 1;
        }

        var palette = counts.OrderByDescending(kv => kv.Value).Take(256).Select(kv => kv.Key).ToList();
        var index = new Dictionary<int, byte>();
        for (var i = 0; i < palette.Count; i++)
        {
            index[palette[i]] = (byte)i;
        }

        var indices = new byte[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
        {
            var rgb = pixels[i] & 0xFFFFFF;
            if (!index.TryGetValue(rgb, out var k))
            {
                k = Nearest(palette, rgb);
                index[rgb] = k;
            }

            indices[i] = k;
        }

        return (palette, indices);
    }

    private static byte Nearest(List<int> palette, int rgb)
    {
        var best = 0;
        var bestDistance = int.MaxValue;
        for (var i = 0; i < palette.Count; i++)
        {
            var dr = ((palette[i] >> 16) & 0xFF) - ((rgb >> 16) & 0xFF);
            var dg = ((palette[i] >> 8) & 0xFF) - ((rgb >> 8) & 0xFF);
            var db = (palette[i] & 0xFF) - (rgb & 0xFF);
            var d = (dr * dr) + (dg * dg) + (db * db);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = i;
            }
        }

        return (byte)best;
    }

    /// <summary>GIF LZW with 8-bit roots: clear 256, end 257, codes up to 12 bits, reset when the table fills.</summary>
    internal static byte[] Lzw(byte[] indices)
    {
        const int Clear = 256;
        const int End = 257;
        var output = new List<byte>();
        var bitBuffer = 0L;
        var bitCount = 0;
        void Emit(int code, int size)
        {
            bitBuffer |= (long)code << bitCount;
            bitCount += size;
            while (bitCount >= 8)
            {
                output.Add((byte)(bitBuffer & 0xFF));
                bitBuffer >>= 8;
                bitCount -= 8;
            }
        }

        var table = new Dictionary<int, int>();
        var codeSize = 9;
        var next = End + 1;
        Emit(Clear, codeSize);
        if (indices.Length == 0)
        {
            Emit(End, codeSize);
        }
        else
        {
            int prefix = indices[0];
            for (var i = 1; i < indices.Length; i++)
            {
                int k = indices[i];
                var key = (prefix << 8) | k;
                if (table.TryGetValue(key, out var code))
                {
                    prefix = code;
                    continue;
                }

                Emit(prefix, codeSize);
                if (next < 4096)
                {
                    table[key] = next++;
                    if (next > (1 << codeSize) && codeSize < 12)
                    {
                        codeSize++;
                    }
                }
                else
                {
                    Emit(Clear, codeSize);
                    table.Clear();
                    next = End + 1;
                    codeSize = 9;
                }

                prefix = k;
            }

            Emit(prefix, codeSize);
            Emit(End, codeSize);
        }

        if (bitCount > 0)
        {
            output.Add((byte)(bitBuffer & 0xFF));
        }

        return [.. output];
    }

    private static void WriteSubBlocks(BinaryWriter w, byte[] data)
    {
        for (var i = 0; i < data.Length; i += 255)
        {
            var n = Math.Min(255, data.Length - i);
            w.Write((byte)n);
            w.Write(data, i, n);
        }

        w.Write((byte)0);
    }
}
