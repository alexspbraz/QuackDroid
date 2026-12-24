using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuackDroid;

/// <summary>The choices for screenshots, recordings and the live screen.</summary>
static class Capture
{
    /// <summary>The device's screen as it is turned now, or its natural size.</summary>
    public static (int Width, int Height)? ScreenSize(string dumpsys)
    {
        var m = Regex.Match(dumpsys, @"cur=(\d+)x(\d+)");
        if (!m.Success) m = Regex.Matches(dumpsys, @"size: (\d+)x(\d+)").LastOrDefault() ?? m;
        return m.Success && int.TryParse(m.Groups[1].Value, out var w) && int.TryParse(m.Groups[2].Value, out var h) && w > 0 && h > 0 ? (w, h) : null;
    }

    /// <summary>screenrecord's arguments. The picture is never enlarged, and encoders want multiples of 8.</summary>
    /// <param name="side">The short side in pixels, 0 for the screen's own.</param>
    public static string RecordOptions((int Width, int Height)? screen, int side, int mbps)
    {
        var o = mbps > 0 ? $" --bit-rate {mbps * 1_000_000L}" : "";
        if (side <= 0 || screen is not var (w, h) || Math.Min(w, h) <= side) return o;
        var scale = (double)side / Math.Min(w, h);
        int Round(int x) => Math.Max(8, (int)Math.Round(x * scale / 8) * 8);
        return o + $" --size {Round(w)}x{Round(h)}";
    }

    /// <summary>scrcpy limits the long side, where the choice names the short one.</summary>
    public static int LongSide((int Width, int Height)? screen, int side) =>
        side <= 0 || screen is not var (w, h) || Math.Min(w, h) <= side ? 0 : (int)Math.Round((double)Math.Max(w, h) * side / Math.Min(w, h));

    /// <summary>scrcpy's arguments; 0 leaves its own choice.</summary>
    public static List<string> MirrorOptions(int size, int mbps, int fps)
    {
        List<string> o = [];
        if (size > 0) o.Add($"--max-size={size}");
        if (mbps > 0) o.Add($"--video-bit-rate={mbps}M");
        if (fps > 0) o.Add($"--max-fps={fps}");
        return o;
    }

    /// <summary>Writes the device's PNG as the chosen file: a .jpg name makes a JPEG. The PNG may be overwritten; the caller deletes it.</summary>
    /// <param name="percent">Of the width and height.</param>
    public static void SavePicture(string png, string target, int percent)
    {
        var jpeg = Path.GetExtension(target).ToLowerInvariant() is ".jpg" or ".jpeg";
        if (!jpeg && percent is <= 0 or >= 100)
        {
            // Not moved: that would keep the temporary folder's permissions.
            File.Copy(png, target, true);
            return;
        }
        BitmapSource picture;
        using (var from = File.OpenRead(png))
            picture = BitmapDecoder.Create(from, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        if (percent is > 0 and < 100) picture = new TransformedBitmap(picture, new ScaleTransform(percent / 100.0, percent / 100.0));
        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 90 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        // Complete before it replaces anything.
        using (var to = File.Create(png)) encoder.Save(to);
        File.Copy(png, target, true);
    }
}
