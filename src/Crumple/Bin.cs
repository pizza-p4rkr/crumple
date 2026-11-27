using System.Security.Principal;
using System.Text;
using System.Text.Json;
using static Crumple.Native;

namespace Crumple;

/// <summary>
/// One item Crumple put in the Recycle Bin, exactly where it sits there, and (for desktop icons) the spot
/// its icon had on the desktop so Undo can put it back there.
/// </summary>
internal sealed record Crumpled(string Original, string BinItem, string InfoFile, bool IsFolder, int? DeskX = null, int? DeskY = null);

internal sealed record Batch(DateTime When, List<Crumpled> Items)
{
    public string Label => Items.Count == 1 ? Path.GetFileName(Items[0].Original) : $"{Items.Count} items";
}

/// <summary>
/// Everything that touches the user's files. Crumple never deletes anything itself: it asks Windows to
/// move the items to the Recycle Bin (with Windows' own "permanently delete?" warning as a last guard),
/// then finds each item's exact place in the bin so Undo can rename it straight back. If Crumple
/// crashes at any point, the items are simply in the Recycle Bin, restorable the normal way.
/// </summary>
internal static class Bin
{
    static readonly string Sid = WindowsIdentity.GetCurrent().User?.Value ?? "";

    // ---- what may be crumpled ------------------------------------------------------------------

    /// <summary>Why this path must be left alone, or null when it's fine to recycle.</summary>
    public static string? WhyNot(string path)
    {
        string full;
        try { full = Trim(Path.GetFullPath(path)); }
        catch { return "that isn't a normal file path"; }
        string name = Path.GetFileName(full);
        if (name.Length == 0) name = full;

        if (full.StartsWith(@"\\")) return $"{name} is on a network share, which has no Recycle Bin";
        string root = Path.GetPathRoot(full) ?? "";
        if (Same(full, root)) return $"{full} is a whole drive";
        try
        {
            var drive = new DriveInfo(root);
            if (drive.DriveType == DriveType.Removable) return $"{name} is on a removable drive, which has no Recycle Bin";
            if (drive.DriveType != DriveType.Fixed) return $"{name} is on a drive without a Recycle Bin";
        }
        catch { return $"{name} is on a drive Crumple can't check"; }

        if (!File.Exists(full) && !Directory.Exists(full)) return $"{name} isn't there any more";
        if (full.Contains(@"\$Recycle.Bin", StringComparison.OrdinalIgnoreCase)) return $"{name} is already in the Recycle Bin";
        if (full.Contains(@"\System Volume Information", StringComparison.OrdinalIgnoreCase)) return $"{name} belongs to Windows";

        var (systemTrees, keptFolders) = Folders;
        foreach (var sys in systemTrees)
            if (Same(full, sys) || Under(full, sys)) return $"{name} is part of Windows or an installed program";
        foreach (var keep in keptFolders)
            if (Same(full, keep) || Under(keep, full)) return $"{name} is one of your main folders";

        string exe = Environment.ProcessPath ?? "";
        if (exe.Length > 0 && Under(exe, full)) return $"{name} holds Crumple itself";

        try
        {
            var attrs = File.GetAttributes(full);
            if ((attrs & FileAttributes.System) != 0) return $"{name} is marked as a system item";
        }
        catch { return $"{name} can't be read"; }
        return null;
    }

    // The protected folders, looked up once per drag (RefreshFolders) instead of once per file per check.
    static (string[] systemTrees, string[] keptFolders)? _folders;
    static (string[] systemTrees, string[] keptFolders) Folders => _folders ??= LookUpFolders();

    /// <summary>Look the protected folders up again (they can be moved while Crumple runs).</summary>
    public static void RefreshFolders() => _folders = LookUpFolders();

