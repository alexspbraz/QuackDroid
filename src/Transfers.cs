using System.Collections.Concurrent;
using System.Diagnostics;

namespace QuackDroid;

// UI-free: planning, queue, progress, speed/ETA and cleanup. A UI polls TransferQueue.

/// <summary>A file or folder. In a tree, Rel is the '/'-separated path below the root ("" is the root itself).</summary>
record Node(string Rel, bool IsDir, long Size, long Time = 0);

/// <summary>One end of a transfer.</summary>
interface ISide
{
    string NameOf(string path);
    string Join(string dir, string rel);
    Task<(List<Node> Nodes, List<string> Errors)> Tree(string path, CancellationToken ct);
    /// <returns>null when there is nothing at the path; throws when that cannot be told.</returns>
    Task<Node> Stat(string path, CancellationToken ct);
    /// <summary>With their parents; those that exist are fine.</summary>
    Task MakeDirs(IReadOnlyList<string> paths, CancellationToken ct);
    Task Remove(string file, CancellationToken ct);
    /// <summary>Renames within a folder. Without replace it throws when "to" exists.</summary>
    Task Move(string from, string to, bool replace, CancellationToken ct);
    Task<long?> Free(string dir, CancellationToken ct);
}

record Route(ISide From, ISide To, Func<string, string, CancellationToken, Task> Copy, bool ToWindows, string Serial = null)
{
    /// <summary>The same copy over a second connection to the same device: the USB one and the other, or null when there is only one.</summary>
    public Func<CancellationToken, Task<(Func<string, string, CancellationToken, Task> Usb, Func<string, string, CancellationToken, Task> Wifi)?>> Links { get; init; }
    /// <summary>A copy that says itself how far it is, used instead of looking at the target: an MTP upload, which keeps the device busy.</summary>
    public Func<string, string, Action<long>, CancellationToken, Task> Reporting { get; init; }
    /// <summary>The MTP device the job is for; Serial is for adb.</summary>
    public string Device { get; init; }
}

record FileItem(string From, string To, long Size);

class Plan
{
    public Route Route;
    public string Label, Target;
    public readonly List<string> Dirs = [], Skipped = [];
    public readonly List<FileItem> Files = [];
    /// <summary>Destination files that already exist, as they were when the user was asked.</summary>
    public readonly Dictionary<string, Node> Conflicts = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Set once the user has agreed: only the files asked about may be replaced.</summary>
    public bool Overwrite;
    /// <summary>The conflicts whose source is newer, or has another size and the same date.</summary>
    public readonly HashSet<string> Changed = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>How many conflicts are newer at the destination. Those are never in Changed.</summary>
    public int Newer;
    /// <summary>With Overwrite: replace only those.</summary>
    public bool ChangedOnly;

    // Two seconds of slack: SD cards store times that coarsely.
    // An unknown date (0) is neither older nor newer.
    public static bool Older(Node a, Node b) => a.Time != 0 && a.Time + 2 < b.Time;
    public static bool Differs(Node source, Node there) => Older(there, source) || source.Size != there.Size && !Older(source, there);

    public bool Replaces(string to) => Overwrite && (!ChangedOnly || Changed.Contains(to));

