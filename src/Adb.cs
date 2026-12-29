using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace QuackDroid;

/// <param name="Sized">A folder whose Size was added up on request.</param>
record Entry(string Name, bool IsDir, long Size, DateTime Modified, bool Sized = false);

/// <param name="Twin">Another device of the same model is connected.</param>
/// <param name="UsbSerial">Of an MTP device, when it has one.</param>
/// <param name="NotAllowed">adb sees it too, and waits for the permission on the device.</param>
record Device(string Serial, string State, string Model, bool Twin = false, string UsbSerial = null, bool NotAllowed = false)
{
    /// <summary>Reached as "File transfer" only; Serial is then "mtp:" and the id Windows knows it by.</summary>
    public bool Mtp => Serial.StartsWith("mtp:");
    public bool Ready => State == "device";
    /// <summary>Over the network (an address, or the name adb found it by) rather than a cable.</summary>
    public bool Wireless => !Mtp && Adb.Wireless(Serial);
    public string Link => Wireless ? L.T("Network") : Mtp ? L.T("USB (file transfer)") : "USB";
    public string Glyph => Wireless ? "\uE701" : "\uE88E";
    /// <summary>Nothing but Twin differs, which only says that another device came or went.</summary>
    public bool Same(Device other) => other != null && this == other with { Twin = Twin };
    /// <summary>With how it is connected, and the serial when that and the model are not enough to tell two apart.</summary>
    public override string ToString() => (Ready ? Model : $"{Model} ({(State == "unauthorized" ? L.T("not allowed yet") : State)})") + " · " + Link + (Twin ? " · " + Serial : "");
}

enum PlaceKind { Internal, SdCard, Usb }

/// <summary>A storage location. Total and Free are bytes, 0 when unknown.</summary>
record Place(string Path, PlaceKind Kind, long Total = 0, long Free = 0, string Extra = "")
{
    public string Name => Kind switch { PlaceKind.Internal => L.T("Internal storage"), PlaceKind.Usb => L.T("USB drive"), _ => L.T("SD card") } + Extra;
}

static class Adb
{
    /// <summary>Full path of adb.exe, or null when there is none.</summary>
    public static string Exe { get; private set; }

    /// <summary>The folders winget unzips Google's platform-tools into.</summary>
    public static IEnumerable<string> FromWinget(string packages)
    {
        try { return [.. Directory.GetDirectories(packages, "Google.PlatformTools*").Select(d => Path.Combine(d, "platform-tools"))]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Fills in Exe. Off the window's thread: PATH can name a lost network drive.</summary>
    // The SDK copy first: an older adb earlier in PATH must not win.
    public static string Find() => Exe =
#if DEBUG
        UiTest.NoAdb ? null :
#endif
        new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Android\Sdk\platform-tools"),
        }
        // Not through PATH: winget changes it only for programs started afterwards.
        .Concat(FromWinget(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Packages")))
        .Append(Path.Combine(AppContext.BaseDirectory, "platform-tools"))
        .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(d => d.Trim(' ', '"')))
        .Where(Path.IsPathFullyQualified)
        .Select(d => Path.Combine(d, "adb.exe")).FirstOrDefault(File.Exists);

#if DEBUG
    /// <summary>Answers instead of adb when the app runs with --demo.</summary>
    public static Func<string[], CancellationToken, Task<(int, string, string)>> Fake;
#endif

    /// <summary>Before 33.0.3 "adb pull" of a folder takes whatever names the device sends, "..\\" included.</summary>
    public static bool TooOld(string versionOutput) =>
        System.Text.RegularExpressions.Regex.Match(versionOutput, @"^Version (\d+\.\d+\.\d+)", System.Text.RegularExpressions.RegexOptions.Multiline) is { Success: true } m
        && Version.Parse(m.Groups[1].Value) < new Version(33, 0, 3);

    // Not redirected: the adb daemon would inherit the pipes and the read would never end.
    public static void StartServer()
    {
#if DEBUG
        if (Fake != null) return;
#endif
        using var p = Process.Start(new ProcessStartInfo(Exe, "start-server") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Exe) });
        p.WaitForExit(15000);
    }

