using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Runtime.InteropServices.ComTypes;
using static Crumple.Native;
using IComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace Crumple;

/// <summary>
/// One screen corner's drop target: an invisible window that only exists while something is being
/// dragged. Its corner zone is painted at alpha 2/255 (enough to catch the drag, too faint to see).
/// When a drag carrying real files enters, it glows purple and offers to crumple them; anything it
/// mustn't recycle makes it glow red and refuse the drop. It always answers "Copy" (never "Move"), so
/// the app the files came from never deletes them itself: Crumple does the recycling.
/// </summary>
internal sealed class CornerTarget : LayeredWindow, Native.IDropTarget
{
    const float SizeDip = 180, ZoneDip = 76;

    public Rectangle Screen { get; }
    public Corner Corner { get; }
    public float Scale { get; }
    int Size => (int)(SizeDip * Scale);

    string[]? _files;          // what the drag over us carries (null: not files)
    string? _refusal;           // why it can't be crumpled
    double _glow, _glowTo;      // 0..1
    Bitmap? _picture;           // the dragged file's picture, fetched while it hovers
    string? _pictureOf;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    DateTime _last;
    IDropTargetHelper? _helper;
    readonly SynchronizationContext _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

    public event Action<CornerTarget, string[]>? Dropped;

    /// <summary>Hand over the picture fetched for this file (or null), the caller owns it.</summary>
    public Bitmap? TakePicture(string file)
    {
        var p = _pictureOf == file ? _picture : null;
        if (p == null) _picture?.Dispose();
        _picture = null; _pictureOf = null;
        return p;
    }

    public bool Hot => _glowTo > 0;
    public string? Refusal => _glowTo > 0 ? _refusal : null;

    public CornerTarget(Rectangle screen, Corner corner)
        : base($"Crumple corner {corner}", clickThrough: false)
    {
        Screen = screen;
        Corner = corner;
        var (cx, cy) = CornerPoint;
        Scale = ScaleAt(cx, cy);
        _timer.Tick += (_, _) => Step();
        try { _helper = (IDropTargetHelper)new DragDropHelper(); } catch { _helper = null; }
        int rc = RegisterDragDrop(Handle, this);
        if (rc != 0) Log.Write($"RegisterDragDrop failed for {corner}: 0x{rc:X}");
        Redraw();
    }

    /// <summary>The corner's own pixel.</summary>
    public (int x, int y) CornerPoint => Corner switch
    {
        Corner.TopLeft => (Screen.Left, Screen.Top),
        Corner.TopRight => (Screen.Right - 1, Screen.Top),
        Corner.BottomLeft => (Screen.Left, Screen.Bottom - 1),
        _ => (Screen.Right - 1, Screen.Bottom - 1),
    };

    public void Reset()
    {
        _files = null; _refusal = null;
        _glow = _glowTo = 0;
        _timer.Stop();
        Redraw();
    }

    // ---- IDropTarget ---------------------------------------------------------------------------

    public int DragEnter(IComDataObject data, int keys, POINTL pt, ref int effect)
    {
        try
        {
            _files = ReadFiles(data);
            _refusal = null;
            if (_files != null)
            {
                foreach (var f in _files)
                    if (Bin.WhyNot(f) is { } why) { _refusal = why; break; }
                Glow(1);
                if (_refusal == null && (_picture == null || _pictureOf != _files[0]))
                {
                    // Fetch the file's picture now (after answering the drag), so the paper is ready on drop.
                    string first = _files[0];
                    _ui.Post(_ =>
                    {
                        if (_pictureOf == first) return;
                        _picture?.Dispose();
                        _picture = Paper.Picture(first, (int)(96 * Scale));
                        _pictureOf = first;
                    }, null);
                }
            }
            effect = Effect(effect);
            var p = new POINT(pt.x, pt.y);
            _helper?.DragEnter(Handle, data, ref p, effect);
        }
        catch (Exception ex) { Log.Write($"drag enter: {ex.Message}"); effect = DROPEFFECT_NONE; }
        return 0;
    }

    public int DragOver(int keys, POINTL pt, ref int effect)
    {
        effect = Effect(effect);
        var p = new POINT(pt.x, pt.y);
        try { _helper?.DragOver(ref p, effect); } catch { }
        return 0;
    }

    public int DragLeave()
    {
        try { _helper?.DragLeave(); } catch { }
        _files = null;
        Glow(0);
        return 0;
    }

    public int Drop(IComDataObject data, int keys, POINTL pt, ref int effect)
    {
        effect = Effect(effect);
        var p = new POINT(pt.x, pt.y);
        try { _helper?.Drop(data, ref p, effect); } catch { }
        var files = _files;
        bool ok = files != null && _refusal == null && effect != DROPEFFECT_NONE;
        _files = null;
        if (ok)
        {
            Log.Write($"dropped {files!.Length} item(s) in the {Corner} corner");
            // Answer the drag first; do the work once it has finished.
            _ui.Post(_ => Dropped?.Invoke(this, files), null);
        }
        else Glow(0);
        return 0;
    }