    /// <summary>The same job for only these files, with the same answers about replacing.</summary>
    public Plan Rest(IEnumerable<FileItem> files)
    {
        var rest = new Plan { Route = Route, Label = Label, Target = Target, Overwrite = Overwrite, ChangedOnly = ChangedOnly };
        rest.Dirs.AddRange(Dirs);
        rest.Files.AddRange(files);
        foreach (var f in rest.Files)
            if (Conflicts.TryGetValue(f.To, out var old)) rest.Conflicts[f.To] = old;
        rest.Changed.UnionWith(Changed);
        return rest;
    }

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³", "CONIN$", "CONOUT$",
    };

    /// <summary>':' would write an alternate data stream and '\' could leave the target folder.</summary>
    public static bool ValidOnWindows(string name) =>
        name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && !name.EndsWith('.') && !name.EndsWith(' ') && !Reserved.Contains(name.Split('.')[0].TrimEnd());

    public static async Task<Plan> Prepare(Route route, IReadOnlyList<string> sources, string toDir, CancellationToken ct = default)
    {
        var plan = new Plan { Route = route, Target = toDir };
        var seen = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // destination -> is folder
        var names = sources.Select(route.From.NameOf).ToList();
        if (names.Contains("")) throw new IOException(L.T("A whole drive cannot be copied. Open it and pick folders."));
        bool Allowed(string name) => !route.ToWindows || ValidOnWindows(name);
        foreach (var side in new[] { route.From, route.To }.OfType<MtpSide>()) await side.Relist(ct);
        // Several at once: with a device on one end, each item is a program to start.
        var trees = new ((List<Node> Nodes, List<string> Errors) From, List<Node> To)[sources.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, sources.Count).Where(i => Allowed(names[i])), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (i, token) => trees[i] = (await route.From.Tree(sources[i], token), (await route.To.Tree(route.To.Join(toDir, names[i]), token)).Nodes));
        foreach (var (i, source) in sources.Index())
        {
            var name = names[i];
            if (!Allowed(name)) { plan.Skipped.Add(L.T("{0} (name not allowed on Windows)", name)); continue; }
            var top = route.To.Join(toDir, name);
            var (nodes, errors) = trees[i].From;
            plan.Skipped.AddRange(errors);
            if (nodes.Count == 0 && errors.Count == 0) plan.Skipped.Add(L.T("{0} (not found)", name));
            var there = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in trees[i].To) there[n.Rel] = n;

            foreach (var n in nodes)
            {
                var shown = n.Rel.Length == 0 ? name : name + "/" + n.Rel;
                var parts = n.Rel.Length == 0 ? [] : n.Rel.Split('/');
                if (parts.Any(p => p is "" or "." or ".." || route.ToWindows && !ValidOnWindows(p)))
                {
                    plan.Skipped.Add(L.T("{0} (name not allowed on Windows)", shown));
                    continue;
                }
                var to = n.Rel.Length == 0 ? top : route.To.Join(top, n.Rel);
                // Parents are listed first, so anything below a skipped folder ends here too.
                if (parts.Length > 0 && !(seen.TryGetValue(parts.Length == 1 ? top : route.To.Join(top, string.Join('/', parts[..^1])), out var inDir) && inDir))
                {
                    plan.Skipped.Add(L.T("{0} (its folder is skipped)", shown));
                    continue;
                }
                if (seen.TryGetValue(to, out var wasDir))
                {
                    if (!(wasDir && n.IsDir)) plan.Skipped.Add(L.T("{0} (another item has the same name, ignoring case)", shown));
                    continue;
                }
                seen[to] = n.IsDir;
                there.TryGetValue(n.Rel, out var old);
                if (old != null && old.IsDir != n.IsDir)
                    throw new IOException(L.T("“{0}” is a folder on one side and a file on the other. Rename one of them first.", shown));
                if (n.IsDir)
                {
                    if (old == null) plan.Dirs.Add(to);
                }
                else
                {
                    plan.Files.Add(new(n.Rel.Length == 0 ? source : route.From.Join(source, n.Rel), to, n.Size));
                    if (old != null)
                    {
                        plan.Conflicts[to] = old;
                        if (Differs(n, old)) plan.Changed.Add(to);
                        if (Older(n, old)) plan.Newer++;
                    }
                }
            }
        }
        plan.Label = sources.Count == 1 ? route.From.NameOf(sources[0]) : L.T("{0} items", sources.Count);
        return plan;
    }
}

record Progress(string File, int Index, int Count, long FileDone, long Done, long Total, double Speed, TimeSpan? Eta, int Waiting);

/// <param name="Retry">What did not arrive, ready to be queued again; null when there is nothing left.</param>
record Result(Plan Plan, string Message, bool Problem, Plan Retry = null, bool Keep = false);

/// <summary>
/// Copies one job at a time: small files several at once, then big ones one by one. Each file gets a temporary name
/// first and its own name when complete, so a cancelled or broken copy never costs the old file nor leaves a cut-off
/// one that looks finished. A file that fails is reported and the rest carry on.
/// shortcut: one adb process per file; batch them per folder if thousands of tiny files are still too slow.
/// </summary>
class TransferQueue(int pollMs = 1000, long bigAt = 1 << 20, int settleMs = 3000)
{
    readonly List<Plan> pending = [];
    CancellationTokenSource cts;
    Plan running;
    Task worker = Task.CompletedTask;

    public bool Busy { get; private set; }
    public Progress Current { get; private set; }
    public ConcurrentQueue<Result> Finished { get; } = new();
    public Task Idle { get { lock (pending) return worker; } }

    public void Add(Plan plan)
    {
        lock (pending)
        {
            pending.Add(plan);
            if (Busy) return;
            Busy = true;
            worker = Task.Run(Work);
        }
    }

