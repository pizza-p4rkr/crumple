using System.Drawing.Drawing2D;
using System.IO.Pipes;

namespace Crumple;

/// <summary>
/// Crumple: drag a file into a screen corner and let go; it crumples into a paper ball and drops into
/// the Recycle Bin, with Undo. A tray app; a second launch (or Crumple.exe --quit / --reload / --undo)
/// talks to the running copy over the "Crumple" pipe, which only this Windows user can reach.
/// </summary>
internal static class Program
{
    public const string PipeName = "Crumple";
    public const string Website = "https://p4rkr.online/tools/crumple/";

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--export-icon")
        {
            AppIcon.Export(args[1]);
            return;
        }
#if DEBUG
        if (args.Length == 1 && args[0] == "--selftest-desktop") { SelfTest.DesktopUndo(); return; }
#endif
        if (args.Length == 1 && args[0] is "--quit" or "--reload" or "--undo")
        {
            Send(args[0][2..]);
            return;
        }

        using var single = new Mutex(true, @"Local\Crumple.SingleInstance", out bool first);
        if (!first)
        {
            // Already running: say so (people double-click again when nothing seems to happen).
            Send("hello");
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.OleRequired();
        Application.ThreadException += (_, e) => Log.Write($"error: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"crash: {e.ExceptionObject}");
        using var app = new CrumpleApp(atStartup: args.Contains("--startup"));
        Application.Run(app);
    }

    static void Send(string command)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1000);
            using var w = new StreamWriter(pipe);
            w.Write(command);
        }
        catch { /* not running */ }
    }
}

internal sealed class CrumpleApp : ApplicationContext
{
    static readonly Font MenuFont = new("Segoe UI", 9.5f);

    readonly SynchronizationContext _ui;
    readonly NotifyIcon _tray;
    readonly DragHook _hook;
    readonly UndoCard _card = new();
    readonly List<CornerTarget> _corners = new();
    readonly System.Windows.Forms.Timer _hideCorners = new() { Interval = 400 };
    string _layout = "";

    public CrumpleApp(bool atStartup)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _hook = new DragHook(_ui);
        _hook.Started += OnDragStarted;
        _hook.Ended += OnDragEnded;
        _hideCorners.Tick += (_, _) => HideCorners();
        _card.UndoClicked += Undo;

