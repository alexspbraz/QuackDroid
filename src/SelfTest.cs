namespace QuackDroid;

/// <summary>"--selftest [log]" checks the logic and touches no device.
/// "--selftest log --device SERIAL" also writes, reads and removes a temp folder on each storage of that device.</summary>
static partial class SelfTest
{
    public static async Task<int> Run(string[] args, string pages)
    {
        var log = args.Length > 1 && args[1] != "--device" ? args[1] : Path.Combine(Path.GetTempPath(), "quackdroid-selftest.txt");
        var lines = new List<string>();
        try
        {
            Is(pages == null, "windows: " + pages);
            Checks(); Maths(); lines.Add("logic ok");
            Languages(log); lines.Add("languages ok");
            await Interrupts(); lines.Add("stop signal ok");
#if DEBUG
            await Removal(); lines.Add("app removal and restore ok");
            await Blocking(); lines.Add("ad blocking ok");
            await AppsAndLinks(); lines.Add("saving, uninstalling and pairing the two links ok");
#endif
            await Transfers(); lines.Add("transfer engine ok (between two PC folders)");
            await MtpSides(); await MtpCopies(); await MtpDangers(); MtpList(); await MtpStall(); await MtpFaults(); MtpFallback(); await MtpPage(); lines.Add("MTP paths, replace and copying ok");
            var i = Array.IndexOf(args, "--device");
            if (i >= 0) await RoundTrip(args[i + 1], lines.Add);
            if (args.Contains("--mtp-write")) await MtpRoundTrip(lines.Add, Array.IndexOf(args, "--mtp-write") is var w && w + 1 < args.Length && args[w + 1].StartsWith('/') ? args[w + 1] : "/sdcard");
            if (Array.IndexOf(args, "--mtp") is var m && m >= 0) await Task.Run(() => MtpListing(args[m + 1], lines.Add));
            lines.Add("PASS");
        }
        catch (Exception ex) { lines.Add("FAIL " + ex.Message); }
        File.WriteAllLines(log, lines);
        return lines[^1] == "PASS" ? 0 : 1;
    }

    /// <summary>Builds and lays out every window, unseen: a wrong resource name only fails when its page is made. What went wrong, or null.</summary>
    public static string Pages()
    {
        try
        {
            ((App)System.Windows.Application.Current).ApplyTheme("Dark", "Green");
            var main = new MainWindow();
            Is(main.PanesWork(new("mtp:x", "device", "Phone")), "the panes work on a File transfer phone");
            foreach (var window in new System.Windows.Window[] { main, new ConnectDialog(null), new SearchWindow(null, "x", null), new RemoteWindow() })
            {
                var content = (System.Windows.UIElement)window.Content;
                content.Measure(new(1044, 481));
                content.Arrange(new(0, 0, 1044, 481));
                content.UpdateLayout();
            }
            Is(ConnectDialog.Picture(Adb.PairingCode("quack-abcdefgh", "abcdefghijkm")).PixelWidth > 200, "pairing code picture");
            var logs = new LogsPage();
            // The same text twice: two lines, not one.
            for (var i = 0; i < LogsPage.Keep + 10; i++) logs.incoming.Enqueue("12-23 18:00:00.000 E/Tag( 1): " + i / 2);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            logs.Drain();
            var spent = clock.ElapsedMilliseconds;
            Is(logs.List.Items.Count == LogsPage.Keep && logs.List.Items[0].ToString().EndsWith(": 5") && logs.incoming.IsEmpty, "the newest log lines are kept");
            logs.List.SelectedItem = logs.List.Items[1];
            Is(logs.List.SelectedIndex == 1 && !logs.List.Items[0].Equals(logs.List.Items[1]), "equal log lines are told apart");
            var before = logs.incoming;
            logs.Stop();
            before.Enqueue("late");
            logs.Drain();
            Is(logs.List.Items.Count == LogsPage.Keep, "a stopped reader adds nothing to the next log");
            Is(spent < 2000, $"a full log takes {spent} ms to show");
            return null;
        }
        catch (Exception ex) { return ex.ToString(); }
    }

    /// <summary>On a program with a hidden console, like scrcpy while it records. This process has to survive it, and start others after it.</summary>
    static async Task Interrupts()
    {
        for (var round = 0; round < 2; round++)
        {
            ScrcpyRecorder.HearInterrupt();
            using var ping = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            try
            {
                // At once in the first round: its console may not be there yet.
                await Task.Delay(round * 500);
                for (var i = 0; i < 20 && !ScrcpyRecorder.Interrupt(ping) && !ping.HasExited; i++) await Task.Delay(100);
                Is(ping.WaitForExit(5000), "a hidden program obeys the stop signal");
            }
            finally { if (!ping.HasExited) ping.Kill(); }
        }
    }

#if DEBUG
    /// <summary>Against a pretend device: what is sent when it refuses, and when it is gone.</summary>
    static async Task Removal()
    {
        var was = Adb.Fake;
        var sent = new List<string>();
        var (answer, system) = ("", "package:a.app\n");
        Adb.Fake = (args, _) =>
        {
            var command = args[^1];
            sent.Add(command);
            return Task.FromResult((0, command.EndsWith(" -s") ? system : command.Contains("disable-user") || command.Contains("pm enable") ? answer
                : command.Contains("uninstall") ? "Success" : "Package a.app installed for user: 0", ""));
        };
        try
        {
            async Task<bool> Removed(int sdk, string said, string preinstalled = "package:a.app\n")
            {
                (answer, system) = (said, preinstalled);
                sent.Clear();
                try { await Optimize.Remove("x", new("a.app", "A"), sdk); } catch (IOException) { }
                return sent.Any(c => c.Contains("uninstall -k"));
            }
            const string no = "java.lang.SecurityException: Cannot disable system packages";
            Is(await Removed(30, no), "a refused preinstalled app is removed for the user");
            Is(!await Removed(29, no), "never where its data would be lost");
            Is(!await Removed(30, "error: device not found"), "a lost device removes nothing");
            Is(!await Removed(30, no, ""), "an app the user installed is never removed");
            (answer, system) = (no, "package:a.app\n");
            sent.Clear();
            try { await Optimize.Remove("x", new("a.app", "A", OwnData: true), 30); } catch (Optimize.NotAllowed) { }
            Is(!sent.Any(c => c.Contains("uninstall")), "an app with the user's own data is never removed");
            List<Bloat> two = [new("a.app", "A"), new("b.app", "B")];
            var steps = 0;
            List<Bloat> refused = [];
            await Optimize.RemoveAll("x", two, 29, refused, (_, _) => steps++, default);
            Is(refused.Count == 2 && steps == 2, "one refusal does not end the list");
            (answer, steps) = ("error: device offline", 0);
            var stopped = false;
            try { await Optimize.RemoveAll("x", two, 29, [], (_, _) => steps++, default); } catch (IOException) { stopped = true; }
            Is(stopped && steps == 1, "a lost device ends the list");
            using (var stop = new CancellationTokenSource())
            {
                List<Bloat> three = [new("a.app", "A"), new("b.app", "B"), new("c.app", "C")];
                refused.Clear();
                sent.Clear();
                var cancelled = false;
                try
                {
                    await Optimize.RemoveAll("x", three, 29, refused, (app, i) =>
                    {
                        answer = i == 0 ? no : "Package b.app new state: disabled-user";
                        // Pressed while the second is being removed: that one is finished.
                        if (i == 1) stop.Cancel();
                    }, stop.Token);
                }
                catch (OperationCanceledException) { cancelled = true; }
                Is(cancelled && refused is [{ Package: "a.app" }] && sent.Any(c => c.EndsWith("b.app")) && !sent.Any(c => c.EndsWith("c.app")), "Cancel between apps keeps what was refused");
            }
            answer = no;
            await Optimize.Restore("x", "a.app", false);
            var threw = false;
            try { await Optimize.Restore("x", "a.app", true); } catch (IOException) { threw = true; }
            Is(threw, "an app that stays off is reported");
        }
        finally { Adb.Fake = was; }
    }

    /// <summary>Ad blocking that the network does not let through is taken back.</summary>
    static async Task AppsAndLinks()
    {
        var was = Adb.Fake;
        var sent = new List<string>();
        var folder = Directory.CreateTempSubdirectory().FullName;
        var parts = 1;
        var refuse = false;
        Adb.Fake = (args, _) =>
        {
            sent.Add(string.Join(' ', args));
            var command = args[^1];
            if (args.Contains("pull")) { File.WriteAllText(command, "apk"); return Task.FromResult((0, "", "")); }
            if (args[0] == "devices") return Task.FromResult((0, "List\ncable device model:A\n10.0.0.2:5555 device model:A\nother device model:A\n", ""));
            return Task.FromResult((0, command == "am get-current-user" ? "10\n"
                : command.StartsWith("pm path") ? "package:/data/app/base.apk\n" + (parts > 1 ? "package:/data/app/split_config.apk\n" : "")
                : command.StartsWith("pm uninstall") ? refuse ? "Failure [DELETE_FAILED]" : "Success"
                // The same serial number on all three, one boot id shared by the first two.
                : command.StartsWith("getprop ro.serialno") ? "S1\n" + (args[1] == "other" ? "boot2" : "boot1") + "\n" : "", ""));
        };
        try
        {
            var one = await Apps.Save("x", "a.app", folder, _ => true, default);
            Is(one == Path.Combine(folder, "a.app.apk") && File.ReadAllText(one) == "apk", "one APK saved");
            Is(await Apps.Save("x", "a.app", folder, _ => false, default) == null && File.Exists(one), "a refused replacement leaves the file");
            parts = 2;
            var split = await Apps.Save("x", "a.app", folder, _ => true, default);
            Is(Directory.Exists(split) && Adb.Installable(split) && Directory.GetFiles(split).Length == 2, "a split app is saved as a folder that installs");
            Is(Directory.GetFileSystemEntries(folder).Length == 2, "no temporary files left");
            Is(sent.Any(c => c.Contains("pm path --user 10")), "the profile in front is asked for");
            sent.Clear();
            await Apps.Uninstall("x", "a.app", default);
            Is(sent[^1].Contains("pm uninstall --user 10 'a.app'"), "uninstalls for one profile only");
            refuse = true;
            var threw = false;
            try { await Apps.Uninstall("x", "a.app", default); } catch (IOException) { threw = true; }
            Is(threw, "a refused uninstall is reported");
            sent.Clear();
            // A commit that is refused: Android has dropped the session by then, so abandoning it fails too.
            var fake = Adb.Fake;
            Adb.Fake = (args, ct) => args[^1] switch
            {
                var c when c.StartsWith("pm install-create") => Task.FromResult((0, "Success: created install session [7]", "")),
                var c when c.StartsWith("pm install-write") => Task.FromResult((0, "Success", "")),
                var c when c.StartsWith("pm install-") => Task.FromResult((1, "", "Failure")),
                _ => fake(args, ct),
            };
            threw = false;
            try { await Adb.Install("x", split, default); } catch (IOException) { threw = true; }
            Is(threw && sent.Any(c => c.Contains("rm -f '/data/local/tmp/.quackadb-")), "a refused install removes its parts");
            Adb.Fake = fake;
            Is(await Adb.Links("cable", default) is ("cable", "10.0.0.2:5555"), "USB and Wi-Fi of one phone are paired");
            Is(await Adb.Links("other", default) == null, "another start of another phone is not");
        }
        finally
        {
            Adb.Fake = was;
            Directory.Delete(folder, true);
        }
    }

    static async Task Blocking()
    {
        var was = Adb.Fake;
        var sent = new List<string>();
        var resolves = true;
        Adb.Fake = (args, _) =>
        {
            sent.Add(args[^1]);
            return Task.FromResult((0, args[^1].StartsWith("sleep") ? resolves ? "resolved" : "" : "done", ""));
        };
        try
        {
            var before = new Phone(null, 30, "1", [], [], [], "hostname", "my.dns");
            await Optimize.BlockAds("x", true, before);
            Is(sent.Count == 3 && sent[0].IndexOf("setsid") < sent[0].IndexOf("private_dns_mode hostname") && sent[2].StartsWith("rm -f"), "ad blocking on, with its own way back set first");
            sent.Clear();
            resolves = false;
            var threw = false;
            try { await Optimize.BlockAds("x", true, before); } catch (IOException) { threw = true; }
            Is(threw && sent[^1].Contains("private_dns_specifier my.dns") && sent[^1].Contains("private_dns_mode hostname") && sent[^1].Contains("rm -f"), "no names: what was there comes back");
            sent.Clear();
            await Optimize.BlockAds("x", false, before);
            Is(sent is [var read, var off] && read.StartsWith("cat ") && off.Contains("delete global private_dns_mode") && off.Contains("delete global private_dns_specifier"), "ad blocking off");
        }
        finally { Adb.Fake = was; }
    }
#endif

