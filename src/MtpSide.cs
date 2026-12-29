using System.Collections.Concurrent;

namespace QuackDroid;

/// <summary>An MTP device as one end of a transfer, by the same paths as adb uses: "/sdcard/…" and "/storage/name/…".
/// One call at a time: the public methods take the lock, the private ones run inside it.</summary>
class MtpSide(Func<IMtpStore> open) : ISide
{
    static readonly ConcurrentDictionary<string, MtpSide> Shared = new();
    /// <summary>The one instance for a device, so that there is one lock for it.</summary>
    public static MtpSide For(string id) => Shared.GetOrAdd(id, x => new(() => Mtp.Open(x)));

    readonly SemaphoreSlim gate = new(1);
    IMtpStore store;
    // Listings by object id. The device refuses a taken name, which covers what these missed.
    readonly Dictionary<string, List<MtpItem>> known = [];
    List<(Place Place, string Id)> storages;

    IMtpStore Store => store ??= open();
    /// <summary>A copy this large takes long enough for something else to have taken the name.</summary>
    public long RelistAt = 64 << 20;

    void Drop()
    {
        store?.Dispose();
        store = null;
        storages = null;
        known.Clear();
    }

    readonly CancellationTokenSource left = new();

    /// <summary>The device is gone: a call to it may never come back, so nobody waits for one any more.
    /// The next one to plug in under this id gets a new instance, with a new lock.</summary>
    public void Leave() => left.Cancel();

    public static void LeaveAllBut(IEnumerable<string> present)
    {
        foreach (var id in Shared.Keys.Except(present).ToList())
            if (Shared.TryRemove(id, out var side)) side.Leave();
    }