    static (string[], string[]) LookUpFolders()
    {
        static string[] Paths(IEnumerable<string?> ps) =>
            ps.Where(p => !string.IsNullOrEmpty(p)).Select(p => Trim(p!)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

        var system = Paths(new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
                                   Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData }
                           .Select(Special));

        // Folders never crumpled themselves (nor anything that contains them), wherever they've been moved to.
        string home = Special(Environment.SpecialFolder.UserProfile);
        var kept = Paths(new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Desktop,
                                 Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
                                 Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic,
                                 Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.ApplicationData,
                                 Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.CommonDesktopDirectory }
                         .Select(Special)
                         .Append(KnownFolder(DownloadsId) ?? Path.Combine(home, "Downloads"))
                         .Append(Path.Combine(home, "OneDrive"))
                         .Append(Environment.GetEnvironmentVariable("OneDrive"))
                         .Append(Environment.GetEnvironmentVariable("OneDriveConsumer"))
                         .Append(Environment.GetEnvironmentVariable("OneDriveCommercial")));
        return (system, kept);
    }

    static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

    /// <summary>Where a known folder really is now (Downloads can be moved to another drive), or null.</summary>
    static string? KnownFolder(Guid id)
    {
        try
        {
            if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) != 0) return null;
            try { return System.Runtime.InteropServices.Marshal.PtrToStringUni(p); }
            finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(p); }
        }
        catch { return null; }
    }

    static string Trim(string p) => p.Length > 3 ? p.TrimEnd('\\') : p;
    static bool Same(string a, string b) => string.Equals(Trim(a), Trim(b), StringComparison.OrdinalIgnoreCase);
    /// <summary>Is <paramref name="inner"/> strictly inside <paramref name="outer"/>?</summary>
    static bool Under(string inner, string outer) =>
        inner.StartsWith(Trim(outer).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) && !Same(inner, outer);

    // ---- recycling -----------------------------------------------------------------------------

    /// <summary>
    /// Move these to the Recycle Bin and find where each one landed. Runs on its own thread (Windows may
    /// show its own dialog, e.g. a file in use). Never throws.
    /// </summary>
    public static (Batch? batch, string? problem) Recycle(string[] paths, IReadOnlyDictionary<string, Point>? desktopSpots = null)
    {
        var full = paths.Select(p => Trim(Path.GetFullPath(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var started = DateTime.UtcNow.AddSeconds(-2);
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = string.Join('\0', full) + "\0\0",
            // ALLOWUNDO = Recycle Bin. WANTNUKEWARNING: if Windows ever can't recycle something (too big for
            // the bin, bin turned off) it asks before deleting for good instead of silently doing it.
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_WANTNUKEWARNING),
        };
        int rc;
        try { rc = SHFileOperation(ref op); }
        catch (Exception ex) { return (null, ex.Message); }

        var items = new List<Crumpled>();
        var missing = new List<string>();
        foreach (var p in full)
        {
            if (File.Exists(p) || Directory.Exists(p)) continue;   // left where it was (skipped or cancelled)
            if (Find(p, started) is { } c)
                items.Add(desktopSpots != null && desktopSpots.TryGetValue(p, out var spot) ? c with { DeskX = spot.X, DeskY = spot.Y } : c);
            else missing.Add(p);
        }
        foreach (var m in missing) Log.Write($"recycled but not found in the bin: {m}");

        string? problem = null;
        if (op.fAnyOperationsAborted || rc != 0)
            problem = items.Count == 0 ? "Windows didn't recycle it" : "Some items were left where they were";
        else if (missing.Count > 0)
            problem = "It's in the Recycle Bin, but Undo couldn't find it there";
        if (items.Count == 0) return (null, problem ?? "Nothing was recycled");

        var batch = new Batch(DateTime.Now, items);
        History.Add(batch);
        foreach (var c in items) Log.Write($"crumpled {c.Original} -> {c.BinItem}");
        return (batch, problem);
    }

    /// <summary>Find a just-recycled item: the newest $I record in that drive's bin naming this path.</summary>
    static Crumpled? Find(string original, DateTime since)
    {
        try
        {
            string bin = Path.Combine(Path.GetPathRoot(original)!, "$Recycle.Bin", Sid);
            var hits = new DirectoryInfo(bin).EnumerateFiles("$I*")
                .Where(f => f.LastWriteTimeUtc >= since)
                .Select(f => (info: f, rec: ReadInfo(f.FullName)))
                .Where(x => x.rec is { } r && Same(r.path, original))
                .OrderByDescending(x => x.rec!.Value.deleted)
                .ToList();
            foreach (var (info, _) in hits)
            {
                string item = Path.Combine(bin, "$R" + info.Name[2..]);
                if (File.Exists(item)) return new Crumpled(original, item, info.FullName, false);
                if (Directory.Exists(item)) return new Crumpled(original, item, info.FullName, true);
            }
        }
        catch (Exception ex) { Log.Write($"looking in the bin for {original}: {ex.Message}"); }
        return null;
    }

    /// <summary>A $I file: version, size, deletion time, original path.</summary>
    static (string path, DateTime deleted)? ReadInfo(string file)
    {
        try
        {
            var b = File.ReadAllBytes(file);
            if (b.Length < 28) return null;
            long version = BitConverter.ToInt64(b, 0);
            var when = DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 16));
            string path = version >= 2
                ? Encoding.Unicode.GetString(b, 28, Math.Min(BitConverter.ToInt32(b, 24) * 2, b.Length - 28))
                : Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24));
            return (path.TrimEnd('\0'), when);
        }
        catch { return null; }
    }

    // ---- undo ----------------------------------------------------------------------------------

    /// <summary>
    /// Put a batch back. Returns what couldn't be restored (empty when everything is back). Desktop icons
    /// are put back on their old spot as Explorer notices them.
    /// </summary>
    public static List<string> Restore(Batch batch)
    {
        var failed = new List<string>();
        foreach (var c in batch.Items)
        {
            try
            {
                string target = RestoreOne(c);
                if (c.DeskX is int x && c.DeskY is int y) Desktop.PlaceWhenItAppears(target, new Point(x, y));
            }
            catch (Exception ex)
            {
                Log.Write($"undo {c.Original}: {ex.Message}");
                failed.Add($"{Path.GetFileName(c.Original)}: {ex.Message}");
            }
        }
        if (failed.Count == 0) History.Remove(batch);
        return failed;
    }

    /// <summary>Move one item back out of the bin; returns where it landed.</summary>
    static string RestoreOne(Crumpled c)
    {
        bool there = c.IsFolder ? Directory.Exists(c.BinItem) : File.Exists(c.BinItem);
        if (!there) throw new IOException("it's no longer in the Recycle Bin");
        if (ReadInfo(c.InfoFile) is not { } rec || !Same(rec.path, c.Original))
            throw new IOException("its Recycle Bin record changed");

        string target = c.Original;
        if (File.Exists(target) || Directory.Exists(target)) target = FreeName(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (c.IsFolder) Directory.Move(c.BinItem, target);
        else File.Move(c.BinItem, target);
        try { File.Delete(c.InfoFile); } catch (Exception ex) { Log.Write($"left {c.InfoFile}: {ex.Message}"); }

        SHChangeNotify(c.IsFolder ? SHCNE_MKDIR : SHCNE_CREATE, SHCNF_PATHW, target, IntPtr.Zero);
        SHChangeNotify(SHCNE_UPDATEDIR, SHCNF_PATHW, Path.GetDirectoryName(c.InfoFile), IntPtr.Zero);
        Log.Write($"put back {target}");
        return target;
    }

    /// <summary>"report.pdf" is taken again → "report (restored).pdf", then "(restored 2)" …</summary>
    static string FreeName(string path)
    {
        string dir = Path.GetDirectoryName(path)!, stem = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            string p = Path.Combine(dir, $"{stem} (restored{(i > 1 ? " " + i : "")}){ext}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }

    public static bool StillInBin(Batch b) => b.Items.Any(c => File.Exists(c.BinItem) || Directory.Exists(c.BinItem));
}

/// <summary>The last few crumples, kept in %APPDATA%\Crumple\history.json so "Undo last" survives a restart.</summary>
internal static class History
{
    static readonly string FilePath = Path.Combine(Settings.Dir, "history.json");
    static readonly object Gate = new();
    static List<Batch>? _items;

    static List<Batch> Items
    {
        get
        {
            if (_items != null) return _items;
            try
            {
                _items = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<List<Batch>>(File.ReadAllText(FilePath), Settings.Opts) ?? new()
                    : new();
            }
            catch { _items = new(); }
            return _items;
        }
    }

    public static void Add(Batch b) { lock (Gate) { Items.Add(b); if (Items.Count > 20) Items.RemoveAt(0); Save(); } }
    public static void Remove(Batch b) { lock (Gate) { Items.Remove(b); Save(); } }

    /// <summary>The most recent batch that's still in the Recycle Bin.</summary>
    public static Batch? Last()
    {
        lock (Gate) return Items.LastOrDefault(Bin.StillInBin);
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Items, Settings.Opts));
        }
        catch (Exception ex) { Log.Write($"couldn't save history: {ex.Message}"); }
    }
}
