using System.Text.Json;

namespace QuackDroid;

record Favourite(string Path, bool OnDevice)
{
    public string Name => Path.TrimEnd('/', '\\') is var p && p[(p.LastIndexOfAny(['/', '\\']) + 1)..] is { Length: > 0 } n ? n : Path;
}

/// <summary>What the next start picks up again.</summary>
class Settings
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
    public string PcFolder { get; set; }
    public string DeviceFolder { get; set; }
    /// <summary>Column widths of the two file lists.</summary>
    public Dictionary<string, double> PcColumns { get; set; } = [];
    public Dictionary<string, double> DeviceColumns { get; set; } = [];
    /// <summary>Read from older versions only: now the first of Network.</summary>
    public string WifiAddress { get; set; }
    /// <summary>Addresses connected to over the network, the newest first.</summary>
    public List<string> Network { get; set; } = [];
    public bool Thumbnails { get; set; } = true;
    /// <summary>"png" or "jpg", and the size in percent.</summary>
    public string ShotFormat { get; set; } = "png";
    public int ShotScale { get; set; } = 100;
    public string LastShot { get; set; }
    public string CaptureFolder { get; set; }
    public bool CheckUpdates { get; set; } = true;
    public bool AutoUpdate { get; set; } = true;
    /// <summary>The remote control keeps the device from going to sleep while it is open.</summary>
    public bool KeepAwake { get; set; } = true;
    /// <summary>GitHub repositories ("owner/name") under My apps. The maker's public Android apps are there to start with.</summary>
    public List<string> MyApps { get; set; } = ["alexspbraz/quacktv"];
    /// <summary>0 everywhere below leaves the device's or scrcpy's own choice.</summary>
    public int RecordSide { get; set; }
    public int RecordMbps { get; set; }
    /// <summary>Only scrcpy can limit it.</summary>
    public int RecordFps { get; set; }
    public int MirrorSize { get; set; }
    public int MirrorMbps { get; set; }
    public int MirrorFps { get; set; }
    /// <summary>"System", "Light" or "Dark".</summary>
    public string Theme { get; set; } = "System";
    public string Accent { get; set; } = "Green";
    /// <summary>"System", "en" or the name of a language file, like "pt-PT".</summary>
    public string Language { get; set; } = "System";
    public List<Favourite> Favourites { get; set; } = [];
    /// <summary>Built-in folder buttons the user took away: a PC path, or the folder's name on the device, on whichever storage.</summary>
    public List<Favourite> Hidden { get; set; } = [];
    public string Page { get; set; } = "Home";
    public bool RailCollapsed { get; set; }

    /// <summary>The file was there and could not be read: it must not be written over.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Unreadable { get; private set; }

    public static string Default => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuackDroid", "settings.json");

    /// <summary>Whether the window can go back there: a monitor may be gone, and a size WPF refuses would stop every start.</summary>
    public bool Fits(System.Windows.Rect screens, double minWidth, double minHeight)
    {
        // A window snapped to an edge has an invisible border just outside the screen.
        screens.Inflate(8, 8);
        return Width >= minWidth && Height >= minHeight && Height <= screens.Height
            && screens.Contains(new System.Windows.Rect(Left, Top, Width, 40));
    }

    /// <summary>A missing or damaged file means a fresh start, never a failed one.</summary>
    public static Settings Load(string file)
    {
        try
        {
            var s = JsonSerializer.Deserialize<Settings>(Read(file)) ?? new();
            // A hand-edited file may say null where something belongs.
            s.Favourites = [.. (s.Favourites ?? []).Where(f => f?.Path != null)];
            s.Hidden = [.. (s.Hidden ?? []).Where(f => f?.Path != null)];
            s.Network = Reconnect.Usable(s.Network ?? []);
            s.MyApps = [.. (s.MyApps ?? []).Where(a => a != null && QuackDroid.MyApps.Repo(a) == a)];
            if (s.Network.Count == 0) s.Network = Reconnect.Usable([s.WifiAddress]);
            s.WifiAddress = null;
            s.PcColumns = Columns(s.PcColumns);
            s.DeviceColumns = Columns(s.DeviceColumns);
            // 1e999 reads as infinity, which cannot be written back.
            if (!double.IsFinite(s.Left + s.Top + s.Width + s.Height)) s.Left = s.Top = s.Width = s.Height = 0;
            return s;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new() { Unreadable = File.Exists(file) }; }
        catch (JsonException) { return new(); }
    }

    // A backup or a virus scanner can hold the file for a moment.
    static string Read(string file)
    {
        for (var i = 0; ; i++)
            try { return File.ReadAllText(file); }
            catch (IOException) when (i < 3 && File.Exists(file)) { Thread.Sleep(200); }
    }

    // WPF throws on a negative width.
    static Dictionary<string, double> Columns(Dictionary<string, double> widths) =>
        new((widths ?? []).Where(w => w.Value is >= 60 and <= 10000));

    public void Save(string file)
    {
        if (Unreadable) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            // Written in full before it replaces the old one: a crash or a full disk must not cost the pinned folders.
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(this));
            File.Move(file + ".new", file, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