        _tray = new NotifyIcon { Icon = AppIcon.Tray(), Visible = true };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) typeof(NotifyIcon).GetMethod("ShowContextMenu",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(_tray, null);
        };
        RefreshTray();
        ListenForCommands();
        Startup.Repair();
        Log.Write($"Crumple {AppIcon.Version} started ({(Settings.Current.Enabled ? "on" : "off")})");

        if (!Settings.Current.Welcomed)
        {
            Settings.Current.Welcomed = true;
            Settings.Save(Settings.Current);
            _ui.Post(_ => Hello("Crumple is running in the tray", "Drag a file into any screen corner", 12), null);
        }
        else if (!atStartup)
            _ui.Post(_ => Hello("Crumple is running in the tray", "Drag a file into any screen corner", 5), null);
    }

    /// <summary>A short card at the bottom right of the main screen.</summary>
    void Hello(string title, string detail, double seconds)
    {
        var screen = Screen.PrimaryScreen!;
        float scale = Native.ScaleAt(screen.Bounds.X + 1, screen.Bounds.Y + 1);
        _card.ShowInfo(title, detail, seconds, screen.WorkingArea, Corner.BottomRight, scale);
    }

    // ---- corners -------------------------------------------------------------------------------

    void OnDragStarted()
    {
        if (!Settings.Current.Enabled || Native.SomethingFullScreen()) return;
        Bin.RefreshFolders();
        BuildCorners();
        _hideCorners.Stop();
        foreach (var c in _corners)
        {
            if (!c.Visible) c.Reset();
            c.Show();
        }
    }

    void OnDragEnded()
    {
        // Let go on a corner that refused (a system folder, a network drive…): say why.
        if (_corners.FirstOrDefault(c => c.Visible && c.Refusal != null) is { } refused)
            _card.ShowProblem("Crumple left it alone", refused.Refusal!, WorkArea(refused), refused.Corner, refused.Scale);
        _hideCorners.Stop();
        // No file over a corner: nothing to wait for, so get out of the way at once (a quick click on
        // Show desktop right after a drag must not land on an invisible corner). Otherwise give the drop,
        // which arrives just after the button goes up, a moment.
        if (!_corners.Any(c => c.Visible && c.Hot)) HideCorners();
        else _hideCorners.Start();
    }

    void HideCorners()
    {
        _hideCorners.Stop();
        foreach (var c in _corners) { c.Hide(); c.Reset(); }
    }

    /// <summary>
    /// One target per enabled corner of each screen, but only outer corners: ones where the mouse
    /// actually stops, so a fling lands there. A corner where two monitors meet isn't one.
    /// </summary>
    void BuildCorners()
    {
        var s = Settings.Current;
        var screens = Screen.AllScreens;
        var use = s.AllScreens ? screens : screens.Where(x => x.Primary).ToArray();
        // Rebuild when monitors, their scaling or the corner choices change.
        string layout = string.Join(";", screens.Select(x => $"{x.Bounds}@{Native.ScaleAt(x.Bounds.X + 1, x.Bounds.Y + 1)}"))
                        + $"|{s.AllScreens}{s.TopLeft}{s.TopRight}{s.BottomLeft}{s.BottomRight}";
        if (layout == _layout && _corners.Count > 0) return;
        _layout = layout;
        foreach (var c in _corners) c.Dispose();
        _corners.Clear();

        bool OnAny(int x, int y) => screens.Any(sc => sc.Bounds.Contains(x, y));
        foreach (var sc in use)
            foreach (Corner corner in Enum.GetValues<Corner>())
            {
                if (!s.Corner(corner)) continue;
                var b = sc.Bounds;
                int x = corner is Corner.TopLeft or Corner.BottomLeft ? b.Left : b.Right - 1;
                int y = corner is Corner.TopLeft or Corner.TopRight ? b.Top : b.Bottom - 1;
                int dx = corner is Corner.TopLeft or Corner.BottomLeft ? -1 : 1;
                int dy = corner is Corner.TopLeft or Corner.TopRight ? -1 : 1;
                if (OnAny(x + dx, y) || OnAny(x, y + dy)) continue;
                var target = new CornerTarget(b, corner);
                target.Dropped += OnDropped;
                _corners.Add(target);
            }
        Log.Write($"corners: {string.Join(", ", _corners.Select(c => $"{c.Corner}@{c.Screen.Location}"))}");
    }

    static Rectangle WorkArea(CornerTarget c)
    {
        var (x, y) = c.CornerPoint;
        return Screen.FromPoint(new Point(x, y)).WorkingArea;
    }

    // ---- crumple -------------------------------------------------------------------------------

    void OnDropped(CornerTarget target, string[] files)
    {
        HideCorners();
        // Check again at the moment of the drop (the drag may have been long).
        foreach (var f in files)
            if (Bin.WhyNot(f) is { } why)
            {
                _card.ShowProblem("Crumple left it alone", why, WorkArea(target), target.Corner, target.Scale);
                return;
            }

        var area = WorkArea(target);
        var picture = target.TakePicture(files[0]) ?? Paper.Picture(files[0], (int)(96 * target.Scale));
        var show = new Crumpling(target.Screen, target.Corner, target.Scale, picture, files.Length);
        bool landed = false;
        (Batch? batch, string? problem)? result = null;

        void Report()
        {
            if (!landed || result is not { } r) return;
            if (r.batch != null) _card.ShowCrumpled(r.batch, r.problem, area, target.Corner, target.Scale);
            else _card.ShowProblem("Nothing was crumpled", (r.problem ?? "Windows didn't recycle it") + "; it's still there", area, target.Corner, target.Scale);
            RefreshTray();
        }

        show.Landed += () => { landed = true; Report(); };
        show.Finished += () => show.Dispose();
        show.Play();
        Paper.Crinkle();

        // Note where desktop icons sit now (this needs the UI thread), so Undo can put them back there.
        var spots = Desktop.Positions(files.Select(f => Path.GetFullPath(f).TrimEnd('\\')));

        var worker = new Thread(() =>
        {
            var r = Bin.Recycle(files, spots);
            _ui.Post(_ => { result = r; Report(); }, null);
        }) { IsBackground = false, Name = "Crumple recycle" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    void Undo(Batch batch)
    {
        var failed = Bin.Restore(batch);
        if (failed.Count == 0) _card.ShowRestored(batch, _card.Area, _card.Corner, _card.ScaleFactor);
        else _card.ShowProblem("Couldn't put it all back", failed[0], _card.Area, _card.Corner, _card.ScaleFactor);
        RefreshTray();
    }

    void UndoLast()
    {
        if (History.Last() is not { } batch) return;
        var screen = Screen.PrimaryScreen!;
        var corner = Corner.BottomRight;
        float scale = Native.ScaleAt(screen.Bounds.X + 1, screen.Bounds.Y + 1);
        var failed = Bin.Restore(batch);
        if (failed.Count == 0) _card.ShowRestored(batch, screen.WorkingArea, corner, scale);
        else _card.ShowProblem("Couldn't put it all back", failed[0], screen.WorkingArea, corner, scale);
        RefreshTray();
    }

    // ---- commands (a second launch, Crumple.exe --quit / --reload / --undo) -----------------------

    void ListenForCommands()
    {
        Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    // CurrentUserOnly: other users and services on this PC can't connect.
                    using var server = new NamedPipeServerStream(Program.PipeName, PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync();
                    using var reader = new StreamReader(server);
                    string command = (await reader.ReadToEndAsync()).Trim().ToLowerInvariant();
                    Log.Write($"pipe command: {command}");
                    _ui.Post(_ =>
                    {
                        switch (command)
                        {
                            case "quit": ExitThread(); break;
                            case "reload": Settings.Reload(); _layout = ""; RefreshTray(); break;
                            case "undo": UndoLast(); break;
                            case "hello": Hello("Crumple is already running", "It's in the tray, ready for files", 5); break;
                        }
                    }, null);
                }
                catch (Exception ex)
                {
                    Log.Write($"pipe: {ex.Message}");
                    await Task.Delay(500);
                }
            }
        });
    }

    // ---- tray ----------------------------------------------------------------------------------

    void RefreshTray()
    {
        _tray.Text = Settings.Current.Enabled ? "Crumple: drag a file into a corner" : "Crumple (off)";
        var old = _tray.ContextMenuStrip;
        _tray.ContextMenuStrip = BuildMenu();
        old?.Dispose();
    }

    void Change(Action<Settings> change)
    {
        change(Settings.Current);
        Settings.Save(Settings.Current);
        _layout = "";
        RefreshTray();
    }

    ContextMenuStrip BuildMenu()
    {
        var s = Settings.Current;
        var menu = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, ShowCheckMargin = true, Font = MenuFont };
        menu.Items.Add(new ToolStripLabel("Drag a file into a corner to recycle it") { ForeColor = DarkRenderer.Muted });
        menu.Items.Add(new ToolStripMenuItem("On", null, (_, _) => Change(x => x.Enabled = !x.Enabled)) { Checked = s.Enabled });

        var corners = new ToolStripMenuItem("Corners");
        foreach (var (c, name) in new[] { (Corner.TopLeft, "Top left"), (Corner.TopRight, "Top right"), (Corner.BottomLeft, "Bottom left"), (Corner.BottomRight, "Bottom right") })
            corners.DropDownItems.Add(new ToolStripMenuItem(name, null, (_, _) => Change(x => x.SetCorner(c, !x.Corner(c)))) { Checked = s.Corner(c) });
        corners.DropDownItems.Add(new ToolStripSeparator());
        corners.DropDownItems.Add(new ToolStripMenuItem("On every screen", null, (_, _) => Change(x => x.AllScreens = !x.AllScreens)) { Checked = s.AllScreens });
        menu.Items.Add(corners);
        menu.Items.Add(new ToolStripMenuItem("Paper sound", null, (_, _) => Change(x => x.Sound = !x.Sound)) { Checked = s.Sound });
        menu.Items.Add(new ToolStripMenuItem("Start with Windows", null, (_, _) => { Startup.Set(!Startup.Enabled); RefreshTray(); }) { Checked = Startup.Enabled });

        menu.Items.Add(new ToolStripSeparator());
        var last = History.Last();
        menu.Items.Add(new ToolStripMenuItem(last != null ? $"Undo: put back {last.Label}" : "Nothing to undo", null, (_, _) => UndoLast()) { Enabled = last != null });
        menu.Items.Add("Open the Recycle Bin", null, (_, _) => Open("explorer.exe", "shell:RecycleBinFolder"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add($"About Crumple {AppIcon.Version}", null, (_, _) => Open(Program.Website, null));
        menu.Items.Add("Quit Crumple", null, (_, _) => ExitThread());

        foreach (ToolStripItem i in menu.Items)
            if (i is ToolStripMenuItem m) foreach (ToolStripItem d in m.DropDownItems) d.ForeColor = DarkRenderer.Text;
        if (corners.DropDown is ToolStripDropDownMenu dd) { dd.ShowImageMargin = false; dd.ShowCheckMargin = true; }
        menu.Opening += (_, _) => { /* keep "Undo" current */ if (History.Last()?.Label != last?.Label) _ui.Post(_ => RefreshTray(), null); };
        return menu;
    }

    static void Open(string file, string? args)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, args ?? "") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write($"open {file}: {ex.Message}"); }
    }

    protected override void ExitThreadCore()
    {
        _hook.Dispose();
        HideCorners();
        foreach (var c in _corners) c.Dispose();
        _card.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        Log.Write("Crumple quit");
        base.ExitThreadCore();
    }
}

