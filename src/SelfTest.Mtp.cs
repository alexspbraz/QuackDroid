namespace QuackDroid;

static partial class SelfTest
{
    /// <summary>An MTP device in memory. Like the phone, it refuses a name that is taken, ignoring case.</summary>
    internal class FakeStore : IMtpStore
    {
        public class Thing
        {
            public string Id, Name;
            public bool Dir;
            public byte[] Data = [];
            public DateTime Modified = new(2026, 1, 1, 12, 0, 0);
            public List<Thing> Kids = [];
        }

        readonly Thing root = new() { Id = IMtpStore.Root, Dir = true };
        readonly Dictionary<string, Thing> all = [];
        readonly HashSet<string> fixedStorage = [];
        int ids, renames;
        public readonly HashSet<int> FailRename = [];
        public string FailChildren;
        public bool WrongSize;
        public int Listed;
        public Action Wrote;
        public bool ShortStore, RevertFails;
        public readonly HashSet<int> ThrowAfterRename = [];
        /// <summary>The Nth call from now on fails, as when the cable goes.</summary>
        public int FailAt;
        int calls;
        void Count() { if (FailAt > 0 && ++calls >= FailAt) throw new IOException("unplugged"); }
        /// <summary>Other devices: a rename gives a new id, or takes a taken name without a word, or the date sent is ignored.</summary>
        public bool NewIdOnRename, OverwritesSilently, IgnoresDates;
        public Action Renamed;
        /// <summary>Milliseconds for each piece sent, and a screen that is locked.</summary>
        public int Slow = 0;
        public bool Locked = false;
        /// <summary>While not set, listing and sending never return, as a phone that stopped answering.</summary>
        public ManualResetEventSlim Hang;

        public FakeStore()
        {
            all[root.Id] = root;
            fixedStorage.Add(New(root, "Internal", true).Id);
            New(root, "CARD", true);
        }

        Thing New(Thing parent, string name, bool dir)
        {
            var t = new Thing { Id = "o" + ++ids, Name = name, Dir = dir };
            parent.Kids.Add(t);
            return all[t.Id] = t;
        }

        /// <summary>The thing at "Internal/a/b", made as needed; a trailing '/' makes a folder.</summary>
        public Thing Put(string path, string text = "")
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var at = root;
            for (var i = 0; i < parts.Length; i++)
                at = at.Kids.Find(k => k.Name == parts[i]) ?? New(at, parts[i], i < parts.Length - 1 || path.EndsWith('/'));
            if (!at.Dir) at.Data = System.Text.Encoding.UTF8.GetBytes(text);
            return at;
        }

        /// <summary>As an app saving a file does: the same name, another object.</summary>
        public void Swap(string path, string text)
        {
            Delete(Find(path).Id, true);
            Put(path, text);
        }

        public void NoStorage() => root.Kids.Clear();
        public void NoneFixed() => fixedStorage.Clear();

        public Thing Find(string path)
        {
            var at = root;
            foreach (var p in path.Split('/')) if ((at = at.Kids.Find(k => k.Name == p)) == null) return null;
            return at;
        }

        public string Names(string folder) => string.Join(' ', Find(folder).Kids.Select(k => k.Name).Order(StringComparer.Ordinal));
        public string Text(string path) => Find(path) is { } t ? System.Text.Encoding.UTF8.GetString(t.Data) : null;

        MtpItem Show(Thing t) => new(t.Id, t.Name, t.Dir, t.Data.Length + (WrongSize && !t.Dir ? 1 : 0), t.Modified);
        Thing Get(string id) => all.TryGetValue(id, out var t) ? t : throw new IOException("gone");

        public List<MtpItem> Children(string id)
        {
            Hang?.Wait(60000);
            if (Locked && id == IMtpStore.Root) return [];
            Listed++;
            return Counted(id).Name == FailChildren && FailChildren != null ? throw new IOException("cannot list") : [.. Get(id).Kids.Select(Show)];
        }
        Thing Counted(string id) { Count(); return Get(id); }
        public MtpItem Item(string id) { Count(); return all.TryGetValue(id, out var t) ? Show(t) : null; }