    /// <summary>Read only: how long one folder takes to list. The path is "internal/..." or "removable/...".</summary>
    static void MtpListing(string path, Action<string> say)
    {
        using var store = Mtp.Open(Mtp.Devices() is [var device, ..] ? device.Id : throw new Exception("no MTP device"));
        var parts = path.Split('/');
        var storages = store.Children(IMtpStore.Root);
        var id = storages.FirstOrDefault(x => store.Space(x.Id).Fixed == (parts[0] == "internal"))?.Id ?? throw new Exception($"mtp: {storages.Count} storages, none {parts[0]}");
        foreach (var name in parts.Skip(1))
        {
            var children = store.Children(id);
            id = children.FirstOrDefault(x => x.Name == name)?.Id ?? throw new Exception($"mtp: no {name} among {string.Join(", ", children.Select(x => x.Name).Take(30))}");
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var count = store.Children(id).Count;
        say($"mtp: {count} items in {clock.Elapsed.TotalSeconds:F2} s");
    }

    static void Is(bool ok, string what) { if (!ok) throw new Exception(what); }

    static void Checks()
    {
        Is(Mtp.UsbSerial(@"USB\VID_18D1&PID_4EE2&MI_00\8&1D2&0&0000", @"USB\VID_18D1&PID_4EE2\ABC123") == "ABC123"
            && Mtp.UsbSerial(@"USB\VID_18D1&PID_4EE1\ABC123", @"USB\ROOT_HUB30\4&1&0") == "ABC123", "USB serial of an MTP device");
        Is(Mtp.UsbSerial(@"USB\VID_18D1&PID_4EE1\6&2A1&0&3", @"USB\ROOT_HUB30\4&1&0") == null, "no serial from a made-up id");
        Is(Adb.Q("a'b & c") == "'a'\\''b & c'", "quoting");
        Is(Adb.IsApk(@"C:\a b.APK") && !Adb.IsApk("a.apk.exe") && Adb.IsApk("a.apks") && Adb.IsApk("a.apkm") && !Adb.IsApk("a.xapk"), "apk names");
        Is(Adb.Parent("/storage/X/a") == "/storage/X" && Adb.Parent("/sdcard") == "/", "parent");
        Is(!Adb.ValidName("..") && !Adb.ValidName("a/b") && Adb.ValidName("a b"), "names");
        foreach (var no in new[] { "/", "/storage/", "/storage/emulated", "/storage/self", "/mnt/user/0", "/mnt/user/0/1234-ABCD", "/system/bin", "/data", "/sdcard/..", "/sdcardx" })
            Is(Adb.Protected(no), "protected " + no);
        foreach (var yes in new[] { "/sdcard", "/sdcard/a", "/storage/1234-ABCD", "/storage/emulated/0/DCIM", "/data/local/tmp" })
            Is(!Adb.Protected(yes), "allowed " + yes);
        var spaced = Adb.ParseDevices("List of devices attached\n* daemon started\nadb-X1-ab (2)._adb-tls-connect._tcp device product:p model:Pixel_8\n192.168.0.9:5555 offline\n");
        Is(spaced.Count == 2 && spaced[0] is { Serial: "adb-X1-ab (2)._adb-tls-connect._tcp", State: "device", Model: "Pixel 8" } && spaced[1].State == "offline", "serial with a space");
        Is(Adb.RenameCommand("/sdcard", "a", "b").StartsWith("if [ -e '/sdcard/b' ]") && Adb.RenameCommand("/sdcard", "a", "A").StartsWith("mv -n '/sdcard/a' '/sdcard/.quackadb-rename-"), "rename");
        Is(Adb.RenameCommand("/sdcard", "a", "A").Contains("|| { mv -n '/sdcard/.quackadb-rename-"), "failed rename is undone");
        Is(Adb.ParseDevices("List\nx1 rescue\nx2 detached usb:1\n").Count == 2, "rare device states");
        Is(Adb.ParseList("regular file/1/99999999999999//sdcard/a/\nregular file/1/-99999999999999//sdcard/b/\n").Count == 2, "nonsense dates");
        var cutOff = false;
        try { Adb.Complete("regular file/1/1//sdcard/a/\n", ""); } catch (IOException) { cutOff = true; }
        Is(cutOff, "cut-off listing");
        Adb.Complete("x\n" + Adb.End + "\n", "");
        var l = Adb.ParseList("regular file/5/1700000000//sdcard/b c.txt/\r\ndirectory/1/1700000000//sdcard/Z/\r\nregular file/1/1700000000//sdcard/cut\nname/\n");
        Is(l.Count == 2 && l[1] is { IsDir: true, Name: "Z" } && l[0] is { Name: "b c.txt", Size: 5 }, "list");
        Is(Adb.ParseVolumes("private mounted null\npublic:179,1 mounted 1234-ABCD\r\npublic:8,1 mounted 55AA\npublic:8,2 unmounted 66BB\nemulated;0 mounted null\n")
            is [{ Path: "/storage/1234-ABCD", Kind: PlaceKind.SdCard }, { Path: "/storage/55AA", Kind: PlaceKind.Usb }], "volumes");
        Place[] plugged = [new("/sdcard", PlaceKind.Internal), new("/storage/1111-1111", PlaceKind.SdCard), new("/storage/2222-2222", PlaceKind.SdCard), new("/storage/3333-3333", PlaceKind.Usb)];
        Is(Adb.Distinguish([.. plugged], "    fsType=exfat fsUuid=1111-1111 fsLabel=My_Card \r\n    fsType=vfat fsUuid=2222-2222 fsLabel=null \n    fsType=vfat fsUuid=3333-3333 fsLabel=Alone \n")
            .Select(p => p.Extra).SequenceEqual(["", " (My_Card)", " 2", ""]), "two cards told apart");
        Is(Adb.Distinguish([.. plugged], "fsUuid=1111-1111 fsLabel=A\nfsUuid=2222-2222 fsLabel=A\n").Select(p => p.Extra).SequenceEqual(["", " 1", " 2", ""]), "cards with one name are numbered");
        var card = new Place("/storage/1234-ABCD", PlaceKind.SdCard);
        Is(Capture.LongSide((1080, 2400), 720) == 1600 && Capture.LongSide((2400, 1080), 0) == 0 && Capture.LongSide(null, 720) == 0, "recording size for scrcpy");
        Is(Reconnect.Doubles(["10.0.0.2:5", "adb-x (2)._adb-tls-connect._tcp", "10.0.0.3:5"], "adb-x (2)\t_adb-tls-connect._tcp\t10.0.0.2:5\r\nother\t_adb-tls-connect._tcp\t10.0.0.3:5\r\n").SequenceEqual([("10.0.0.2:5", "adb-x (2)._adb-tls-connect._tcp")]), "one phone found twice");
        Is(Reconnect.SamePlace("10.0.0.2:5", "10.0.0.2:6") && !Reconnect.SamePlace("10.0.0.2:5", "10.0.0.3:5") && !Reconnect.SamePlace("a1b2c3d", "a1b2c3e"), "same device on a new port");
        Is(Reconnect.ByNumber(["10.0.0.2:5", "adb-AB12-x (2)._adb-tls-connect._tcp", "10.0.0.3:5"], new Dictionary<string, string> { ["10.0.0.2:5"] = "AB12", ["10.0.0.3:5"] = "AB1", ["10.0.0.4:5"] = "AB12" }).SequenceEqual([("10.0.0.2:5", "adb-AB12-x (2)._adb-tls-connect._tcp")]), "one phone found twice, told by its number");
        Device byName = new("adb-x._adb-tls-connect._tcp", "device", "P", true), byAddress = new("10.0.0.2:5", "device", "P", true), other = new("10.0.0.3:5", "device", "P", true);
        string Once(string prefer, params Device[] found)
        {
            var (left, stay) = Reconnect.Once([.. found], [(byAddress.Serial, byName.Serial)], prefer);
            return string.Join(' ', left.Select(d => d == byName with { Twin = d.Twin } ? "name" : d.Serial == byAddress.Serial ? "address" : "other")) + "|" + (stay == byName.Serial ? "name" : stay == byAddress.Serial ? "address" : stay) + "|" + left[0].Twin;
        }
        Is(Once(null, byAddress, byName) == "name||False" && Once(byAddress.Serial, byAddress, byName) == "address|address|False" && Once(byName.Serial, other, byAddress, byName) == "other name|name|True", "one phone is listed once, as the one in use");
        Is(Once(byAddress.Serial, other, byAddress with { State = "offline" }, byName) == "other name|name|True" && Once(byName.Serial, byAddress, byName with { State = "offline" }) == "address|address|False", "the entry that works is kept");
        foreach (var brand in new[] { "Xiaomi", "Samsung", "Oppo / Realme / OnePlus", "Motorola", "vivo / iQOO", "Huawei / Honor", "Tecno / Infinix / itel", "Sony", "Asus", "Google Pixel", "LG", "Nokia", "TCL / Alcatel", "Lenovo", "ZTE / nubia", "Android TV", null })
        {
            var list = Optimize.ListFor(brand);
            Is(list.All(b => Apps.ValidPackage(b.Package)) && list.DistinctBy(b => b.Package).Count() == list.Count, "debloat list " + brand);
            Is(!list.Any(b => System.Text.RegularExpressions.Regex.IsMatch(b.Package, "launcher|inputmethod|keyboard|dialer|messaging|telephony|systemui|securitycenter|contacts|permissioncontroller|pushagent|safecenter|findphone|hwid|finddevice|findmy|webview|account|camera|\\.gallery|knox|cloudservice|(^com\\.google\\.android\\.gms)")), "debloat list leaves what the phone needs " + brand);
        }
        Is(Optimize.BrandOf("Xiaomi", "POCO") == "Xiaomi" && Optimize.BrandOf("OnePlus", "OnePlus") == "Oppo / Realme / OnePlus" && Optimize.BrandOf("motorola", "motorola") == "Motorola" && Optimize.BrandOf("Google", "google") == "Google Pixel" && Optimize.BrandOf("unknown", "generic") == null, "debloat brands");
        Is(Optimize.BrandOf("vivo", "iQOO") == "vivo / iQOO" && Optimize.BrandOf("HUAWEI", "HONOR") == "Huawei / Honor" && Optimize.BrandOf("TECNO MOBILE LIMITED", "TECNO") == "Tecno / Infinix / itel"
            && Optimize.BrandOf("itel", "Itel") == "Tecno / Infinix / itel" && Optimize.BrandOf("Sony", "Sony") == "Sony" && Optimize.BrandOf("asus", "asus") == "Asus", "more debloat brands");
        Is(Optimize.BrandOf("LGE", "lge") == "LG" && Optimize.BrandOf("HMD Global", "Nokia") == "Nokia" && Optimize.BrandOf("TCL", "Alcatel") == "TCL / Alcatel" && Optimize.BrandOf("LENOVO", "Lenovo") == "Lenovo"
            && Optimize.BrandOf("nubia", "nubia") == "ZTE / nubia" && Optimize.BrandOf("motorola", "lenovo") == "Motorola", "still more debloat brands");
        var seen = Optimize.Parse("Redmi\r\nXiaomi\r\n28\r\nnull\r\n1.0\r\n1\r\nnull\r\nnull\r\ntv=0\r\nhome=a.home/.M\r\n==all\r\npackage:com.miui.videoplayer\r\npackage:com.miui.player\r\npackage:com.miui.notes\r\npackage:a.other\r\n==in\r\npackage:com.miui.videoplayer\r\npackage:com.miui.notes\r\npackage:a.other\r\n==off\r\npackage:com.miui.notes\r\n");
        Is(seen is { Brand: "Xiaomi", Sdk: 28, Speed: "1" } && seen.Present is [{ Package: "com.miui.videoplayer" }] && seen.Off.Select(b => b.Package).SequenceEqual(["com.miui.player", "com.miui.notes"]), "what is on and what can be restored");
        var threw = false;
        try { Optimize.Parse("x\ny\n30\n1\n1\n1\nnull\nnull\ntv=0\nhome=\n==all\n==in\n==off\n"); } catch (IOException) { threw = true; }
        Is(threw, "an unread app list is not an empty one");
        string SpeedOf(string three) => Optimize.Parse($"a\nb\n30\n{three}\nnull\nnull\ntv=0\nhome=\n==all\n==in\npackage:a.b\n==off\n").Speed;
        Is(SpeedOf("0\n0.0\n0") == "0" && SpeedOf(".5\n0.5\n0.5") == "0.5" && SpeedOf("2.0\n2\n2") == "2" && SpeedOf("1\n0.5\n1") == "", "animation speed as it is");
        Phone Set(string tv, string home) => Optimize.Parse($"Xiaomi\nXiaomi\n30\n1\n1\n1\nhostname\nmy.dns\ntv={tv}\nhome={home}\n==all\n==in\npackage:com.mitv.tvhome.atv\npackage:com.netflix.ninja\npackage:com.miui.player\n==off\n");
        Is(Set("1", "x/.M") is { Brand: "Android TV", Provider: "my.dns", Present.Count: 2 }, "a TV gets the TV list, whoever made it");
        Is(Set("1", "").Present is [{ Package: "com.netflix.ninja" }] && Set("1", "android/.Resolver").Present.Count == 1, "no clear home screen: the other one is left alone");
        Is(Set("1", "com.mitv.tvhome.atv/.Home").Present is [{ Package: "com.netflix.ninja" }], "the home screen in use is never offered");
        Is(Set("0", "x/.M") is { Brand: "Xiaomi", Present: [{ Package: "com.miui.player" }] }, "a phone gets no TV apps");
        Is(Optimize.Refusal("java.lang.SecurityException: Cannot disable system packages") && !Optimize.Refusal("error: device not found"), "only a refusal leads to removal");
        Is(Optimize.Freed("/dev/a 100 50 1000 5% /data\n/dev/a 100 40 1010 4% /data\n") == 10240 && Optimize.Freed("Error") == null, "freed space");
        Is(Apps.Named([new("a.one")], "a.one\tOne\t2.5\r\n") is [{ Name: "One", Version: "2.5", Under: "a.one" }], "app versions");
        Is(Adb.Compression(@"C:\roms\Game.NSP") is ["-Z"] && Adb.Compression("/sdcard/clip.mp4") is ["-Z"] && Adb.Compression("notes.txt") is [], "compression off only for packed files");
        var packages = Directory.CreateTempSubdirectory("quackadb").FullName;
        Directory.CreateDirectory(Path.Combine(packages, "Google.PlatformTools_x", "platform-tools"));
        Directory.CreateDirectory(Path.Combine(packages, "Other_x"));
        Is(Adb.FromWinget(packages).SequenceEqual([Path.Combine(packages, "Google.PlatformTools_x", "platform-tools")]) && !Adb.FromWinget(Path.Combine(packages, "none")).Any(), "adb from winget");
        Directory.Delete(packages, true);
        Is(new LocalSide().Free(Path.GetTempPath(), default).GetAwaiter().GetResult() > 0, "free space");
        Is(LocalFiles.ShareRoot(@"\\nas\films\new") == @"\\nas\films" && LocalFiles.ShareRoot(@"\\nas") == null && LocalFiles.ShareRoot(@"\\?\C:\x") == null && LocalFiles.ShareRoot(@"C:\films") == null, "share roots");
        Is(MyApps.Repo("https://github.com/me/my.app.git") == "me/my.app" && MyApps.Repo(" me/app ") == "me/app" && MyApps.Repo("me/..") == null && MyApps.Repo("-R/x") == null && MyApps.Repo("C:\\apps\\a.apk") == null && MyApps.Repo("me/a b") == null, "repository names");
        var rel = MyApps.Parse("""{"tag_name":"v1.0.0","assets":[{"name":"Tv-arm64-v8a.apk","browser_download_url":"https://github.com/me/tv/releases/download/v1.0.0/Tv-arm64-v8a.apk"},{"name":"Tv-universal.apk","browser_download_url":"https://github.com/me/tv/releases/download/v1.0.0/Tv-universal.apk"},{"name":"Tv-x86_64.apk","browser_download_url":"https://github.com/me/tv/releases/download/v1.0.0/Tv-x86_64.apk"},{"name":"../x.apk","browser_download_url":"https://github.com/me/tv/releases/download/v1.0.0/x.apk"},{"name":"y.apk","browser_download_url":"https://example.com/y.apk"}]}""", "me/tv");
        Is(rel.Apks.Count == 3 && MyApps.Pick(rel.Apks, ["arm64-v8a"]).Name == "Tv-arm64-v8a.apk" && MyApps.Pick(rel.Apks, ["x86"]).Name == "Tv-universal.apk" && MyApps.Pick([rel.Apks[0]], ["armeabi-v7a"]) == null && MyApps.Pick([new("Tv (x86).apk", "", null)], [""]) == null && MyApps.Parse("{}", "me/tv") == null, "my apps from a release");
        static string Release(string tag, string file, string more = "") => $$"""{"tag_name":"{{tag}}",{{more}}"assets":[{"name":"{{file}}","browser_download_url":"https://github.com/me/tv/releases/download/{{tag}}/{{file}}"}]}""";
        var mixed = "[" + string.Join(",", Release("desktop-v2", "Tv.exe"), Release("android-v3", "Beta.apk", "\"prerelease\":true,"), Release("android-v2", "Tv.apk"), Release("android-v1", "Old.apk")) + "]";
        Is(MyApps.Newest(mixed, "me/tv") is { Tag: "android-v2" } && MyApps.Newest("[]", "me/tv") == null && MyApps.Newest("{}", "me/tv") == null, "newest release with an APK");
        var about = Apps.Details("size=1048576\nsize=1048576\n    versionCode=5 minSdk=31 targetSdk=36\n    lastUpdateTime=2026-12-12 05:34:00\n    installerPackageName=com.android.vending\n    User 0: installed=true\n      firstInstallTime=2025-07-08 09:10:00\n        android.permission.CAMERA: granted=true\n    User 10: installed=false\n      firstInstallTime=1970-01-01 01:00:00\n        android.permission.RECORD_AUDIO: granted=true\n");
        Is(about.Count == 6 && about.Any(f => f.Value == "Google Play") && about[^1].Value == L.T("Camera") && Apps.Details("").Count == 0, "app details");
        string May(string dump) => Apps.Details(dump).FirstOrDefault(f => f.Label == L.T("Allowed to use"))?.Value;
        var none = L.T("None of the main permissions");
        Is(May("size=5\n") == null, "no word on permissions that were not read");
        Is(May("    User 0:\n    User 10:\n  Package [a.b] (1):\n    User 0: installed=true\n    User 10: installed=true\n  SharedUser [a.c] (2):\n    User 0:\n      android.permission.CAMERA: granted=true, flags=[ USER_SET ]\n    User 10:\n      android.permission.RECORD_AUDIO: granted=true\n") == L.T("Camera"), "permissions of a shared user ID");
        Is(May("    User 0: installed=false\n    User 10: installed=true\n      android.permission.CAMERA: granted=true\n") == L.T("Camera"), "permissions of an app only in a profile");
        Is(May("    User 0: installed=true\n      android.permission.CAMERA: granted=true, flags=[ USER_SET|REVOKED_COMPAT ]\n") == none, "a permission turned off for an old app");
        Is(May("    User 0: installed=true\nUid mode: MANAGE_EXTERNAL_STORAGE: allow\n") == L.T("Files and media") && May("    User 0: installed=true\nUid mode: MANAGE_EXTERNAL_STORAGE: ignore\nMANAGE_EXTERNAL_STORAGE: allow\n") == none, "access to all files");
        Is(Apps.Details("      firstInstallTime=1969-12-31 19:00:00\n").Count == 0, "a date that means never");
        var phone = Extras.Details("ro.product.manufacturer=Maker\nro.product.model=X\nro.build.version.release=15\nro.build.version.sdk=35\nMemTotal: 2048 kB\nMemAvailable: 1024 kB\nPhysical size: 1080x2400\nfps=60.0\nfps=120.00001\nup=90061.5 1\n  status: 2\n  level: 74\n  temperature: 230\n");
        Is(phone.Battery == 74 && phone.Facts.Any(f => f.Value == "Maker X") && phone.Facts.Any(f => f.Value == "1080 × 2400") && phone.Facts.Any(f => f.Value == "120 Hz") && phone.BatteryAbout.StartsWith(L.T("Charging")), "device details");
        var chips = Extras.Details("CPU part\t: 0xd05\nCPU part\t: 0xd05\nCPU part\t: 0xd41\nkhz=2000000\nkhz=2000000\nkhz=2200000\nGLES: Maker, Chip (TM) 7, OpenGL ES 3.2 build 1\ngpuhz=680000000\n").Facts.Select(f => f.Value).ToList();
        Is(chips.SequenceEqual([L.T("{0} cores", 3) + $": 1 × {2.2.ToString("0.##")} GHz, 2 × 2 GHz", "2 × Cortex-A55, 1 × Cortex-A78", "Chip (TM) 7 · OpenGL ES 3.2", "680 MHz"]), "processor and graphics");
        var odd = Extras.Details("CPU part\t: 0xd05\nkhz=2000000\nkhz=\nkhz=00000\nGLES: Google Inc. (ARM), ANGLE (ARM, Vulkan 1.3.278 (Mali-G715 (0xB8A21000)), Mali-G715-44.1.0), OpenGL ES 3.2 (ANGLE 2.1)\ngpuhz=\n").Facts.Select(f => f.Value).ToList();
        Is(odd.SequenceEqual([L.T("{0} cores", 3) + ": 1 × 2 GHz", "Cortex-A55", "Mali-G715 · OpenGL ES 3.2"]), "cores that are off, and ANGLE");
        Is(Extras.Details("khz=\nkhz=\n").Facts.Single().Value == L.T("{0} cores", 2), "cores without a speed");
        Is(Extras.Details("khz=\n").Facts.Single().Value == L.T("1 core"), "one core");
        Is(Extras.Details("up=999999999999\n").Facts.Count == 0, "a device with a nonsense clock");
        Is(Extras.Details("").Facts.Count == 0 && Extras.Details("").Battery == null, "a device that says nothing");
        string Png(int width, int height)
        {
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[width * height * 4], width * 4)));
            using var to = new MemoryStream();
            encoder.Save(to);
            return Convert.ToBase64String(to.ToArray());
        }
        bool HasIcon(string icon) => Apps.Named([new("a.one")], $"a.one\tOne\t2.5\t{icon}\r\n") is [{ Name: "One", Version: "2.5", Icon: not null }];
        Is(HasIcon(Png(72, 72)) && !HasIcon("") && !HasIcon("%") && !HasIcon("AAAA") && !HasIcon(Png(1, 5000)), "app icons, only the size the helper draws");
        string Answer(string tag, string host) => $$"""{"tag_name":"{{tag}}","assets":[{"name":"x-win-x64.zip","browser_download_url":"{{host}}/x.zip"},{"name":"x-win-x64.zip.sha256","browser_download_url":"{{host}}/x.sha256"},{"name":"x-win-x64.zip.sig","browser_download_url":"{{host}}/x.sig"}]}""";
        const string ours = "https://github.com/alexspbraz/QuackDroid/releases/download/v";
        Is(Update.Parse(Answer("v1.1.0", ours), new(1, 0, 0))?.Version == new Version(1, 1, 0) && Update.Parse(Answer("v1.0.0", ours), new(1, 0, 0)) == null
            && Update.Parse(Answer("v2.0.0", "https://example.com"), new(1, 0, 0)) == null && Update.Parse(Answer("v1.1", ours), new(1, 0, 0)) == null && Update.Parse(Answer("v1.0.0.1", ours), new(1, 0, 0)) == null && Update.Parse("{}", new(1, 0, 0)) == null && Update.Parse("<", new(1, 0, 0)) == null, "only a newer release from this project is taken");
        Is(Adb.FreeName("a.txt", false, ["a.txt", "a (2).txt"]) == "a (3).txt" && Adb.FreeName("v1.0", true, ["v1.0"]) == "v1.0 (2)" && Adb.FreeName("b", false, []) == "b", "free names on the device");
        var moved = Adb.PlaceCommand("/sdcard/a'b", "/storage/X", "a'b", true);
        Is(moved.StartsWith("if [ -e") && moved.IndexOf("cp -R") < moved.IndexOf("rm -rf '/sdcard/a'\\''b'") && !Adb.PlaceCommand("/sdcard/a", "/sdcard/b", "a", false).Contains("rm -rf '/sdcard/a'"), "a move removes the original only after the copy, a copy never");
        Is(LocalFiles.CanOpen("a.JPG") && !LocalFiles.CanOpen("notes.py") && !LocalFiles.CanOpen("x.svg") && !LocalFiles.CanOpen("noending") && LocalFiles.CanRun("notes.py"), "only harmless files open from a device");
        Is(Adb.Why("Failure [INSTALL_FAILED_VERSION_DOWNGRADE]").Length < 60 && Adb.Why("odd") == "odd", "install errors in plain words");
        {
            var keys = Directory.CreateTempSubdirectory().FullName;
            try
            {
                var (key, file) = (Path.Combine(keys, "key"), Path.Combine(keys, "zip"));
                var open = Update.NewKey(key);
                File.WriteAllText(file, "release");
                Update.Sign(key, file, open);
                var signature = File.ReadAllText(file + ".sig");
                Is(Update.Signed(File.ReadAllBytes(file), signature, open) && !Update.Signed("changed"u8.ToArray(), signature, open)
                    && !Update.Signed(File.ReadAllBytes(file), signature, Update.Key) && !Update.Signed([], "no signature", open), "only a signed update is taken");
            }
            finally { Directory.Delete(keys, true); }
        }
        Is(Update.SumMatches([1, 2, 3], Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(new byte[] { 1, 2, 3 })).ToLowerInvariant() + "  x.zip") && !Update.SumMatches([1], "00  x.zip"), "download sum");
        var swap = Directory.CreateTempSubdirectory("quackswap").FullName;
        try
        {
            var (ready, exe) = (Path.Combine(swap, "ready"), Path.Combine(swap, "app.exe"));
            File.WriteAllText(exe, "1");
            try { Update.Swap(ready, exe); } catch (IOException) { }
            Is(File.ReadAllText(exe) == "1", "no download, the app stays");
            File.WriteAllText(ready, "2");
            // Open the way Windows holds a running program: it may be renamed.
            using (new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) Update.Swap(ready, exe);
            Is(File.ReadAllText(exe) == "2" && File.ReadAllText(exe + ".old") == "1" && !File.Exists(ready) && !File.Exists(exe + ".new"), "an update in place");
        }
        finally { Directory.Delete(swap, true); }
        Is(Apps.Named([new("a.one"), new("b.two")], "b.two\tAlpha\r\njunk\n") is [{ Package: "a.one", Name: "" }, { Package: "b.two", Name: "Alpha" }] or [{ Name: "Alpha" }, { Name: "" }], "app names");
        Is(Capture.ScreenSize("init=1080x2400 cur=2400x1080") == (2400, 1080) && Capture.ScreenSize("Physical size: 1080x2400\nOverride size: 720x1600") == (720, 1600) && Capture.ScreenSize("no") == null, "screen size");
        Is(Capture.RecordOptions((2400, 1080), 720, 8) == " --bit-rate 8000000 --size 1600x720" && Capture.RecordOptions((640, 480), 720, 0) == "" && Capture.RecordOptions(null, 720, 0) == "", "recording options");
        Is(Capture.MirrorOptions(1280, 0, 60).SequenceEqual(["--max-size=1280", "--max-fps=60"]), "live screen options");
        Is(Reconnect.Remember(["10.0.0.2:1", "10.0.0.3:1"], "10.0.0.3:9").SequenceEqual(["10.0.0.3:9", "10.0.0.2:1"]), "a device is remembered once, newest first");
        Is(Reconnect.Missing(["10.0.0.2:1", "10.0.0.3:1", "10.0.0.4:1"], ["10.0.0.2:7", "adb-x._adb-tls-connect._tcp"], "adb-x\t_adb-tls-connect._tcp\t10.0.0.3:5\r\n").SequenceEqual(["10.0.0.4:1"]), "only devices that are not there are looked for");
        const string Found = "adb-x\t_adb-tls-connect._tcp\t10.0.0.3:5\r\n", Named = "adb-x._adb-tls-connect._tcp";
        Is(Reconnect.Listed("10.0.0.3:1", ["usb", "10.0.0.2:7", Named], Found) == Named && Reconnect.Listed("10.0.0.2:1", [Named, "10.0.0.2:7"], Found) == "10.0.0.2:7" && Reconnect.Listed("10.0.0.4:1", [Named], Found) == null, "a device used before, by name or on another port");
        Is(Reconnect.Entries(Named, ["10.0.0.2:5", "10.0.0.3:5", Named], Found).SequenceEqual([Named, "10.0.0.3:5"]) && Reconnect.Entries("10.0.0.2:5", ["10.0.0.2:5", "10.0.0.3:5", Named], Found).Count == 1, "disconnecting takes both entries of one phone, and no other");
        Is(Reconnect.Missing(["10.0.0.3:1"], ["adb-x (2)._adb-tls-connect._tcp"], "adb-x (2)\t_adb-tls-connect._tcp\t10.0.0.3:5\n").Count == 0, "a device whose name has a space is there");
        Is(Reconnect.Usable([null, "", "10.0.0.2", "-a:1", "a b:1", "10.0.0.2:1", "10.0.0.2:2", "tv.lan:5555"]).SequenceEqual(["10.0.0.2:1", "tv.lan:5555"]), "only usable addresses are kept");
        var app = Directory.CreateTempSubdirectory().FullName;
        var (shot, saved) = (Path.Combine(app, "a.png"), Path.Combine(app, "b.jpg"));
        void Shoot()
        {
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(40, 80, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, new byte[40 * 80 * 4], 160)));
            using var to = File.Create(shot);
            encoder.Save(to);
        }
        Shoot();
        Capture.SavePicture(shot, saved, 50);
        using (var from = File.OpenRead(saved))
            Is(System.Windows.Media.Imaging.BitmapFrame.Create(from) is { PixelWidth: 20, PixelHeight: 40, Decoder: System.Windows.Media.Imaging.JpegBitmapDecoder }, "a screenshot becomes a smaller JPEG");
        File.WriteAllText(shot, "no picture");
        var kept = new FileInfo(saved).Length;
        try { Capture.SavePicture(shot, saved, 50); } catch (Exception ex) when (ex is NotSupportedException or FormatException) { }
        Is(new FileInfo(saved).Length == kept, "a damaged screenshot does not cost the file it would replace");
        var inner = Directory.CreateDirectory(Path.Combine(app, "scrcpy-win64-v5.1", "scrcpy-win64-v5.1")).FullName;
        Is(Mirror.Unzipped(app).Contains(inner), "an unzipped scrcpy is found next to the app");
        Directory.Delete(app, true);
        Is(new[] { "10.0.0.2", "172.16.0.1", "172.31.0.1", "192.168.1.2", "169.254.1.1", "fe80::1", "fd00::1" }.All(a => Adb.IsLocal(System.Net.IPAddress.Parse(a)))
            && !new[] { "8.8.8.8", "172.32.0.1", "192.169.1.1", "0.0.0.0", "2001:4860::1", "a00::1" }.Any(a => Adb.IsLocal(System.Net.IPAddress.Parse(a))), "only local addresses are searched");
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var at = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        Is(Task.Run(() => Adb.OpenPorts(System.Net.IPAddress.Loopback, at - 2, Math.Min(at + 2, 65535), default)).Result.Contains(at), "an open port is found");
        listener.Stop();
        Is(Adb.ConnectAddress("a\t_adb-tls-connect._tcp\t10.0.0.21:1\nb\t_adb-tls-connect._tcp\t10.0.0.2:4567\r\n", "10.0.0.2") == "10.0.0.2:4567"
            && Adb.ConnectAddress("a\t_adb-tls-pairing._tcp\t10.0.0.2:4567\n", "10.0.0.2") == null, "connect to the device just paired, and no other");
        Is(Adb.PairingCode("quack-a", "p") == "WIFI:T:ADB;S:quack-a;P:p;;"
            && Adb.PairingAddress("List\nother\t_adb-tls-pairing._tcp\t10.0.0.9:1\nquack-a (2)\t_adb-tls-pairing._tcp.\t10.0.0.2:4567\r\n", "quack-a") == "10.0.0.2:4567"
            && Adb.PairingAddress("quack-a\t_adb-tls-connect._tcp\t10.0.0.2:4567\n", "quack-a") == null, "pairing by QR code finds only its own device");
        const string crash = "12-23 18:00:00.000 E/AndroidRuntime( 1): FATAL EXCEPTION: main", chatter = "12-23 18:00:00.000 I/Tag( 1): E/AndroidRuntime";
        Is(Logs.Matches(crash, 3, "") && Logs.Matches(crash, 2, "fatal") && !Logs.Matches(crash, 0, "absent") && !Logs.Matches(chatter, 3, "") && !Logs.Matches(chatter, 1, "") && Logs.Matches(chatter, 0, ""), "log filter");
        string[] Filled(string log, bool crashes)
        {
            var into = new System.Collections.Concurrent.ConcurrentQueue<string>();
            Logs.Fill(new StringReader(log), into, crashes, 2).GetAwaiter().GetResult();
            return [.. into];
        }
        Is(Filled("a\nb\nc", false).SequenceEqual(["b", "c"]) && Filled($"{crash}\n{chatter}\n{chatter}\n{chatter}", true).SequenceEqual([crash]), "chatter does not push out a crash");
        Is(Adb.PairingAddress("quack-ab\t_adb-tls-pairing._tcp\t10.0.0.9:1\nquack-a\t_adb-tls-pairing._tcp\t10.0.0.9:1 -x\n", "quack-a") == null, "names and addresses made up by others on the network");
        Is(Adb.NoTrace("Error: bad APK\n\tat a.b(C.java:1)\nCaused by: x\n\t... 9 more\nFailure [X]\n") == "Error: bad APK\nFailure [X]", "no stack trace");
        Is(Adb.Failure("", "[ 91%] /sdcard/a\r[ 92%] /sdcard/a\r\n") == "The copy stopped. Check the connection and that the storage is still there."
            && Adb.Failure("adb: error: read failed\n", "[  1%] /sdcard/a\n") == "adb: error: read failed", "a failed copy says why, not how far it got");
        Place[] two = [new("/sdcard", PlaceKind.Internal), card with { Total = 9, Free = 5 }];
        Is(Folders.Parent(card.Path, two) == "" && Folders.Parent("", two) == "" && Folders.Parent(card.Path + "/a", two) == card.Path && Folders.Parent("/sdcard", [two[0]]) == "/sdcard", "up to the drive list");
        Is(Folders.Join("", "SD card", two) == card.Path && Folders.Join("", "Internal storage", two) == "/sdcard" && Folders.Join("/sdcard", "a", two) == "/sdcard/a", "a drive's row leads to its folder");
        Is(Folders.List(two) is [{ Name: "Internal storage", IsDir: true }, { Name: "SD card", Size: 5 }], "drive rows");
        Is(Folders.List([card, card with { Total = 9 }]).Select(x => new Row(x, null).Size).SequenceEqual(["", L.T("{0} free", "0 B")]), "unknown free space is not a full drive");
        Is(Folders.Clean("", two) == "" && Folders.Clean("", [two[0]]) == "/sdcard" && Folders.Clean("", []) == "/sdcard" && Folders.Clean("sdcard/../a", two) == "/a", "no list for one storage");
        bool Pulled(string dir) => Folders.Gone(dir, two, [two[0]]);
        Is(Pulled(card.Path) && Pulled(card.Path + "/a") && Pulled("") && !Pulled("/sdcard/a") && !Pulled("/system") && !Folders.Gone("", [two[0]], two), "gone with its drive");
        Is(FilePane.Kept([card.Path, "", "/sdcard", "/sdcard/a"], "/sdcard", Pulled).SequenceEqual(["/sdcard/a"])
            && FilePane.Kept(["/sdcard", card.Path, "/sdcard", "/system"], "/x", Pulled).SequenceEqual(["/system", "/sdcard"]) && FilePane.Kept(["", card.Path], "", x => x == card.Path).Count == 0, "history without a pulled drive");
        Is(Folders.Crumbs("", two, "Phone").SequenceEqual([("Phone", "")]) && Folders.Crumbs(card.Path, two, "Phone").SequenceEqual([("Phone", ""), ("SD card", card.Path)])
            && Folders.Crumbs("/system", two, "Phone")[0].Path == "/" && Folders.Crumbs("/sdcard", [two[0]], "Phone").Count == 1, "crumbs from the drive list");
        Is(Adb.ParseDf(card, "Filesystem 1K-blocks Used Available Use% Mounted on\n/dev/fuse 1000 600 400 60% /storage/x\n") is { Total: 1024000, Free: 409600 }, "df");
        Is(Adb.ParseDf(card, "df: nope\n") == card, "df error");
        Is(Adb.Clean("storage/./emulated//0/../") == "/storage/emulated" && Adb.Clean("/../..") == "/" && Adb.Clean("/a b/") == "/a b", "clean path");
        Is(Adb.Protected(Adb.Clean("/storage/.")), "protected through a typed path");
        Place[] places = [new("/sdcard", PlaceKind.Internal), card];
        Is(Adb.Crumbs("/storage/1234-ABCD/a/b", places).SequenceEqual([("SD card", card.Path), ("a", card.Path + "/a"), ("b", card.Path + "/a/b")]), "crumbs");
        Is(Adb.Crumbs("/sdcard2", places).SequenceEqual([("Device", "/"), ("sdcard2", "/sdcard2")]) && Adb.Crumbs("/", places).Count == 1 && Adb.Crumbs("", []).Count == 1, "crumbs outside storage");
        Entry[] files = [new("b", false, 9, new(2026, 1, 1)), new("a", false, 5, new(2026, 1, 2)), new("Z", true, 0, new(2026, 1, 3))];
        string Sorted(string by, bool down) => string.Concat(files.Order(new EntryOrder(by, down)).Select(x => x.Name));
        Is(Sorted("Name", false) == "Zab" && Sorted("Name", true) == "Zba" && Sorted("Size", false) == "Zab" && Sorted("Modified", false) == "Zba", "sorting");
        var d = Adb.ParseDevices("List of devices attached\nabc device product:x model:Pixel_8 device:k\nz unauthorized\n\n");
        Is(d.Count == 2 && d[0].Model == "Pixel 8" && d[1].State == "unauthorized", "devices");
        Is(d[0].ToString() == "Pixel 8 · USB" && d[1].ToString() == "z (not allowed yet) · USB"
            && Adb.ParseDevices("List\na device model:P\nb device model:P\n")[1].ToString() == "P · USB · b", "devices of one model told apart");
        Is(Adb.ParseDevices("List\nabc device model:P\nadb-abc-x (2)._adb-tls-connect._tcp device model:P\n") is [var cable, var air] && cable.ToString() == "P · USB" && air.ToString() == "P · Network" && !cable.Wireless && air.Wireless, "one device on a cable and over the network");
        Is(d[0].Same(d[0] with { Twin = true }) && !d[0].Same(d[0] with { State = "offline" }) && !d[0].Same(d[1]) && !d[0].Same(null), "a second device of the same model changes nothing");
        Is(Adb.ParseList("regular file/9223372036854775807/1//sdcard/a/\nregular file/9223372036854775807/1//sdcard/b/\n").Sum(x => x.Size) > 0, "nonsense sizes can be added up");
        Is(Adb.WithPort("192.168.0.9") == "192.168.0.9:5555" && Adb.WithPort("192.168.0.9:37000") == "192.168.0.9:37000", "usual port");
        // Android 7: stat has no -L, and find crashes when -iname follows a test that failed.
        Is(Adb.Refused("quackadb-end\n", "find: exec stat: Argument list too long\n") && Adb.Refused("regular file/1/1//sdcard/a/\nquackadb-end\n", "Argument list too long")
            && !Adb.Refused("quackadb-end\n", "") && !Adb.Refused("", "cd: /x: Permission denied") && !Adb.Refused("directory/1/1//sdcard/a/\nquackadb-end\n", "find: /sdcard/b: Permission denied"), "refused listing");
        Is(!Adb.Stats.Contains("stat -L -c") && !Adb.LinkStats.Contains("-L"), "stat without -L");
        Is(Extras.SearchCommand("/sdcard", "a") is var s && s.IndexOf("-iname") < s.IndexOf("-mindepth"), "search on Android 7");
    }

    static void Languages(string log)
    {
        Is(L.Parse("{ broken") == null && L.Parse("[1]") == null && L.Parse("{\"a\":1}") == null && L.Parse("null") == null, "broken language file");
        Is(L.Fits("{0} of {1}", "{1}: {0}") && !L.Fits("{0} of {1}", "{0}") && !L.Fits("Copy", "{0}") && !L.Fits("Copy", "a { b") && !L.Fits("{0}", "{0} }"), "placeholders");
        Is(L.Usable(new() { ["a"] = "b", ["c"] = "", ["d"] = null, ["{0}"] = "x" }).Keys is var u && u.SequenceEqual(["a"]), "bad entries stay English");
        string[] tags = ["pt-BR", "pt-PT", "de"];
        Is(L.Chosen("System", "pt-PT", tags) == "pt-PT" && L.Chosen("System", "pt-AO", tags) == "pt-BR" && L.Chosen("System", "de-AT", tags) == "de"
            && L.Chosen("System", "en-GB", tags) == null && L.Chosen("en", "pt-PT", tags) == null && L.Chosen("de", "pt-PT", tags) == "de"
            && L.Chosen("xx", "pt-PT", tags) == "pt-PT" && L.Chosen(null, "fr-FR", tags) == null, "language choice");
        Is(L.T("Copy {0}", 1) == "Copy 1" && L.N(1, "one", "{0} many") == "one" && L.N(2, "one", "{0} many") == "2 many", "English without a language");

        // A translator's folder, loaded and applied.
        var folder = Directory.CreateTempSubdirectory("quacklang").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "qq-QQ.json"), "{\"Copy\":\"Kopie\",\"{0} free\":\"no hole\"}");
            File.WriteAllText(Path.Combine(folder, "xx.json"), "{ broken");
            File.WriteAllText(Path.Combine(folder, "template.json"), "{}");
            Dictionary<string, Dictionary<string, string>> all;
            File.WriteAllText(Path.Combine(folder, "aa.json"), "{}");
            using (new FileStream(Path.Combine(folder, "aa.json"), FileMode.Open, FileAccess.Read, FileShare.None)) all = L.All(folder);
            Is(!all.ContainsKey("aa") && all.ContainsKey("qq-QQ") && !all.ContainsKey("xx") && !all.ContainsKey("template"), "language folder");
            L.Use(all["qq-QQ"]);
            Is(L.T("Copy") == "Kopie" && L.T("Paste") == "Paste" && L.T("{0} free", 5) == "5 free", "a language applied");
        }
        finally
        {
            // The later tests read English.
            L.Use([]);
            Directory.Delete(folder, true);
        }

        var keys = SourceTexts();
        var app = System.Reflection.Assembly.GetExecutingAssembly();
        var template = L.Parse(L.Embedded("Languages/template.json"));
        if (template == null || !template.Keys.ToHashSet().SetEquals(keys) || template.Values.Any(v => v != ""))
        {
            var fresh = log + ".template.json";
            var relaxed = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            File.WriteAllText(fresh, System.Text.Json.JsonSerializer.Serialize(keys.ToDictionary(k => k, _ => ""), relaxed) + "\n");
            throw new Exception($"Languages/template.json is out of date. Copy {fresh} over it and build again.");
        }
        foreach (var name in app.GetManifestResourceNames().Where(n => n.StartsWith("Languages/") && n != "Languages/template.json"))
        {
            var file = L.Parse(L.Embedded(name));
            Is(file != null, name + " is not valid JSON of texts");
            foreach (var (english, text) in file)
            {
                Is(keys.Contains(english), $"{name}: unknown text “{english}”");
                Is(english == L.NameKey || string.IsNullOrEmpty(text) || L.Fits(english, text), $"{name}: wrong placeholders for “{english}”");
            }
        }
    }

    /// <summary>Every text the sources pass to L, with the key for the language's name.</summary>
    static HashSet<string> SourceTexts()
    {
        const string literal = "\"((?:[^\"\\\r\n]|\\.)*)\"";
        HashSet<string> found = [L.NameKey];
        var names = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceNames();
        foreach (var name in names.Where(n => n.StartsWith("src/") && n is not ("src/SelfTest.cs" or "src/Demo.cs" or "src/L.cs")).Order(StringComparer.Ordinal))
        {
            var source = L.Embedded(name);
            if (name.EndsWith(".cs"))
                foreach (System.Text.RegularExpressions.Match call in System.Text.RegularExpressions.Regex.Matches(source, @"\bL\.([TN])\("))
                {
                    var one = call.Groups[1].Value == "T";
                    var pattern = (one ? @"\G\s*" + literal : @"\G[^""]*?,\s*" + literal + @",\s*" + literal) + @"\s*[,)]";
                    var m = new System.Text.RegularExpressions.Regex(pattern).Match(source, call.Index + call.Length);
                    Is(m.Success, $"{name}: L.{call.Groups[1].Value} needs plain literal texts, near “{source.Substring(call.Index, Math.Min(60, source.Length - call.Index))}”");
                    foreach (var g in m.Groups.Values.Skip(1)) found.Add(System.Text.RegularExpressions.Regex.Unescape(g.Value));
                }
            else
                foreach (var a in System.Xml.Linq.XDocument.Parse(source).Descendants().SelectMany(e => e.Attributes()))
                {
                    if (System.Text.RegularExpressions.Regex.Match(a.Value, @"^\{local:T '(.*)'\}$") is { Success: true } m) found.Add(m.Groups[1].Value.Replace("\\'", "'"));
                    // Unquoted or spaced forms would work in the app and never reach the template.
                    else if (a.Value.StartsWith("{local:T")) Is(false, $"{name}: write {{local:T '…'}}, not “{a.Value}”");
                    else Is(a.Name.LocalName is not ("Text" or "Content" or "ToolTip" or "Header" or "Title" or "AutomationProperties.Name")
                        || a.Value.StartsWith('{') || a.Value == "QuackDroid" || !a.Value.Any(char.IsAsciiLetter), $"{name}: “{a.Value}” is not translatable; use {{local:T '…'}}");
                }
        }
        return found;
    }

    static void Maths()
    {
        var m = new SpeedMeter();
        m.Add(0, 0);
        Is(m.Speed == 0, "speed unknown");
        for (var t = 1; t <= 10; t++) m.Add(t, t * 100);
        Is(m.Speed == 100, "speed");
        for (var t = 11; t <= 30; t++) m.Add(t, 1000);
        Is(m.Speed == 0, "stalled");
        Is(Format.Size(1536).Replace(',', '.') == "1.5 KB" && Format.Size(0) == "0 B" && Format.Size(5L << 30) == "5 GB", "size format");
        Is(Format.Time(TimeSpan.FromSeconds(65)) == "1 min 5 s" && Format.Time(TimeSpan.FromMinutes(125)) == "2 h 5 min", "time format");
        List<string> left = [];
        var tree = Adb.ParseTree("directory/4096/1//sdcard/D/\nregular empty file/0/1//sdcard/D/e/\r\nregular file/7/1//sdcard/D/s/f.bin/\nregular file/7/1//etc/x/\n"
            + "symbolic link/7/1//sdcard/D/ln/\nregular file/7/1//sdcard/D/two\nlines/\n", "/sdcard/D", left);
        Is(left.Count == 2 && tree.Select(n => $"{n.Rel}:{n.Size}").SequenceEqual([":0", "e:0", "s/f.bin:7"]), "device tree");
        Is(LocalFiles.Parent(@"C:\") == "" && LocalFiles.Parent(@"C:\a") == @"C:\" && LocalFiles.Parent("") == "", "pc parent");
        Is(LocalFiles.Crumbs(@"C:\a\b").SequenceEqual([("This PC", ""), ("C:", @"C:\"), ("a", @"C:\a"), ("b", @"C:\a\b")]) && LocalFiles.Crumbs("").Count == 1, "pc crumbs");
        Is(LocalFiles.Clean("c:", @"D:\x") == @"c:\" && LocalFiles.Clean("This PC", @"D:\x") == "" && LocalFiles.Clean("\"C:\\a\\\"", "") == @"C:\a" && LocalFiles.Clean("..", @"D:\x\y") == @"D:\x", "pc typed path");
        Is(new LocalSide().NameOf(@"C:\") == "" && new LocalSide().NameOf(@"C:\a\b\") == "b" && new AdbSide("").NameOf("/sdcard/a\\b/") == "a\\b", "names of paths");
        Is(!Plan.ValidOnWindows("a:b") && !Plan.ValidOnWindows(@"a\..\b") && !Plan.ValidOnWindows("con.txt") && !Plan.ValidOnWindows("x.")
            && !Plan.ValidOnWindows("..") && Plan.ValidOnWindows("João & co.txt"), "windows names");
    }

    /// <summary>Copying and moving inside the device, and saving and installing an app as a set of parts.</summary>
    static async Task OnDevice(string serial, Action<string> say)
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        // Two file systems: the card as apps see it, and the shell's own folder.
        var (here, there) = ("/sdcard/_qd_" + id, "/data/local/tmp/_qd_" + id);
        var local = Directory.CreateTempSubdirectory("quackdroid").FullName;
        Task<string> Sh(string command) => Adb.Shell(serial, command);
        async Task<bool> Fails(string command) { try { await Sh(command); return false; } catch (IOException) { return true; } }
        try
        {
            await Sh($"mkdir -p {here}/a/sub {here}/b {there} && echo quack > {Adb.Q(here + "/a/sub/it's é.txt")}");
            await Sh(Adb.PlaceCommand(here + "/a", here + "/b", "a", false));
            await Sh($"[ -f {Adb.Q(here + "/b/a/sub/it's é.txt")} ] && [ -d {here}/a ]");
            Is(await Fails(Adb.PlaceCommand(here + "/a", here + "/b", "a", false)), "never onto something");
            await Sh(Adb.PlaceCommand(here + "/a", here + "/b", "a (2)", true));
            await Sh($"[ -d '{here}/b/a (2)/sub' ] && [ ! -e {here}/a ]");
            await Sh(Adb.PlaceCommand(here + "/b/a", there, "a", true));
            await Sh($"[ -f {Adb.Q(there + "/a/sub/it's é.txt")} ] && [ ! -e {here}/b/a ]");
            Is((await Sh($"ls -A {there}")).Trim() == "a", "no temporary folder left");
            // A folder name is text, also where the shell's trap holds it.
            var odd = here + "/o'$(kill -9 $$)`x` $HOME";
            await Sh("mkdir " + Adb.Q(odd));
            await Sh(Adb.PlaceCommand(here + "/b", odd, "b", false));
            await Sh($"[ -d {Adb.Q(odd + "/b")} ]");
            say("copy and move on the device ok");

            // Uninstalling costs an app its data: only ever on an emulator.
            if (!serial.StartsWith("emulator-")) return;
            var user = await Apps.User(serial, default);
            var all = await Apps.List(serial);
            say($"user {user}, {all.Count} installed apps listed");
            var package = all.Count > 0 ? all[0].Package : null;
            if (package == null) return;
            var saved = await Apps.Save(serial, package, local, _ => true, default);
            // As a folder of parts, so that it goes in through an install session, also when it is one file.
            if (File.Exists(saved))
            {
                var folder = Directory.CreateDirectory(Path.Combine(local, "parts")).FullName;
                File.Move(saved, Path.Combine(folder, "base.apk"));
                saved = folder;
            }
            await Adb.Install(serial, saved, default);
            var zip = Path.Combine(local, "set.apks");
            System.IO.Compression.ZipFile.CreateFromDirectory(saved, zip);
            await Adb.Install(serial, zip, default);
            Is((await Sh("ls /data/local/tmp/.quackadb-* 2>/dev/null; true")).Trim().Length == 0, "no parts left on the device");
            say($"{package}: saved and installed again from a folder and from .apks");
            await Apps.Uninstall(serial, package, default);
            Is((await Apps.List(serial)).All(a => a.Package != package), "uninstalled");
            await Adb.Install(serial, saved, default);
            say("uninstalled and put back");
        }
        finally
        {
            try { await Sh($"rm -rf {here} {there}"); }
            catch (IOException) { }
            Directory.Delete(local, true);
        }
    }

    static async Task RoundTrip(string serial, Action<string> say)
    {
        Adb.Find();
        Adb.StartServer();
        using (var keys = await KeyHelper.Start(serial))
        {
            Is(keys != null, "key helper starts");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // 0 is the unknown key: it moves nothing.
            for (var i = 0; i < 5; i++) Is(await keys.Press("0"), "key helper press");
            say($"key helper: {clock.ElapsedMilliseconds / 5} ms a key");
        }
        await OnDevice(serial, say);
        foreach (var card in (await Adb.Places(serial, [], default)).Select(x => x.Path))
        {
            var test = "_quackadb_test_" + Guid.NewGuid().ToString("N")[..8];
            var remote = Adb.Join(card, test);
            var local = Directory.CreateTempSubdirectory("quackadb").FullName;
            var name = "João's test & 1.txt";
            File.WriteAllText(Path.Combine(local, name), "quack");
            await Adb.Shell(serial, "mkdir " + Adb.Q(remote));
            try
            {
                await Adb.Push(serial, Path.Combine(local, name), Adb.Join(remote, name), default);
                Is((await Adb.List(serial, remote)) is [{ Size: 5 } e] && e.Name == name, "upload + list");
                var side = new AdbSide(serial);
                Is((await side.Stat(Adb.Join(remote, name), default)) is { Size: 5, IsDir: false }, "stat");
                Is(await side.Stat(Adb.Join(remote, "missing"), default) == null, "stat missing");
                Is((await side.Tree(remote, default)).Item1.Select(n => n.Rel).Order().SequenceEqual(["", name]), "tree");
                Is(await side.Free(remote, default) > 0, "df");
                await Adb.Shell(serial, $"cp {Adb.Q(Adb.Join(remote, name))} {Adb.Q(Adb.Join(remote, "part"))}");
                var refused = false;
                try { await side.Move(Adb.Join(remote, "part"), Adb.Join(remote, name), false, default); } catch (IOException) { refused = true; }
                Is(refused, "move keeps an existing file");
                await side.Move(Adb.Join(remote, "part"), Adb.Join(remote, name), true, default);
                await Adb.Shell(serial, $"mv -n {Adb.Q(Adb.Join(remote, name))} {Adb.Q(Adb.Join(remote, "renamed é.txt"))}");
                var back = Directory.CreateDirectory(Path.Combine(local, "back")).FullName;
                await Adb.Pull(serial, Adb.Join(remote, "renamed é.txt"), Path.Combine(back, "renamed é.txt"), default);
                Is(File.ReadAllText(Path.Combine(back, "renamed é.txt")) == "quack", "download");
                await Adb.Shell(serial, "rm -rf " + Adb.Q(Adb.Join(remote, "renamed é.txt")));
                Is((await Adb.List(serial, remote)).Count == 0, "delete");
                say($"{card}: upload, list, stat, tree, move, rename, download, delete ok");
            }
            finally
            {
                await Adb.Shell(serial, "rm -rf " + Adb.Q(remote));
                Directory.Delete(local, true);
            }
        }
    }

    // A made-up source listing, for names a Windows disk cannot hold.
    class Listed(params Node[] nodes) : LocalSide, ISide
    {
        Task<(List<Node>, List<string>)> ISide.Tree(string path, CancellationToken ct) => Task.FromResult((nodes.ToList(), new List<string>()));
    }

    class Blind : LocalSide, ISide
    {
        Task<Node> ISide.Stat(string path, CancellationToken ct) => throw new IOException("cannot tell");
    }

    static async Task Transfers()
    {
        var root = Directory.CreateTempSubdirectory("quackadb").FullName;
        try
        {
            var from = Directory.CreateDirectory(Path.Combine(root, "src", "D")).FullName;
            Directory.CreateDirectory(Path.Combine(from, "empty"));
            Directory.CreateDirectory(Path.Combine(from, "sub"));
            File.WriteAllText(Path.Combine(from, "zero"), "");
            File.WriteAllText(Path.Combine(from, "sub", "a.txt"), "0123456789");
            File.WriteAllText(Path.Combine(from, "hidden"), "h");
            File.SetAttributes(Path.Combine(from, "hidden"), FileAttributes.Hidden);

            var local = new LocalSide();
            // Writes half, waits, writes the rest: slow enough to poll and to cancel.
            var half = new TaskCompletionSource();
            var hold = 0;
            async Task SlowCopy(string f, string t, CancellationToken ct)
            {
                var data = await File.ReadAllBytesAsync(f, ct);
                await File.WriteAllBytesAsync(t, data[..(data.Length / 2)], ct);
                half.TrySetResult();
                await Task.Delay(hold, ct);
                await File.WriteAllBytesAsync(t, data, ct);
            }
            var route = new Route(local, local, SlowCopy, true);
            var queue = new TransferQueue(10, 1);

            Result Taken()
            {
                Is(queue.Finished.TryDequeue(out var r), "no result");
                return r;
            }
            async Task<Result> Run(Plan p)
            {
                queue.Add(p);
                await queue.Idle;
                return Taken();
            }

            var dst = Directory.CreateDirectory(Path.Combine(root, "dst")).FullName;
            var plan = await Plan.Prepare(route, [from], dst);
            Is(plan.Files.Count == 3 && plan.Dirs.Count == 3 && plan.Conflicts.Count == 0, "plan");
            var result = await Run(plan);
            var a = Path.Combine(dst, "D", "sub", "a.txt");
            Is(!result.Problem && Directory.Exists(Path.Combine(dst, "D", "empty")) && File.ReadAllText(a) == "0123456789"
                && File.Exists(Path.Combine(dst, "D", "zero")) && File.Exists(Path.Combine(dst, "D", "hidden")), "folder copy: " + result.Message);

            // Existing files stay untouched unless overwriting was chosen.
            File.WriteAllText(a, "mine");
            plan = await Plan.Prepare(route, [from], dst);
            Is(plan.Conflicts.Count == 3, "conflicts");
            await Run(plan);
            Is(File.ReadAllText(a) == "mine", "skip existing");

            // A file that appeared after the question was asked is not overwritten either.
            var late = Directory.CreateDirectory(Path.Combine(root, "late")).FullName;
            var one = Path.Combine(from, "sub", "a.txt");
            plan = await Plan.Prepare(route, [one], late);
            plan.Overwrite = true;
            File.WriteAllText(Path.Combine(late, "a.txt"), "new here");
            await Run(plan);
            Is(File.ReadAllText(Path.Combine(late, "a.txt")) == "new here", "appeared later");

            // Cancel: the unfinished copy is removed; a file it was to replace is untouched.
            hold = 60000;
            async Task<Result> CancelHalfway(Plan p)
            {
                half = new();
                queue.Add(p);
                await half.Task;
                await Task.Delay(50);
                Is(queue.Current is { FileDone: > 0 and < 10, Total: 10 }, "progress while copying");
                queue.Cancel();
                await queue.Idle;
                return Taken();
            }
            var cut = Directory.CreateDirectory(Path.Combine(root, "cut")).FullName;
            result = await CancelHalfway(await Plan.Prepare(route, [one], cut));
            Is(!Directory.EnumerateFileSystemEntries(cut).Any() && !result.Problem, "cancel removes new file");
            File.WriteAllText(Path.Combine(late, "a.txt"), "old");
            plan = await Plan.Prepare(route, [one], late);
            plan.Overwrite = true;
            result = await CancelHalfway(plan);
            Is(File.ReadAllText(Path.Combine(late, "a.txt")) == "old" && Directory.GetFiles(late).Length == 1 && !result.Problem, "cancel keeps replaced file");
            hold = 0;
            plan = await Plan.Prepare(route, [one], late);
            plan.Overwrite = true;
            await Run(plan);
            Is(File.ReadAllText(Path.Combine(late, "a.txt")) == "0123456789" && Directory.GetFiles(late).Length == 1, "overwrite");

            // Edited at the destination while its replacement was being copied: the edit stays.
            hold = 300;
            half = new();
            plan = await Plan.Prepare(route, [one], late);
            plan.Overwrite = true;
            queue.Add(plan);
            await half.Task;
            File.WriteAllText(Path.Combine(late, "a.txt"), "edited meanwhile");
            await queue.Idle;
            Is(!Taken().Problem && File.ReadAllText(Path.Combine(late, "a.txt")) == "edited meanwhile" && Directory.GetFiles(late).Length == 1, "changed during the copy");
            hold = 0;

            // If the destination cannot be checked, nothing is written or removed.
            File.WriteAllText(Path.Combine(late, "a.txt"), "safe");
            plan = await Plan.Prepare(route with { To = new Blind() }, [one], late);
            plan.Overwrite = true;
            result = await Run(plan);
            Is(result.Problem && File.ReadAllText(Path.Combine(late, "a.txt")) == "safe", "unknown destination");

            // Looked at several at once, but kept in the order they were chosen.
            string[] chosen = [one, Path.Combine(root, "missing"), Path.Combine(from, "hidden"), Path.Combine(from, "zero")];
            plan = await Plan.Prepare(route, chosen, cut);
            Is(plan.Files.Select(f => f.From).SequenceEqual([chosen[0], chosen[2], chosen[3]]) && plan.Skipped.Count == 1, "order of the plan");

            var odd = new Listed(new("", true, 0), new("A.txt", false, 1), new("a.TXT", false, 1), new("x:y", false, 1), new("ok", false, 1));
            plan = await Plan.Prepare(route with { From = odd }, [Path.Combine(root, "odd")], cut);
            Is(plan.Files.Count == 2 && plan.Skipped.Count == 2, "case clash and bad names");
            odd = new Listed(new("", true, 0), new("A", false, 1), new("a", true, 0), new("a/x", false, 1), new("a/b", true, 0), new("a/b/y", false, 1));
            plan = await Plan.Prepare(route with { From = odd }, [Path.Combine(root, "odd")], cut);
            Is(plan.Files.Count == 1 && plan.Dirs.Count == 1 && plan.Skipped.Count == 4, "folder clashing with a file");

            // Many small files and a big one, with one that fails: the rest still arrive and it is named.
            var many = Directory.CreateDirectory(Path.Combine(root, "many", "M")).FullName;
            for (var n = 0; n < 25; n++) File.WriteAllText(Path.Combine(many, $"f{n}"), "x");
            File.WriteAllText(Path.Combine(many, "bad"), "x");
            File.WriteAllBytes(Path.Combine(many, "large"), new byte[200]);
            var flaky = new Route(local, local, (f, t, ct) => f.EndsWith("bad") ? throw new IOException("unreadable") : SlowCopy(f, t, ct), true);
            var mixed = Directory.CreateDirectory(Path.Combine(root, "mixed")).FullName;
            var mixedQueue = new TransferQueue(10, 100);
            mixedQueue.Add(await Plan.Prepare(flaky, [many], mixed));
            await mixedQueue.Idle;
            Is(mixedQueue.Finished.TryDequeue(out result) && result.Problem && result.Message.Contains("bad: unreadable"), "failure reported");
            Is(Directory.GetFiles(Path.Combine(mixed, "M")).Length == 26, "the rest copied: " + result.Message);
            // A destination that is gone stops after a few instead of trying them all.
            var tried = 0;
            var lostDir = Path.Combine(root, "dead");
            var dead = new Route(local, local, (f, t, ct) => { Interlocked.Increment(ref tried); if (Directory.Exists(lostDir)) Directory.Delete(lostDir, true); throw new IOException("gone"); }, true);
            result = await Run(await Plan.Prepare(dead, [many], Directory.CreateDirectory(lostDir).FullName));
            Is(result.Problem && tried < 10, "stops when the destination is gone: " + tried);
            // Every copy failing while both ends answer: an end is put to it all the same.
            tried = 0;
            var broken = new Route(local, local, (f, t, ct) => { Interlocked.Increment(ref tried); throw new IOException("no"); }, true);
            result = await Run(await Plan.Prepare(broken, [many], Directory.CreateDirectory(Path.Combine(root, "broken")).FullName));
            Is(result.Problem && tried is >= 20 and < 25, "stops when everything keeps failing: " + tried);
            // The same for small files, which run several at once.
            tried = 0;
            var deadDir = Directory.CreateDirectory(Path.Combine(root, "dead2")).FullName;
            lostDir = deadDir;
            mixedQueue.Add(await Plan.Prepare(dead, [many], deadDir));
            await mixedQueue.Idle;
            Is(mixedQueue.Finished.TryDequeue(out result) && result.Problem && tried < 10 && !mixedQueue.Busy, "stops small files too: " + tried);

            // Cancelling several small copies at once leaves no unfinished file behind.
            hold = 60000;
            half = new();
            var stopped = Directory.CreateDirectory(Path.Combine(root, "stopped")).FullName;
            mixedQueue.Add(await Plan.Prepare(route, [many], stopped));
            await half.Task;
            mixedQueue.Cancel();
            await mixedQueue.Idle;
            Is(mixedQueue.Finished.TryDequeue(out result) && !result.Problem && Directory.GetFiles(Path.Combine(stopped, "M")).Length == 0, "cancel small files: " + result.Message);
            hold = 0;

            // Only changed: an untouched file stays, a newer one is replaced.
            Is(!Plan.Differs(new("", false, 1, 10), new("", false, 1, 9)) && Plan.Differs(new("", false, 1, 20), new("", false, 1, 9)) && Plan.Differs(new("", false, 2, 9), new("", false, 1, 9))
                && !Plan.Differs(new("", false, 2, 9), new("", false, 1, 20)) && Plan.Differs(new("", false, 2, 20), new("", false, 1, 9)), "differs");
            var src = Directory.CreateDirectory(Path.Combine(root, "chg", "C")).FullName;
            var there = Directory.CreateDirectory(Path.Combine(root, "chgdst", "C")).FullName;
            foreach (var n in new[] { "same", "newer" })
            {
                File.WriteAllText(Path.Combine(src, n), "new");
                File.WriteAllText(Path.Combine(there, n), "old");
                File.SetLastWriteTimeUtc(Path.Combine(there, n), File.GetLastWriteTimeUtc(Path.Combine(src, n)));
            }
            File.SetLastWriteTimeUtc(Path.Combine(src, "newer"), DateTime.UtcNow.AddHours(1));
            // Edited at the destination since: another size, but newer there.
            File.WriteAllText(Path.Combine(src, "edited there"), "source");
            File.WriteAllText(Path.Combine(there, "edited there"), "mine");
            File.SetLastWriteTimeUtc(Path.Combine(there, "edited there"), DateTime.UtcNow.AddHours(1));
            plan = await Plan.Prepare(route, [src], Path.Combine(root, "chgdst"));
            (plan.Overwrite, plan.ChangedOnly) = (true, true);
            await Run(plan);
            Is(plan.Changed.Count == 1 && File.ReadAllText(Path.Combine(there, "same")) == "old" && File.ReadAllText(Path.Combine(there, "newer")) == "new"
                && plan.Newer == 1 && File.ReadAllText(Path.Combine(there, "edited there")) == "mine", "only changed");
            // Changed while the copy waited: not the file the user agreed to lose, even with "Replace all".
            plan = await Plan.Prepare(route, [src], Path.Combine(root, "chgdst"));
            plan.Overwrite = true;
            File.WriteAllText(Path.Combine(there, "same"), "edited while waiting");
            await Run(plan);
            Is(File.ReadAllText(Path.Combine(there, "same")) == "edited while waiting" && File.ReadAllText(Path.Combine(there, "edited there")) == "source", "changed while waiting");

            var file = Path.Combine(root, "settings.json");
            new Settings { PcFolder = @"C:\a", Width = 1200, Maximized = true }.Save(file);
            Is(Settings.Load(file) is { PcFolder: @"C:\a", Width: 1200, Maximized: true }, "settings");
            File.WriteAllText(file, "{ broken");
            Is(Settings.Load(file).PcFolder == null && Settings.Load(file + "x").Width == 0, "damaged settings");
            var screen = new System.Windows.Rect(0, 0, 1920, 1080);
            bool Fits(string json) { File.WriteAllText(file, json); return Settings.Load(file).Fits(screen, 1060, 520); }
            Is(Fits("{\"Left\":-7,\"Top\":0,\"Width\":1100,\"Height\":1047}"), "snapped window");
            foreach (var bad in new[] { "\"Height\":1e999", "\"Height\":1e300", "\"Height\":-5", "\"Width\":1e999", "\"Width\":\"NaN\"", "\"Left\":-1e999", "\"Left\":5000", "\"Top\":-500" })
                Is(!Fits("{\"Width\":1100,\"Height\":600," + bad + "}"), "window from settings: " + bad);
            File.WriteAllText(file, "{\"Left\":1e999,\"Theme\":null,\"Page\":null,\"Accent\":null,\"Favourites\":[null,{\"Path\":null},{\"Path\":\"/sdcard/a\",\"OnDevice\":true}],\"MyApps\":[null,\"C:\\\\a.apk\",\"me/app\"]}");
            Settings.Load(file).Save(file);
            Is(Settings.Load(file) is { Left: 0, Favourites: [{ Name: "a" }], MyApps: ["me/app"] } && !File.Exists(file + ".new"), "hostile settings can be saved again");
            new Settings { PcColumns = new() { ["Name"] = 200, ["Modified"] = -5 } }.Save(file);
            Is(Settings.Load(file).PcColumns is { Count: 1 } w && w["Name"] == 200, "column widths");

            // Retry holds what did not arrive; cancelling one job leaves the next one to run.
            var again = Directory.CreateDirectory(Path.Combine(root, "again")).FullName;
            var fail = true;
            var sometimes = new Route(local, local, (f, t, ct) => fail && f.EndsWith("bad") ? throw new IOException("unreadable") : SlowCopy(f, t, ct), true);
            var retryQueue = new TransferQueue(10, 100);
            retryQueue.Add(await Plan.Prepare(sometimes, [many], again));
            await retryQueue.Idle;
            Is(retryQueue.Finished.TryDequeue(out result) && result.Retry is { Files.Count: 1 }, "retry holds the failed file");
            fail = false;
            retryQueue.Add(result.Retry);
            await retryQueue.Idle;
            Is(retryQueue.Finished.TryDequeue(out result) && !result.Problem && result.Retry == null && File.Exists(Path.Combine(again, "M", "bad")), "retry: " + result.Message);
            // A retry replaces the file the user was asked about, not one that changed since.
            fail = true;
            foreach (var edited in new[] { true, false })
            {
                var target = Path.Combine(again, "bad");
                File.WriteAllText(target, "old");
                plan = await Plan.Prepare(sometimes, [Path.Combine(many, "bad")], again);
                plan.Overwrite = true;
                retryQueue.Add(plan);
                await retryQueue.Idle;
                Is(retryQueue.Finished.TryDequeue(out result) && result.Retry is { Conflicts.Count: 1 }, "retry keeps the answer");
                if (edited) File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddHours(1));
                fail = false;
                retryQueue.Add(result.Retry);
                await retryQueue.Idle;
                fail = true;
                Is(retryQueue.Finished.TryDequeue(out result) && !result.Problem && File.ReadAllText(target) == (edited ? "old" : "x"), "retry over an existing file, edited: " + edited);
            }
            hold = 60000;
            half = new();
            var first = await Plan.Prepare(route, [one], Directory.CreateDirectory(Path.Combine(root, "q1")).FullName);
            var second = await Plan.Prepare(route, [one], Directory.CreateDirectory(Path.Combine(root, "q2")).FullName);
            var third = await Plan.Prepare(route, [one], Directory.CreateDirectory(Path.Combine(root, "q3")).FullName);
            queue.Add(first);
            queue.Add(second);
            queue.Add(third);
            await half.Task;
            queue.Remove(third);
            Is(queue.Jobs.SequenceEqual([(first, true), (second, false)]), "running and waiting jobs");
            hold = 0;
            queue.Remove(first);
            await queue.Idle;
            Is(queue.Finished.TryDequeue(out var gone) && !gone.Problem && queue.Finished.TryDequeue(out var kept) && !kept.Problem
                && File.Exists(Path.Combine(root, "q2", "a.txt")) && !File.Exists(Path.Combine(root, "q1", "a.txt")) && !File.Exists(Path.Combine(root, "q3", "a.txt")), "cancel one job");

            // Two connections to one device.
            {
                var pair = Directory.CreateDirectory(Path.Combine(root, "pair")).FullName;
                string[] Files(string name, int count)
                {
                    var dir = Directory.CreateDirectory(Path.Combine(pair, name)).FullName;
                    return [.. Enumerable.Range(0, count).Select(i => { var f = Path.Combine(dir, "f" + i); File.WriteAllBytes(f, new byte[1000]); return f; })];
                }
                var usbSent = 0;
                var wifiSent = 0;
                Func<string, string, CancellationToken, Task> Sends(Action count, Func<CancellationToken, Task> wait) => async (f, t, ct) =>
                {
                    count();
                    await File.WriteAllBytesAsync(t, new byte[10], ct);
                    await wait(ct);
                    File.Copy(f, t, true);
                };
                var usb = Sends(() => Interlocked.Increment(ref usbSent), ct => Task.Delay(100, ct));
                async Task<(Result, string[])> Copy(string name, int count, Func<string, string, CancellationToken, Task> wifi, Func<string, string, CancellationToken, Task> wired = null)
                {
                    usbSent = wifiSent = 0;
                    var files = Files(name, count);
                    var to = Directory.CreateDirectory(Path.Combine(pair, name + "-to")).FullName;
                    var two = new Route(local, local, usb, true) { Links = _ => Task.FromResult<(Func<string, string, CancellationToken, Task>, Func<string, string, CancellationToken, Task>)?>((wired ?? usb, wifi)) };
                    var lanes = new TransferQueue(10, 1, 100);
                    lanes.Add(await Plan.Prepare(two, files, to));
                    var limit = Task.Delay(20000);
                    Is(await Task.WhenAny(lanes.Idle, limit) != limit, name + ": never finished");
                    Is(lanes.Finished.TryDequeue(out var r), name + ": no result");
                    return (r, Directory.GetFiles(to));
                }
                bool Whole(string[] made, int count) => made.Length == count && made.All(f => new FileInfo(f).Length == 1000 && !f.EndsWith(".part"));
                var quick = Sends(() => Interlocked.Increment(ref wifiSent), ct => Task.Delay(150, ct));
                var (r, made) = await Copy("six", 6, quick);
                Is(!r.Problem && Whole(made, 6) && usbSent + wifiSent == 6 && wifiSent > 0 && r.Message.Contains("Wi-Fi"), $"shared out: {usbSent}+{wifiSent} {r.Message}");
                (r, made) = await Copy("two", 2, quick);
                Is(!r.Problem && Whole(made, 2) && wifiSent == 0, "two equal files stay on USB");
                (r, made) = await Copy("broken", 8, Sends(() => Interlocked.Increment(ref wifiSent), _ => throw new IOException("Wi-Fi gone")));
                Is(!r.Problem && r.Retry == null && Whole(made, 8) && wifiSent == 1 && usbSent == 8, $"Wi-Fi fails: {usbSent}+{wifiSent} {r.Message}");
                (r, made) = await Copy("stalled", 6, Sends(() => Interlocked.Increment(ref wifiSent), ct => Task.Delay(Timeout.Infinite, ct)));
                Is(!r.Problem && Whole(made, 6) && wifiSent > 0 && usbSent == 6, $"Wi-Fi stalls: {usbSent}+{wifiSent} {r.Message}");
                (r, made) = await Copy("usbgone", 6, quick, Sends(() => { }, _ => throw new IOException("unplugged")));
                Is(r.Problem && r.Retry != null, "USB fails: " + r.Message);
                Is(Directory.GetFiles(Path.Combine(pair, "usbgone-to"), "*.part").Length == 0, "nothing unfinished after USB fails");

                // Stops just short of the end, where the average speed still looks fine.
                (r, made) = await Copy("latestall", 6, async (f, t, ct) =>
                {
                    Interlocked.Increment(ref wifiSent);
                    await File.WriteAllBytesAsync(t, new byte[999], ct);
                    await Task.Delay(Timeout.Infinite, ct);
                });
                Is(!r.Problem && Whole(made, 6) && wifiSent > 0, "late stall: " + r.Message);
                // Started on the Wi-Fi entry and the cable is pulled: the job finishes over Wi-Fi.
                {
                    var files = Files("unplugged", 6);
                    var to = Directory.CreateDirectory(Path.Combine(pair, "unplugged-to")).FullName;
                    Func<string, string, CancellationToken, Task> pulled = (_, _, _) => throw new IOException("unplugged");
                    var two = new Route(local, local, usb, true, "10.0.0.2:5555") { Links = _ => Task.FromResult<(Func<string, string, CancellationToken, Task>, Func<string, string, CancellationToken, Task>)?>((pulled, usb)) };
                    var lanes = new TransferQueue(10, 1, 100);
                    lanes.Add(await Plan.Prepare(two, files, to));
                    usbSent = 0;
                    await lanes.Idle;
                    // Six copies for six files: the one under way when the cable went was not started again.
                    Is(lanes.Finished.TryDequeue(out r) && !r.Problem && Whole(Directory.GetFiles(to), 6) && usbSent == 6, $"cable pulled, job on Wi-Fi: {usbSent} {r?.Message}");
                }

                var hang = Sends(() => { }, ct => Task.Delay(Timeout.Infinite, ct));
                var held = Files("held", 6);
                var heldTo = Directory.CreateDirectory(Path.Combine(pair, "held-to")).FullName;
                var stuck = new Route(local, local, hang, true) { Links = _ => Task.FromResult<(Func<string, string, CancellationToken, Task>, Func<string, string, CancellationToken, Task>)?>((hang, hang)) };
                var cancels = new TransferQueue(10, 1, 100);
                cancels.Add(await Plan.Prepare(stuck, held, heldTo));
                for (var i = 0; i < 500 && Directory.GetFiles(heldTo).Length < 2; i++) await Task.Delay(10);
                Is(Directory.GetFiles(heldTo).Length == 2, "two copies at once");
                cancels.Cancel();
                await cancels.Idle;
                Is(Directory.GetFiles(heldTo).Length == 0, "cancel removes both unfinished files");
            }

            var tools = Directory.CreateDirectory(Path.Combine(root, "tools")).FullName;
            Is(Mirror.Find(["", ".", "tools", tools]) == null, "no scrcpy");
            File.WriteAllText(Path.Combine(tools, "scrcpy.exe"), "");
            // From root, "tools" really is relative: between two drives, no relative path to it exists.
            var cwd = Environment.CurrentDirectory;
            Environment.CurrentDirectory = root;
            try
            {
                Is(Mirror.Find(["", ".", "tools", root, $" \"{tools}\" "]) == Path.Combine(tools, "scrcpy.exe") && Mirror.Find(["tools"]) == null, "scrcpy only from a full path");
            }
            finally { Environment.CurrentDirectory = cwd; }

            var pc = Directory.CreateDirectory(Path.Combine(root, "pc")).FullName;
            LocalFiles.MakeFolder(pc, "New");
            LocalFiles.Rename(pc, "New", "new");
            File.WriteAllText(Path.Combine(pc, "f"), "x");
            var kept2 = 0;
            foreach (var bad in new Action[] { () => LocalFiles.MakeFolder(pc, "NEW"), () => LocalFiles.Rename(pc, "f", "new"), () => LocalFiles.Rename(pc, "f", @"..\x"), () => LocalFiles.MakeFolder("", "x") })
                try { bad(); } catch (IOException) { kept2++; }
            Is(kept2 == 4 && Directory.GetDirectories(pc) is [var d1] && Path.GetFileName(d1) == "new" && File.Exists(Path.Combine(pc, "f")), "pc names");

            // Nothing real is deleted here: it would end up in the user's Recycle Bin.
            var untouched = 0;
            foreach (var bad in new Action[] { () => LocalFiles.Delete(Path.Combine(pc, "f."), true), () => LocalFiles.Delete(Path.Combine(pc, "f "), false), () => LocalFiles.Rename(pc, "f.", "g") })
                try { bad(); } catch (IOException) { untouched++; }
            Is(untouched == 3 && File.Exists(Path.Combine(pc, "f")), "names Windows would change");
            LocalFiles.Delete(Path.Combine(pc, "f"), false);
            LocalFiles.Delete(Path.Combine(pc, "new"), false);
            Is(!Directory.EnumerateFileSystemEntries(pc).Any(), "pc delete");
            Is(!LocalFiles.HasRecycleBin(@"\\server\share\x") && !LocalFiles.HasRecycleBin(""), "no recycle bin on a network folder");
            Directory.CreateDirectory(Path.Combine(pc, "a.b"));
            File.WriteAllText(Path.Combine(pc, "a.b (2)"), "");
            Is(Apps.FreeFolder(pc, "a.b") == Path.Combine(pc, "a.b (3)") && Apps.FreeFolder(pc, "c.d") == Path.Combine(pc, "c.d"), "apk folder never replaces");

            Is(Apps.Parse("package:com.b.app\r\npackage:a.one\npackage:bad;rm -rf x\njunk\n") is [{ Package: "a.one" }, { Package: "com.b.app" }], "packages");
            Is(!Apps.ValidPackage("a") && !Apps.ValidPackage("a.b\n") && !Apps.ValidPackage("a.b'c") && !Apps.ValidPackage("..\\x.y"), "package names");
            Is(Apps.ParsePaths("package:/data/app/x==/base.apk\r\npackage:/data/app/x==/split_config.en.apk\nError\n").Count == 2, "apk paths");
            Is(Thumbnails.Supported("a.JPG", 10, true) && !Thumbnails.Supported("a.jpg", 9 << 20, true) && Thumbnails.Supported("a.jpg", 9 << 20, false) && !Thumbnails.Supported("a.mp4", 10, false), "thumbnail files");
            string Picture(int width, int height)
            {
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Gray8, null, new byte[width * height], width)));
                using var stream = File.Create(Path.Combine(root, "picture.png"));
                png.Save(stream);
                return stream.Name;
            }
            Is(Thumbnails.Decode(Picture(200, 100)) is System.Windows.Media.Imaging.BitmapSource { PixelHeight: 64 } && Thumbnails.Decode(Picture(20000, 2)) == null, "preview of an absurd picture");
            Is(Thumbnails.Decode(Picture(200, 100), 50) is { Picture: { PixelHeight: 50, IsFrozen: true }, Width: 200, Height: 100 } && Thumbnails.Decode(Picture(200, 100), 0).Picture.PixelHeight == 100, "preview of a capture");
            var turns = new Turns(1);
            await turns.Wait(default);
            using var gaveUp = new CancellationTokenSource();
            Task[] waits = [turns.Wait(default), turns.Wait(default), turns.Wait(gaveUp.Token)];
            gaveUp.Cancel();
            await Task.WhenAny(waits[2]);
            turns.Done();
            Is(await Task.WhenAny(waits[..2]) == waits[1] && waits[2].IsCanceled && !waits[0].IsCompleted, "the newest preview first");
            turns.Done();
            await waits[0];
            turns.Done();
            Is(turns.Wait(default).IsCompletedSuccessfully, "a free turn after all are done");
            var dirs = Enumerable.Range(0, 300).Select(n => $"/sdcard/it's {n}/" + new string('x', 100)).ToList();
            var commands = AdbSide.MakeDirCommands(dirs).ToList();
            Is(commands.Count is > 1 and < 10 && commands.All(c => c.Length < 8300) && commands[0].StartsWith("mkdir -p '/sdcard/it'\\''s 0/")
                && string.Concat(commands.Select(c => c["mkdir -p".Length..])) == string.Concat(dirs.Select(x => " " + Adb.Q(x))) && !AdbSide.MakeDirCommands([]).Any(), "folders in few commands");

            Is(Extras.SearchPattern("a*[1]?") == @"*a\*\[1\]\?*", "search pattern");
            Is(Extras.StopCommand("/sdcard/.quackadb-rec-ab1.mp4") == "p=$(pgrep -f '.quackadb-rec-ab[1]'); [ -z \"$p\" ] || { kill -INT $p && echo stopped; }", "stop command");
            Is(Extras.ParseSize("12\t/sdcard/a/\n") == 12288 && Extras.ParseSize("du: nope") == null, "du");
            var facts = Extras.DescribeDevice("Maker\r\nModel X\r\n13\r\n33\r\nCurrent Battery Service state:\r\n  level: 87\r\n  temperature: 291\r\n").Replace(',', '.');
            Is(facts == "Maker Model X\nAndroid 13 (API 33)\nBattery 87%\nBattery temperature 29.1 °C", "device facts: " + facts);
            var tv = Extras.DescribeDevice("Maker\nTV\n12\n31\n  present: false\n  level: 0\n  temperature: 0\n");
            Is(tv == "Maker TV\nAndroid 12 (API 31)", "no battery on a tv: " + tv);
            Is(Extras.DescribeDevice("M\nX\n1\n2\n  level: 5\n  temperature: 99999999999999\n") == "M X\nAndroid 1 (API 2)\nBattery 5%" && Extras.ParseSize("99999999999999999999999\t/x\n") == null, "nonsense numbers from the device");
            Place[] stores = [new("/sdcard", PlaceKind.Internal), new("/storage/1234-ABCD", PlaceKind.SdCard)];
            var dcim = new Entry("DCIM", true, 0, default);
            Is(Folders.Parent("/sdcard", stores) == "" && Folders.Parent("/storage/1234-ABCD", stores) == "" && Folders.Parent("/sdcard/DCIM", stores) == "/sdcard", "up never reaches Android's own folders");
            Is(Folders.Describe("/sdcard", dcim, stores).StartsWith("Camera") && Folders.Describe("/sdcard/x", dcim, stores) == "" && !Folders.Inside("/", stores) && Folders.Inside("/sdcard/x", stores), "folder words");
            var places = LocalFiles.Common().ToList();
            Is(places[0] == ("This PC", "") && places.Skip(1).All(x => Directory.Exists(x.Path)), "pc shortcuts");
            Is(Folders.Present("/sdcard/x", stores) && Folders.Present("/storage/1234-ABCD/x", stores) && Folders.Present("/storage/emulated/0/x", stores) && !Folders.Present("/storage/9999-0000/x", stores), "pins on a card of another device");
            Is(Shortcut.For([("Downloads", "/sdcard/Download"), ("Download", "/sdcard/Download"), ("x", "/sdcard/x")], "/sdcard/x") is [{ Label: "Downloads", Current: false }, { Label: "x", Current: true }], "one button per folder");
            string[] has = ["/sdcard/Download", "/sdcard/Music", "/storage/1234-ABCD/Music", ""];
            Is(Folders.Shortcuts("/storage/1234-ABCD/x", stores, has).SequenceEqual([("All drives", ""), ("Music", "/storage/1234-ABCD/Music")])
                && Folders.Shortcuts("/sdcard", stores, has).Select(x => x.Label).SequenceEqual(["All drives", "Downloads", "Music"]) && Folders.Shortcuts("/", stores, has).Count() == 3, "buttons of the open storage, only for folders that exist");
            Is(Folders.ExistingCommand(stores) is var all && all.StartsWith("for d in '/sdcard/Download' ") && all.Contains(" '/storage/1234-ABCD/DCIM' ") && all.EndsWith("; do [ -d \"$d\" ] && echo \"$d\"; done; true"), "existing folders command");
            Is(new Row(dcim, null) { Hint = "   Photos" }.ToString() == "DCIM, Photos" && new Row(dcim, null).ToString() == "DCIM", "hint is spoken");
            var find = Directory.CreateDirectory(Path.Combine(root, "find", "in")).FullName;
            File.WriteAllText(Path.Combine(find, "Needle.txt"), "12345");
            Is(Extras.SearchPc(Path.Combine(root, "find"), "needle", default) is [{ Entry.Name: "Needle.txt" }] && Extras.PcSize(Path.Combine(root, "find"), default) == 5, "pc search and size");
            // Hidden items count for the size but are not found: the pane does not show them. Links are not followed.
            File.WriteAllText(Path.Combine(find, "needle.cfg"), "123");
            File.SetAttributes(Path.Combine(find, "needle.cfg"), FileAttributes.Hidden);
            // Without the right to make links, this part is not checked.
            try { Directory.CreateSymbolicLink(Path.Combine(find, "loop"), Path.Combine(root, "find")); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Is(Extras.SearchPc(Path.Combine(root, "find"), "needle", default).Count == 1 && Extras.PcSize(Path.Combine(root, "find"), default) == 8, "hidden items and links");
            var kept3 = false;
            try { await Extras.Fetch("none", "/sdcard/x", Path.Combine(find, "Needle.txt")); } catch (IOException) { kept3 = true; }
            Is(kept3 && File.ReadAllText(Path.Combine(find, "Needle.txt")) == "12345", "a capture never replaces a file");
            var told = Extras.StillThere("gone.", "/sdcard/r.mp4");
            Is(told.Contains("gone.") && told.Contains("/sdcard/r.mp4"), "where a recording is left");
            var stamp = Extras.NewFile(find, "screenshot", "png", new(2026, 1, 2, 3, 4, 5));
            File.WriteAllText(stamp, "");
            Is(stamp.EndsWith("screenshot-20260102-030405.png") && Extras.NewFile(find, "screenshot", "png", new(2026, 1, 2, 3, 4, 5)).EndsWith(" (2).png"), "capture names");
            Is(new Favourite("/sdcard/Roms/", true).Name == "Roms" && new Favourite(@"C:\", false).Name == "C:", "favourite names");
            foreach (var (name, basis) in Accents.All.Where(a => a.Base != null).Append(("yellow", "#FFEE00")).Append(("near black", "#050505")))
                foreach (var dark in new[] { true, false })
                {
                    var page = dark ? System.Windows.Media.Color.FromRgb(0x1C, 0x1F, 0x1E) : System.Windows.Media.Colors.White;
                    var s = Accents.Shades((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(basis), dark, page);
                    Is(Accents.Contrast(s.Accent, System.Windows.Media.Colors.White) >= 4.5 && Accents.Contrast(s.Ink, page) >= 4.5 && Accents.Contrast(s.OnSoft, s.Accent) >= 4.5, $"accent {name} readable, dark {dark}");
                    var logo = Logo.Vivid((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(basis));
                    Is(Accents.Contrast(logo, Logo.Tile) >= 4.5 && !Logo.Draw(logo).Drawing.Bounds.IsEmpty, $"logo in accent {name}");
                }

            Directory.CreateDirectory(Path.Combine(cut, "a.txt"));
            var refused = false;
            try { await Plan.Prepare(route, [one], cut); }
            catch (IOException) { refused = true; }
            Is(refused, "file over folder");
        }
        finally
        {
            File.SetAttributes(Path.Combine(root, "src", "D", "hidden"), FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }
}