/// <summary>
/// Crumple's icon: a purple rounded tile with a white paper ball, drawn in code. The exe's .ico is made
/// from the same drawing (Crumple.exe --export-icon Crumple.ico) so the two can't drift apart.
/// </summary>
internal static class AppIcon
{
    public static string Version =>
        typeof(AppIcon).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float k = size / 32f;
        using var tile = Style.Round(new RectangleF(1 * k, 1 * k, 30 * k, 30 * k), 8 * k);
        using var purple = new SolidBrush(Style.Accent);
        g.FillPath(purple, tile);
        Crumpling.DrawBall(g, new PointF(16 * k, 16.5f * k), 10.5f * k, 25, 5, 1);
        return bmp;
    }

    /// <summary>The tray icon at the size Windows wants for this screen's scaling.</summary>
    public static Icon Tray()
    {
        int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        using var bmp = Draw(size);
        var handle = bmp.GetHicon();
        using var temp = Icon.FromHandle(handle);
        var icon = (Icon)temp.Clone();
        Native.DestroyIcon(handle);
        return icon;
    }

    /// <summary>Writes a multi-size .ico (PNG-compressed entries, Vista and later).</summary>
    public static void Export(string path)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var pngs = sizes.Select(s =>
        {
            using var bmp = Draw(s);
            using var ms = new MemoryStream();
            bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            return ms.ToArray();
        }).ToArray();
        using var f = File.Create(path);
        using var w = new BinaryWriter(f);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }
}