        void Free(Thing parent, string name, Thing self = null)
        {
            if (parent.Kids.Any(k => (k != self || k.Name != name) && k.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new IOException("name taken");
        }

        public string CreateFolder(string parent, string name) { Count(); Free(Get(parent), name); return New(Get(parent), name, true).Id; }

        public string Upload(string parent, string name, Stream data, long size, DateTime modified, Action<long> sent, CancellationToken ct)
        {
            Count();
            Free(Get(parent), name);
            var t = New(Get(parent), name, false);
            var done = false;
            try
            {
                var copy = new MemoryStream();
                var buffer = new byte[4];
                int n;
                while ((n = data.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    Thread.Sleep(Slow);
                    Hang?.Wait(60000);
                    copy.Write(buffer, 0, n);
                    sent?.Invoke(copy.Length);
                    Count();
                    Wrote?.Invoke();
                }
                if (copy.Length != size) throw new IOException("changed");
                (t.Data, t.Modified, done) = (ShortStore ? copy.ToArray()[..^1] : copy.ToArray(), IgnoresDates ? DateTime.Now : modified, true);
                return t.Id;
            }
            finally { if (!done && !RevertFails) Delete(t.Id, false); }
        }

        public void Download(string id, Stream to, Action<long> received, CancellationToken ct)
        {
            Count();
            var t = Get(id);
            to.Write(t.Data);
            Hang?.Wait(60000);
            received?.Invoke(t.Data.Length);
        }

        public void Rename(string id, string name)
        {
            Count();
            if (FailRename.Contains(++renames)) throw new IOException("rename failed");
            var t = Get(id);
            var parent = all.Values.First(p => p.Kids.Contains(t));
            if (OverwritesSilently) parent.Kids.RemoveAll(k => k != t && k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            else Free(parent, name, t);
            t.Name = name;
            if (NewIdOnRename)
            {
                all.Remove(t.Id);
                all[t.Id = "o" + ++ids] = t;
            }
            Renamed?.Invoke();
            if (ThrowAfterRename.Contains(renames)) throw new IOException("could not check");
        }

        public void Delete(string id, bool recursive)
        {
            Count();
            var t = Get(id);
            if (!recursive && t.Kids.Count > 0) throw new IOException("not empty");
            all.Values.First(p => p.Kids.Contains(t)).Kids.Remove(t);
            all.Remove(id);
        }

        public long Room = 500;
        public (long Total, long Free, bool Fixed) Space(string storageId) => (2 * Room, Room, fixedStorage.Contains(storageId));
        public void Dispose() { }
    }

    static async Task<bool> Fails(Func<Task> run)
    {
        try { await run(); return false; }
        catch (IOException) { return true; }
    }

    class NoParts : LocalSide, ISide
    {
        Task<Node> ISide.Stat(string path, CancellationToken ct) => path.EndsWith(".part") ? throw new IOException("not polled") : Stat(path, ct);
    }

    static async Task<Result> Copy(TransferQueue queue, Plan plan)
    {
        queue.Add(plan);
        await queue.Idle;
        return queue.Finished.TryDequeue(out var r) ? r : throw new Exception("no result");
    }

    static async Task MtpCopies()
    {
        var root = Directory.CreateTempSubdirectory("quackmtp").FullName;
        try
        {
            var from = Directory.CreateDirectory(Path.Combine(root, "P")).FullName;
            var a = Path.Combine(from, "a.txt");
            File.WriteAllText(a, "0123456789");
            var when = new DateTime(2024, 7, 15, 12, 30, 40);
            File.SetLastWriteTime(a, when);
            var queue = new TransferQueue(10, 1);

            var reported = new TaskCompletionSource();
            var route = new Route(new LocalSide(), new NoParts(), null, false)
            {
                Reporting = async (f, t, report, ct) =>
                {
                    report(5);
                    await reported.Task;
                    File.Copy(f, t);
                },
            };
            queue.Add(await Plan.Prepare(route, [a], Path.Combine(root, "half")) is var p && Directory.CreateDirectory(Path.Combine(root, "half")) != null ? p : null);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (queue.Current?.FileDone != 5 && clock.ElapsedMilliseconds < 3000) await Task.Delay(10);
            var half = queue.Current?.FileDone;
            reported.SetResult();
            await queue.Idle;
            queue.Finished.TryDequeue(out _);
            Is(half == 5, "progress from the copy");

            var fake = new FakeStore();
            var side = new MtpSide(() => fake);
            var push = side.PushRoute("id");
            Is(push.Device == "id" && !push.ToWindows && side.PullRoute("id") is { Device: "id", ToWindows: true }, "mtp routes");
            var locked = false;
            fake.Wrote = () =>
            {
                try { File.AppendAllText(a, "more"); }
                catch (IOException) { locked = true; }
            };
            var pushed = await Copy(queue, await Plan.Prepare(push, [from], "/sdcard"));
            var there = fake.Find("Internal/P/a.txt");
            Is(!pushed.Problem && fake.Text("Internal/P/a.txt") == "0123456789" && there.Modified == when && fake.Names("Internal/P") == "a.txt", "mtp push: " + pushed.Message);
            Is(locked, "mtp source cannot change while uploading");

            var back = Directory.CreateDirectory(Path.Combine(root, "back")).FullName;
            var pulled = await Copy(queue, await Plan.Prepare(side.PullRoute("id"), ["/sdcard/P/a.txt"], back));
            var got = Path.Combine(back, "a.txt");
            Is(!pulled.Problem && File.ReadAllText(got) == "0123456789" && Math.Abs((File.GetLastWriteTime(got) - when).TotalSeconds) <= 2, "mtp pull: " + pulled.Message);
            File.Delete(got);
            fake.WrongSize = true;
            var cut = await Copy(queue, await Plan.Prepare(side.PullRoute("id"), ["/sdcard/P/a.txt"], back));
            Is(cut.Problem && Directory.GetFiles(back).Length == 0, "mtp short download");
            fake.WrongSize = false;

            File.WriteAllText(a, "a new and longer text");
            fake.Wrote = queue.Cancel;
            var plan = await Plan.Prepare(push, [from], "/sdcard");
            plan.Overwrite = true;
            await Copy(queue, plan);
            Is(fake.Names("Internal/P") == "a.txt" && fake.Text("Internal/P/a.txt") == "0123456789", "mtp cancel");
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>"--mtp-write [/storage/NAME]": copies to and from the first MTP device, inside a new folder that is removed again.</summary>
    static async Task MtpRoundTrip(Action<string> say, string at)
    {
        CancellationToken none = default;
        var device = Mtp.Devices() is [var first, ..] ? first : throw new Exception("no MTP device");
        var side = MtpSide.For(device.Id);
        var places = await side.Places(none);
        Is(places.Count > 0, "unlock the device");
        var folder = at + "/QuackDroidMtpTest-" + Guid.NewGuid().ToString("N")[..8];
        var root = Directory.CreateTempSubdirectory("quackmtp").FullName;
        try
        {
            var from = Directory.CreateDirectory(Path.Combine(root, "P")).FullName;
            var random = System.Security.Cryptography.RandomNumberGenerator.GetBytes(3 << 20);
            File.WriteAllBytes(Path.Combine(from, "big.bin"), random);
            var note = Path.Combine(from, "note.txt");
            File.WriteAllText(note, "first");
            var when = new DateTime(2024, 7, 15, 12, 30, 40);
            File.SetLastWriteTime(note, when);
            File.WriteAllText(Path.Combine(from, "empty.txt"), "");
            var queue = new TransferQueue();

            await side.MakeDirs([folder], none);
            var pushed = await Copy(queue, await Plan.Prepare(side.PushRoute(device.Id), [from], folder));
            Is(!pushed.Problem, "push: " + pushed.Message);
            say("mtp push ok");
            var listed = await side.List(folder + "/P", none);
            Is(listed.Select(x => x.Name + " " + x.Size).Order().SequenceEqual(["big.bin " + random.Length, "empty.txt 0", "note.txt 5"]), "list: " + string.Join(", ", listed.Select(x => x.Name + " " + x.Size)));
            Is(await side.Stat(folder + "/P/note.txt", none) is { } there && Math.Abs(there.Time - new DateTimeOffset(when).ToUnixTimeSeconds()) <= 2, "date on the device");
            say("mtp list and dates ok");

            File.WriteAllText(note, "second, longer");
            var again = await Plan.Prepare(side.PushRoute(device.Id), [note], folder + "/P");
            Is(again.Conflicts.Count == 1, "the file is seen to exist");
            again.Overwrite = true;
            var replaced = await Copy(queue, again);
            Is(!replaced.Problem && (await side.List(folder + "/P", none)).Count == 3 && await side.Stat(folder + "/P/note.txt", none) is { Size: 14 }, "replace: " + replaced.Message);
            say("mtp replace ok");

            await side.RenameItem(folder + "/P", "note.txt", "Note.txt", none);
            await side.RenameItem(folder + "/P", "Note.txt", "other.txt", none);
            var back = Directory.CreateDirectory(Path.Combine(root, "back")).FullName;
            var pulled = await Copy(queue, await Plan.Prepare(side.PullRoute(device.Id), [folder + "/P"], back));
            Is(!pulled.Problem && File.ReadAllBytes(Path.Combine(back, "P", "big.bin")).SequenceEqual(random)
                && File.ReadAllText(Path.Combine(back, "P", "other.txt")) == "second, longer" && new FileInfo(Path.Combine(back, "P", "empty.txt")).Length == 0, "pull: " + pulled.Message);
            say("mtp rename and pull ok");
        }
        finally
        {
            await side.Delete(folder, none);
            Is(await side.Stat(folder, none) == null, "test folder left at " + folder);
            Directory.Delete(root, true);
        }
        say("mtp test folder removed");
    }

    static async Task MtpPage()
    {
        CancellationToken none = default;
        var fake = new FakeStore();
        fake.Put("Internal/Download/");
        fake.Put("CARD/DCIM/");
        var side = new MtpSide(() => fake);
        IDeviceFiles files = new MtpFiles("id", side);
        var places = await files.Places([], none);
        Is((await files.Existing(places, none)).Order().SequenceEqual(["/sdcard/Download", "/storage/CARD/DCIM"]), "mtp common folders");
        await files.MakeFolder("/sdcard", "New", none);
        Is(fake.Find("Internal/New") is { Dir: true } && await Fails(() => files.MakeFolder("/sdcard", "New", none)), "mtp new folder");
        var atOnce = false;
        fake.Wrote = () => atOnce = side.Places(none).IsCompletedSuccessfully;
        var any = Path.GetTempFileName();
        try
        {
            File.WriteAllText(any, "12345678");
            await side.PushRoute("id").Copy(any, "/sdcard/New/x.bin", none);
        }
        finally { File.Delete(any); }
        Is(atOnce, "mtp storages answer at once during a copy");
        Is(files.Push() is { Device: "id", ToWindows: false } && files.Pull() is { Device: "id", ToWindows: true }, "mtp page routes");
    }

    static void MtpList()
    {
        List<Device> Merge(List<Device> adb, string[] numbers, params MtpDevice[] mtp) => Mtp.Merge(adb, [.. mtp], numbers);
        var phone = new MtpDevice(@"\\?\usb#a", "Phone", "ABC1");
        var other = new MtpDevice(@"\\?\usb#b", "Phone", null);
        Is(Merge([new("abc1", "device", "Phone")], [], phone) is [{ Mtp: false }], "one device once: adb over USB");
        Is(Merge([new("192.168.0.2:5555", "device", "Phone")], ["ABC1"], phone) is [{ Mtp: false }], "one device once: adb over Wi-Fi");
        foreach (var state in new[] { "unauthorized", "offline" })
            Is(Merge([new("abc1", state, "abc1")], [], phone) is [{ Mtp: true, Ready: true } only] && only.NotAllowed == (state == "unauthorized"), "one device once: adb " + state);
        var both = Merge([], [], phone, other);
        Is(both.Count == 2 && both.All(d => d.Twin && d.Mtp && !d.Wireless && d.Model == "Phone") && both[0].Serial == "mtp:" + phone.Id && both[0].UsbSerial == "ABC1", "two phones stay two");
    }

    static void MtpFallback()
    {
        var phone = new MtpDevice(@"\\?\usb#a", "Phone", "ABC1");
        Dictionary<string, DateTime> since = [];
        var start = new DateTime(2026, 1, 1, 12, 0, 0);
        int Shown(int second, bool adb, params Device[] listed) => Mtp.Settled([phone], [.. listed], adb, since, start.AddSeconds(second)).Count;
        Is(Shown(0, false) == 1, "mtp at once without adb");
        since.Clear();
        Is(Shown(0, true) == 0 && Shown(4, true) == 0 && Shown(6, true) == 1, "mtp waits for adb");
        Is(Shown(7, true, new Device("abc1", "device", "Phone")) == 1 && Shown(9, true) == 0 && Shown(10, true, new Device("abc1", "offline", "abc1")) == 0 && Shown(13, true) == 1, "mtp waits again when adb drops it");
        since.Clear();
        Is(Shown(20, true, new Device("abc1", "unauthorized", "abc1")) == 1, "mtp at once when adb may not");

        Device usb = new("abc1", "device", "Phone"), mtp = new("mtp:x", "device", "Phone", UsbSerial: "ABC1"), wifi = new("1.2.3.4:5", "device", "Phone");
        Is(Mtp.SamePhone(usb, mtp) && Mtp.SamePhone(mtp, usb) && !Mtp.SamePhone(mtp, wifi) && !Mtp.SamePhone(new("mtp:y", "device", "Phone"), new("mtp:z", "device", "Phone")) && !Mtp.SamePhone(null, usb), "same phone by either way in");
    }

    /// <summary>The cable goes at every possible moment of a replace, a rename and a download: nothing may be lost.</summary>
    static async Task MtpFaults()
    {
        CancellationToken none = default;
        var root = Directory.CreateTempSubdirectory("quackmtp").FullName;
        try
        {
            var file = Path.Combine(root, "old.txt");
            File.WriteAllText(file, "NEW");
            var back = Directory.CreateDirectory(Path.Combine(root, "back")).FullName;
            for (var n = 1; n <= 40; n++)
            {
                var store = new FakeStore();
                var side = new MtpSide(() => store);
                store.Put("Internal/M/old.txt", "OLD");
                var plan = await Plan.Prepare(side.PushRoute("id"), [file], "/sdcard/M");
                plan.Overwrite = true;
                store.FailAt = n;
                var result = await Copy(new TransferQueue(10, 1), plan);
                store.FailAt = 0;
                var texts = store.Find("Internal/M").Kids.Select(k => k.Name + "=" + System.Text.Encoding.UTF8.GetString(k.Data)).ToList();
                Is(result.Problem ? texts.Any(t => t.StartsWith("old.txt") && t.EndsWith("=OLD")) || store.Text("Internal/M/old.txt") == "NEW"
                    : store.Text("Internal/M/old.txt") == "NEW", $"mtp fault {n} in a replace lost a file: {string.Join(' ', texts)} / {result.Message}");
                // Whatever is left over must have been told.
                // The one thing left unsaid: a spare of the old file, when the cable goes after the new one is in place.
                var spare = store.Text("Internal/M/old.txt") == "NEW";
                Is(texts.All(t => t.StartsWith("old.txt=") || spare && t.EndsWith("=OLD") || result.Message.Contains(t[..t.IndexOf('=')])), $"mtp fault {n} left something untold: {string.Join(' ', texts)} / {result.Message}");

                store = new FakeStore();
                side = new MtpSide(() => store);
                store.Put("Internal/M/a.txt", "A");
                await side.List("/sdcard/M", none);
                store.FailAt = n;
                string said = null;
                try { await side.RenameItem("/sdcard/M", "a.txt", "A.txt", none); }
                catch (IOException ex) { said = ex.Message; }
                store.FailAt = 0;
                var names = store.Names("Internal/M");
                Is(said == null ? names == "A.txt" : names is "a.txt" or "A.txt" || said.Contains(names), $"mtp fault {n} in a rename: {names} / {said}");

                store = new FakeStore();
                side = new MtpSide(() => store);
                store.Put("Internal/M/p.txt", "PULL");
                var got = Path.Combine(back, "p.txt");
                File.Delete(got);
                store.FailAt = n;
                Result pulled = null;
                try { pulled = await Copy(new TransferQueue(10, 1), await Plan.Prepare(side.PullRoute("id"), ["/sdcard/M/p.txt"], back)); }
                catch (IOException) { }
                Is(pulled is { Problem: false } ? File.ReadAllText(got) == "PULL" : Directory.GetFiles(back).Length == 0, $"mtp fault {n} in a download left a part");
            }

            foreach (var (variant, set) in new (string, Action<FakeStore>)[] { ("new ids", s => s.NewIdOnRename = true), ("silent overwrite", s => s.OverwritesSilently = true), ("no dates", s => s.IgnoresDates = true) })
            {
                var store = new FakeStore();
                set(store);
                var side = new MtpSide(() => store);
                store.Put("Internal/M/old.txt", "OLD");
                var plan = await Plan.Prepare(side.PushRoute("id"), [file], "/sdcard/M");
                plan.Overwrite = true;
                var result = await Copy(new TransferQueue(10, 1), plan);
                Is(!result.Problem && store.Names("Internal/M") == "old.txt" && store.Text("Internal/M/old.txt") == "NEW", $"mtp on a device with {variant}: {store.Names("Internal/M")} / {result.Message}");
                await side.RenameItem("/sdcard/M", "old.txt", "OLD.txt", none);
                Is(store.Names("Internal/M") == "OLD.txt", $"mtp rename on a device with {variant}");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>A phone that stops answering: whoever waits must be able to give up, or be let go when it leaves.</summary>
    static async Task MtpStall()
    {
        var store = new FakeStore();
        var side = new MtpSide(() => store);
        store.Put("Internal/M/a.txt", "A");
        await side.Places(default);
        store.Hang = new(false);
        using var cancel = new CancellationTokenSource(200);
        var listing = side.List("/sdcard/M", cancel.Token);
        Is(await Task.WhenAny(listing, Task.Delay(3000)) == listing && listing.IsCanceled, "a listing that never ends can be cancelled");
        var waiting = side.Tree("/sdcard/M", default);
        side.Leave();
        Is(await Task.WhenAny(waiting, Task.Delay(3000)) == waiting && waiting.Exception?.InnerException is IOException, "who waits for a phone that left is let go");
        store.Hang.Set();

        store = new FakeStore { Room = 1 << 20 };
        side = new MtpSide(() => store);
        await side.Places(default);
        store.Put("Internal/M/");
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "12345678");
            store.Hang = new(false);
            var sending = side.PushRoute("id").Copy(file, "/sdcard/M/x", default);
            await Task.Delay(300);
            side.Leave();
            Is(await Task.WhenAny(sending, Task.Delay(3000)) == sending && sending.Exception?.InnerException is IOException, "a copy to a phone that left ends");
            store.Hang.Set();
        }
        finally
        {
            await Task.Delay(300);
            File.Delete(file);
        }

        store = new FakeStore();
        side = new MtpSide(() => store);
        store.Put("Internal/M/a.txt", "A");
        await side.Places(default);
        await side.List("/sdcard/M", default); // found before the phone hangs, so the call gets as far as the PC file
        var part = Path.GetTempFileName();
        store.Hang = new(false);
        var getting = side.PullRoute("id").Copy("/sdcard/M/a.txt", part, default);
        await Task.Delay(300);
        side.Leave();
        _ = Task.Delay(500).ContinueWith(_ => store.Hang.Set());
        try { await getting; } catch (IOException) { }
        File.Delete(part); // throws while the abandoned call still has it open
    }

    static async Task MtpDangers()
    {
        CancellationToken none = default;
        FakeStore store = null;
        MtpSide side = null;
        void New()
        {
            store = new FakeStore();
            var fake = store;
            side = new MtpSide(() => fake);
            store.Put("Internal/M/old", "OLD");
            store.Put("Internal/M/tmp", "NEW!");
        }
        async Task<string> Said(Func<Task> run)
        {
            try { await run(); return null; }
            catch (IOException ex) { return ex.Message; }
        }

        New();
        await side.Stat("/sdcard/M/old", none);
        store.Swap("Internal/M/old", "SAVED AGAIN");
        Is(await side.Stat("/sdcard/M/old", none) is { Size: 11 }, "mtp swapped target is seen");

        New();
        store.ThrowAfterRename.Add(1);
        Is(await Said(() => side.Move("/sdcard/M/tmp", "/sdcard/M/old", true, none)) == "could not check"
            && store.Text("Internal/M/old") == "OLD" && store.Text("Internal/M/tmp") == "NEW!" && store.Names("Internal/M") == "old tmp", "mtp unchecked rename is taken back");

        New();
        var root = Directory.CreateTempSubdirectory("quackmtp").FullName;
        try
        {
            var file = Path.Combine(root, "old");
            File.WriteAllText(file, "longer than before");
            store.ShortStore = true;
            var plan = await Plan.Prepare(side.PushRoute("id"), [file], "/sdcard/M");
            plan.Overwrite = true;
            var result = await Copy(new TransferQueue(10, 1), plan);
            Is(result.Problem && store.Text("Internal/M/old") == "OLD" && store.Names("Internal/M") == "old tmp", "mtp short upload replaces nothing");

            store.ShortStore = false;
            store.RevertFails = true;
            using var cancel = new CancellationTokenSource();
            store.Wrote = cancel.Cancel;
            await side.Stat("/sdcard/M/old", none);
            try { await side.PushRoute("id").Copy(file, "/sdcard/M/x.part", cancel.Token); }
            catch (OperationCanceledException) { }
            await side.Remove("/sdcard/M/x.part", none);
            Is(store.Find("Internal/M/x.part") == null, "mtp leftover of a cancel is removed");
        }
        finally { Directory.Delete(root, true); }

        New();
        await side.Stat("/sdcard/M/old", none);
        store.Put("Internal/M/late", "1");
        await side.Free("/sdcard/M", none);
        Is(await side.Stat("/sdcard/M/late", none) != null, "mtp a new job looks again");
        side.RelistAt = 1;
        store.Put("Internal/M/later", "1");
        Is(await Fails(() => side.Move("/sdcard/M/tmp", "/sdcard/M/later", false, none)) && store.Text("Internal/M/later") == "1", "mtp a long copy looks again");

        New();
        store.FailRename.UnionWith([2, 3]);
        Is(await Said(() => side.RenameItem("/sdcard/M", "old", "OLD", none)) is { } told && told.Contains(".quackadb-rename-"), "mtp stuck rename is named");
        New();
        store.ThrowAfterRename.Add(1);
        Is(await Said(() => side.RenameItem("/sdcard/M", "old", "OLD", none)) != null && store.Names("Internal/M") == "old tmp", "mtp unchecked case rename is taken back");

        New();
        store.NoneFixed();
        Is((await side.Places(none)).All(x => x.Path.StartsWith("/storage/")), "mtp no internal storage is guessed");
        New();
        store.NoStorage();
        Is((await side.Places(none)).Count == 0 && await Fails(async () => await side.Stat("/sdcard/M/old", none)) && await Fails(() => side.Delete("/sdcard/M/old", none)), "mtp locked device cannot tell");
    }

    static async Task MtpSides()
    {
        CancellationToken none = default;
        (FakeStore, MtpSide) New()
        {
            var fake = new FakeStore();
            return (fake, new MtpSide(() => fake));
        }

        var (store, side) = New();
        var places = await side.Places(none);
        Is(places is [{ Path: "/sdcard", Kind: PlaceKind.Internal, Total: 1000, Free: 500 }, { Path: "/storage/CARD" }], "mtp storages");
        store.Put("CARD2/");
        store.Find("CARD2").Name = "CARD";
        Is((await side.Places(none)).Select(p => p.Path).Distinct().Count() == 3, "mtp storage names");

        store.Put("Internal/D/a.txt", "12345");
        store.Put("Internal/D/sub/b.txt", "1");
        Is(await side.Stat("/sdcard/D/none", none) == null && await side.Stat("/sdcard/D/a.txt", none) is { IsDir: false, Size: 5 } s
            && s.Time == new DateTimeOffset(store.Find("Internal/D/a.txt").Modified).ToUnixTimeSeconds(), "mtp stat");
        Is((await side.List("/sdcard/D", none)).Select(x => x.Name + x.Size).Order().SequenceEqual(["a.txt5", "sub0"]), "mtp list");
        var (nodes, errors) = await side.Tree("/sdcard/D", none);
        Is(errors.Count == 0 && nodes.Select(n => $"{n.Rel}:{n.IsDir}:{n.Size}").Order(StringComparer.Ordinal)
            .SequenceEqual([":True:0", "a.txt:False:5", "sub/b.txt:False:1", "sub:True:0"]), "mtp tree");
        Is(nodes.FindIndex(n => n.Rel == "") == 0 && nodes.FindIndex(n => n.Rel == "sub") < nodes.FindIndex(n => n.Rel == "sub/b.txt"), "mtp tree order");
        Is(await side.Tree("/sdcard/nowhere", none) is ([], []), "mtp tree missing");
        store.FailChildren = "sub";
        await side.Relist(none); // as before every job
        Is(await Fails(() => side.Tree("/sdcard/D", none)), "mtp tree never partial");
        store.FailChildren = "D";
        await side.Relist(none); // as before every job
        Is(await Fails(async () => { await side.Tree("/sdcard", none); }) && await Fails(async () => { await side.List("/sdcard/D", none); }), "mtp stat cannot tell");
        store.FailChildren = null;

        await side.Remove("/sdcard/D/none", none);
        await side.MakeDirs(["/sdcard/D", "/sdcard/new/deep/er", "/sdcard/new/deep"], none);
        Is(store.Find("Internal/new/deep/er") is { Dir: true } && store.Names("Internal/D") == "a.txt sub", "mtp make dirs");

        store.Put("Internal/M/old", "OLD");
        store.Put("Internal/M/tmp", "NEW!");
        Is(await Fails(() => side.Move("/sdcard/M/tmp", "/sdcard/M/old", false, none)) && store.Text("Internal/M/old") == "OLD" && store.Text("Internal/M/tmp") == "NEW!", "mtp move");
        await side.Move("/sdcard/M/tmp", "/sdcard/M/old", true, none);
        Is(store.Names("Internal/M") == "old" && store.Text("Internal/M/old") == "NEW!", "mtp replace");

        // The second rename is the one that gives the new file its name; with 3, taking it back fails too.
        foreach (var (fail, what) in new[] { (new[] { 2 }, "mtp replace fails"), (new[] { 2, 3 }, "mtp rollback fails") })
        {
            (store, side) = New();
            store.Put("Internal/M/old", "OLD");
            store.Put("Internal/M/tmp", "NEW");
            store.FailRename.UnionWith(fail);
            var said = "";
            try { await side.Move("/sdcard/M/tmp", "/sdcard/M/old", true, none); }
            catch (IOException ex) { said = ex.Message; }
            var backup = store.Find("Internal/M").Kids.Find(k => k.Name.StartsWith("old.quackadb-old-"));
            Is(fail.Length == 1 ? said == "rename failed" && store.Text("Internal/M/old") == "OLD" && store.Text("Internal/M/tmp") == "NEW" && backup == null
                : backup != null && said.Contains(backup.Name) && System.Text.Encoding.UTF8.GetString(backup.Data) == "OLD", what);
        }

        (store, side) = New();
        store.Put("Internal/M/old", "OLD");
        store.Put("Internal/M/tmp", "NEW");
        await side.Stat("/sdcard/M/old", none);
        store.WrongSize = false;
        var size = store.Find("Internal/M/tmp");
        store.Renamed = () => { if (size.Name == "old") store.WrongSize = true; };
        var refused = await Fails(() => side.Move("/sdcard/M/tmp", "/sdcard/M/old", true, none));
        store.WrongSize = false;
        Is(refused && store.Text("Internal/M/old") == "OLD", "mtp replace check");

        (store, side) = New();
        store.Put("Internal/M/old", "OLD");
        store.Put("Internal/M/tmp", "NEW");
        store.Put("Internal/M/old.quackadb-old-00000000", "OLDER");
        using var cancel = new CancellationTokenSource();
        store.Renamed = cancel.Cancel;
        await side.Move("/sdcard/M/tmp", "/sdcard/M/old", true, cancel.Token);
        Is(store.Text("Internal/M/old") == "NEW" && store.Names("Internal/M") == "old old.quackadb-old-00000000", "mtp cancel between renames, old backup there");

        (store, side) = New();
        for (var i = 0; i < 5; i++) store.Put($"Internal/Full/t{i}", "1");
        await side.Stat("/sdcard/Full/t0", none);
        var listed = store.Listed;
        for (var i = 0; i < 5; i++)
        {
            await side.Stat($"/sdcard/Full/f{i}", none);
            await side.Move($"/sdcard/Full/t{i}", $"/sdcard/Full/f{i}", false, none);
            Is(await side.Stat($"/sdcard/Full/f{i}", none) != null, "mtp moved file is found");
        }
        await side.Remove("/sdcard/Full/f0", none);
        Is(await side.Stat("/sdcard/Full/f0", none) == null && store.Listed == listed, "mtp a full folder is listed once");
        listed = store.Listed;
        await Plan.Prepare(side.PullRoute("id"), ["/sdcard/Full/f1", "/sdcard/Full/f2", "/sdcard/Full/f3"], Path.GetTempPath());
        Is(store.Listed - listed <= 3, $"mtp several items from one folder list it once, not {store.Listed - listed} times");

        (store, side) = New();
        store.Put("Internal/M/a", "A");
        await side.RenameItem("/sdcard/M", "a", "A", none);
        Is(store.Names("Internal/M") == "A" && store.Text("Internal/M/A") == "A", "mtp case rename");
        store.Put("Internal/M/x", "1");
        store.Put("Internal/M/X", "22");
        await side.List("/sdcard/M", none);
        Is(await side.Stat("/sdcard/M/x", none) is { Size: 1 } && await side.Stat("/sdcard/M/X", none) is { Size: 2 }, "mtp names");
        await side.Delete("/sdcard/M", none);
        Is(store.Find("Internal/M") == null && await Fails(() => side.Delete("/sdcard", none)), "mtp delete");
    }
}
