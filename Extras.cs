using System.Globalization;
using System.IO.Enumeration;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace QuackDroid;

/// <summary>One line of what is known about a device.</summary>
record Fact(string Label, string Value);

/// <summary>Screen capture, search, folder sizes and device facts.</summary>
static class Extras
{
    public const int SearchLimit = 1000;

    static string Temp(string kind, string extension) => $"/sdcard/.quackadb-{kind}-{Guid.NewGuid().ToString("N")[..12]}.{extension}";

    /// <summary>A free name like "screenshot-20260131-101500.png" in folder.</summary>
    public static string NewFile(string folder, string kind, string extension, DateTime now)
    {
        var name = $"{kind}-{now:yyyyMMdd-HHmmss}";
        var path = Path.Combine(folder, $"{name}.{extension}");
        for (var n = 2; Path.Exists(path); n++) path = Path.Combine(folder, $"{name} ({n}).{extension}");
        return path;
    }

    /// <summary>Copies a file made on the device to the PC. Never onto an existing file, and leaves no half one behind.</summary>
    internal static async Task Fetch(string serial, string remote, string local, CancellationToken ct = default)
    {
        if (Path.Exists(local)) throw new IOException(L.T("“{0}” already exists.", local));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        try { await Adb.Pull(serial, remote, local, limit.Token); }
        catch (Exception ex)
        {
            try { File.Delete(local); } catch (Exception io) when (io is IOException or UnauthorizedAccessException) { }
            if (ex is OperationCanceledException && !ct.IsCancellationRequested) throw new IOException(L.T("Copying it to the PC took too long."));
            throw;
        }
    }

    static async Task Remove(string serial, string remote)
    {
        try { await Adb.Quick(serial, "rm -f " + Adb.Q(remote)); }
        catch (IOException) { }
    }

    /// <summary>A sleeping screen gives a black picture and an empty recording.</summary>
    public static async Task NeedScreen(string serial, CancellationToken ct)
    {
        // Wake, never toggle. A locked device shows its lock screen: unlocking is left to its owner.
        await Adb.Quick(serial, "input keyevent KEYCODE_WAKEUP; sleep 1", ct);
        var o = await Adb.Quick(serial, "dumpsys power | grep mWakefulness=; true", ct);
        if (o.Contains("mWakefulness=Asleep") || o.Contains("mWakefulness=Dozing"))
            throw new IOException(L.T("The device’s screen is off. Wake it and try again."));
    }

    public static async Task Screenshot(string serial, string local, CancellationToken ct)
    {
        await NeedScreen(serial, ct);
        var remote = Temp("shot", "png");
        try
        {
            await Adb.Quick(serial, "screencap -p " + Adb.Q(remote), ct);
            await Fetch(serial, remote, local, ct);
        }
        finally { await Remove(serial, remote); }
    }

    /// <summary>Returns once the recording has ended (by Stop or after 3 minutes, Android's limit) and is on the PC.</summary>
    public static async Task Record(string serial, string remote, string local, string options = "")
    {
        var (code, o, e) = (-1, "", "");
        // Longer than any recording: a connection that hangs counts as one that dropped.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(200));
        try { (code, o, e) = await Adb.Run(limit.Token, "-s", serial, "shell", "screenrecord --time-limit 180" + options + " " + Adb.Q(remote)); }
        catch (OperationCanceledException) { }
        // Not every encoder takes every size: then the device's own, for which screenrecord has a fallback.
        var plain = Regex.Replace(options, @" --size \S+", "");
        if (code != 0 && plain != options && Regex.IsMatch(e + o, "unable to (configure|start)", RegexOptions.IgnoreCase))
        {
            await Record(serial, remote, local, plain);
            return;
        }
        // The connection may have dropped with the recorder still writing. It normally finishes by itself then;
        // a second signal while it does would break the file, so only one that still runs after a while is stopped.
        if (code != 0)
            try
            {
                await Task.Delay(2000);
                if (await StopRecording(serial, remote)) await Task.Delay(2000);
            }
            catch (IOException) { }
        // Stopping it by signal is not a failure; only a recording that never started is.
        try { await Fetch(serial, remote, local); }
        catch (IOException ex) when (code != 0 && ex.Message.Contains("remote object")) { throw new IOException(L.T("The device could not record its screen.") + " " + (e + o).Trim()); }
        // The only copy: it stays on the device until it is on the PC.
        catch (IOException ex) { throw new IOException(StillThere(ex.Message, remote)); }
        await Remove(serial, remote);
        if (new FileInfo(local).Length == 0)
        {
            File.Delete(local);
            throw new IOException(L.T("Nothing was recorded. The device’s screen has to stay on."));
        }
    }