    /// <summary>The job being copied, if any, then the waiting ones. One look, so a job that is just starting is not listed twice.</summary>
    public List<(Plan Plan, bool Now)> Jobs
    {
        get { lock (pending) return [.. running == null ? [] : new[] { (running, true) }, .. pending.Select(p => (p, false))]; }
    }

    /// <summary>Drops a waiting job, or stops it when it is the running one.</summary>
    public void Remove(Plan plan)
    {
        lock (pending)
            if (!pending.Remove(plan) && running == plan) cts?.Cancel();
    }

    /// <summary>Stops the running copy and drops the waiting ones.</summary>
    public void Cancel()
    {
        lock (pending)
        {
            pending.Clear();
            cts?.Cancel();
        }
    }

    async Task Work()
    {
        while (true)
        {
            Plan plan;
            CancellationTokenSource mine;
            lock (pending)
            {
                if (pending.Count == 0)
                {
                    Busy = false;
                    Current = null;
                    return;
                }
                plan = running = pending[0];
                pending.RemoveAt(0);
                cts = mine = new();
            }
            Finished.Enqueue(await Execute(plan, mine.Token));
            lock (pending) (cts, running) = (null, null); // not disposed: Cancel may be inside it, and it holds no timer
        }
    }

    async Task<Result> Execute(Plan plan, CancellationToken ct)
    {
        var to = plan.Route.To;
        var clock = Stopwatch.StartNew();
        var files = plan.Files.Where(f => !plan.Conflicts.ContainsKey(f.To) || plan.Replaces(f.To)).ToList();
        var small = files.Where(f => f.Size < bigAt).ToList();
        var big = files.Where(f => f.Size >= bigAt).ToList();
        long done = 0, total = files.Sum(f => f.Size), bigLeft = big.Sum(f => f.Size);
        int copied = 0, skipped = plan.Files.Count - files.Count, finished = 0, streak = 0, smallDone = 0;
        // One place for each connection: 0 is the only one, or USB; 1 is Wi-Fi beside it.
        double[] lastSpeed = [0, 0];
        (FileItem File, long Done, double Speed)?[] flying = [null, null];
        bool usedBoth = false, usbCopied = false, wifiCopied = false, usbFailed = false;
        List<string> failed = [], left = [];
        var gate = new object();
        // Copied or deliberately skipped: not part of a retry.
        HashSet<FileItem> settled = [];

        // The speed is that of big files only: small ones are all overhead and would ruin the estimate.
        void Report(int lane, FileItem f, long sent, double rate)
        {
            lock (gate)
            {
                flying[lane] = (f, sent, rate);
                var (shown, fileDone, _) = (flying[0] ?? flying[1]).Value;
                var sum = (flying[0]?.Done ?? 0) + (flying[1]?.Done ?? 0);
                var speed = (flying[0]?.Speed ?? 0) + (flying[1]?.Speed ?? 0);
                var smallLeft = small.Count - smallDone;
                TimeSpan? eta = null;
                if ((smallLeft == 0 || smallDone >= 8) && (bigLeft == 0 || speed >= 1))
                {
                    var seconds = smallLeft == 0 ? 0 : smallLeft * clock.Elapsed.TotalSeconds / smallDone;
                    if (bigLeft > 0) seconds += Math.Max(0, bigLeft - sum) / speed;
                    if (seconds is > 0 and < 360000) eta = TimeSpan.FromSeconds(Math.Ceiling(seconds));
                }
                Current = new(to.NameOf(shown.To), Math.Min(finished + 1, files.Count), files.Count, fileDone, done + sum, total,
                    speed, eta, pending.Count);
            }
        }

        static bool Same(Node a, Node b) => (a.IsDir, a.Size, a.Time) == (b.IsDir, b.Size, b.Time);

        // False when the file at the destination is not one the user agreed to replace: it appeared, or changed, while
        // this waited in the queue or for a retry.
        // "copying" also stops when the other connection takes the file back; checking and renaming only when the user cancels.
        async Task<bool> Put(FileItem f, Func<string, string, CancellationToken, Task> copy, Action<long> report, CancellationToken copying, CancellationToken token)
        {
            // A failure here throws, so an unknown file is never touched.
            var old = await to.Stat(f.To, token);
            if (old is { IsDir: true }) throw new IOException(L.T("“{0}” is a folder now.", f.To));
            if (old != null && (!plan.Conflicts.TryGetValue(f.To, out var asked) || !Same(asked, old))) return false;
            var temp = f.To[..^to.NameOf(f.To).Length] + ".quackadb-" + Guid.NewGuid().ToString("N")[..12] + ".part";
            try
            {
                await Watch(plan.Route, copy, f, temp, report, copying);
                // A long copy leaves time to change the old file; gone by now is fine.
                if (old != null && await to.Stat(f.To, token) is { } now && !Same(old, now))
                {
                    if (await CleanUp(to, temp) is { } note) lock (gate) left.Add(note);
                    return false;
                }
                if (plan.Route.ToWindows && plan.Route.From is not LocalSide) LocalFiles.MarkFromOutside(temp, to.NameOf(f.To));
                await to.Move(temp, f.To, old != null, token);
                return true;
            }
            catch
            {
                if (await CleanUp(to, temp) is { } note) lock (gate) left.Add(note);
                throw;
            }
        }

        // False: the second connection did not bring the file, so the first one has to.
        async Task<bool> Item(FileItem f, bool isBig, CancellationToken token, int lane = 0, Func<string, string, CancellationToken, Task> copy = null, CancellationToken copying = default, bool spare = false)
        {
            copy ??= plan.Route.Copy;
            if (!copying.CanBeCanceled) copying = token;
            var meter = new SpeedMeter();
            var own = Stopwatch.StartNew();
            double Speed(long n)
            {
                if (!isBig) return lastSpeed[lane];
                meter.Add(own.Elapsed.TotalSeconds, n);
                return own.Elapsed.TotalSeconds >= 3 && meter.Speed >= 1 ? lastSpeed[lane] = meter.Speed : lastSpeed[lane];
            }
            token.ThrowIfCancellationRequested();
            Report(lane, f, 0, Speed(0));
            try
            {
                var put = await Put(f, copy, n => Report(lane, f, n, Speed(n)), copying, token);
                lock (gate)
                {
                    flying[lane] = null;
                    usedBoth |= lane == 1 && put;
                    if (lane == 0) (usbCopied, usbFailed) = (put, false);
                    else wifiCopied = put;
                    settled.Add(f);
                    if (put) { done += f.Size; copied++; }
                    else { total -= f.Size; skipped++; }
                    streak = 0;
                }
            }
            // Not counted against the job: another connection tries the file next.
            catch (Exception) when ((lane == 1 || spare) && !token.IsCancellationRequested)
            {
                lock (gate) flying[lane] = null;
                return false;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                bool many;
                lock (gate)
                {
                    flying[lane] = null;
                    if (lane == 0) (usbCopied, usbFailed) = (false, true);
                    total -= f.Size;
                    failed.Add($"{to.NameOf(f.To)}: {ex.Message}");
                    many = ++streak >= 3;
                }
                // A device that went away or a full disk fails everything: stop. Bad files alone must not keep the rest from being copied.
                if (many && (streak >= 20 || !await Usable(f, token))) throw new IOException(L.T("Several files in a row failed.") + " " + ex.Message);
            }
            lock (gate)
            {
                finished++;
                if (isBig) bigLeft -= f.Size;
                else smallDone++;
            }
            return true;
        }

        // Both ends answer and there is room to go on.
        async Task<bool> Usable(FileItem f, CancellationToken token)
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(15000);
                return await plan.Route.From.Stat(f.From, limit.Token) != null
                    && await to.Stat(plan.Target, limit.Token) != null
                    && !(await to.Free(plan.Target, limit.Token) < 1 << 20);
            }
            catch (Exception) when (!token.IsCancellationRequested) { return false; }
        }

        // Big files over two connections. USB takes the largest one waiting. Wi-Fi takes the largest one it can finish
        // before USB would be through with the rest, so that it never makes the job longer; and USB takes a file back
        // when it could copy all of it sooner than Wi-Fi can finish it, which also covers a connection that stalls.
        async Task Both(List<FileItem> waiting, Func<string, string, CancellationToken, Task> usb, Func<string, string, CancellationToken, Task> wifi, CancellationToken token)
        {
            waiting.Sort((a, b) => b.Size.CompareTo(a.Size));
            Task<bool> first = null, second = null;
            FileItem ours = null, theirs = null;
            Stopwatch oursFor = null, theirsFor = null;
            CancellationTokenSource stop = null;
            var lost = false;
            // The job was started on the Wi-Fi entry: without the cable it can still finish there, as it always could.
            var spare = plan.Route.Serial is { } chosen && Adb.Wireless(chosen);
            // Bytes a second; until a copy has been timed, Wi-Fi counts as half as fast as USB.
            double usbRate = 30e6, wifiMeasured = 0;
            long seen = 0;
            var still = Stopwatch.StartNew();
            double Assumed() => wifiMeasured > 0 ? wifiMeasured : usbRate / 2;
            double WifiRate() => theirs != null && theirsFor.ElapsedMilliseconds >= settleMs
                ? (flying[1]?.Done ?? 0) / theirsFor.Elapsed.TotalSeconds : Assumed();
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    if (first == null && waiting.Count > 0)
                    {
                        (ours, oursFor) = (waiting[0], Stopwatch.StartNew());
                        waiting.RemoveAt(0);
                        first = Item(ours, true, token, 0, usb, spare: spare);
                    }
                    if (second == null && !lost)
                    {
                        var queued = waiting.Sum(f => f.Size) + (ours == null ? 0 : ours.Size - (flying[0]?.Done ?? 0));
                        var at = waiting.FindIndex(f => f.Size / Assumed() <= (queued - f.Size) / usbRate);
                        if (at >= 0)
                        {
                            (theirs, theirsFor, stop) = (waiting[at], Stopwatch.StartNew(), CancellationTokenSource.CreateLinkedTokenSource(token));
                            waiting.RemoveAt(at);
                            seen = 0;
                            still.Restart();
                            second = Item(theirs, true, token, 1, wifi, stop.Token);
                        }
                    }
                    if (first == null && second == null)
                    {
                        if (waiting.Count == 0) return;
                        continue;
                    }
                    if (second != null && (flying[1]?.Done ?? 0) is var now && now != seen)
                    {
                        seen = now;
                        still.Restart();
                    }
                    // Nothing new for a long while is a stall, however good the average still looks.
                    if (first == null && !stop.IsCancellationRequested && theirsFor.ElapsedMilliseconds >= settleMs
                        && (still.ElapsedMilliseconds >= settleMs * 7
                            || !usbFailed && theirs.Size / usbRate < (theirs.Size - (flying[1]?.Done ?? 0)) / Math.Max(WifiRate(), 1)))
                    {
                        stop.Cancel();
                        // Taken back, not failed: the connection stays in use.
                        if (!await second) waiting.Insert(0, theirs);
                        (second, theirs) = (null, null);
                        continue;
                    }
                    using (var tick = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        await Task.WhenAny(new Task[] { first, second, Task.Delay(pollMs, tick.Token) }.Where(t => t != null));
                        tick.Cancel();
                    }
                    if (first is { IsCompleted: true })
                    {
                        if (!await first)
                        {
                            // The cable went: let the other copy finish, then everything on the connection asked for.
                            while (second is { IsCompleted: false })
                            {
                                await Task.WhenAny(second, Task.Delay(pollMs));
                                if ((flying[1]?.Done ?? 0) is var sent && sent != seen) { seen = sent; still.Restart(); }
                                else if (still.ElapsedMilliseconds >= settleMs * 7) stop.Cancel();
                            }
                            if (second != null && !await second) waiting.Add(theirs);
                            (first, second) = (null, null);
                            waiting.Insert(0, ours);
                            foreach (var f in waiting) await Item(f, true, token);
                            return;
                        }
                        if (usbCopied && oursFor.Elapsed.TotalSeconds > 0) usbRate = ours.Size / oursFor.Elapsed.TotalSeconds;
                        (first, ours) = (null, null);
                    }
                    if (second is { IsCompleted: true })
                    {
                        // A Wi-Fi copy that failed by itself: leave that connection alone for the rest of this job.
                        if (!await second)
                        {
                            lost = true;
                            waiting.Insert(0, theirs);
                        }
                        else if (wifiCopied && theirsFor.Elapsed.TotalSeconds > 0) wifiMeasured = theirs.Size / theirsFor.Elapsed.TotalSeconds;
                        (second, theirs) = (null, null);
                    }
                }
            }
            finally
            {
                // Neither copy may outlive the job: each removes its own unfinished file.
                stop?.Cancel();
                foreach (var t in new[] { first, second })
                    if (t != null) await t.ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }

        string Note(string message)
        {
            if (failed.Count > 0) message += "\n" + L.N(failed.Count, "1 file failed:", "{0} files failed:") + "\n" + string.Join("\n", failed.Take(8));
            return left.Count > 0 ? message + "\n" + string.Join("\n", left.Take(8)) : message;
        }

        Plan Left() => files.Where(f => !settled.Contains(f)).ToList() is { Count: > 0 } rest ? plan.Rest(rest) : null;

        try
        {
            // A replaced file is only gone once its new copy is complete, so the largest needs room next to the old one.
            var replaced = files.Where(f => plan.Conflicts.ContainsKey(f.To)).ToList();
            var links = plan.Route.Links != null && big.Count > 1 ? await plan.Route.Links(ct) : null;
            long Room(int atOnce) => total - replaced.Sum(f => Math.Min(f.Size, plan.Conflicts[f.To].Size)) + replaced.Select(f => f.Size).OrderDescending().Take(atOnce).Sum();
            var free = await to.Free(plan.Target, ct);
            // Two copies at once need room for two new files beside their old ones; with only room for one, use one.
            if (links != null && free < Room(2)) links = null;
            var need = Room(1);
            if (free < need) throw new IOException(L.T("Not enough space: {0} needed, {1} free.", Format.Size(need), Format.Size(free.Value)));

            await to.MakeDirs(plan.Dirs, ct);
            await Parallel.ForEachAsync(small, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
                async (f, token) => await Item(f, false, token));
            if (links is var (usb, wifi)) await Both([.. big], usb, wifi, ct);
            else foreach (var f in big) await Item(f, true, ct);

            var time = clock.Elapsed;
            var message = L.N(copied, "{1}: copied 1 file, {2} in {3}", "{1}: copied {0} files, {2} in {3}", plan.Label, Format.Size(done), Format.Time(time));
            if (time.TotalSeconds >= 1) message += $" ({Format.Size((long)(done / time.TotalSeconds))}/s)";
            if (usedBoth) message += "\n" + L.T("USB and Wi-Fi were both used.");
            if (skipped > 0) message += "\n" + L.N(skipped, "Skipped 1 existing file", "Skipped {0} existing files");
            return new(plan, Note(message), failed.Count > 0 || left.Count > 0, Left(), skipped > 0);
        }
        catch (Exception ex)
        {
            var cancelled = ct.IsCancellationRequested;
            var message = (cancelled ? L.T("{0}: cancelled", plan.Label) : L.T("{0}: failed: {1}", plan.Label, ex.Message))
                + "\n" + L.N(files.Count, "{1} of 1 file was copied.", "{1} of {0} files were copied.", copied);
            return new(plan, Note(message), !cancelled || left.Count > 0, cancelled ? null : Left());
        }
        finally { Current = null; }
    }

    async Task Watch(Route route, Func<string, string, CancellationToken, Task> send, FileItem f, string temp, Action<long> report, CancellationToken ct)
    {
        long written = 0;
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var copy = route.Reporting is { } reporting ? reporting(f.From, temp, n => Interlocked.Exchange(ref written, n), ct) : send(f.From, temp, gone.Token);
        long seen = 0; // a missed poll keeps the last value
        var still = Stopwatch.StartNew();
        var last = 0L;
        while (await Task.WhenAny(copy, Task.Delay(pollMs)) != copy)
        {
            // Nothing new for half a minute and no answer either: the device left without adb noticing.
            // adb only: an MTP phone answers one request at a time, so the question would wait behind the copy itself.
            if (route.Reporting == null && route.Serial != null && still.ElapsedMilliseconds > settleMs * 10)
            {
                still.Restart();
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(10000);
                    await route.From.Stat(f.From, limit.Token);
                    await route.To.Stat(temp, limit.Token);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    gone.Cancel();
                    try { await copy; } catch (Exception) { }
                    throw new IOException(L.T("The device stopped answering."));
                }
            }
            try
            {
                using var poll = CancellationTokenSource.CreateLinkedTokenSource(ct);
                poll.CancelAfter(10000);
                seen = Math.Min(route.Reporting != null ? Interlocked.Read(ref written) : (await route.To.Stat(temp, poll.Token))?.Size ?? 0, f.Size);
            }
            catch { } // a missed poll must not fail the copy; awaiting it below reports cancel and errors
            if (seen != last) { last = seen; still.Restart(); }
            report(seen);
        }
        await copy;
    }

    /// <summary>Removes the temporary file; the only thing a stopped copy ever deletes.</summary>
    static async Task<string> CleanUp(ISide to, string temp)
    {
        // Its own limit: a device that dropped off the network must not hang cancel or close.
        using var limit = new CancellationTokenSource(15000);
        try { await to.Remove(temp, limit.Token); return null; }
        catch { return L.T("An unfinished copy may be left at “{0}”. It can be deleted.", temp); }
    }
}