    public static async Task<(int Code, string Out, string Err)> Run(CancellationToken ct, params string[] args)
    {
#if DEBUG
        if (Fake != null) return await Fake(args, ct);
#endif
        var psi = new ProcessStartInfo(Exe)
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            // The daemon keeps its folder in use; not whichever one the app was started from.
            WorkingDirectory = Path.GetDirectoryName(Exe),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // Starting a program takes long enough to make the window stutter, and this happens every two seconds.
        using var p = await Task.Run(() => Process.Start(psi), ct);
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        // Kills inside Cancel() itself. Only the client, never its process tree: the server can be a child.
        using var kill = ct.Register(() =>
        {
            // It may have finished in the meantime.
            try { p.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        });
        try { await p.WaitForExitAsync(ct); }
        // Gone, with its files closed, before anyone cleans up.
        catch (OperationCanceledException) { await p.WaitForExitAsync(CancellationToken.None); throw; }
        // A daemon started by this call can keep the pipes open after adb itself is gone: do not wait for it forever.
        var grace = TimeSpan.FromSeconds(10);
        try { return (p.ExitCode, await o.WaitAsync(grace, ct), await e.WaitAsync(grace, ct)); }
        catch (TimeoutException) { throw new IOException(L.T("adb had to be started again. Try once more.")); }
    }

    /// <summary>Quotes a path for the device's shell.</summary>
    public static string Q(string path) => "'" + path.Replace("'", "'\\''") + "'";

    public static string Join(string dir, string name) => dir.TrimEnd('/') + "/" + name;

    public static string Parent(string path)
    {
        var p = path.TrimEnd('/');
        var i = p.LastIndexOf('/');
        return i <= 0 ? "/" : p[..i];
    }

    /// <summary>Absolute path without "//", "." or "..", so a typed path cannot slip past Protected.</summary>
    public static string Clean(string path)
    {
        var parts = new List<string>();
        foreach (var x in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (x == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (x != ".") parts.Add(x);
        return "/" + string.Join('/', parts);
    }

    public static bool ValidName(string n) => n.Length > 0 && n != "." && n != ".." && !n.Contains('/');

    /// <summary>Deleting and renaming are only allowed inside the storage folders, never among volumes or system folders.</summary>
    public static bool Protected(string dir) => !Regex.IsMatch(Clean(dir) + "/", "^/(sdcard|data/local/tmp|storage/emulated/[0-9]+|storage/(?!emulated/|self/)[^/]+)/");

    /// <summary>Never onto something that exists: mv onto a folder would move the item inside it.</summary>
    public static string RenameCommand(string dir, string from, string to)
    {
        string a = Q(Join(dir, from)), b = Q(Join(dir, to));
        // Quoted like a path: a translation may hold quotes.
        var taken = Q(L.T("That name already exists."));
        // Only the case changes: storage that ignores case says the new name exists, so it goes through another one.
        if (from.Equals(to, StringComparison.OrdinalIgnoreCase))
        {
            var t = Q(Join(dir, ".quackadb-rename-" + Guid.NewGuid().ToString("N")[..8]));
            return $"mv -n {a} {t} && {{ if [ -e {b} ]; then mv -n {t} {a}; echo {taken}; exit 1; fi; mv -n {t} {b} || {{ mv -n {t} {a}; exit 1; }}; }}";
        }
        return $"if [ -e {b} ]; then echo {taken}; exit 1; fi; mv -n {a} {b}";
    }

    /// <summary>The folders above and including dir, starting at the storage location that holds it.</summary>
    public static List<(string Label, string Path)> Crumbs(string dir, IEnumerable<Place> places)
    {
        dir = Clean(dir);
        var root = places.FirstOrDefault(p => dir == p.Path || dir.StartsWith(p.Path + "/"));
        var list = new List<(string, string)> { root == null ? (L.T("Device"), "/") : (root.Name, root.Path) };
        var at = root?.Path ?? "/";
        foreach (var x in dir[at.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries)) list.Add((x, at = Join(at, x)));
        return list;
    }

    public static async Task<string> Shell(string serial, string command, CancellationToken ct = default)
    {
        var (code, o, e) = await Run(ct, "-s", serial, "shell", command);
        if (code != 0) throw new IOException((e + o).Trim());
        return o;
    }

    /// <summary>A command that should answer at once: a device that dropped off must not hang the window.</summary>
    public static async Task<string> Quick(string serial, string command, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(15000);
        try { return await Shell(serial, command, limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException(L.T("The device is not answering.")); }
    }

    public static async Task<List<Device>> Devices()
    {
        using var limit = new CancellationTokenSource(15000);
        try
        {
            var r = await Run(limit.Token, "devices", "-l");
            Check(r);
            return ParseDevices(r.Out);
        }
        catch (OperationCanceledException) { throw new IOException(L.T("adb is not answering.")); }
    }

    public static string NameOf(string path) => path.TrimEnd('/')[(path.TrimEnd('/').LastIndexOf('/') + 1)..];

    public static bool Wireless(string serial) => serial.Contains(':') || serial.Contains("._adb");

    /// <summary>The USB and the Wi-Fi entry of the device behind serial, when adb has both; null otherwise, and whenever
    /// that cannot be told, so the copy goes over the one connection it was asked for.</summary>
    public static async Task<(string Usb, string Wifi)?> Links(string serial, CancellationToken ct)
    {
        try
        {
            var ready = (await Devices()).Where(d => d.State == "device" && !d.Serial.StartsWith("emulator-")).Select(d => d.Serial).ToList();
            // The serial number alone is not enough: cheap devices share one. The boot id is new at every start.
            // A device that does not answer in time is passed over.
            async Task<string> Id(string s)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(5000);
                try
                {
                    var (code, o, _) = await Run(limit.Token, "-s", s, "shell", "getprop ro.serialno; cat /proc/sys/kernel/random/boot_id");
                    var lines = o.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    return code == 0 && lines.Length == 2 ? lines[0] + " " + lines[1] : null;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
            }
            var id = await Id(serial);
            if (id == null) return null;
            // The connection that was asked for is one of the two.
            var (usb, wifi) = Wireless(serial) ? ((string)null, serial) : (serial, (string)null);
            foreach (var s in ready)
                if (s != serial && (Wireless(s) ? wifi : usb) == null && await Id(s) == id)
                    if (Wireless(s)) wifi = s;
                    else usb = s;
            return usb != null && wifi != null ? (usb, wifi) : null;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return null; }
    }

    // By the state word: a wireless serial can contain spaces, like "adb-x (2)._adb-tls-connect._tcp".
    public static List<Device> ParseDevices(string text)
    {
        List<Device> found = [.. from line in text.Split('\n').Skip(1)
            let m = Regex.Match(line.TrimEnd(), @"^(?!\*)(.+?)\s+(device|unauthorized|offline|recovery|rescue|sideload|bootloader|authorizing|connecting|detached|no permissions|host)\b(.*)$")
            where m.Success
            let model = Regex.Match(m.Groups[3].Value, @"model:(\S+)")
            select new Device(m.Groups[1].Value, m.Groups[2].Value, model.Success ? model.Groups[1].Value.Replace('_', ' ') : m.Groups[1].Value)];
        return Twins(found);
    }

    public static List<Device> Twins(List<Device> found) =>
        [.. found.Select(d => d with { Twin = found.Count(x => x.Model == d.Model && x.Wireless == d.Wireless) > 1 })];

    /// <summary>Internal storage plus every mounted removable volume, with sizes.</summary>
    /// <param name="known">What this device had before. No answer about the volumes does not mean they were pulled out.</param>
    public static async Task<List<Place>> Places(string serial, IEnumerable<Place> known, CancellationToken ct)
    {
        List<Place> found = [new("/sdcard", PlaceKind.Internal)];
        try { found.AddRange(await Volumes(serial, ct)); } catch (IOException) { found.AddRange(known.Where(p => p.Kind != PlaceKind.Internal)); }
        // Only two of a kind need telling apart, and only then are their own names asked for.
        if (found.GroupBy(p => p.Kind).Any(g => g.Count() > 1))
        {
            var mount = "";
            try { mount = await Quick(serial, "dumpsys mount", ct); } catch (IOException) { }
            found = Distinguish(found, mount);
        }
        for (int i = 0; i < found.Count; i++)
            try { found[i] = ParseDf(found[i], await Quick(serial, "df -k " + Q(found[i].Path), ct)); } catch (IOException) { }
        return found;
    }

    public static async Task<List<Place>> Volumes(string serial, CancellationToken ct = default) =>
        ParseVolumes(await Quick(serial, "sm list-volumes all", ct));

    /// <summary>Two cards or two drives get their own name from "dumpsys mount", or a number if they have none.</summary>
    public static List<Place> Distinguish(List<Place> places, string mount)
    {
        var labels = new Dictionary<string, string>();
        foreach (var line in mount.Split('\n'))
            if (Regex.Match(line, @"fsUuid=(\S+) fsLabel=(.*?)\s*$") is { Success: true } m && m.Groups[2].Value is not ("null" or ""))
                labels["/storage/" + m.Groups[1].Value] = m.Groups[2].Value;
        return [.. places.Select(p =>
        {
            var same = places.Where(x => x.Kind == p.Kind).ToList();
            if (same.Count < 2) return p;
            // A name both of them have tells nothing, so those are numbered too.
            var named = labels.TryGetValue(p.Path, out var label) && same.Count(x => labels.GetValueOrDefault(x.Path) == label) == 1;
            return p with { Extra = named ? $" ({label})" : $" {same.IndexOf(p) + 1}" };
        })];
    }

    /// <summary>Removable volumes from "sm list-volumes all".</summary>
    public static List<Place> ParseVolumes(string text) =>
        [.. from line in text.Split('\n')
            let f = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
            where f.Length == 3 && f[0].StartsWith("public:") && f[1] == "mounted"
            // Block device major 8 is a USB mass storage disk.
            select new Place("/storage/" + f[2], f[0].StartsWith("public:8,") ? PlaceKind.Usb : PlaceKind.SdCard)];

    /// <summary>df's last line: filesystem, total KB, used, available, …</summary>
    public static Place ParseDf(Place p, string text)
    {
        var f = text.TrimEnd().Split('\n')[^1].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        return f.Length > 3 && long.TryParse(f[1], out var total) && long.TryParse(f[3], out var free)
            ? p with { Total = total * 1024, Free = free * 1024 } : p;
    }

    public static async Task<List<Entry>> List(string serial, string dir, CancellationToken ct = default)
    {
        var d = dir.TrimEnd('/') + "/";
        // The cd check separates "cannot open" from "empty"; unreadable children only lose their own row.
        var (_, o, e) = await StatAll(serial, each => $"cd {Q(d)} && {{ find -H {Q(d)} -mindepth 1 -maxdepth 1 {each} ; echo {End}; }}", Stats, ct);
        var entries = await Task.Run(() => ParseList(o), ct);
        if (entries.Count == 0 && e.Trim().Length > 0) throw new IOException(e.Trim());
        Complete(o, e);
        return entries;
    }

    /// <summary>The end of a find command: stat on everything it found.</summary>
    public static string Each(string stats, bool portions) => portions ? $"-print0 | xargs -0 -n 500 {stats}" : $"-exec {stats} {{}} +";

    /// <summary>On old Android versions find hands every name to one command, which the system refuses for tens of thousands
    /// of files. Then it is asked again in portions; not always, because xargs fails on an empty folder there.</summary>
    public static async Task<(int Code, string Out, string Err)> StatAll(string serial, Func<string, string> command, string stats, CancellationToken ct)
    {
        var r = await Run(ct, "-s", serial, "shell", command(Each(stats, false)));
        if (!Refused(r.Out, r.Err)) return r;
        var again = await Run(ct, "-s", serial, "shell", command(Each(stats, true)));
        return again.Out.TrimEnd() == End ? r : again;
    }

    public static bool Refused(string output, string error) =>
        error.Contains("Argument list too long") || error.Trim().Length > 0 && output.Trim() == End;

    /// <summary>For the parsers below. The last "/" cannot be part of a name, so a line without it is a name cut at a line break.</summary>
    public const string Stats = "stat $(stat -L / >/dev/null 2>&1 && echo -L)" + StatFormat; // Android 7 has no -L
    /// <summary>The same, but a link is described as a link.</summary>
    public const string LinkStats = "stat" + StatFormat;
    const string StatFormat = " -c '%F/%s/%Y/%n/'";

    /// <summary>Printed after a listing: without it the connection dropped and part of the folder is missing.</summary>
    public const string End = "quackadb-end";

    public static void Complete(string output, string error)
    {
        if (!output.TrimEnd().EndsWith(End)) throw new IOException((L.T("The listing was cut off. Check the connection and try again.") + " " + error).Trim());
    }

    /// <summary>At most 16 TB: a damaged card can report sizes whose sum does not fit in a number.</summary>
    static bool ParseBytes(string text, out long size)
    {
        var ok = long.TryParse(text, out size);
        size = Math.Clamp(size, 0, 1L << 44);
        return ok;
    }

    /// <summary>Leaves out names with a line break: shown cut off, they could stand for another file when deleting.</summary>
    public static List<Entry> ParseList(string text)
    {
        var list = new List<Entry>();
        foreach (var line in text.Split('\n'))
        {
            var f = line.TrimEnd('\r').Split('/', 4);
            if (f.Length < 4 || !ParseBytes(f[1], out var size) || !long.TryParse(f[2], out var time) || !f[3].EndsWith('/')) continue;
            var name = f[3][..^1];
            name = name[(name.LastIndexOf('/') + 1)..];
            // One file with a nonsense date must not make the whole folder unreadable.
            if (name.Length > 0) list.Add(new(name, f[0] == "directory", size,
                DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(time, 0, 253402214400)).LocalDateTime));
        }
        return list;
    }

    // Already compressed: adb compressing it again only slows the copy (about 15% over Wi-Fi).
    static readonly HashSet<string> Packed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".gz", ".xz", ".zst", ".bz2", ".apk", ".apks", ".xapk", ".obb",
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".avif", ".mp3", ".m4a", ".aac", ".ogg", ".opus", ".flac",
        ".mp4", ".mkv", ".webm", ".mov", ".avi", ".nsp", ".nsz", ".xci", ".xcz", ".chd", ".rvz", ".cso", ".pbp", ".cia", ".pkg",
    };

    /// <summary>adb's "-Z", no compression, for a source that is already compressed; nothing for the rest.</summary>
    public static string[] Compression(string source) => Packed.Contains(Path.GetExtension(source)) ? ["-Z"] : [];

    public static Task Push(string serial, string local, string remote, CancellationToken ct) =>
        Copy(["-s", serial, "push"], local, remote, ct);

    public static Task Pull(string serial, string remote, string local, CancellationToken ct) =>
        Copy(["-s", serial, "pull", "-a"], remote, local, ct);

    static async Task Copy(string[] command, string source, string destination, CancellationToken ct)
    {
        var plain = Compression(source);
        var result = await Run(ct, [.. command, .. plain, source, destination]);
        // An adb from before platform-tools 30 does not know the option.
        if (result.Code != 0 && plain.Length > 0 && (result.Out + result.Err).Contains("option") && (result.Out + result.Err).Contains("-Z"))
            result = await Run(ct, [.. command, source, destination]);
        Check(result);
    }

    /// <summary>By name only: asked on every mouse move, where a lost network drive would freeze the window.</summary>
    public static bool IsApk(string path) => path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || IsBundle(path);
    static bool IsBundle(string path) => path.EndsWith(".apks", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".apkm", StringComparison.OrdinalIgnoreCase);
    /// <summary>An APK, a set of its parts in one file, or a folder of parts as "Save APK" makes. Reads the disk.</summary>
    public static bool Installable(string path) => File.Exists(path) ? IsApk(path) : File.Exists(Path.Combine(path, "base.apk"));

    /// <summary>Installs or updates an app, keeping its data.
    /// Copied first and installed from the device: "adb install" says nothing until it is done.</summary>
    /// <param name="progress">The bytes copied so far; null once the device is installing.</param>
    public static async Task Install(string serial, string apk, CancellationToken ct, Action<long?> progress = null)
    {
        if (Directory.Exists(apk) || IsBundle(apk))
        {
            await InstallParts(serial, apk, ct, progress);
            return;
        }
        var spare = "/data/local/tmp/.quackadb-" + Guid.NewGuid().ToString("N")[..12] + ".apk";
        try
        {
            var push = Push(serial, apk, spare, ct);
            while (progress != null && await Task.WhenAny(push, Task.Delay(500)) != push && !ct.IsCancellationRequested)
                try { if (long.TryParse((await Quick(serial, $"stat -c %s {Q(spare)} 2>/dev/null; true", ct)).Trim(), out var copied)) progress(copied); }
                // Only the figures are missing: the copy itself says what went wrong.
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            try { await push; }
            catch (IOException ex) { throw new IOException(L.T("{0} was not installed.", Path.GetFileName(apk)) + " " + ex.Message); }
            progress?.Invoke(null);
            var (code, o, e) = await Run(ct, "-s", serial, "shell", "pm install -r " + Q(spare));
            // Old versions exit 0 on failure.
            if (code != 0 || !(o + e).Contains("Success")) throw new IOException(L.T("{0} was not installed.", Path.GetFileName(apk)) + " " + Why(NoTrace(e + o)));
        }
        finally
        {
            // A device that is gone keeps the leftover; that must not hide what went wrong.
            try { await Quick(serial, "rm -f " + Q(spare)); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }

    /// <summary>An app in several APKs goes in as one "session": all of its parts, or nothing.</summary>
    static async Task InstallParts(string serial, string source, CancellationToken ct, Action<long?> progress)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
        IOException Failed(string why) => new(L.T("{0} was not installed.", name) + " " + why);
        string unpacked = null, session = null;
        var spares = new List<string>();
        try
        {
            string[] parts;
            if (Directory.Exists(source)) parts = Directory.GetFiles(source, "*.apk");
            else
            {
                unpacked = Directory.CreateTempSubdirectory("quackdroid-apks-").FullName;
                parts = await Task.Run(() => Unpack(source, unpacked), ct);
            }
            if (parts.Length == 0) throw Failed(L.T("It holds no APK that can be installed this way."));
            long sent = 0;
            foreach (var part in parts)
            {
                var spare = "/data/local/tmp/.quackadb-" + Guid.NewGuid().ToString("N")[..12] + ".apk";
                spares.Add(spare);
                await Push(serial, part, spare, ct);
                progress?.Invoke(sent += new FileInfo(part).Length);
            }
            progress?.Invoke(null);
            async Task<string> Pm(string command)
            {
                var (code, o, e) = await Run(ct, "-s", serial, "shell", "pm " + command);
                if (code != 0 || !(o + e).Contains("Success")) throw Failed(Why(NoTrace(e + o)));
                return o;
            }
            session = Regex.Match(await Pm("install-create -r"), @"\[(\d+)\]").Groups[1].Value;
            if (session.Length == 0) throw Failed("");
            for (var i = 0; i < parts.Length; i++) await Pm($"install-write -S {new FileInfo(parts[i]).Length} {session} part{i} {Q(spares[i])}");
            await Pm("install-commit " + session);
            session = null;
        }
        finally
        {
            // The files first, each on its own: after a refused commit there is no session left to abandon.
            if (spares.Count > 0)
                try { await Quick(serial, "rm -f " + string.Join(' ', spares.Select(Q))); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            if (session is { Length: > 0 })
                try { await Quick(serial, "pm install-abandon " + session); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            if (unpacked != null)
                try { Directory.Delete(unpacked, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The APKs at the top of the archive, under names chosen here. Archives made for Google's bundletool keep
    /// many variants in folders, only some of which belong on one device: those give nothing.</summary>
    public static string[] Unpack(string archive, string folder)
    {
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(archive);
            if (zip.Entries.Any(e => e.FullName.StartsWith("splits/", StringComparison.Ordinal))) return [];
            return [.. zip.Entries.Where(e => !e.FullName.Contains('/') && IsApk(e.FullName) && !IsBundle(e.FullName)).Select((e, i) =>
            {
                if (e.Length > 4L << 30) throw new IOException(L.T("It holds no APK that can be installed this way."));
                var path = Path.Combine(folder, $"part{i}.apk");
                System.IO.Compression.ZipFileExtensions.ExtractToFile(e, path);
                return path;
            })];
        }
        catch (InvalidDataException ex) { throw new IOException(ex.Message, ex); }
    }

    /// <summary>Copies or moves within the device. Never onto something: the caller picks a free name, and it is checked again there.
    /// Within one storage a move is a rename; between two, the original goes only after all of it arrived.</summary>
    public static string PlaceCommand(string from, string toDir, string name, bool move, string temp = null)
    {
        string f = Q(from), d = Q(Join(toDir, name)), t = Q(temp ?? Join(toDir, ".quackadb-" + Guid.NewGuid().ToString("N")[..12] + ".part"));
        var taken = Q(L.T("That name already exists."));
        // With the dates where this Android's cp knows how.
        // The trap: adb that is cut off hangs the shell up, and a half copy must not stay.
        var copy = "trap " + Q("rm -rf " + t + "; exit 1") + " HUP INT TERM; " + $"{{ cp -R --preserve=t {f} {t} 2>/dev/null || {{ rm -rf {t}; cp -R {f} {t}; }}; }} && {{ [ ! -e {d} ] && mv {t} {d}; }} || {{ rm -rf {t}; exit 1; }}";
        var check = $"if [ -e {d} ]; then echo {taken}; exit 1; fi; ";
        return check + (move ? $"if [ \"$(stat -c %d {f})\" = \"$(stat -c %d {Q(toDir.TrimEnd('/') + "/")})\" ]; then mv -n {f} {d}; else {copy} && rm -rf {f}; fi" : copy);
    }

    /// <summary>"name", or "name (2)" and so on, for the first that is not taken.</summary>
    public static string FreeName(string name, bool folder, ICollection<string> taken)
    {
        var dot = folder ? -1 : name.LastIndexOf('.');
        var (stem, ending) = dot > 0 ? (name[..dot], name[dot..]) : (name, "");
        var free = name;
        for (var n = 2; taken.Contains(free); n++) free = $"{stem} ({n}){ending}";
        return free;
    }

    /// <summary>The common reasons Android gives, in plain words; the rest as it says them.</summary>
    public static string Why(string said) =>
        said.Contains("INSTALL_FAILED_VERSION_DOWNGRADE") ? L.T("The device already has a newer version.")
        : said.Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE") || said.Contains("signatures do not match") ? L.T("The installed app is signed differently. Uninstall it first.")
        : said.Contains("INSTALL_FAILED_INSUFFICIENT_STORAGE") ? L.T("The device is out of space.")
        : said.Contains("INSTALL_FAILED_NO_MATCHING_ABIS") ? L.T("It does not fit this device’s processor.")
        : said.Contains("INSTALL_FAILED_OLDER_SDK") ? L.T("This Android version is too old for it.")
        : said;

    /// <summary>Without the lines of a Java stack trace: "pm" prints one for a damaged APK.</summary>
    public static string NoTrace(string said) => Regex.Replace(said, @"^(\s+at |Caused by: |\s+\.\.\. \d+ more).*\n?", "", RegexOptions.Multiline).Trim();

    /// <summary>With adb's usual port when none was typed: the device is listed under the full address.</summary>
    public static string WithPort(string address) => address.Contains(':') ? address : address + ":5555";

    /// <summary>"adb connect" or "adb pair". Both exit 0 even when they fail, so the output decides.</summary>
    public static async Task Wireless(string success, params string[] args)
    {
        if (args.Skip(1).Any(a => a.StartsWith('-') || a.Any(char.IsWhiteSpace))) throw new IOException(L.T("That is not an address or a code."));
        using var limit = new CancellationTokenSource(20000);
        try
        {
            var (_, o, e) = await Run(limit.Token, args);
            // Not allowed yet: it is listed as "unauthorized", and the window says what to do on the device.
            if (!o.Contains(success) && !o.Contains("failed to authenticate to")) throw new IOException((o + e).Trim());
        }
        catch (OperationCanceledException) { throw new IOException(L.T("No answer. Check the address and that both are on the same network.")); }
    }

    /// <summary>What Android's "Pair device with QR code" reads.</summary>
    public static string PairingCode(string name, string password) => $"WIFI:T:ADB;S:{name};P:{password};;";

    /// <summary>The address the device offers after reading the code, from "adb mdns services", or null.</summary>
    public static string PairingAddress(string services, string name) =>
        (from line in services.Split('\n')
         let m = Regex.Match(line.TrimEnd(), @"^(.+?)\s+_adb-tls-pairing\._tcp\.?\s+(\S+:\d+)$")
         // adb adds " (2)" to a name it has seen before.
         where m.Success && (m.Groups[1].Value == name || m.Groups[1].Value.StartsWith(name + " ("))
         select m.Groups[2].Value).FirstOrDefault();

    /// <summary>Where the device with this IP address takes connections, from "adb mdns services", or null.</summary>
    public static string ConnectAddress(string services, string host) =>
        (from line in services.Split('\n')
         let m = Regex.Match(line.TrimEnd(), @"\s_adb-tls-connect\._tcp\.?\s+(\S+):(\d+)$")
         where m.Success && m.Groups[1].Value == host
         select host + ":" + m.Groups[2].Value).FirstOrDefault();

    /// <summary>An address only used inside a home or office network, never one on the internet.</summary>
    public static bool IsLocal(IPAddress ip) => ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal
        || ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes() is [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..] or [169, 254, ..];

    /// <summary>The ports in this range that take a connection, for a device that does not answer the network search.</summary>
    public static async Task<List<int>> OpenPorts(IPAddress host, int first, int last, CancellationToken ct)
    {
        var open = new ConcurrentBag<int>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = 1000, CancellationToken = ct };
        await Parallel.ForEachAsync(Enumerable.Range(first, last - first + 1), options, async (port, _) =>
        {
            using var client = new TcpClient(host.AddressFamily);
            // Windows retries a refused port for two seconds: ask once (SIO_TCP_INITIAL_RTO, no SYN retransmissions).
            try { client.Client.IOControl(unchecked((int)0x98000011), [0xFF, 0xFF, 0xFE, 0], null); }
            // An older Windows 10 does not know it: slower, but it still works.
            catch (SocketException) { }
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(500);
            try { await client.ConnectAsync(host, port, limit.Token); open.Add(port); }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException) { }
        });
        return [.. open.Order()];
    }

    static void Check((int Code, string Out, string Err) r)
    {
        if (r.Code != 0) throw new IOException(Failure(r.Err, r.Out));
    }

    /// <summary>What adb said went wrong. Its progress lines ("[ 91%] path") are not that.</summary>
    public static string Failure(string error, string output)
    {
        var said = string.Join('\n', (error + "\n" + output).Split('\r', '\n').Where(x => x.Trim().Length > 0 && !Regex.IsMatch(x, @"^\[\s*(\d+%|\?)\]")));
        return said.Length > 0 ? said : L.T("The copy stopped. Check the connection and that the storage is still there.");
    }

    /// <summary>Parses Stats lines into nodes relative to root. What cannot be copied is named in errors; anything outside root is dropped.</summary>
    public static List<Node> ParseTree(string text, string root, List<string> errors)
    {
        var list = new List<Node>();
        foreach (var line in text.Split('\n'))
        {
            var f = line.TrimEnd('\r').Split('/', 4);
            if (f.Length < 4 || !ParseBytes(f[1], out var size) || !long.TryParse(f[2], out var time)) continue;
            if (!f[3].EndsWith('/')) { errors.Add(L.T("{0}… (line break in the name)", f[3])); continue; }
            var path = f[3][..^1];
            var link = f[0] == "symbolic link";
            // The chosen folder may be a link itself, like /sdcard.
            var dir = f[0] == "directory" || link && path == root;
            if (link && !dir) { errors.Add(L.T("{0} (link, not followed)", path)); continue; }
            // Empty files are "regular empty file".
            if (!dir && !f[0].StartsWith("regular")) continue;
            if (path == root) list.Add(new("", dir, dir ? 0 : size, time));
            else if (path.StartsWith(root + "/")) list.Add(new(path[(root.Length + 1)..], dir, dir ? 0 : size, time));
        }
        return list;
    }
}

/// <summary>The device as one end of a transfer.</summary>
class AdbSide(string serial) : ISide
{
    public string Serial => serial;

    public static Route PushRoute(string serial) =>
        new(new LocalSide(), new AdbSide(serial), (f, t, ct) => Adb.Push(serial, f, t, ct), false, serial)
        {
            Links = async ct => await Adb.Links(serial, ct) is var (usb, wifi) ? ((f, t, c) => Adb.Push(usb, f, t, c), (f, t, c) => Adb.Push(wifi, f, t, c)) : null,
        };

    public static Route PullRoute(string serial) =>
        new(new AdbSide(serial), new LocalSide(), (f, t, ct) => Adb.Pull(serial, f, t, ct), true, serial)
        {
            Links = async ct => await Adb.Links(serial, ct) is var (usb, wifi) ? ((f, t, c) => Adb.Pull(usb, f, t, c), (f, t, c) => Adb.Pull(wifi, f, t, c)) : null,
        };

    public string NameOf(string path) => Adb.NameOf(path);
    public string Join(string dir, string rel) => Adb.Join(dir, rel);

    Task<(int Code, string Out, string Err)> Shell(string command, CancellationToken ct) => Adb.Run(ct, "-s", serial, "shell", command);

    public async Task<(List<Node>, List<string>)> Tree(string path, CancellationToken ct)
    {
        var root = path.TrimEnd('/');
        var q = Adb.Q(root);
        // Links below the root are listed as links, not followed.
        var (code, o, e) = await Adb.StatAll(serial, each => $"if [ -d {q} ]; then find -H {q} \\( -type d -o -type f -o -type l \\) {each}; elif [ -e {q} ]; then {Adb.Stats} {q}; fi; echo {Adb.End}", Adb.LinkStats, ct);
        List<string> errors = [];
        var nodes = Adb.ParseTree(o, root, errors);
        if (code != 0 && nodes.Count == 0) throw new IOException((e + o).Trim());
        Adb.Complete(o, e);
        return (nodes, [.. errors, .. e.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]);
    }

    public async Task<Node> Stat(string path, CancellationToken ct)
    {
        var q = Adb.Q(path);
        var (code, o, e) = await Shell($"if [ -e {q} ]; then {Adb.Stats} {q}; fi", ct);
        if (code != 0) throw new IOException((e + o).Trim());
        if (o.Trim().Length == 0) return null;
        var f = o.Split('/', 4);
        return new("", f[0] == "directory", long.Parse(f[1]), long.Parse(f[2]));
    }

    public async Task MakeDirs(IReadOnlyList<string> paths, CancellationToken ct)
    {
        foreach (var command in MakeDirCommands(paths)) await Adb.Shell(serial, command, ct);
    }

    /// <summary>Many folders per command: each command is a program to start. Short enough for any command line.</summary>
    public static IEnumerable<string> MakeDirCommands(IReadOnlyList<string> paths)
    {
        for (var i = 0; i < paths.Count;)
        {
            var command = new StringBuilder("mkdir -p");
            do command.Append(' ').Append(Adb.Q(paths[i++])); while (i < paths.Count && command.Length + paths[i].Length < 8000);
            yield return command.ToString();
        }
    }

    public Task Remove(string file, CancellationToken ct) => Adb.Shell(serial, "rm -f " + Adb.Q(file), ct);

    public Task Move(string from, string to, bool replace, CancellationToken ct)
    {
        var t = Adb.Q(to);
        var taken = Adb.Q(L.T("Something else has that name now."));
        // Never onto a folder: mv would put the file inside it.
        return Adb.Shell(serial, $"if [ {(replace ? "-d" : "-e")} {t} ]; then echo {taken}; exit 1; fi; mv -f {Adb.Q(from)} {t}", ct);
    }

    public async Task<long?> Free(string dir, CancellationToken ct)
    {
        var (code, o, _) = await Shell("df -k " + Adb.Q(dir), ct);
        return code == 0 && Adb.ParseDf(new(dir, PlaceKind.Internal), o) is { Total: > 0 } p ? p.Free : null;
    }
}