    public static string StillThere(string why, string remote) =>
        L.T("The recording was not copied to the PC. {0}\n\nIt may still be on the device as {1} and can be copied from there.", why, remote);

    public static string RecordingPath() => Temp("rec", "mp4");

    /// <summary>The bracket keeps the pattern from matching the shell that runs this command.</summary>
    public static string StopCommand(string remote)
    {
        var name = remote[(remote.LastIndexOf('/') + 1)..^4];
        return $"p=$(pgrep -f '{name[..^1]}[{name[^1]}]'); [ -z \"$p\" ] || {{ kill -INT $p && echo stopped; }}";
    }

    /// <summary>False when nothing was recording. Only once per recording: a second signal ends it without finishing the file.</summary>
    public static async Task<bool> StopRecording(string serial, string remote) => (await Adb.Quick(serial, StopCommand(remote))).Contains("stopped");

    /// <summary>The typed text is matched as it is, not as a pattern.</summary>
    public static string SearchPattern(string text) => "*" + Regex.Replace(text, @"[\\*?\[\]]", @"\$0") + "*";

    /// <summary>-iname comes first: find on Android 7 crashes when a test before it fails.</summary>
    public static string SearchCommand(string dir, string text) =>
        $"find -H {Adb.Q(dir.TrimEnd('/') + "/")} -iname {Adb.Q(SearchPattern(text))} -mindepth 1 -exec {Adb.Stats} {{}} + 2>/dev/null | head -n {SearchLimit}; echo {Adb.End}";

    public static async Task<List<(Entry Entry, string Path)>> SearchDevice(string serial, string dir, string text, CancellationToken ct)
    {
        var (_, o, _) = await Adb.Run(ct, "-s", serial, "shell", SearchCommand(dir, text));
        Adb.Complete(o, "");
        List<(Entry, string)> found = [];
        foreach (var line in o.Split('\n'))
        {
            var f = line.TrimEnd('\r').Split('/', 4);
            if (f.Length == 4 && f[3].EndsWith('/') && Adb.ParseList(line) is [var entry]) found.Add((entry, Adb.Clean(f[3])));
        }
        return found;
    }

