using System.Runtime.InteropServices;

namespace Crumple;

/// <summary>
/// Where icons sit on the desktop. Crumple notes a desktop item's spot before crumpling it, and after
/// Undo puts it back on that spot (otherwise Explorer drops a restored file into the first free slot).
/// Uses the desktop's own shell view (IFolderView), the same interface Explorer uses to place icons.
/// Every call is best effort: if anything fails, the file is still restored, just not repositioned.
/// </summary>
internal static class Desktop
{
    /// <summary>Spots (in the desktop view's own coordinates) of the given paths that are desktop icons.</summary>
    public static Dictionary<string, Point> Positions(IEnumerable<string> paths)
    {
        var want = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var view = View();
            if (view == null) return found;
            foreach (var (path, pidl) in Items(view))
            {
                try
                {
                    if (want.Contains(path) && view.GetItemPosition(pidl, out var pt) == 0) found[path] = new Point(pt.X, pt.Y);
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
        }
        catch (Exception ex) { Log.Write($"desktop positions: {ex.Message}"); }
        return found;
    }

    /// <summary>
    /// Put a just-restored desktop item back on its spot. Explorer only notices the restored file a moment
    /// later, so this keeps looking for it for up to ~2 seconds.
    /// </summary>
    public static void PlaceWhenItAppears(string path, Point spot)
    {
        int tries = 0;
        var timer = new System.Windows.Forms.Timer { Interval = 100 };
        timer.Tick += (_, _) =>
        {
            tries++;
            bool done = TryPlace(path, spot);
            if (done || tries >= 20)
            {
                timer.Stop();
                timer.Dispose();
                Log.Write(done ? $"put {Path.GetFileName(path)} back on its desktop spot" : $"couldn't find {Path.GetFileName(path)} on the desktop to place it");
            }
        };
        timer.Start();
    }

    internal static bool TryPlace(string path, Point spot)
    {
        try
        {
            var view = View();
            if (view == null) return false;
            foreach (var (p, pidl) in Items(view))
            {
                try
                {
                    if (!string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) continue;
                    var pidls = new[] { pidl };
                    var pts = new[] { new Native.POINT(spot.X, spot.Y) };
                    return view.SelectAndPositionItems(1, pidls, pts, SVSI_POSITIONITEM) == 0;
                }
                finally { Marshal.FreeCoTaskMem(pidl); }
            }
        }
        catch (Exception ex) { Log.Write($"desktop place: {ex.Message}"); }
        return false;
    }

    /// <summary>Each desktop item's file-system path and its (caller-freed) item ID.</summary>
    static IEnumerable<(string path, IntPtr pidl)> Items(IFolderView view)
    {
        if (view.ItemCount(SVGIO_ALLVIEW, out int count) != 0) yield break;
        for (int i = 0; i < count; i++)
        {
            if (view.Item(i, out var pidl) != 0 || pidl == IntPtr.Zero) continue;
            // The desktop view's folder is the root of the shell namespace, so its item IDs are absolute.
            string? path = null;
            if (SHGetNameFromIDList(pidl, SIGDN_FILESYSPATH, out var name) == 0)
            {
                path = Marshal.PtrToStringUni(name);
                Marshal.FreeCoTaskMem(name);
            }
            if (path == null) { Marshal.FreeCoTaskMem(pidl); continue; }
            yield return (path, pidl);
        }
    }

    /// <summary>The desktop's shell view, found the documented way (ShellWindows → the desktop's browser).</summary>
    static IFolderView? View()
    {
        var type = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
        if (type == null || Activator.CreateInstance(type) is not IShellWindows windows) return null;
        object loc = CSIDL_DESKTOP, root = null!;
        var disp = windows.FindWindowSW(ref loc, ref root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
        if (disp is not IServiceProvider sp) return null;
        var sid = SID_STopLevelBrowser; var iid = typeof(IShellBrowser).GUID;
        if (sp.QueryService(ref sid, ref iid, out var browserObj) != 0 || browserObj is not IShellBrowser browser) return null;
        if (browser.QueryActiveShellView(out var shellView) != 0 || shellView == null) return null;
        return shellView as IFolderView;
    }

    // ---- interop -----------------------------------------------------------------------------

    const int CSIDL_DESKTOP = 0, SWC_DESKTOP = 8, SWFO_NEEDDISPATCH = 1;
    const uint SVGIO_ALLVIEW = 2, SVSI_POSITIONITEM = 0x80;
    const int SIGDN_FILESYSPATH = unchecked((int)0x80058000);
    static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");

    [DllImport("shell32.dll")]
    static extern int SHGetNameFromIDList(IntPtr pidl, int sigdn, out IntPtr name);

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item([MarshalAs(UnmanagedType.Struct)] object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        void Register([MarshalAs(UnmanagedType.IDispatch)] object disp, int hwnd, int swClass, out int cookie);
        void RegisterPending(int threadId, [MarshalAs(UnmanagedType.Struct)] ref object loc, [MarshalAs(UnmanagedType.Struct)] ref object root, int swClass, out int cookie);
        void Revoke(int cookie);
        void OnNavigate(int cookie, [MarshalAs(UnmanagedType.Struct)] ref object loc);
        void OnActivated(int cookie, bool active);
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object loc, [MarshalAs(UnmanagedType.Struct)] ref object root, int swClass, out int hwnd, int options);
        void OnCreated(int cookie, [MarshalAs(UnmanagedType.IUnknown)] object punk);
        void ProcessAttachDetach(bool attach);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? obj);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        // IOleWindow
        [PreserveSig] int GetWindow(out IntPtr hwnd);
        [PreserveSig] int ContextSensitiveHelp(bool enter);
        // IShellBrowser
        [PreserveSig] int InsertMenusSB(IntPtr menu, IntPtr widths);
        [PreserveSig] int SetMenuSB(IntPtr menu, IntPtr olemenu, IntPtr active);
        [PreserveSig] int RemoveMenusSB(IntPtr menu);
        [PreserveSig] int SetStatusTextSB(IntPtr text);
        [PreserveSig] int EnableModelessSB(bool enable);
        [PreserveSig] int TranslateAcceleratorSB(IntPtr msg, short id);
        [PreserveSig] int BrowseObject(IntPtr pidl, uint flags);
        [PreserveSig] int GetViewStateStream(uint mode, out IntPtr stream);
        [PreserveSig] int GetControlWindow(uint id, out IntPtr hwnd);
        [PreserveSig] int SendControlMsg(uint id, uint msg, IntPtr w, IntPtr l, out IntPtr ret);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out object? view);
        [PreserveSig] int OnViewWindowActive(IntPtr view);
        [PreserveSig] int SetToolbarItems(IntPtr buttons, uint count, uint flags);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint mode);
        [PreserveSig] int SetCurrentViewMode(uint mode);
        [PreserveSig] int GetFolder(ref Guid riid, out IntPtr folder);
        [PreserveSig] int Item(int index, out IntPtr pidl);
        [PreserveSig] int ItemCount(uint flags, out int count);
        [PreserveSig] int Items(uint flags, ref Guid riid, out IntPtr items);
        [PreserveSig] int GetSelectionMarkedItem(out int item);
        [PreserveSig] int GetFocusedItem(out int item);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out Native.POINT pt);
        [PreserveSig] int GetSpacing(ref Native.POINT pt);
        [PreserveSig] int GetDefaultSpacing(out Native.POINT pt);
        [PreserveSig] int GetAutoArrange();
        [PreserveSig] int SelectItem(int item, uint flags);
        [PreserveSig] int SelectAndPositionItems(uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls,
            [MarshalAs(UnmanagedType.LPArray)] Native.POINT[] pts, uint flags);
    }
}