    /// <summary>Copy when allowed (else Link); never Move, so the source never deletes anything itself.</summary>
    int Effect(int allowed)
    {
        if (_files == null || _refusal != null) return DROPEFFECT_NONE;
        if ((allowed & DROPEFFECT_COPY) != 0) return DROPEFFECT_COPY;
        if ((allowed & DROPEFFECT_LINK) != 0) return DROPEFFECT_LINK;
        return DROPEFFECT_NONE;
    }

    /// <summary>The paths in a file drag (CF_HDROP), or null for text, links, virtual files…</summary>
    static string[]? ReadFiles(IComDataObject data)
    {
        var fmt = new FORMATETC { cfFormat = 15 /* CF_HDROP */, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
        try
        {
            if (data.QueryGetData(ref fmt) != 0) return null;
            data.GetData(ref fmt, out var medium);
            try
            {
                uint n = DragQueryFile(medium.unionmember, 0xFFFFFFFF, null, 0);
                var list = new List<string>();
                for (uint i = 0; i < n; i++)
                {
                    var sb = new StringBuilder(1024);
                    DragQueryFile(medium.unionmember, i, sb, sb.Capacity);
                    if (sb.Length > 0) list.Add(sb.ToString());
                }
                return list.Count > 0 ? list.ToArray() : null;
            }
            finally { ReleaseStgMedium(ref medium); }
        }
        catch { return null; }
    }

    // ---- glow ----------------------------------------------------------------------------------

    void Glow(double to)
    {
        _glowTo = to;
        _last = DateTime.Now;
        _timer.Start();
    }

    void Step()
    {
        double dt = (DateTime.Now - _last).TotalMilliseconds;
        _last = DateTime.Now;
        double speed = _glowTo > _glow ? 1 / 200.0 : 1 / 160.0;
        _glow = _glowTo > _glow ? Math.Min(_glowTo, _glow + dt * speed) : Math.Max(_glowTo, _glow - dt * speed);
        Redraw();
        if (_glow == _glowTo) _timer.Stop();
    }

    void Redraw()
    {
        int s = Size;
        int x = Corner is Corner.TopLeft or Corner.BottomLeft ? Screen.Left : Screen.Right - s;
        int y = Corner is Corner.TopLeft or Corner.TopRight ? Screen.Top : Screen.Bottom - s;
        Paint(x, y, s, s, Draw);
    }

    void Draw(Graphics g)
    {
        int s = Size;
        bool flipX = Corner is Corner.TopRight or Corner.BottomRight, flipY = Corner is Corner.BottomLeft or Corner.BottomRight;
        // Draw as if this were the top-left corner, mirrored into place.
        g.Transform = new Matrix(flipX ? -1 : 1, 0, 0, flipY ? -1 : 1, flipX ? s : 0, flipY ? s : 0);
        float k = Scale;

        // The catch zone: practically invisible, but solid enough for Windows to aim drags at it.
        float z = ZoneDip * k;
        // (SourceCopy, so blending can't round the faint alpha down to nothing.)
        g.CompositingMode = CompositingMode.SourceCopy;
        using (var catchBrush = new SolidBrush(Color.FromArgb(2, 0, 0, 0)))
            g.FillEllipse(catchBrush, -z, -z, z * 2, z * 2);
        g.CompositingMode = CompositingMode.SourceOver;

        double t = Style.EaseOutCubic(_glow);
        if (t <= 0.001) return;
        var color = _refusal == null ? Style.Accent : Style.Danger;

        // Soft glow from the corner.
        float r = (float)Style.Lerp(ZoneDip * 0.8, SizeDip, t) * k;
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(-r, -r, r * 2, r * 2);
            using var brush = new PathGradientBrush(path)
            {
                CenterPoint = new PointF(0, 0),
                CenterColor = Style.A(color, 0.62 * t),
                SurroundColors = new[] { Style.A(color, 0) },
                Blend = new Blend { Factors = new[] { 0f, 0.35f, 0.75f, 1f }, Positions = new[] { 0f, 0.35f, 0.7f, 1f } },
            };
            g.FillPath(brush, path);
        }

        // A thin ring marking where to let go.
        float ring = (float)(ZoneDip * k * (0.86 + 0.14 * t));
        using (var pen = new Pen(Style.A(Color.White, 0.55 * t), 1.6f * k))
            g.DrawArc(pen, -ring, -ring, ring * 2, ring * 2, 0, 90);

        // A little paper ball (or a "no" sign).
        float gr = (float)(10 * k * (0.7 + 0.3 * t));
        var at = new PointF(30 * k, 30 * k);
        if (_refusal == null)
            Crumpling.DrawBall(g, at, gr, rotation: 20, seed: 3, alpha: t);
        else
        {
            using var pen = new Pen(Style.A(Color.White, 0.9 * t), 2f * k);
            g.DrawEllipse(pen, at.X - gr, at.Y - gr, gr * 2, gr * 2);
            g.DrawLine(pen, at.X - gr * 0.7f, at.Y + gr * 0.7f, at.X + gr * 0.7f, at.Y - gr * 0.7f);
        }
    }

    public override void Dispose()
    {
        _timer.Dispose();
        _picture?.Dispose();
        if (Handle != IntPtr.Zero) RevokeDragDrop(Handle);
        if (_helper != null) { Marshal.ReleaseComObject(_helper); _helper = null; }
        base.Dispose();
    }
}