    /// <param name="stoppable">For work that only reads: it may be left to end by itself. The lock is held until it does.</param>
    async Task<T> Do<T>(Func<T> work, CancellationToken ct, bool stoppable = false)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, left.Token);
        Task<T> running = null;
        try
        {
            await gate.WaitAsync(either.Token);
            running = Task.Run(() =>
            {
                try { return work(); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Drop();
                    throw;
                }
                finally { gate.Release(); }
            });
            return await running.WaitAsync(stoppable ? either.Token : left.Token);
        }
        catch (OperationCanceledException) when (left.IsCancellationRequested)
        {
            // A pulled cable ends the call soon: waiting for that lets a half copy on the PC be removed.
            if (running != null) await Task.WhenAny(running, Task.Delay(2000));
            if (running is { IsCompleted: true }) return await running;
            throw new IOException(L.T("The device was disconnected."));
        }
    }

    Task Do(Action work, CancellationToken ct) => Do(() => { work(); return true; }, ct);

    List<MtpItem> Kids(string id) => known.TryGetValue(id, out var list) ? list : known[id] = Store.Children(id);

    List<(Place Place, string Id)> Storages()
    {
        if (storages != null) return storages;
        var found = Store.Children(IMtpStore.Root).Select(x => (Item: x, Space: Store.Space(x.Id))).ToList();
        if (found.Count == 0) return [];
        // Only a fixed storage is internal: with none, nothing is guessed to be "/sdcard".
        var inside = found.FindIndex(x => x.Space.Fixed);
        HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase) { "emulated", "self" };
        return storages = [.. found.Select((x, i) =>
        {
            var (total, free, _) = x.Space;
            if (i == inside) return (new Place("/sdcard", PlaceKind.Internal, total, free), x.Item.Id);
            var safe = string.Concat(x.Item.Name.Select(c => c == '/' || char.IsControl(c) ? '_' : c)).Trim();
            if (safe is "" or "." or "..") safe = "card";
            var name = safe;
            for (var n = 2; !taken.Add(name); n++) name = safe + " " + n;
            return (new Place("/storage/" + name, PlaceKind.SdCard, total, free, $" ({name})"), x.Item.Id);
        }).OrderBy(x => x.Item1.Kind)];
    }

    // The exact name first; ignoring case only when that leaves no doubt.
    static MtpItem Match(List<MtpItem> items, string name) =>
        items.Find(x => x.Name == name) ?? (items.Where(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList() is [var only] ? only : null);

    /// <returns>null when there is nothing at the path.</returns>
    MtpItem Find(string path)
    {
        path = Adb.Clean(path);
        // A locked device lists no storage: that is not the same as the file being gone.
        if (Storages().Count == 0) throw new IOException(L.T("Unlock the device"));
        var (place, id) = Storages().FirstOrDefault(s => path == s.Place.Path || path.StartsWith(s.Place.Path + "/"));
        if (place == null) return null;
        var item = new MtpItem(id, place.Name, true, 0, default);
        foreach (var name in path[place.Path.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (!item.IsDir || (item = Match(Kids(item.Id), name)) == null) return null;
        return item;
    }

    MtpItem Need(string path) => Find(path) ?? throw new IOException(L.T("{0} (not found)", path));

    static long Seconds(DateTime local) => local == default ? 0 : new DateTimeOffset(local).ToUnixTimeSeconds();

    public string NameOf(string path) => Adb.NameOf(path);
    public string Join(string dir, string rel) => Adb.Join(dir, rel);

    List<Place> lastPlaces;

    /// <summary>During a copy the last answer is given at once: waiting for the file being sent would stop the window.</summary>
    public Task<List<Place>> Places(CancellationToken ct) => gate.CurrentCount == 0 && lastPlaces is { } last ? Task.FromResult(last) : Do(() =>
    {
        storages = null;
        return lastPlaces = Storages().Select(s => s.Place).ToList();
    }, ct, true);

    public Task<List<Entry>> List(string dir, CancellationToken ct) => Do(() =>
    {
        var at = Need(dir);
        if (!at.IsDir) throw new IOException(L.T("{0} (not found)", dir));
        return (known[at.Id] = Store.Children(at.Id)).Select(x => new Entry(x.Name, x.IsDir, x.Size, x.Modified)).ToList();
    }, ct, true);

    /// <summary>Forgets what is known, as after the device was plugged in again.</summary>
    public Task Reset() => Do(Drop, default);

    /// <summary>Forgets the listings, once before a job is planned: each Tree of it then reads a folder only once.</summary>
    public Task Relist(CancellationToken ct) => Do(known.Clear, ct);

    public async Task<(List<Node> Nodes, List<string> Errors)> Tree(string path, CancellationToken ct) => await Do(() =>
    {
        List<Node> nodes = [];
        void Walk(MtpItem item, string rel)
        {
            ct.ThrowIfCancellationRequested();
            nodes.Add(new(rel, item.IsDir, item.Size, Seconds(item.Modified)));
            // A device that reports folders without end must not take the app down with it.
            if (item.IsDir && rel.Count(c => c == '/') > 100) throw new IOException(L.T("“{0}” is nested too deeply.", path));
            if (item.IsDir)
                foreach (var x in Kids(item.Id)) Walk(x, rel.Length == 0 ? x.Name : rel + "/" + x.Name);
        }
        if (Find(path) is { } top) Walk(top, "");
        return (nodes, new List<string>());
    }, ct, true);

    public Task<Node> Stat(string path, CancellationToken ct) => Do(() =>
    {
        var item = Find(path);
        // A file may have changed since it was listed. An app that saved it anew gave it another id: look again.
        if (item is { IsDir: false })
        {
            var now = Store.Item(item.Id);
            if (now == null || now.Name != item.Name)
            {
                known.Clear();
                now = Find(path) is { } again ? Store.Item(again.Id) : null;
            }
            item = now;
        }
        return item == null ? null : new Node("", item.IsDir, item.Size, Seconds(item.Modified));
    }, ct, true);

    public Task MakeDirs(IReadOnlyList<string> paths, CancellationToken ct) => Do(() =>
    {
        foreach (var path in paths) MakeDir(path, ct);
    }, ct);

    MtpItem MakeDir(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Find(path) is { } there) return there.IsDir ? there : throw new IOException(L.T("Something else has that name now."));
        var above = Adb.Parent(path);
        if (above == path || above == "/") throw new IOException(L.T("{0} (not found)", path));
        var parent = MakeDir(above, ct);
        var name = NameOf(path);
        var id = Store.CreateFolder(parent.Id, name);
        var made = new MtpItem(id, name, true, 0, DateTime.Now);
        Kids(parent.Id).RemoveAll(x => x.Id == id);
        Kids(parent.Id).Add(made);
        known[id] = [];
        return made;
    }

    /// <summary>A file only. One that is already gone is fine.</summary>
    public Task Remove(string file, CancellationToken ct) => Do(() =>
    {
        if (Find(file) is not { IsDir: false } item) return;
        if (Store.Item(item.Id) != null) Store.Delete(item.Id, false);
        Kids(Need(Adb.Parent(file)).Id).RemoveAll(x => x.Id == item.Id);
    }, ct);

    /// <summary>A file or a whole folder; never a storage.</summary>
    public Task Delete(string path, CancellationToken ct) => Do(() =>
    {
        if (Storages().Any(s => s.Place.Path == Adb.Clean(path))) throw new IOException(L.T("Items in this folder cannot be deleted here."));
        if (Find(path) is not { } item) return;
        Store.Delete(item.Id, true);
        known.Clear();
    }, ct);

    public Task RenameItem(string dir, string from, string to, CancellationToken ct) => Do(() =>
    {
        var item = Need(Adb.Join(dir, from));
        var folder = Need(dir);
        if (Match(Kids(folder.Id), to) is { } taken && taken.Id != item.Id) throw new IOException(L.T("That name already exists."));
        // Only the case changes: a device that ignores case says the name is taken, so it goes through another one.
        if (from != to && from.Equals(to, StringComparison.OrdinalIgnoreCase))
        {
            var temp = ".quackadb-rename-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                Store.Rename(item.Id, temp);
                known.Clear();
                Store.Rename(Need(Adb.Join(dir, temp)).Id, to);
            }
            catch
            {
                TakeBack(dir, temp, from, null, L.T("It is now named “{0}”.", temp));
                throw;
            }
        }
        else Store.Rename(item.Id, to);
        known.Clear();
    }, ct);

    /// <summary>After a rename that failed, or could not be checked: gives the item at "hidden" its name back.
    /// What has taken that name meanwhile is first called "arrived" again. Throws "stuck" when it cannot tell.</summary>
    void TakeBack(string folder, string hidden, string name, string arrived, string stuck)
    {
        try
        {
            // Ids may not survive whatever went wrong: look again by name.
            Drop();
            if (Find(folder + "/" + hidden) is not { } item)
            {
                if (Find(folder + "/" + name) != null) return; // never renamed
                throw new IOException(stuck);
            }
            if (arrived != null && Find(folder + "/" + name) is { } there && there.Name == name) Store.Rename(there.Id, arrived);
            known.Clear();
            Store.Rename(Need(folder + "/" + hidden).Id, name);
            known.Clear();
        }
        catch (Exception ex) { throw new IOException(stuck, ex); }
    }

    public Task Move(string from, string to, bool replace, CancellationToken ct) => Do(() =>
    {
        ct.ThrowIfCancellationRequested();
        var source = Need(from);
        var name = NameOf(to);
        if (source.Size >= RelistAt) known.Remove(Need(Adb.Parent(to)).Id);
        var old = Find(to);
        if (old?.Id == source.Id) old = null;
        if (old != null && (old.IsDir || !replace)) throw new IOException(L.T("Something else has that name now."));
        if (old == null) Store.Rename(source.Id, name);
        else source = Replace(source, old, from, to);
        // Kept up to date rather than listed again: a copy into a full folder moves once for every file.
        var kids = Kids(Need(Adb.Parent(to)).Id);
        kids.RemoveAll(x => x.Id == source.Id || x.Id == old?.Id);
        kids.Add(source with { Name = name });
    }, ct);

    // Never cancelled from here on: the old file must end up under one name or the other.
    MtpItem Replace(MtpItem source, MtpItem old, string from, string to)
    {
        var name = NameOf(to);
        var folder = Need(Adb.Parent(to)).Id;
        MtpItem there;
        var backup = name + ".quackadb-old-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Store.Rename(old.Id, backup);
            Store.Rename(source.Id, name);
            there = Store.Item(source.Id);
            // Some devices give a renamed file a new id: only then is the folder read again.
            if (there?.Name != name)
            {
                known.Remove(folder);
                there = Find(to) is { } now ? Store.Item(now.Id) : null;
            }
            if (there == null || there.Name != name || there.Size != source.Size)
                throw new IOException(L.T("The new copy did not arrive whole. The old file was kept."));
        }
        catch
        {
            TakeBack(Adb.Parent(to), backup, name, NameOf(from), L.T("The old file is kept as “{0}”.", backup));
            throw;
        }
        try
        {
            var spare = Store.Item(old.Id);
            if (spare?.Name != backup)
            {
                known.Remove(folder);
                spare = Find(Adb.Parent(to) + "/" + backup);
            }
            if (spare != null) Store.Delete(spare.Id, false);
        }
        // The new file is in place; a spare copy of the old one is no failure.
        catch (IOException) { }
        Kids(folder).RemoveAll(x => x.Id == old.Id || x.Id == source.Id);
        return there;
    }

    public Route PushRoute(string id) => new(new LocalSide(), this, (f, t, ct) => Upload(f, t, null, ct), false)
    {
        Device = id,
        Reporting = Upload,
    };

    public Route PullRoute(string id) => new(this, new LocalSide(), Download, true) { Device = id };

    Task Upload(string from, string to, Action<long> sent, CancellationToken ct) => Do(() =>
    {
        // Nothing can write to it while it is open, so the size stays what it says here.
        using var data = File.OpenRead(from);
        var modified = File.GetLastWriteTime(from);
        var parent = Need(Adb.Parent(to));
        try
        {
            var id = Store.Upload(parent.Id, NameOf(to), data, data.Length, modified, sent, ct);
            if (Store.Item(id)?.Size != data.Length) throw new IOException(L.T("The copy is not whole."));
            Kids(parent.Id).Add(new(id, NameOf(to), false, data.Length, modified));
        }
        catch
        {
            // What a cancel could not take back must still be found, to be removed.
            known.Remove(parent.Id);
            throw;
        }
    }, ct);

    Task Download(string from, string to, CancellationToken ct) => Do(() =>
    {
        var item = Store.Item(Need(from).Id) ?? throw new IOException(L.T("{0} (not found)", from));
        using (var file = File.Create(to)) Store.Download(item.Id, file, null, ct);
        if (new FileInfo(to).Length != item.Size) throw new IOException(L.T("The copy is not whole."));
        if (item.Modified != default) File.SetLastWriteTime(to, item.Modified);
    }, ct);

    // The queue asks this once for each job, which may have waited a while: everything is looked at again.
    public async Task<long?> Free(string dir, CancellationToken ct) => await Do(() =>
    {
        storages = null;
        known.Clear();
        var path = Adb.Clean(dir);
        return Storages().FirstOrDefault(s => path == s.Place.Path || path.StartsWith(s.Place.Path + "/")).Place is { Total: > 0 } p ? p.Free : (long?)null;
    }, ct);
}
