using System.Text.RegularExpressions;

namespace QuackDroid;

/// <param name="Name">What the device calls it; empty when that could not be read.</param>
record AndroidApp(string Package, string Name = "", string Version = "")
{
    public System.Windows.Media.ImageSource Icon { get; init; }
    public string Title => Name.Length > 0 ? Name : Package;
    public string Under => Name.Length > 0 ? Package : "";
    public override string ToString() => Name.Length > 0 ? $"{Name} ({Package})" : Package;
}

/// <summary>Apps the user installed. System apps are never listed, so they cannot be removed here.</summary>
static class Apps
{
    /// <summary>Package names go into shell commands and file names: nothing else gets through.</summary>
    public static bool ValidPackage(string name) => Regex.IsMatch(name, @"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z0-9_]+)+\z");

    public static List<AndroidApp> Parse(string text) =>
        [.. from line in text.Split('\n')
            let m = Regex.Match(line.Trim(), @"^package:(\S+)$")
            where m.Success && ValidPackage(m.Groups[1].Value)
            orderby m.Groups[1].Value
            select new AndroidApp(m.Groups[1].Value)];

    /// <summary>Starts the app as its icon would, on a phone or on a TV.</summary>
    public static async Task Open(string serial, string package, CancellationToken ct)
    {
        if (!ValidPackage(package)) return;
        var said = await Adb.Quick(serial, "for c in LAUNCHER LEANBACK_LAUNCHER; do a=$(cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.$c " + package
            + " | tail -n 1); case \"$a\" in */*) am start -n \"$a\" >/dev/null && echo opened; break;; esac; done; true", ct);
        if (!said.Contains("opened")) throw new IOException(L.T("This app has no screen to open."));
    }

    public static Task<string> DetailsText(string serial, string package, CancellationToken ct) => !ValidPackage(package) ? Task.FromResult("")
        : Adb.Quick(serial, $"for f in $(pm path {package} | cut -d: -f2); do echo \"size=$(stat -c %s \"$f\")\"; done; dumpsys package {package} | grep -E 'versionCode=|firstInstallTime=|lastUpdateTime=|installerPackageName=|granted=true|User [0-9]+:|(Package|SharedUser) [[]'; appops get {package} MANAGE_EXTERNAL_STORAGE 2>/dev/null; true", ct);

