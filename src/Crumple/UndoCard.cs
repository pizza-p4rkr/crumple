using System.Diagnostics;
using System.Drawing.Drawing2D;
using static Crumple.Native;

namespace Crumple;

/// <summary>
/// The little house-style card near the corner: "Crumpled report.pdf · Undo". It never takes focus,
/// waits while the mouse is on it, and slides away after a few seconds. Clicking the card itself (not
/// Undo) dismisses it.
/// </summary>
internal sealed class UndoCard : LayeredWindow
{
    enum Kind { Crumpled, Restored, Problem, Info }

    const float W = 372, H = 64, Margin = 14;   // DIPs; margin leaves room for the shadow

    readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    readonly Stopwatch _shown = new();
    Kind _kind;
    string _title = "", _sub = "";
    Batch? _batch;
    Rectangle _area;
    Corner _corner;
    float _k = 1;
    double _lifeMs, _usedMs;
    DateTime _lastTick;
    bool _hover, _hoverUndo, _pressUndo, _closing, _tracking;
    double _closeAt;
    // Made once per screen scale, not every frame.
    Font? _titleFont, _subFont, _buttonFont;
    float _fontsFor;
    static readonly StringFormat LineFmt = new(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
    static readonly StringFormat CenterFmt = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

    public event Action<Batch>? UndoClicked;

    public UndoCard() : base("Crumple card", clickThrough: false)
    {
        _timer.Tick += (_, _) => Tick();
    }

    public Batch? Batch => _kind == Kind.Crumpled && Visible ? _batch : null;

    public void ShowCrumpled(Batch batch, string? problem, Rectangle area, Corner corner, float scale)
    {
        _batch = batch;
        Open(Kind.Crumpled, $"Crumpled {batch.Label}", problem ?? "In the Recycle Bin", Settings.Current.CardSeconds, area, corner, scale);
    }

    public void ShowRestored(Batch batch, Rectangle area, Corner corner, float scale) =>
        Open(Kind.Restored, $"Put back {batch.Label}", "Right where it was", 2.2, area, corner, scale);

    public void ShowProblem(string title, string detail, Rectangle area, Corner corner, float scale) =>
        Open(Kind.Problem, title, detail, 6, area, corner, scale);

    /// <summary>A plain note (welcome, "already running").</summary>
    public void ShowInfo(string title, string detail, double seconds, Rectangle area, Corner corner, float scale) =>
        Open(Kind.Info, title, detail, seconds, area, corner, scale);

    void Open(Kind kind, string title, string sub, double seconds, Rectangle area, Corner corner, float scale)
    {
        bool wasUp = Visible && !_closing;
        _kind = kind; _title = title; _sub = sub;
        _area = area; _corner = corner; _k = scale;
        if (_fontsFor != scale)
        {
            _titleFont?.Dispose(); _subFont?.Dispose(); _buttonFont?.Dispose();
            _titleFont = new Font(Style.FontName, 14.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _subFont = new Font(Style.FontName, 12.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _buttonFont = new Font(Style.FontName, 13.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            _fontsFor = scale;
        }
        _lifeMs = seconds * 1000; _usedMs = 0;
        _closing = false; _pressUndo = false;
        if (!wasUp) _shown.Restart();
        _lastTick = DateTime.Now;
        Redraw();
        Show();
        _timer.Start();
    }

    public void Close()
    {
        if (!Visible || _closing) return;
        _closing = true;
        _closeAt = _shown.Elapsed.TotalMilliseconds;
    }

    // ---- layout --------------------------------------------------------------------------------

    int PxW => (int)((W + Margin * 2) * _k);
    int PxH => (int)((H + Margin * 2) * _k);

    (int x, int y) Place()
    {
        // Next to its corner but clear of the corner's own catch zone, inside the work area.
        int inset = (int)(20 * _k), side = (int)(84 * _k), m = (int)(Margin * _k);
        int x = _corner is Corner.TopLeft or Corner.BottomLeft ? _area.Left + side - m : _area.Right - side - PxW + m;
        int y = _corner is Corner.TopLeft or Corner.TopRight ? _area.Top + inset - m : _area.Bottom - inset - PxH + m;
        return (x, y);
    }

    RectangleF Card => new(Margin * _k, Margin * _k, W * _k, H * _k);
    RectangleF UndoRect
    {
        get
        {
            var c = Card;
            float bw = 74 * _k, bh = 34 * _k;
            return new RectangleF(c.Right - 15 * _k - bw, c.Top + (c.Height - bh) / 2, bw, bh);
        }
    }

    // ---- life ----------------------------------------------------------------------------------

    void Tick()
    {
        double dt = (DateTime.Now - _lastTick).TotalMilliseconds;
        _lastTick = DateTime.Now;
        if (!_hover) _usedMs += dt;
        if (!_closing && _usedMs >= _lifeMs) Close();
        if (_closing && _shown.Elapsed.TotalMilliseconds - _closeAt > 220)
        {
            _timer.Stop();
            Hide();
            _closing = false;
            return;
        }
        Redraw();
    }

    void Redraw()
    {
        double t = _shown.Elapsed.TotalMilliseconds;
        double rise = Style.EaseOutCubic(Style.Seg(t, 0, 380));
        double fade = _closing ? 1 - Style.Seg(t - _closeAt, 0, 220) : 1;
        var (x, y) = Place();
        bool bottom = _corner is Corner.BottomLeft or Corner.BottomRight;
        int dy = (int)((1 - rise) * 8 * _k) * (bottom ? 1 : -1) + (int)((1 - fade) * 4 * _k) * (bottom ? 1 : -1);
        Paint(x, y + dy, PxW, PxH, Draw, Math.Min(rise * 1.4, 1) * fade);
    }

    void Draw(Graphics g)
    {
        float k = _k;
        var card = Card;

        // A whisper of shadow so it reads over any background.
        for (int i = 1; i <= 6; i++)
        {
            using var sp = Style.Round(RectangleF.Inflate(card, i * 1.6f * k, i * 1.6f * k), (16 + i * 1.6f) * k);
            using var sb = new SolidBrush(Color.FromArgb(10, 0, 0, 0));
            g.FillPath(sb, sp);
        }
        using (var body = Style.Round(card, 16 * k))
        {
            using var fill = new SolidBrush(Style.Surface);
            g.FillPath(fill, body);
            using var border = new Pen(Style.Border, Math.Max(1, k));
            g.DrawPath(border, body);
        }

        // Badge on the left.
        var badge = new RectangleF(card.Left + 14 * k, card.Top + (card.Height - 36 * k) / 2, 36 * k, 36 * k);
        using (var bb = new SolidBrush(_kind switch
        {
            Kind.Restored => Style.A(Style.Online, 0.14),
            Kind.Problem => Style.A(Style.Danger, 0.14),
            _ => Style.Surface2,
        }))
            g.FillEllipse(bb, badge);
        var mid = new PointF(badge.X + badge.Width / 2, badge.Y + badge.Height / 2);
        switch (_kind)
        {
            case Kind.Crumpled:
            case Kind.Info:
                Crumpling.DrawBall(g, mid, 10.5f * k, 25, 5, 1);
                break;
            case Kind.Restored:
                using (var pen = new Pen(Style.Online, 2.4f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawLines(pen, new[] { new PointF(mid.X - 7 * k, mid.Y), new PointF(mid.X - 2 * k, mid.Y + 5 * k), new PointF(mid.X + 7 * k, mid.Y - 5 * k) });
                break;
            default:
                using (var pen = new Pen(Style.Danger, 2.4f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, mid.X, mid.Y - 7 * k, mid.X, mid.Y + 2 * k);
                    g.DrawLine(pen, mid.X, mid.Y + 6.5f * k, mid.X, mid.Y + 6.6f * k);
                }
                break;
        }

        // Words.
        bool undo = _kind == Kind.Crumpled;
        float textLeft = badge.Right + 12 * k;
        float textRight = undo ? UndoRect.Left - 12 * k : card.Right - 16 * k;
        using (var tb = new SolidBrush(Style.Text))
            g.DrawString(_title, _titleFont!, tb, new RectangleF(textLeft, card.Top + 11 * k, textRight - textLeft, 22 * k), LineFmt);
        using (var sb = new SolidBrush(_kind == Kind.Problem ? Style.A(Style.Danger, 0.95) : Style.Muted))
            g.DrawString(_sub, _subFont!, sb, new RectangleF(textLeft, card.Top + 32 * k, textRight - textLeft, 20 * k), LineFmt);

        if (undo)
        {
            var r = UndoRect;
            if (_pressUndo) r.Offset(0, 1 * k);
            using var path = Style.Round(r, 10 * k);
            using var fill = new SolidBrush(_hoverUndo ? Style.AccentHover : Style.Accent);
            g.FillPath(fill, path);
            using var ink = new SolidBrush(Style.AccentInk);
            g.DrawString("Undo", _buttonFont!, ink, r, CenterFmt);
        }

        // Time left: a thin line along the bottom that shrinks (and waits while the mouse is on the card).
        if (!_closing && _kind == Kind.Crumpled)
        {
            double left = 1 - Math.Clamp(_usedMs / _lifeMs, 0, 1);
            float x0 = card.Left + 16 * k, x1 = card.Right - 16 * k;
            using var pen = new Pen(Style.A(Style.Accent, 0.6), 2 * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            if (left > 0.01) g.DrawLine(pen, x0, card.Bottom - 2.5f * k, x0 + (float)((x1 - x0) * left), card.Bottom - 2.5f * k);
        }
    }

    // ---- mouse ---------------------------------------------------------------------------------

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_MOUSEMOVE:
            {
                var p = Local(m.LParam);
                if (!_tracking)
                {
                    var tme = new TRACKMOUSEEVENT { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = TME_LEAVE, hwndTrack = Handle };
                    _tracking = TrackMouseEvent(ref tme);
                }
                bool onCard = Card.Contains(p), onUndo = _kind == Kind.Crumpled && UndoRect.Contains(p);
                if (onCard != _hover || onUndo != _hoverUndo) { _hover = onCard; _hoverUndo = onUndo; Redraw(); }
                break;
            }
            case WM_MOUSELEAVE:
                _tracking = false;
                _hover = _hoverUndo = _pressUndo = false;
                Redraw();
                break;
            case WM_SETCURSOR:
                SetCursor(LoadCursor(IntPtr.Zero, _hoverUndo ? IDC_HAND : IDC_ARROW));
                m.Result = (IntPtr)1;
                return;
            case WM_LBUTTONDOWN:
                _pressUndo = _kind == Kind.Crumpled && UndoRect.Contains(Local(m.LParam));
                Redraw();
                break;
            case WM_LBUTTONUP:
            {
                var p = Local(m.LParam);
                bool undo = _pressUndo && UndoRect.Contains(p);
                _pressUndo = false;
                if (undo && _batch is { } b && !_closing) UndoClicked?.Invoke(b);
                else if (Card.Contains(p)) Close();
                break;
            }
        }
        base.WndProc(ref m);
    }

    static PointF Local(IntPtr l) => new((short)((long)l & 0xFFFF), (short)(((long)l >> 16) & 0xFFFF));

    public Rectangle Area => _area;
    public Corner Corner => _corner;
    public float ScaleFactor => _k;

    public override void Dispose()
    {
        _timer.Dispose();
        _titleFont?.Dispose(); _subFont?.Dispose(); _buttonFont?.Dispose();
        base.Dispose();
    }
}
