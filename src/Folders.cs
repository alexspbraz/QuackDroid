namespace QuackDroid;

/// <summary>Android's folder names, in words a Windows user knows.</summary>
static class Folders
{
    static readonly Dictionary<string, string> Meanings = new()
    {
        ["DCIM"] = L.T("Camera photos and videos"), ["Download"] = L.T("Downloads"), ["Pictures"] = L.T("Pictures and screenshots"), ["Movies"] = L.T("Videos"),
        ["Alarms"] = L.T("Alarm sounds"), ["Notifications"] = L.T("Notification sounds"), ["Recordings"] = L.T("Sound recordings"),
        ["Android"] = L.T("App data"),
    };

    /// <summary>The ones worth a shortcut, at the top of a storage.</summary>
    static IEnumerable<(string Label, string Path)> Common(string root) =>
        [(L.T("Downloads"), Adb.Join(root, "Download")), (L.T("Camera"), Adb.Join(root, "DCIM")), (L.T("Pictures"), Adb.Join(root, "Pictures")),
         (L.T("Videos"), Adb.Join(root, "Movies")), (L.T("Music"), Adb.Join(root, "Music")), (L.T("Documents"), Adb.Join(root, "Documents"))];

    public static IEnumerable<string> CommonPaths(IEnumerable<Place> places) => places.SelectMany(p => Common(p.Path)).Select(x => x.Path);

    /// <summary>Prints the common folders that exist, on every storage.</summary>
    public static string ExistingCommand(IEnumerable<Place> places) =>
        $"for d in {string.Join(' ', places.SelectMany(p => Common(p.Path)).Select(x => Adb.Q(x.Path)))}; do [ -d \"$d\" ] && echo \"$d\"; done; true";

    /// <summary>The common folders of the storage that is open; of internal storage outside any.</summary>
    public static IEnumerable<(string Label, string Path)> Shortcuts(string dir, IEnumerable<Place> places, ICollection<string> existing)
    {
        var common = Common(places.FirstOrDefault(p => Inside(dir, [p]))?.Path ?? "/sdcard").Where(x => existing.Contains(x.Path));
        return Several(places) ? common.Prepend((L.T("All drives"), Drives)) : common;
    }

    static bool IsRoot(string dir, IEnumerable<Place> places) => places.Any(x => x.Path == dir);

    /// <summary>Only at the top of a storage: elsewhere a folder of that name can be anything.</summary>
    public static string Describe(string dir, Entry x, IEnumerable<Place> places) =>
        x.IsDir && IsRoot(dir, places) ? Meanings.GetValueOrDefault(x.Name, "") : "";

    /// <summary>The path of the list of storages, above each of them like "This PC" above the drives. Empty, as on the PC side.</summary>
    public const string Drives = "";

    /// <summary>With one storage there is nothing to list.</summary>
    public static bool Several(IEnumerable<Place> places) => places.Count() > 1;

    /// <summary>Up from the top of a storage leads to the list, never into Android's own folders.</summary>
    public static string Parent(string dir, IEnumerable<Place> places) =>
        dir == Drives ? Drives : !IsRoot(dir, places) ? Adb.Parent(dir) : Several(places) ? Drives : dir;

    /// <summary>The path bar: it starts at the list, named after the device, when there is one.</summary>
    public static List<(string Label, string Path)> Crumbs(string dir, IEnumerable<Place> places, string device)
    {
        if (dir == Drives) return [(device, Drives)];
        var crumbs = Adb.Crumbs(dir, places);
        if (Several(places) && Inside(crumbs[0].Path, places)) crumbs.Insert(0, (device, Drives));
        return crumbs;
    }

    /// <summary>A typed or remembered path. Without a second storage there is no list, so that leads to the only one.</summary>
    public static string Clean(string dir, IEnumerable<Place> places) => dir != Drives ? Adb.Clean(dir) : Several(places) ? Drives : "/sdcard";

    /// <summary>True for a folder whose drive was pulled out, and for the list when one storage remains.</summary>
    public static bool Gone(string dir, IEnumerable<Place> before, IEnumerable<Place> now) =>
        dir == Drives ? !Several(now) : Inside(dir, before) && !Inside(dir, now);

    /// <summary>The list's rows: a drive has free space for a size (-1 when unknown), and no date.</summary>
    public static List<Entry> List(IEnumerable<Place> places) => [.. places.Select(p => new Entry(p.Name, true, p.Total > 0 ? p.Free : -1, default))];

    /// <summary>A storage is listed by its name, which is not its folder's.</summary>
    public static string Join(string dir, string name, IEnumerable<Place> places) =>
        dir != Drives ? Adb.Join(dir, name) : places.FirstOrDefault(p => p.Name == name)?.Path ?? "/sdcard";

    public static bool Inside(string dir, IEnumerable<Place> places) => places.Any(x => dir == x.Path || dir.StartsWith(x.Path + "/"));

    /// <summary>False for a folder on a card that is not in this device: pins are shared by all devices.</summary>
    public static bool Present(string dir, IEnumerable<Place> places) =>
        !dir.StartsWith("/storage/") || dir.StartsWith("/storage/emulated/") || Inside(dir, places);
}
