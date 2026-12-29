namespace QuackDroid;

/// <summary>What the Files page does with the device that is shown, over adb or over MTP.</summary>
interface IDeviceFiles
{
    Task<List<Entry>> List(string dir, CancellationToken ct);
    Task<List<Place>> Places(IEnumerable<Place> known, CancellationToken ct);
    /// <summary>Of the common folders on these storages, the ones that exist.</summary>
    Task<string[]> Existing(IEnumerable<Place> places, CancellationToken ct);
    Task MakeFolder(string dir, string name, CancellationToken ct);
    Task Rename(string dir, string from, string to, CancellationToken ct);
    /// <summary>A file or a whole folder.</summary>
    Task Delete(string path, CancellationToken ct);
    Route Push();
    Route Pull();
}

class AdbFiles(string serial) : IDeviceFiles
{
    public Task<List<Entry>> List(string dir, CancellationToken ct) => Adb.List(serial, dir, ct);
    public Task<List<Place>> Places(IEnumerable<Place> known, CancellationToken ct) => Adb.Places(serial, known, ct);
    public async Task<string[]> Existing(IEnumerable<Place> places, CancellationToken ct) =>
        (await Adb.Quick(serial, Folders.ExistingCommand(places), ct)).Split('\n', StringSplitOptions.TrimEntries);
    public Task MakeFolder(string dir, string name, CancellationToken ct) => Adb.Quick(serial, "mkdir " + Adb.Q(Adb.Join(dir, name)), ct);
    public Task Rename(string dir, string from, string to, CancellationToken ct) => Adb.Quick(serial, Adb.RenameCommand(dir, from, to), ct);
    public Task Delete(string path, CancellationToken ct) => Adb.Shell(serial, "rm -rf " + Adb.Q(path), ct);
    public Route Push() => AdbSide.PushRoute(serial);
    public Route Pull() => AdbSide.PullRoute(serial);
}

/// <param name="id">The id Windows Portable Devices knows the device by.</param>
class MtpFiles(string id, MtpSide side) : IDeviceFiles
{
    public MtpFiles(string id) : this(id, MtpSide.For(id)) { }

    public Task<List<Entry>> List(string dir, CancellationToken ct) => side.List(dir, ct);
    /// <summary>None at all means the device is locked, or set to charge only.</summary>
    public Task<List<Place>> Places(IEnumerable<Place> known, CancellationToken ct) => side.Places(ct);

    public async Task<string[]> Existing(IEnumerable<Place> places, CancellationToken ct)
    {
        List<string> found = [];
        foreach (var path in Folders.CommonPaths(places))
            if (await side.Stat(path, ct) is { IsDir: true }) found.Add(path);
        return [.. found];
    }

    public async Task MakeFolder(string dir, string name, CancellationToken ct)
    {
        var path = Adb.Join(dir, name);
        if (await side.Stat(path, ct) != null) throw new IOException(L.T("That name already exists."));
        await side.MakeDirs([path], ct);
    }

    public Task Rename(string dir, string from, string to, CancellationToken ct) => side.RenameItem(dir, from, to, ct);
    public Task Delete(string path, CancellationToken ct) => side.Delete(path, ct);
    public Route Push() => side.PushRoute(id);
    public Route Pull() => side.PullRoute(id);
}
