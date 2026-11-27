using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Crumple;

/// <summary>
/// The show: a sheet of paper carrying the file's picture pops out of the corner, scrunches into a
/// faceted paper ball while it turns, then is flung into the corner, which gulps it with a purple ripple.
/// About 0.6 s for the paper, 0.8 s in all. Click-through and never focused.
/// </summary>
internal sealed class Crumpling : LayeredWindow
{
    const float SizeDip = 330;
    const double PopEnd = 120, CrumpleStart = 80, CrumpleEnd = 340, ThrowStart = 330, ThrowEnd = 580,
        GulpStart = 520, GulpEnd = 780;

    readonly Rectangle _screen;
    readonly Corner _corner;
    readonly float _k;
    readonly int _size;
    readonly Bitmap? _picture;
    readonly int _count;
    readonly Stopwatch _clock = new();
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 10 };
    readonly int _seed;
    bool _landed;

    /// <summary>The ball has gone into the corner (time for the card).</summary>
    public event Action? Landed;
    public event Action? Finished;

    public Crumpling(Rectangle screen, Corner corner, float scale, Bitmap? picture, int count)
        : base("Crumple paper", clickThrough: true)
    {
        _screen = screen; _corner = corner; _k = scale; _picture = picture; _count = count;
        _size = (int)(SizeDip * scale);
        _seed = Environment.TickCount & 0xFFFF;
        _timer.Tick += (_, _) => Frame();
    }

    public void Play()
    {
        Native.timeBeginPeriod(1);
        _clock.Start();
        Frame();
        Show();
        _timer.Start();
    }

    int Left => _corner is Corner.TopLeft or Corner.BottomLeft ? _screen.Left : _screen.Right - _size;
    int Top => _corner is Corner.TopLeft or Corner.TopRight ? _screen.Top : _screen.Bottom - _size;
    /// <summary>The corner, in window coordinates.</summary>
    PointF C => new(_corner is Corner.TopLeft or Corner.BottomLeft ? 0 : _size, _corner is Corner.TopLeft or Corner.TopRight ? 0 : _size);
    /// <summary>Unit-ish direction from the corner into the screen.</summary>
    PointF In => new(_corner is Corner.TopLeft or Corner.BottomLeft ? 1 : -1, _corner is Corner.TopLeft or Corner.TopRight ? 1 : -1);

    void Frame()
    {
        double t = _clock.Elapsed.TotalMilliseconds;
        if (!_landed && t >= ThrowEnd - 40) { _landed = true; Landed?.Invoke(); }
        if (t >= GulpEnd)
        {
            _timer.Stop();
            Native.timeEndPeriod(1);
            Hide();
            Finished?.Invoke();
            return;
        }
        Paint(Left, Top, _size, _size, g => Draw(g, t));
    }

    void Draw(Graphics g, double t)
    {
        float k = _k;
        var c = C; var dir = In;
        var start = new PointF(c.X + dir.X * 128 * k, c.Y + dir.Y * 128 * k);
        var end = new PointF(c.X - dir.X * 30 * k, c.Y - dir.Y * 30 * k);

        double pop = Style.EaseOutBack(Style.Seg(t, 0, PopEnd), 2.2);
        double e = Style.EaseInOutCubic(Style.Seg(t, CrumpleStart, CrumpleEnd));
        double u = Style.Seg(t, ThrowStart, ThrowEnd);

        // Where the paper is: it waits at the start, winds up a touch, then is flung along a curve.
        double w = Style.EaseInBack(u, 0.9);
        // Control point bowed sideways so the flight arcs instead of going straight.
        var mid = new PointF((start.X + end.X) / 2, (start.Y + end.Y) / 2);
        var bow = new PointF(mid.X + dir.X * 46 * k, mid.Y - dir.Y * 10 * k);
        float bx = (float)Bezier(start.X, bow.X, end.X, w), by = (float)Bezier(start.Y, bow.Y, end.Y, w);
        // A little hop as it finishes crumpling.
        double hop = Math.Sin(Math.PI * Style.Seg(t, CrumpleEnd - 70, ThrowStart + 40)) * 7 * k;
        var at = new PointF(bx, by - (float)hop);

        double scale = (0.55 + 0.45 * pop) * (1 - 0.5 * w);
        double rot = 14 + e * 170 + u * u * 420;
        double alpha = Math.Min(1, Style.Seg(t, 0, 70) * 1.0) * (1 - Style.Seg(u, 0.82, 1));

        if (t < ThrowEnd) DrawPaper(g, at, scale, rot, e, alpha);

        // The corner gulps it: a purple ripple and a soft glow.
        double gq = Style.Seg(t, GulpStart, GulpEnd);
        if (gq > 0)
        {
            double ge = Style.EaseOutCubic(gq);
            float r = (float)Style.Lerp(10, 92, ge) * k;
            using (var path = new GraphicsPath())
            {
                float gr = 96 * k;
                path.AddEllipse(c.X - gr, c.Y - gr, gr * 2, gr * 2);
                using var glow = new PathGradientBrush(path)
                {
                    CenterPoint = c,
                    CenterColor = Style.A(Style.Accent, 0.55 * Math.Sin(Math.PI * gq)),
                    SurroundColors = new[] { Style.A(Style.Accent, 0) },
                };
                g.FillPath(glow, path);
            }
            using var pen = new Pen(Style.A(Style.Accent, 0.9 * (1 - gq)), (float)(3.2 * (1 - gq * 0.6)) * k);
            g.DrawEllipse(pen, c.X - r, c.Y - r, r * 2, r * 2);
        }
    }

    static double Bezier(double a, double b, double c, double t) => (1 - t) * (1 - t) * a + 2 * (1 - t) * t * b + t * t * c;

    void DrawPaper(Graphics g, PointF at, double scale, double rot, double e, double alpha)
    {
        if (alpha <= 0.01) return;
        float k = _k * (float)scale;

        // Extra sheets behind for several files; they fold into the same ball.
        for (int extra = Math.Min(_count, 3) - 1; extra >= 1; extra--)
        {
            double a = alpha * (1 - Style.Seg(e, 0, 0.6));
            if (a <= 0.01) break;
            var off = new PointF(at.X + extra * 5 * k, at.Y - extra * 4 * k);
            var pts = Shape(off, k, rot + extra * 9, e, _seed + extra * 31, 1 + _count * 0.04f);
            Fill(g, pts, off, k, e, a * 0.9, _seed + extra * 31);
        }

        var shape = Shape(at, k, rot, e, _seed, 1 + Math.Min(_count, 5) * 0.04f);
        // Soft shadow under the paper.
        using (var sp = new GraphicsPath())
        {
            float sr = (float)Style.Lerp(44, 26, e) * k;
            sp.AddEllipse(at.X - sr, at.Y - sr * 0.6f + 10 * k, sr * 2, sr * 1.4f);
            using var sb = new PathGradientBrush(sp) { CenterColor = Color.FromArgb((int)(60 * alpha), 0, 0, 0), SurroundColors = new[] { Color.Transparent } };
            g.FillPath(sb, sp);
        }
        Fill(g, shape, at, k, e, alpha, _seed);
        using var clip = new GraphicsPath();
        clip.AddPolygon(shape);
        DrawPicture(g, at, k, rot, e, alpha, clip);
    }

    /// <summary>
    /// The paper's outline: a sheet (rounded-ish rectangle) melting into a lumpy ball. Same vertices
    /// throughout, each one pulled from the sheet's edge to its own place on the ball.
    /// </summary>
    static PointF[] Shape(PointF at, float k, double rot, double e, int seed, float grow)
    {
        const int N = 22;
        var rnd = new Random(seed);
        double hw = 34 * k * grow, hh = 43 * k * grow, ballR = 25 * k * grow;
        var pts = new PointF[N];
        double rr = rot * Math.PI / 180;
        for (int i = 0; i < N; i++)
        {
            double th = 2 * Math.PI * i / N;
            double lump = 0.76 + 0.34 * rnd.NextDouble(), wob = rnd.NextDouble() * 2 - 1, twist = (rnd.NextDouble() - 0.5) * 0.25;
            double rect = Math.Min(hw / Math.Max(1e-6, Math.Abs(Math.Cos(th))), hh / Math.Max(1e-6, Math.Abs(Math.Sin(th))));
            double r = Style.Lerp(rect, ballR * lump, e) + Math.Sin(Math.PI * e) * wob * ballR * 0.42;
            double a = th + twist * e + rr;
            pts[i] = new PointF(at.X + (float)(Math.Cos(a) * r), at.Y + (float)(Math.Sin(a) * r));
        }
        return pts;
    }

    static void Fill(Graphics g, PointF[] pts, PointF at, float k, double e, double alpha, int seed)
    {
        int A(double v) => Math.Clamp((int)(v * alpha * 255), 0, 255);
        using var path = new GraphicsPath();
        path.AddPolygon(pts);
        var box = path.GetBounds();
        int dark = (int)Style.Lerp(0xF0, 0xC4, e);
        using (var paper = new LinearGradientBrush(new RectangleF(box.X - 1, box.Y - 1, box.Width + 2, box.Height + 2),
                   Color.FromArgb(A(1), 0xFD, 0xFD, 0xFB), Color.FromArgb(A(1), dark, dark, dark - 4), 50f))
            g.FillPath(paper, path);

        var rnd = new Random(seed * 7 + 1);
        if (e > 0.02)
        {
            // Facets: triangles fanned from an off-centre point, each a slightly different shade.
            var hub = new PointF(at.X + (float)(rnd.NextDouble() - 0.5f) * 10 * k, at.Y + (float)(rnd.NextDouble() - 0.5f) * 10 * k);
            var state = g.Save();
            g.SetClip(path);
            for (int i = 0; i < pts.Length; i++)
            {
                double shade = rnd.NextDouble();
                var tri = new[] { hub, pts[i], pts[(i + 1) % pts.Length] };
                using var b = new SolidBrush(shade < 0.5
                    ? Color.FromArgb(A(0.16 * e * (1 - shade)), 0, 0, 0)
                    : Color.FromArgb(A(0.35 * e * shade), 255, 255, 255));
                g.FillPolygon(b, tri);
            }
            using (var crease = new Pen(Color.FromArgb(A(0.28 * e), 60, 60, 60), Math.Max(1f, 0.9f * k)))
                for (int i = 0; i < pts.Length; i += 3)
                {
                    var p = pts[i];
                    var q = new PointF(hub.X + (p.X - hub.X) * 0.25f, hub.Y + (p.Y - hub.Y) * 0.25f);
                    g.DrawLine(crease, p, q);
                }
            g.Restore(state);
        }

        using (var edge = new Pen(Color.FromArgb(A(0.55), 0xA8, 0xA8, 0xA8), Math.Max(1f, 0.8f * k)) { LineJoin = LineJoin.Round })
            g.DrawPath(edge, path);
    }

    // The picture is drawn on top of the front sheet, separately, so it can fade and turn with it.
    void DrawPicture(Graphics g, PointF at, float k, double rot, double e, double alpha, GraphicsPath clip)
    {
        if (_picture == null || e > 0.8) return;
        double a = alpha * (1 - e / 0.8);
        float s = (float)(44 * k * (1 - e * 0.6));
        var state = g.Save();
        g.SetClip(clip);
        g.TranslateTransform(at.X, at.Y);
        g.RotateTransform((float)rot);
        using var attrs = new ImageAttributes();
        attrs.SetColorMatrix(new ColorMatrix { Matrix33 = (float)a });
        g.DrawImage(_picture, new Rectangle((int)(-s / 2), (int)(-s / 2), (int)s, (int)s), 0, 0, _picture.Width, _picture.Height, GraphicsUnit.Pixel, attrs);
        g.Restore(state);
    }

    /// <summary>A small finished paper ball (tray icon, corner hint, card).</summary>
    public static void DrawBall(Graphics g, PointF at, float r, double rotation, int seed, double alpha)
    {
        var pts = Shape(at, r / 25f, rotation, 1, seed, 1);
        Fill(g, pts, at, r / 25f, 1, alpha, seed);
    }

    public override void Dispose()
    {
        _timer.Dispose();
        _picture?.Dispose();
        base.Dispose();
    }
}
