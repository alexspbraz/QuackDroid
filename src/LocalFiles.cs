using System.Runtime.InteropServices;

namespace QuackDroid;

/// <summary>The PC side. "" is the list of drives, the parent of every drive root.</summary>
static class LocalFiles
{
    public static string Parent(string dir) => dir.Length == 0 ? "" : Path.GetDirectoryName(dir) ?? "";

    /// <summary>What was typed, as a full path; relative to dir.</summary>
    public static string Clean(string typed, string dir)
    {
        typed = typed.Trim(' ', '"');
        if (typed.Length == 0 || typed.Equals(Root, StringComparison.CurrentCultureIgnoreCase) || typed.Equals("This PC", StringComparison.OrdinalIgnoreCase)) return "";
        // On its own, "C:" would mean that drive's current folder.
        if (typed.Length == 2 && typed[1] == ':') typed += "\\";
        return Path.TrimEndingDirectorySeparator(dir.Length == 0 ? Path.GetFullPath(typed) : Path.GetFullPath(typed, dir));
    }

    static string Root => L.T("This PC");

    /// <summary>\\server\share of a network path, or null when it is not one.</summary>
    public static string ShareRoot(string path) =>
        path.StartsWith(@"\\") && path.Split('\\', StringSplitOptions.RemoveEmptyEntries) is [var server, var share, ..] && server is not ("?" or ".") ? $@"\\{server}\{share}" : null;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NetResource
    {
        public int Scope, Type, DisplayType, Usage;
        public string LocalName, RemoteName, Comment, Provider;
    }

