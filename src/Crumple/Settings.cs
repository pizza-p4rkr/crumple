using System.Text.Json;

namespace Crumple;

/// <summary>%APPDATA%\Crumple\settings.json, a flat object. Edit it by hand and send "reload" (Crumple.exe --reload) to apply.</summary>
internal sealed class Settings
{
    /// <summary>Crumple is on: corners catch files while a file is being dragged.</summary>
    public bool Enabled { get; set; } = true;
    public bool TopLeft { get; set; } = true;
    public bool TopRight { get; set; } = true;
    public bool BottomLeft { get; set; } = true;
    public bool BottomRight { get; set; } = true;
    /// <summary>Corners on every monitor (only the outer ones, where the mouse stops); false = the main monitor only.</summary>
    public bool AllScreens { get; set; } = true;
    /// <summary>A soft paper crinkle (never while a game or video is full screen).</summary>
    public bool Sound { get; set; } = true;
    /// <summary>How long the Undo card stays up.</summary>
    public int CardSeconds { get; set; } = 8;
    /// <summary>The first-run welcome card has been shown.</summary>
    public bool Welcomed { get; set; }

    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Crumple");
    public static string FilePath => Path.Combine(Dir, "settings.json");

    internal static readonly JsonSerializerOptions Opts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Settings Current { get; private set; } = Load();

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return Clean(JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Opts) ?? new());
        }
        catch (Exception ex) { Log.Write($"settings unreadable, using defaults: {ex.Message}"); }
        var fresh = new Settings();
        Save(fresh);
        return fresh;
    }

    public static void Reload() => Current = Load();

    public static void Save(Settings s)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(s, Opts));
        }
        catch (Exception ex) { Log.Write($"couldn't save settings: {ex.Message}"); }
    }

    static Settings Clean(Settings s)
    {
        s.CardSeconds = Math.Clamp(s.CardSeconds, 3, 60);
        return s;
    }

    public bool Corner(Corner c) => c switch
    {
        Crumple.Corner.TopLeft => TopLeft,
        Crumple.Corner.TopRight => TopRight,
        Crumple.Corner.BottomLeft => BottomLeft,
        _ => BottomRight,
    };

    public void SetCorner(Corner c, bool on)
    {
        switch (c)
        {
            case Crumple.Corner.TopLeft: TopLeft = on; break;
            case Crumple.Corner.TopRight: TopRight = on; break;
            case Crumple.Corner.BottomLeft: BottomLeft = on; break;
            default: BottomRight = on; break;
        }
    }
}

internal enum Corner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>%APPDATA%\Crumple\crumple.log. Stays small: past 512 KB it becomes crumple.old.log and starts over.</summary>
internal static class Log
{
    const long MaxBytes = 512 * 1024;
    static readonly object Gate = new();
    static readonly string FilePath = Path.Combine(Settings.Dir, "crumple.log");

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Settings.Dir);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(FilePath, Path.Combine(Settings.Dir, "crumple.old.log"), overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
