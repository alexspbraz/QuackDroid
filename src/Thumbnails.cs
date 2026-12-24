using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuackDroid;

/// <summary>Small previews, a couple at a time. A device picture has to be copied over first, so big ones are left alone.</summary>
static class Thumbnails
{
    const long DeviceLimit = 8 << 20, PcLimit = 40 << 20;
    static readonly Turns turns = new(2);
    static readonly Dictionary<(string, long, DateTime), ImageSource> cache = [];

    public static bool Supported(string name, long size, bool onDevice) =>
        size > 0 && size <= (onDevice ? DeviceLimit : PcLimit)
        && Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp";

    /// <summary>Removes device pictures left behind when the app closed in the middle of one. A pull takes 20 seconds at most.</summary>
    public static void Sweep()
    {
        try
        {
            // The creation time: adb gives the file the date it had on the device.
            foreach (var f in new DirectoryInfo(Path.GetTempPath()).EnumerateFiles("quackadb-thumb-*"))
                if (f.CreationTimeUtc < DateTime.UtcNow.AddMinutes(-2)) f.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <param name="serial">null for a file on this PC.</param>
    public static async Task<ImageSource> Load(string serial, string path, Entry entry, CancellationToken ct)
    {
        var key = (serial + "|" + path, entry.Size, entry.Modified);
        lock (cache)
            if (cache.TryGetValue(key, out var known)) return known;
        await turns.Wait(ct);
        string temp = null;
        try
        {
            var file = path;
            if (serial != null)
            {
                temp = Path.Combine(Path.GetTempPath(), "quackadb-thumb-" + Guid.NewGuid().ToString("N"));
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(20000);
                await Adb.Pull(serial, path, temp, limit.Token);
                file = temp;
            }
            var image = await Task.Run(() => Decode(file), ct);
            lock (cache)
            {
                if (cache.Count >= 600) cache.Clear();
                cache[key] = image;
            }
            return image;
        }
        finally
        {
            turns.Done();
            try { if (temp != null) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>A small file can hold a picture that needs gigabytes, or one so long that even its preview is huge.</summary>
    static bool Sane(int width, int height) => (long)width * height <= 250_000_000 && Math.Max(width, height) <= 50 * Math.Min(width, height);

    internal static ImageSource Decode(string file) => Decode(file, 64).Picture;

    /// <summary>No picture when it is not on this PC or not sane. The size is the file's own.</summary>
    /// <param name="height">Of the result, 0 for the picture's own.</param>
    internal static (BitmapSource Picture, int Width, int Height) Decode(string file, int height)
    {
        // Offline or recall-on-access: reading would download the file from the cloud.
        if (((int)File.GetAttributes(file) & 0x401000) != 0) return default;
        // Shared, so a preview never blocks a copy, rename or delete of the same file.
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // Reads the header only.
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        if (!Sane(frame.PixelWidth, frame.PixelHeight)) return default;
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelHeight = height;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return (image, frame.PixelWidth, frame.PixelHeight);
    }
}

/// <summary>Lets a few in at a time, the newest first: after scrolling far, the lines on screen come before those passed on the way.</summary>
class Turns(int free)
{
    readonly Stack<TaskCompletionSource> waiting = new();

    public async Task Wait(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        TaskCompletionSource mine;
        lock (waiting)
        {
            if (free > 0) { free--; return; }
            waiting.Push(mine = new(TaskCreationOptions.RunContinuationsAsynchronously));
        }
        using var cancel = ct.Register(() => mine.TrySetCanceled(ct));
        await mine.Task;
    }

    public void Done()
    {
        lock (waiting)
        {
            // Those that gave up are still in the pile.
            while (waiting.TryPop(out var next)) if (next.TrySetResult()) return;
            free++;
        }
    }
}
