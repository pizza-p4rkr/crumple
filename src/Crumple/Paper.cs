using System.Drawing.Imaging;
using System.Media;
using System.Runtime.InteropServices;
using static Crumple.Native;

namespace Crumple;

/// <summary>The dragged file's own picture (thumbnail or icon), and the paper crinkle sound.</summary>
internal static class Paper
{
    [DllImport("gdi32.dll")]
    static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, IntPtr bits, ref BITMAPINFOHEADER bmi, uint usage);

    /// <summary>Windows' picture of a file (a thumbnail when one is cached, else its icon), or null.</summary>
    public static Bitmap? Picture(string path, int size)
    {
        foreach (int flags in new[] { SIIGBF_RESIZETOFIT | SIIGBF_INCACHEONLY, SIIGBF_ICONONLY })
        {
            try
            {
                SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory);
                try
                {
                    if (factory.GetImage(new SIZE(size, size), flags, out var hbmp) != 0 || hbmp == IntPtr.Zero) continue;
                    try { return FromHbitmap(hbmp); }
                    finally { DeleteObject(hbmp); }
                }
                finally { Marshal.ReleaseComObject(factory); }
            }
            catch (Exception ex) { Log.Write($"picture of {path}: {ex.Message}"); }
        }
        return null;
    }

    /// <summary>Copies a 32-bit shell bitmap keeping its alpha (Image.FromHbitmap would drop it).</summary>
    static Bitmap? FromHbitmap(IntPtr hbmp)
    {
        var info = new BITMAP();
        if (GetObject(hbmp, Marshal.SizeOf<BITMAP>(), ref info) == 0 || info.bmWidth <= 0) return null;
        int w = info.bmWidth, h = Math.Abs(info.bmHeight);
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        var bmi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var dc = GetDC(IntPtr.Zero);
        try { GetDIBits(dc, hbmp, 0, (uint)h, data.Scan0, ref bmi, 0); }
        finally { ReleaseDC(IntPtr.Zero, dc); bmp.UnlockBits(data); }
        return bmp;
    }

    // ---- sound ---------------------------------------------------------------------------------

    static byte[]? _wav;

    /// <summary>A soft crinkle, made up on the spot from little bursts of filtered noise. Quiet on purpose.</summary>
    public static void Crinkle()
    {
        if (!Settings.Current.Sound || SomethingFullScreen()) return;
        try
        {
            _wav ??= MakeCrinkle();
            var player = new SoundPlayer(new MemoryStream(_wav));
            player.Play();
        }
        catch (Exception ex) { Log.Write($"sound: {ex.Message}"); }
    }

    static byte[] MakeCrinkle()
    {
        const int rate = 22050;
        int n = rate * 52 / 100;
        var s = new double[n];
        var rnd = new Random(7);
        // Crackles: many short noise grains, denser and louder in the middle (the scrunch), then a soft thud.
        for (int g = 0; g < 70; g++)
        {
            double t = Math.Pow(rnd.NextDouble(), 1.3) * 0.40;
            int at = (int)(t * rate), len = rate * (4 + rnd.Next(18)) / 1000;
            double amp = (0.25 + rnd.NextDouble() * 0.75) * Math.Sin(Math.PI * Math.Min(1, t / 0.40));
            for (int i = 0; i < len && at + i < n; i++)
                s[at + i] += amp * (rnd.NextDouble() * 2 - 1) * Math.Exp(-6.0 * i / len);
        }
        // High-pass (paper is bright, not rumbly).
        double prev = 0, outPrev = 0;
        for (int i = 0; i < n; i++)
        {
            double y = 0.86 * (outPrev + s[i] - prev);
            prev = s[i]; outPrev = y; s[i] = y;
        }
        // The ball landing: a short, muffled tap.
        int land = rate * 44 / 100;
        for (int i = 0; land + i < n; i++)
            s[land + i] += 0.5 * Math.Sin(2 * Math.PI * 140 * i / rate) * Math.Exp(-i / (rate * 0.012));

        double peak = s.Max(Math.Abs);
        double gain = 0.22 / Math.Max(peak, 1e-6);   // quiet
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(n * 2);
        for (int i = 0; i < n; i++)
        {
            double fade = i < 40 ? i / 40.0 : i > n - 400 ? (n - i) / 400.0 : 1;
            w.Write((short)Math.Clamp(s[i] * gain * fade * 32767, -32767, 32767));
        }
        w.Flush();
        return ms.ToArray();
    }
}