    static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".com", ".scr", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta", ".lnk", ".url", ".reg", ".jar", ".cpl", ".dll", ".msc", ".pif", ".iso", ".img",
        ".docm", ".xlsm", ".pptm", ".doc", ".xls", ".ppt", ".docx", ".xlsx", ".pptx",
        ".py", ".pyw", ".wsh", ".chm", ".application", ".appref-ms", ".msp", ".msu", ".jnlp", ".diagcab", ".xll", ".xlam", ".xlsb", ".xltm", ".xla", ".dotm", ".potm", ".ppsm", ".ppam", ".rtf",
        ".vhd", ".vhdx", ".website", ".library-ms", ".search-ms", ".settingcontent-ms", ".appinstaller", ".msix", ".msixbundle", ".appx", ".appxbundle",
    };

    /// <summary>Whether opening it on this PC could run something.</summary>
    public static bool CanRun(string name) => Programs.Contains(Path.GetExtension(name));

    // Only these are opened straight from a device: Windows runs too many kinds of file to list the bad ones.
    static readonly HashSet<string> Harmless = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".mp4", ".mkv", ".mov", ".avi", ".webm", ".mp3", ".m4a", ".ogg", ".opus", ".wav", ".flac", ".aac", ".pdf", ".txt", ".log",
    };

    public static bool CanOpen(string name) => Harmless.Contains(Path.GetExtension(name));

    /// <summary>As a browser does for a download, so that Windows asks before running it. Best effort: FAT32 cannot hold the mark.</summary>
    /// <param name="name">What the file will be called.</param>
    public static void MarkFromOutside(string file, string name, bool always = false)
    {
        if (!always && !CanRun(name)) return;
        try
        {
            var written = File.GetLastWriteTime(file);
            File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            File.SetLastWriteTime(file, written);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    [DllImport("mpr", CharSet = CharSet.Unicode, EntryPoint = "WNetAddConnection3W")]
    static extern int AddConnection(nint window, ref NetResource resource, string password, string user, int flags);

    /// <summary>Lets Windows ask for the share's password if it needs one. Anything but a cancel is left to the listing to report.</summary>
    public static void Connect(string root, nint window)
    {
        if (Directory.Exists(root)) return;
        var resource = new NetResource { Type = 1, RemoteName = root };
        // 8 is CONNECT_INTERACTIVE, 1223 is ERROR_CANCELLED.
        if (AddConnection(window, ref resource, null, null, 8) == 1223) throw new OperationCanceledException();
    }

    /// <summary>The folders above and including dir, starting at the list of drives.</summary>
    public static List<(string Label, string Path)> Crumbs(string dir)
    {
        var list = new List<(string, string)>();
        for (var at = dir; at.Length > 0; at = Parent(at)) list.Insert(0, (Path.GetFileName(at) is { Length: > 0 } n ? n : at.TrimEnd('\\'), at));
        list.Insert(0, (Root, ""));
        return list;
    }

    /// <summary>The places File Explorer puts one click away; only those that exist.</summary>
    public static IEnumerable<(string Label, string Path)> Common()
    {
        static string Of(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        (string, string)[] all =
        [
            (L.T("Desktop"), Of(Environment.SpecialFolder.DesktopDirectory)), (L.T("Downloads"), Downloads()),
            (L.T("Documents"), Of(Environment.SpecialFolder.MyDocuments)), (L.T("Pictures"), Of(Environment.SpecialFolder.MyPictures)),
            (L.T("Videos"), Of(Environment.SpecialFolder.MyVideos)), (L.T("Music"), Of(Environment.SpecialFolder.MyMusic)),
        ];
        // "" is the list of drives.
        return all.Where(x => x.Item2.Length > 0 && Directory.Exists(x.Item2)).Prepend((Root, ""));
    }

    // Can be moved to another drive, and .NET has no name for it.
    static string Downloads() =>
        Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders", "{374DE290-123F-4565-9164-39C4925E467B}", null) as string
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>False for removable and network drives. A fixed one can still have its bin turned off: Delete covers that.</summary>
    public static bool HasRecycleBin(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))).DriveType == DriveType.Fixed; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileOperation
    {
        public nint Window;
        public uint Function;
        public string From, To;
        public ushort Flags;
        public int Aborted;
        public nint Names;
        public string Title;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    static extern int FileOperate(ref FileOperation operation);

    /// <summary>With bin, Windows asks before destroying anything the Recycle Bin cannot take.
    /// The shell directly, because FileSystem.DeleteFile destroys such items without a word.</summary>
    public static void Delete(string path, bool bin, nint window = 0)
    {
        Own(path);
        // Silent, no confirmation, and never the "x_files" folder that Windows ties to "x.html".
        const ushort quiet = 0x4 | 0x10 | 0x2000, undo = 0x40, warnIfDestroyed = 0x4000;
        // The list of paths ends with an empty one.
        var o = new FileOperation { Window = window, Function = 3, From = Path.GetFullPath(path) + "\0", Flags = (ushort)(bin ? quiet | undo | warnIfDestroyed : quiet) };
        var code = FileOperate(ref o);
        if (o.Aborted != 0) throw new OperationCanceledException();
        if (code != 0 || Path.Exists(path)) throw new IOException(L.T("“{0}” could not be deleted (code {1}).", Path.GetFileName(path), code));
    }

    /// <summary>Windows drops a dot or space at the end of a name, so "a." would change "a" instead.</summary>
    static void Own(string path)
    {
        if (!Plan.ValidOnWindows(Path.GetFileName(path))) throw new IOException(L.T("“{0}” has a name Windows cannot handle safely. It was not touched.", Path.GetFileName(path)));
    }

    /// <summary>A path for a new name in dir; refuses names Windows cannot hold.</summary>
    static string Named(string dir, string name) =>
        dir.Length > 0 && Plan.ValidOnWindows(name) ? Path.Combine(dir, name) : throw new IOException(L.T("Windows does not allow that name."));

    public static void MakeFolder(string dir, string name)
    {
        var path = Named(dir, name);
        if (Path.Exists(path)) throw new IOException(L.T("That name already exists."));
        Directory.CreateDirectory(path);
    }

    public static void Rename(string dir, string from, string to)
    {
        var (a, b) = (Path.Combine(dir, from), Named(dir, to));
        Own(a);
        // Changing only the case names the same item, which is fine.
        if (!from.Equals(to, StringComparison.OrdinalIgnoreCase) && Path.Exists(b)) throw new IOException(L.T("That name already exists."));
        if (Directory.Exists(a)) Directory.Move(a, b);
        else File.Move(a, b);
    }

    // A drive can vanish between two questions; it must not hide the others.
    static Entry Drive(DriveInfo d)
    {
        try { return d.IsReady ? new(d.Name, true, d.AvailableFreeSpace, default) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Network folders Windows already knows that have no drive letter: Explorer's network locations and Quick access.
    /// Names only, without asking the server: an absent one must not hold up the list.</summary>
    static IEnumerable<string> Shares()
    {
        List<string> found = [];
        try
        {
            dynamic script = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            var places = Environment.GetFolderPath(Environment.SpecialFolder.NetworkShortcuts);
            if (Directory.Exists(places))
                foreach (var link in Directory.GetFiles(places, "*.lnk", SearchOption.AllDirectories))
                    found.Add((string)script.CreateShortcut(link).TargetPath);
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
            foreach (var item in shell.Namespace("shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}").Items())
                if ((bool)item.IsFolder) found.Add((string)item.Path);
        }
        // Extra rows only: whatever Windows' shell objects do, the drives must still be listed.
        catch (Exception) { }
        // One row for each share: folders inside it are a click away.
        return found.Where(p => p != null).Select(ShareRoot).Where(r => r != null).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>For drives, Size is the free space and Modified is not set. Network folders among them have no size.</summary>
    public static List<Entry> List(string dir)
    {
        if (dir.Length == 0)
            return [.. DriveInfo.GetDrives().Select(Drive).Where(d => d != null), .. Shares().Select(p => new Entry(p, true, -1, default))];
        return [.. new DirectoryInfo(dir).EnumerateFileSystemInfos()
            .Where(i => (i.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
            .Select(i => new Entry(i.Name, i is DirectoryInfo, i is FileInfo f ? f.Length : 0, i.LastWriteTime))];
    }
}

class LocalSide : ISide
{
    static long Seconds(FileSystemInfo i) => new DateTimeOffset(i.LastWriteTimeUtc).ToUnixTimeSeconds();

    public string NameOf(string path) => Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
    public string Join(string dir, string rel) => Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));

    public Task<(List<Node>, List<string>)> Tree(string path, CancellationToken ct)
    {
        List<Node> nodes = [];
        List<string> errors = [];
        if (File.Exists(path)) nodes.Add(new("", false, new FileInfo(path).Length, Seconds(new FileInfo(path))));
        else if (Directory.Exists(path)) Walk(new DirectoryInfo(path), "");
        return Task.FromResult((nodes, errors));

        // By hand: the built-in recursion hides unreadable folders and follows junctions.
        void Walk(DirectoryInfo dir, string rel)
        {
            ct.ThrowIfCancellationRequested();
            nodes.Add(new(rel, true, 0));
            try
            {
                foreach (var i in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
                {
                    var child = rel.Length == 0 ? i.Name : rel + "/" + i.Name;
                    if (Extras.IsLink(i)) errors.Add(L.T("{0} (link, not followed)", i.FullName));
                    else if (i is DirectoryInfo d) Walk(d, child);
                    else nodes.Add(new(child, false, ((FileInfo)i).Length, Seconds(i)));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { errors.Add(ex.Message); }
        }
    }

    public Task<Node> Stat(string path, CancellationToken ct)
    {
        try
        {
            // GetAttributes throws for "cannot tell", unlike File.Exists which answers false.
            var dir = (File.GetAttributes(path) & FileAttributes.Directory) != 0;
            return Task.FromResult(new Node("", dir, dir ? 0 : new FileInfo(path).Length, Seconds(new FileInfo(path))));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return Task.FromResult<Node>(null); }
    }

    public Task MakeDirs(IReadOnlyList<string> paths, CancellationToken ct)
    {
        foreach (var path in paths) Directory.CreateDirectory(path);
        return Task.CompletedTask;
    }

    public Task Remove(string file, CancellationToken ct)
    {
        File.Delete(file);
        return Task.CompletedTask;
    }

    public Task Move(string from, string to, bool replace, CancellationToken ct)
    {
        File.Move(from, to, replace);
        return Task.CompletedTask;
    }

    // Not DriveInfo: it does not take \\server\share folders.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetDiskFreeSpaceExW(string folder, out long free, out long size, out long freeOnDisk);

    // Off the window's thread: a network folder can take a while to answer.
    public Task<long?> Free(string dir, CancellationToken ct) =>
        Task.Run(() => GetDiskFreeSpaceExW(dir, out var free, out _, out _) ? free : (long?)null, ct);
}
