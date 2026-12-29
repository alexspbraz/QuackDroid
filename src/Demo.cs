#if DEBUG
using System.Text.RegularExpressions;

namespace QuackDroid;

/// <summary>Debug builds only: "--demo [nodevice|unauthorized|noadb|mtp|mtplocked] [--light]" runs the app on invented data, without adb.
/// QUACK_DEMO_LOG names a file that gets every adb command the app would have run.</summary>
static class Demo
{
    public static string State { get; private set; }

    const string Card = "/storage/1234-ABCD";
    static readonly Dictionary<string, string> Folders = new()
    {
        ["/sdcard"] = "Alarms/ Android/ DCIM/ Documents/ Download/ Movies/ Music/ Notifications/ Pictures/ Podcasts/ Recordings/ Ringtones/",
        ["/sdcard/Download"] = "tide-tables-2026.pdf:2411724 platform-notes.txt:8120 field-recorder.apk:18874368 map-tiles.zip:734003200",
        [Card] = "Android/ Audiobooks/ Books/ Camera/ Films/ Maps/ Music/ holiday-plan.pdf:1289748 packing-list.txt:2048",
        [Card + "/Films"] = "",
        [Card + "/Camera"] = "2025/ 2026/ harbour-morning.jpg:4823449 harbour-morning.dng:27262976 ferry-crossing.mp4:1288490188 lighthouse.jpg:5138022 lighthouse-panorama.jpg:18664652 "
            + "market-street.jpg:3984588 night-train.mp4:734003200 rain-on-window.wav:52428800 trail-map.pdf:3355443 camera-settings.json:1184 contact-sheet.zip:96468992",
    };

    /// <summary>Returns whether to use the light theme.</summary>
    public static bool Start(string[] args)
    {
        if (args.Contains("--demo"))
        {
            State = args.FirstOrDefault(x => x is "nodevice" or "unauthorized" or "noadb" or "mtp" or "mtplocked") ?? "";
            if (State is "mtp" or "mtplocked") Mtp.Fake = ([new("demo-mtp", "Pixel 8", "DEMOMTP")], Phone(State == "mtp"));
            Adb.Fake = Answer;
        }
        return args.Contains("--light");
    }

    static SelfTest.FakeStore Phone(bool open)
    {
        var store = new SelfTest.FakeStore();
        foreach (var path in new[] { "Internal/DCIM/", "Internal/Download/tide-tables-2026.pdf", "Internal/Download/platform-notes.txt", "Internal/Pictures/", "CARD/Films/" })
            store.Put(path, "demo");
        if (!open) store.NoStorage();
        return store;
    }

    // Files "uploaded" so far, with their size.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> Uploaded = new();

    internal static async Task<(int, string, string)> Answer(string[] a, CancellationToken ct)
    {
        if (a[0] != "devices" && Environment.GetEnvironmentVariable("QUACK_DEMO_LOG") is { } log) lock (Folders) File.AppendAllText(log, string.Join(" ", a) + "\n");
        a = [.. a.Where(x => x != "-Z")];
        if (a.Length > 2 && a[2] is "push" or "pull")
        {
            var push = a[2] == "push";
            var size = push ? new FileInfo(a[3]).Length : SizeOf(a[4]) ?? 0;
            using var file = push ? null : File.Create(a[5]);
            for (long n = 0; ; n += 9_500_000)
            {
                n = Math.Min(n, size);
                if (push) Uploaded[a[4]] = n; else file.SetLength(n);
                if (n == size) return (0, "", "");
                await Task.Delay(250, ct);
            }
        }
        if (a[0] is "connect" or "pair") { await Task.Delay(500, ct); return (0, "failed to connect to " + a[1], ""); }
        if (a[0] == "devices")
            return (0, "List\n" + State switch { "nodevice" or "mtp" or "mtplocked" => "", "unauthorized" => "demo unauthorized\n", _ => "demo device model:Pixel_8\ndemo2 device model:Galaxy_Tab_S9\n" }, "");
        var cmd = a[^1];
        if (cmd.StartsWith("getprop ro.product.manufacturer")) return (0, "Google\nPixel 8\n14\n34\n  level: 82\n  temperature: 287\n", "");
        if (cmd.StartsWith("getprop ro.product.brand"))
        {
            static string Packages(params string[] names) => string.Concat(names.Select(n => "package:" + n + "\n"));
            string[] on = ["com.google.android.apps.tips", "com.facebook.appmanager", "com.facebook.services", "com.facebook.katana", "com.netflix.mediaclient", "com.google.android.apps.magazines", "com.google.android.youtube"];
            return (0, "google\nGoogle\n34\n1.0\n1.0\n1.0\nnull\nnull\ntv=0\nhome=a.home/.Main\n==all\n" + Packages([.. on, "com.linkedin.android"]) + "==in\n" + Packages(on) + "==off\n", "");
        }
        if (cmd.StartsWith("sm ")) return (0, "public:179,1 mounted 1234-ABCD\n", "");
        if (cmd.StartsWith("df ")) return (0, cmd.Contains(Card) ? "x 249737216 171966464 77770752 69% /" : "x 118013952 44040192 73973760 38% /", "");
        if (cmd.StartsWith("for d in "))
            return (0, string.Join("\n", Regex.Matches(cmd, "'(.*?)'").Select(x => x.Groups[1].Value).Where(p => Folders.GetValueOrDefault(Adb.Parent(p), "").Split(' ').Contains(p[(p.LastIndexOf('/') + 1)..] + "/"))), "");
        if (cmd.StartsWith("cd "))
        {
            var dir = Regex.Match(cmd, "^cd '(.*?)/?' &&").Groups[1].Value;
            return Folders.ContainsKey(dir) ? (0, Lines(dir) + "\n" + Adb.End, "") : (1, "", $"cd: {dir}: Permission denied");
        }
        if (Regex.Match(cmd, "^if \\[ -[de] '(.*?)' \\]; then (find|stat)") is { Success: true } m)
        {
            var path = m.Groups[1].Value;
            return (0, (SizeOf(path) is { } size ? $"regular file/{size}/0/{path}/" : Folders.ContainsKey(path) ? $"directory/0/0/{path}/\n" + Lines(path) : "") + (m.Groups[2].Value == "find" ? "\n" + Adb.End : ""), "");
        }
        return (0, "", "");
    }

    static long? SizeOf(string path) => Uploaded.TryGetValue(path, out var sent) ? sent
        : Regex.Match(Lines(Adb.Parent(path)), $"^regular file/(\\d+)/\\d+/{Regex.Escape(path)}/$", RegexOptions.Multiline) is { Success: true } m ? long.Parse(m.Groups[1].Value) : null;

    static string Lines(string dir) => string.Join("\n", Folders.GetValueOrDefault(dir, "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select((n, i) =>
    {
        var time = new DateTimeOffset(2026, 9, 28, 18, 40, 0, TimeSpan.Zero).AddHours(-31.4 * i).ToUnixTimeSeconds();
        return n[^1] == '/' ? $"directory/4096/{time}/{dir}/{n}" : $"regular file/{n.Split(':')[1]}/{time}/{dir}/{n.Split(':')[0]}/";
    }));
}
#endif