    /// <summary>What the side of the Apps page lists, from the output of DetailsText. What the device does not say is left out.</summary>
    public static List<Fact> Details(string text)
    {
        text = text.Replace("\r", "");
        List<Fact> facts = [];
        void Add(string label, string value) { if (value.Length > 0) facts.Add(new(label, value)); }
        IEnumerable<string> All(string pattern) => Regex.Matches(text, pattern, RegexOptions.Multiline).Select(m => m.Groups[1].Value);
        // The first real date: a user without the app has one in 1970, or 1969 west of Greenwich.
        string Day(string key) => All($@"^\s*{key}=(\d{{4}}-\d\d-\d\d)").FirstOrDefault(x => string.CompareOrdinal(x, "1971") > 0) is { } s
            && DateTime.TryParseExact(s, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day.ToString("d") : "";

        var size = All(@"^size=(\d{1,12})$").Sum(long.Parse);
        if (size > 0) Add(L.T("App size"), Format.Size(size));
        Add(L.T("Installed"), Day("firstInstallTime"));
        Add(L.T("Updated"), Day("lastUpdateTime"));
        Add(L.T("Installed from"), All(@"^\s*installerPackageName=([A-Za-z0-9_.]{1,80})$").FirstOrDefault(x => x != "null") switch
        {
            null => "", "com.android.vending" => "Google Play", "com.amazon.venezia" => "Amazon Appstore", "com.sec.android.app.samsungapps" => "Galaxy Store",
            "org.fdroid.fdroid" => "F-Droid", var other => other,
        });
        if (All(@"\btargetSdk=(\d{1,3})\b").FirstOrDefault() is { } target) Add(L.T("Made for"), $"API {target}" + (All(@"\bminSdk=(\d{1,3})\b").FirstOrDefault() is { } min ? $" ({L.T("needs {0} or later", min)})" : ""));

        // Only the first user who has the app: another profile has permissions of its own.
        var user = All(@"^\s*User (\d+):.*\binstalled=true").FirstOrDefault();
        HashSet<string> granted = [];
        // Those of an app with a shared user ID come after its users, in a block with users again.
        var at = user;
        foreach (var line in text.Split('\n'))
            if (Regex.IsMatch(line, @"^\s*(Package|SharedUser) \[")) at = user;
            else if (Regex.Match(line, @"^\s*User (\d+):") is { Success: true } u) at = u.Groups[1].Value;
            // An app for Android 5 or older keeps "granted" when it is turned off; only the flags tell.
            else if (at == user && Regex.Match(line, @"^\s*android\.permission\.([A-Z_]+): granted=true(?!.*\b(REVOKED_COMPAT|REVOKE_ON_UPGRADE|REVIEW_REQUIRED)\b)") is { Success: true } p) granted.Add(p.Groups[1].Value);
        // Access to all files is a switch of its own, never "granted". The first line counts: it overrules the second.
        if (All(@"\bMANAGE_EXTERNAL_STORAGE: (allow|ignore|deny|default)\b").FirstOrDefault() == "allow") granted.Add("MANAGE_EXTERNAL_STORAGE");
        bool Has(params string[] names) => names.Any(granted.Contains);
        var may = new[]
        {
            (Has("CAMERA"), L.T("Camera")), (Has("RECORD_AUDIO"), L.T("Microphone")), (Has("ACCESS_FINE_LOCATION", "ACCESS_COARSE_LOCATION"), L.T("Location")),
            (Has("READ_CONTACTS", "WRITE_CONTACTS"), L.T("Contacts")), (Has("READ_SMS", "SEND_SMS", "RECEIVE_SMS", "RECEIVE_MMS"), L.T("Text messages")),
            (Has("CALL_PHONE", "READ_CALL_LOG", "WRITE_CALL_LOG", "READ_PHONE_STATE", "READ_PHONE_NUMBERS", "ANSWER_PHONE_CALLS"), L.T("Phone")), (Has("READ_CALENDAR", "WRITE_CALENDAR"), L.T("Calendar")),
            (Has("READ_EXTERNAL_STORAGE", "READ_MEDIA_IMAGES", "READ_MEDIA_VIDEO", "READ_MEDIA_AUDIO", "READ_MEDIA_VISUAL_USER_SELECTED", "MANAGE_EXTERNAL_STORAGE"), L.T("Files and media")),
            (Has("POST_NOTIFICATIONS"), L.T("Notifications")),
        }.Where(x => x.Item1).Select(x => x.Item2).ToList();
        // Without a user nothing was read, which does not mean that nothing is allowed.
        if (user != null) Add(L.T("Allowed to use"), may.Count > 0 ? string.Join(", ", may) : L.T("None of the main permissions"));
        return facts;
    }

    public static async Task<List<AndroidApp>> List(string serial, CancellationToken ct = default)
    {
        var apps = Parse(await Adb.Quick(serial, $"pm list packages -3 --user {await User(serial, ct)}", ct));
        if (apps.Count == 0) return apps;
        var output = await Names(serial, ct);
        // Off the window's thread: there is a picture to decode for each app.
        return await Task.Run(() => Named(apps, output), ct);
    }

    /// <summary>Lines of "package TAB name" from the helper. What it says is shown, never run.</summary>
    public static List<AndroidApp> Named(List<AndroidApp> apps, string output)
    {
        static string Clean(string text) => new string([.. text.Where(c => !char.IsControl(c)).Take(100)]).Trim();
        var found = new Dictionary<string, (string Name, string Version, string Icon)>();
        foreach (var line in output.Split('\n'))
            if (line.TrimEnd('\r').Split('\t', 4) is [var package, var name, .. var rest])
                found[package] = (Clean(name), rest.Length > 0 ? Clean(rest[0]) : "", rest.Length > 1 ? rest[1] : "");
        return [.. apps.Select(a => found.TryGetValue(a.Package, out var f) ? a with { Name = f.Name, Version = f.Version, Icon = Picture(f.Icon) } : a).OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>The device's small PNG, or null for anything else: it is data from outside.</summary>
    static System.Windows.Media.ImageSource Picture(string base64)
    {
        if (base64.Length is 0 or > 200_000) return null;
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(base64));
            // Reads the header only: a small file can hold a picture that needs gigabytes. The helper draws 72 by 72.
            var frame = new System.Windows.Media.Imaging.PngBitmapDecoder(stream, System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation, System.Windows.Media.Imaging.BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth != 72 || frame.PixelHeight != 72) return null;
            stream.Position = 0;
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            // Made away from the window's thread.
            image.Freeze();
            return image;
        }
        // A damaged picture can fail in many ways.
        catch (Exception) { return null; }
    }

    /// <summary>Android has no command for app names: a small helper (helper\AppNames.java) is run from the temporary folder and removed.
    /// A device where it does not work still lists its apps, by package.</summary>
    static async Task<string> Names(string serial, CancellationToken ct)
    {
        var local = Path.GetTempFileName();
        var name = ".quack-names-" + Guid.NewGuid().ToString("N")[..12];
        var remote = $"/data/local/tmp/{name}.dex";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using (var from = typeof(Apps).Assembly.GetManifestResourceStream("AppNames.dex"))
            using (var to = File.Create(local))
                from.CopyTo(to);
            var (code, _, _) = await Adb.Run(limit.Token, "-s", serial, "push", local, remote);
            return code != 0 ? "" : (await Adb.Run(limit.Token, "-s", serial, "shell", $"CLASSPATH={Adb.Q(remote)} app_process / AppNames")).Out;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException && !ct.IsCancellationRequested) { return ""; }
        finally
        {
            File.Delete(local);
            // Some Android versions leave a compiled copy next to it.
            try { await Adb.Quick(serial, $"rm -f {Adb.Q(remote)} /data/local/tmp/oat/*/{name}.*"); } catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }

    static void Check(string package)
    {
        if (!ValidPackage(package)) throw new IOException(L.T("That is not a package name."));
    }

    /// <summary>Removes the app and its data.</summary>
    public static async Task Uninstall(string serial, string package, CancellationToken ct)
    {
        Check(package);
        // The window waits for this, so a device that dropped off must not hold it forever.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        int code;
        string o, e;
        // This profile only: a work or second profile keeps its copy and its data.
        try { (code, o, e) = await Adb.Run(limit.Token, "-s", serial, "shell", $"pm uninstall --user {await User(serial, limit.Token)} {Adb.Q(package)}"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException(L.T("{0}: the device did not answer. Check on the device whether the app is gone.", package)); }
        if (code != 0 || !o.Contains("Success")) throw new IOException($"{package}: {(e + o).Trim()}");
    }

    /// <summary>The profile in front. Without a number pm means every profile, which phones with a secure folder refuse.</summary>
    public static async Task<int> User(string serial, CancellationToken ct)
    {
        var (_, o, _) = await Adb.Run(ct, "-s", serial, "shell", "am get-current-user");
        return int.TryParse(o.Trim(), out var user) ? user : 0;
    }

    /// <summary>"pm path" knows --user only from Android 9 or so.</summary>
    static async Task<string> PathOf(string serial, string package, CancellationToken ct)
    {
        try { return await Adb.Quick(serial, $"pm path --user {await User(serial, ct)} {Adb.Q(package)}", ct); }
        catch (IOException) { return await Adb.Quick(serial, "pm path " + Adb.Q(package), ct); }
    }

    public static List<string> ParsePaths(string text) =>
        [.. from line in text.Split('\n')
            let l = line.Trim()
            where l.StartsWith("package:/") && l.EndsWith(".apk")
            select l[8..]];

    /// <summary>A folder that is not there yet: one that is may hold the user's own files.</summary>
    public static string FreeFolder(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        for (var n = 2; Path.Exists(path); n++) path = Path.Combine(folder, $"{name} ({n})");
        return path;
    }

    /// <summary>Android 7's copy service cannot see installed apps, though its shell can: the APK then goes by way of the temporary folder.</summary>
    static async Task Pull(string serial, string remote, string local, CancellationToken ct)
    {
        try { await Adb.Pull(serial, remote, local, ct); }
        catch (IOException)
        {
            var spare = "/data/local/tmp/.quackadb-" + Guid.NewGuid().ToString("N")[..12] + ".apk";
            try
            {
                await Adb.Shell(serial, $"cp {Adb.Q(remote)} {Adb.Q(spare)}", ct);
                await Adb.Pull(serial, spare, local, ct);
            }
            finally
            {
                // Also after Cancel. A device that is gone keeps the leftover; that must not hide what went wrong.
                try { await Adb.Quick(serial, "rm -f " + Adb.Q(spare)); } catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            }
        }
    }

    /// <summary>Copies the app's APK into folder. A split app becomes a folder holding all its parts.</summary>
    /// <returns>What was written.</returns>
    public static async Task<string> Save(string serial, string package, string folder, Func<string, bool> mayReplace, CancellationToken ct)
    {
        Check(package);
        if (!Plan.ValidOnWindows(package)) throw new IOException(L.T("{0}: Windows does not allow that name.", package));
        var paths = ParsePaths(await PathOf(serial, package, ct));
        if (paths.Count == 0) throw new IOException(L.T("{0}: no APK was found.", package));
        var target = paths.Count == 1 ? Path.Combine(folder, package + ".apk") : FreeFolder(folder, package);
        var replace = Path.Exists(target);
        if (replace && !mayReplace(target)) return null;
        // Under temporary names until complete, like every other copy.
        var temp = Path.Combine(folder, ".quackadb-" + Guid.NewGuid().ToString("N")[..12] + ".part");
        try
        {
            if (paths.Count == 1)
            {
                await Pull(serial, paths[0], temp, ct);
                File.Move(temp, target, replace);
            }
            else
            {
                Directory.CreateDirectory(temp);
                foreach (var p in paths)
                {
                    var name = p[(p.LastIndexOf('/') + 1)..];
                    if (!Plan.ValidOnWindows(name)) throw new IOException(L.T("{0}: unexpected file name “{1}”.", package, name));
                    await Pull(serial, p, Path.Combine(temp, name), ct);
                }
                Directory.Move(temp, target);
            }
            return target;
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }
}