    /// <summary>Everything below dir, without going through links.</summary>
    static IEnumerable<FileSystemInfo> Below(string dir, FileAttributes skip) => new FileSystemEnumerable<FileSystemInfo>(dir, (ref FileSystemEntry e) => e.ToFileSystemInfo(),
        new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = skip })
    {
        ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0 || !IsLink(e.ToFileSystemInfo()),
    };

    /// <summary>Not by the reparse attribute alone: OneDrive files and folders carry that too. But it comes first: LinkTarget opens the file.</summary>
    internal static bool IsLink(FileSystemInfo i)
    {
        try { return (i.Attributes & FileAttributes.ReparsePoint) != 0 && i.LinkTarget != null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    public static List<(Entry Entry, string Path)> SearchPc(string dir, string text, CancellationToken ct)
    {
        List<(Entry, string)> found = [];
        // The pane does not show hidden items, so they could not be shown in their folder.
        foreach (var i in Below(dir, FileAttributes.Hidden | FileAttributes.System))
        {
            ct.ThrowIfCancellationRequested();
            if (!i.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)) continue;
            found.Add((new(i.Name, i is DirectoryInfo, i is FileInfo f ? f.Length : 0, i.LastWriteTime), i.FullName));
            if (found.Count >= SearchLimit) break;
        }
        return found;
    }

    public static long PcSize(string dir, CancellationToken ct)
    {
        long total = 0;
        foreach (var i in Below(dir, 0))
        {
            ct.ThrowIfCancellationRequested();
            if (i is FileInfo f) total += f.Length;
        }
        return total;
    }

    /// <summary>du prints "kilobytes path"; null when it printed nothing usable.</summary>
    public static long? ParseSize(string text) => Regex.Match(text, @"^(\d{1,15})\s", RegexOptions.Multiline) is { Success: true } m ? long.Parse(m.Groups[1].Value) * 1024 : null;

    public static async Task<long?> DeviceSize(string serial, string dir, CancellationToken ct) =>
        ParseSize((await Adb.Run(ct, "-s", serial, "shell", "du -sk " + Adb.Q(dir + "/") + " 2>/dev/null")).Out);

    /// <summary>From four getprop lines followed by "dumpsys battery".</summary>
    public static string DescribeDevice(string text)
    {
        var lines = text.Replace("\r", "").Split('\n');
        var battery = !Regex.IsMatch(text, @"^\s*present: false", RegexOptions.Multiline);
        string Value(string key) => Regex.Match(text, $@"^\s*{key}: (\d{{1,9}})\b", RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value : null;
        List<string> facts = [$"{lines[0]} {lines.ElementAtOrDefault(1)}".Trim(), L.T("Android {0} (API {1})", lines.ElementAtOrDefault(2), lines.ElementAtOrDefault(3))];
        if (battery && Value("level") is { } level) facts.Add(L.T("Battery {0}%", level));
        if (battery && Value("temperature") is { } t) facts.Add(L.T("Battery temperature {0} °C", (int.Parse(t) / 10.0).ToString("0.#")));
        return string.Join("\n", facts);
    }

    // ARM's own core designs, by the number the kernel reports.
    static readonly Dictionary<string, string> CoreNames = new()
    {
        ["0xd03"] = "Cortex-A53", ["0xd04"] = "Cortex-A35", ["0xd05"] = "Cortex-A55", ["0xd07"] = "Cortex-A57", ["0xd08"] = "Cortex-A72",
        ["0xd09"] = "Cortex-A73", ["0xd0a"] = "Cortex-A75", ["0xd0b"] = "Cortex-A76", ["0xd0d"] = "Cortex-A77", ["0xd41"] = "Cortex-A78",
        ["0xd44"] = "Cortex-X1", ["0xd46"] = "Cortex-A510", ["0xd47"] = "Cortex-A710", ["0xd48"] = "Cortex-X2", ["0xd4d"] = "Cortex-A715",
        ["0xd4e"] = "Cortex-X3", ["0xd80"] = "Cortex-A520", ["0xd81"] = "Cortex-A720", ["0xd82"] = "Cortex-X4", ["0xd85"] = "Cortex-X925",
        ["0xd87"] = "Cortex-A725",
    };

    public const string DetailsCommand =
        "for p in ro.product.manufacturer ro.product.model ro.build.version.release ro.build.version.sdk ro.build.version.security_patch ro.build.display.id ro.soc.manufacturer ro.soc.model ro.product.cpu.abi ro.serialno; do echo \"$p=$(getprop $p)\"; done; "
        + "grep -E '^(MemTotal|MemAvailable|SwapTotal):' /proc/meminfo; grep '^CPU part' /proc/cpuinfo; "
        // One line for each core, empty when it is switched off or does not say its speed.
        + "for c in /sys/devices/system/cpu/cpu[0-9]*; do [ -d $c ] && echo \"khz=$(cat $c/cpufreq/cpuinfo_max_freq 2>/dev/null)\"; done; "
        // Adreno only: other graphics chips do not say how fast they are.
        + "echo \"gpuhz=$(cat /sys/class/kgsl/kgsl-3d0/max_gpuclk 2>/dev/null)\"; dumpsys SurfaceFlinger 2>/dev/null | grep -m1 '^GLES:'; echo \"up=$(cat /proc/uptime)\"; wm size; wm density; dumpsys display | grep -o 'fps=[0-9.]*'; ip -f inet addr show wlan0; dumpsys battery; true";

    /// <summary>What the Device page lists, from the output of DetailsCommand. What the device does not say is left out.</summary>
    public static (List<Fact> Facts, int? Battery, string BatteryAbout) Details(string text)
    {
        text = text.Replace("\r", "");
        string Find(string pattern) => Regex.Match(text, pattern, RegexOptions.Multiline) is { Success: true } m ? m.Groups[1].Value.Trim() : "";
        string Prop(string name) => Find($"^{Regex.Escape(name)}=(.*)$");
        static double Number(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n is >= 0 and < 1e12 ? n : -1;
        List<Fact> facts = [];
        void Add(string label, string value)
        {
            // From the device: shown, never run, and kept to a readable length.
            value = new string([.. value.Where(c => !char.IsControl(c)).Take(100)]).Trim();
            if (value.Length > 0) facts.Add(new(label, value));
        }
        Add(L.T("Model"), $"{Prop("ro.product.manufacturer")} {Prop("ro.product.model")}");
        if (Prop("ro.build.version.release") is { Length: > 0 } release) Add("Android", $"{release} (API {Prop("ro.build.version.sdk")})");
        Add(L.T("Security update"), Prop("ro.build.version.security_patch"));
        Add(L.T("Build number"), Prop("ro.build.display.id"));
        Add(L.T("Processor"), $"{Prop("ro.soc.manufacturer")} {Prop("ro.soc.model")}");
        // Fastest first, as "1 × 3.19 GHz, 4 × 2.8 GHz".
        var cores = Regex.Matches(text, "^khz=", RegexOptions.Multiline).Count;
        var speeds = string.Join(", ", Regex.Matches(text, "^khz=([0-9]{5,8})$", RegexOptions.Multiline).Select(m => Number(m.Groups[1].Value)).Where(k => k > 0)
            .GroupBy(k => k).OrderByDescending(g => g.Key).Select(g => $"{g.Count()} \u00D7 {(g.Key / 1e6).ToString("0.##")} GHz"));
        if (cores > 0) Add(L.T("Processor cores"), (cores == 1 ? L.T("1 core") : L.T("{0} cores", cores)) + (speeds.Length > 0 ? ": " + speeds : ""));
        var types = Regex.Matches(text, @"^CPU part\s*:\s*(0x[0-9a-f]{3})$", RegexOptions.Multiline).Select(m => CoreNames.GetValueOrDefault(m.Groups[1].Value)).ToList();
        // Cores that are off are not listed, and old kernels list one for all: then the names go without a count.
        Add(L.T("Core types"), string.Join(", ", types.Where(n => n != null).GroupBy(n => n).Select(g => types.Count == cores ? $"{g.Count()} \u00D7 {g.Key}" : g.Key)));
        Add(L.T("Processor type"), Prop("ro.product.cpu.abi"));
        // "GLES: maker, chip, OpenGL ES 3.2 and a build number".
        var gles = Regex.Match(text, @"^GLES: [^,\n]*, (.+?), (OpenGL ES [0-9.]+)", RegexOptions.Multiline);
        // ANGLE wraps the chip: "ANGLE (ARM, Vulkan 1.3.278 (Mali-G715 (0xB8A21000)), driver)".
        var chip = Regex.Replace(gles.Groups[1].Value, @"^ANGLE \([^,]*, Vulkan [0-9.]+ \((.+?) \(0x.*$", "$1");
        if (gles.Success) Add(L.T("Graphics chip"), $"{chip} \u00B7 {gles.Groups[2].Value}");
        if (Number(Find(@"^gpuhz=(\d{6,11})$")) is > 0 and var hz) Add(L.T("Highest graphics speed"), $"{Math.Round(hz / 1e6)} MHz");
        var (total, free) = (Number(Find(@"^MemTotal:\s+(\d+)")), Number(Find(@"^MemAvailable:\s+(\d+)")));
        if (total > 0 && free >= 0) Add(L.T("Memory"), L.T("{0} free of {1}", Format.Size((long)free * 1024), Format.Size((long)total * 1024)));
        if (Number(Find(@"^SwapTotal:\s+(\d+)")) is > 0 and var swap) Add(L.T("Swap memory"), Format.Size((long)swap * 1024));
        // An override is what the screen uses now.
        var size = Find(@"^Override size: (\d+x\d+)") is { Length: > 0 } o ? o : Find(@"^Physical size: (\d+x\d+)");
        var density = Find(@"^Override density: (\d+)") is { Length: > 0 } d ? d : Find(@"^Physical density: (\d+)");
        if (size.Length > 0) Add(L.T("Screen"), size.Replace("x", " \u00D7 ") + (density.Length > 0 ? $" ({density} dpi)" : ""));
        var fps = Regex.Matches(text, @"^fps=([0-9.]+)$", RegexOptions.Multiline).Select(m => Number(m.Groups[1].Value)).DefaultIfEmpty(0).Max();
        if (fps is > 0 and < 1000) Add(L.T("Highest refresh rate"), $"{Math.Round(fps)} Hz");
        if (Number(Find(@"^up=([0-9.]+)")) is > 0 and < 1e9 and var seconds)
        {
            var up = TimeSpan.FromSeconds(seconds);
            Add(L.T("On for"), up.Days > 0 ? L.T("{0} d {1} h", up.Days, up.Hours) : L.T("{0} h {1} min", up.Hours, up.Minutes));
        }
        Add(L.T("IP address"), Find(@"^\s*inet (\d+\.\d+\.\d+\.\d+)"));
        Add(L.T("Serial number"), Prop("ro.serialno"));

        int? level = !Regex.IsMatch(text, @"^\s*present: false", RegexOptions.Multiline) && int.TryParse(Find(@"^\s*level: (\d{1,3})\b"), out var l) ? Math.Min(l, 100) : null;
        List<string> about = [];
        var state = Find(@"^\s*status: (\d)\b") switch { "2" => L.T("Charging"), "3" => L.T("Not charging"), "4" => L.T("Not charging"), "5" => L.T("Full"), _ => "" };
        if (state.Length > 0) about.Add(state);
        if (Number(Find(@"^\s*temperature: (\d{1,4})\b")) is >= 0 and var t) about.Add($"{(t / 10).ToString("0.#")} \u00B0C");
        var health = Find(@"^\s*health: (\d)\b") switch { "2" => L.T("Good health"), "3" => L.T("Too hot"), "4" => L.T("Battery is dead"), "5" => L.T("Voltage too high"), "7" => L.T("Too cold"), _ => "" };
        if (health.Length > 0) about.Add(health);
        return (facts, level, string.Join(" \u00B7 ", about));
    }

    // "true": dumpsys fails on a device without a battery service, and the rest still counts.
    public static async Task<string> DeviceInfo(string serial, CancellationToken ct) => DescribeDevice(await Adb.Quick(serial,
        "getprop ro.product.manufacturer; getprop ro.product.model; getprop ro.build.version.release; getprop ro.build.version.sdk; dumpsys battery; true", ct));
}

/// <summary>Accent colours, shaded from one base so that text stays readable in both themes.</summary>
static class Accents
{
    public const string Windows = "Windows";
    public static readonly (string Name, string Base)[] All =
        [("Green", "#0F6B54"), ("Blue", "#1F5FBF"), ("Purple", "#6B3FB8"), ("Pink", "#B0306A"), ("Orange", "#A8500F"), ("Grey", "#4A5560"), (Windows, null)];

    public static double Contrast(Color a, Color b)
    {
        static double Channel(byte c) { var x = c / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        static double Light(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        var (x, y) = (Light(a), Light(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    static Color Mix(Color a, Color b, double part) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * part), (byte)(a.G + (b.G - a.G) * part), (byte)(a.B + (b.B - a.B) * part));

    /// <summary>Moves a colour towards another until it can be read against the background.</summary>
    static Color Readable(Color c, Color towards, Color background)
    {
        for (var i = 0; i < 20 && Contrast(c, background) < 4.5; i++) c = Mix(c, towards, 0.1);
        return Contrast(c, background) < 4.5 ? towards : c;
    }

    /// <param name="page">The background the accent's text sits on.</param>
    public static (Color Accent, Color Ink, Color Selected, Color OnSoft) Shades(Color basis, bool dark, Color page)
    {
        var accent = Readable(basis, Colors.Black, Colors.White);
        var ink = dark ? Readable(basis, Colors.White, Mix(page, accent, 0.45)) : accent;
        return (accent, ink, Mix(page, accent, dark ? 0.45 : 0.16), Readable(Mix(Colors.White, accent, 0.14), Colors.White, accent));
    }
}
