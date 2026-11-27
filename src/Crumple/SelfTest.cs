#if DEBUG
namespace Crumple;

/// <summary>
/// Debug builds only (never in the release): crumple and un-crumple a throwaway file on the desktop and
/// check its icon comes back to the same spot. Results go to crumple.log.
///   Crumple.exe --selftest-desktop
/// </summary>
internal static class SelfTest
{
    public static void DesktopUndo()
    {
        string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string file = Path.Combine(desk, "crumple-selftest.txt");
        void Pump(int ms) { var end = DateTime.Now.AddMilliseconds(ms); while (DateTime.Now < end) { Application.DoEvents(); Thread.Sleep(30); } }
        try
        {
            File.WriteAllText(file, "Crumple desktop self-test. Safe to delete.");
            Native.SHChangeNotify(0x2 /* SHCNE_CREATE */, 5, file, IntPtr.Zero);

            // Wait for Explorer to show it, then move it to a distinctive spot.
            Point? before = null;
            for (int i = 0; i < 40 && before == null; i++) { Pump(100); if (Desktop.Positions(new[] { file }).TryGetValue(file, out var p)) before = p; }
            if (before == null) { Log.Write("SELFTEST: test file never appeared on the desktop"); return; }
            var target = new Point(before.Value.X + 300, before.Value.Y + 200);
            Desktop.TryPlace(file, target);
            Pump(400);
            var spots = Desktop.Positions(new[] { file });
            Log.Write($"SELFTEST: placed at {spots[file]} (asked {target})");

            var (batch, problem) = Bin.Recycle(new[] { file }, spots);
            if (batch == null) { Log.Write($"SELFTEST: recycle failed: {problem}"); return; }
            Pump(800);
            var failed = Bin.Restore(batch);
            if (failed.Count > 0) { Log.Write($"SELFTEST: restore failed: {failed[0]}"); return; }
            Pump(2500);   // let the placing timer do its work

            var after = Desktop.Positions(new[] { file });
            bool same = after.TryGetValue(file, out var a) && Math.Abs(a.X - spots[file].X) <= 2 && Math.Abs(a.Y - spots[file].Y) <= 2;
            Log.Write($"SELFTEST: {(same ? "PASS" : "FAIL")} before {spots[file]} after {(after.ContainsKey(file) ? after[file].ToString() : "missing")}");
        }
        catch (Exception ex) { Log.Write($"SELFTEST: crashed: {ex}"); }
        finally
        {
            try { File.Delete(file); Native.SHChangeNotify(0x4 /* SHCNE_DELETE */, 5, file, IntPtr.Zero); } catch { }
        }
    }
}
#endif
