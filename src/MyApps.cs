using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace QuackDroid;

record Apk(string Name, string Url, string Digest);
record AppRelease(string Repo, string Tag, List<Apk> Apks);

/// <summary>The user's own apps, taken from the newest release of their public GitHub repositories.
/// Asked without signing in, so a private repository cannot be seen at all.</summary>
static class MyApps
{
    /// <summary>"owner/name" from what was typed, a link included. Null when it is not a repository.</summary>
    public static string Repo(string typed)
    {
        var m = Regex.Match((typed ?? "").Trim(), @"^(?:https://github\.com/)?([A-Za-z0-9][A-Za-z0-9-]{0,38})/([A-Za-z0-9_.-]{1,100}?)(?:\.git)?(?:/releases(?:/latest)?)?/?$");
        return m.Success && m.Groups[2].Value is not ("." or "..") ? $"{m.Groups[1].Value}/{m.Groups[2].Value}" : null;
    }

    /// <summary>The APK files of GitHub's answer. What it says ends up in file names and command lines: only plain names get through.</summary>
    public static AppRelease Parse(string json, string repo)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.GetProperty("tag_name").GetString() is not { } tag || !Regex.IsMatch(tag, @"^[A-Za-z0-9_.+][A-Za-z0-9_.+-]{0,99}\z")) return null;
            var apks = (from a in root.GetProperty("assets").EnumerateArray()
                        let name = a.GetProperty("name").GetString()
                        let url = a.GetProperty("browser_download_url").GetString()
                        where name != null && Regex.IsMatch(name, @"^[A-Za-z0-9_+][A-Za-z0-9_ .()+-]{0,150}\.apk\z", RegexOptions.IgnoreCase)
                            && url?.StartsWith($"https://github.com/{repo}/releases/download/", StringComparison.OrdinalIgnoreCase) == true
                        select new Apk(name, url, a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null)).ToList();
            return apks.Count > 0 ? new(repo, tag, apks) : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>The file made for the device's processor, else the one for all of them. Null when none fits.</summary>
    public static Apk Pick(IReadOnlyList<Apk> apks, IReadOnlyList<string> abis)
    {
        static bool Has(Apk a, string word) => Regex.IsMatch(a.Name, $@"(?<![A-Za-z0-9]){Regex.Escape(word)}(?![A-Za-z0-9_])", RegexOptions.IgnoreCase);
        var released = apks.Where(a => !Has(a, "debug")).DefaultIfEmpty().Where(a => a != null).ToList();
        if (released.Count == 0) released = [.. apks];
        // An old Android names no processor.
        foreach (var abi in abis.Where(a => a.Length > 0))
            if (released.FirstOrDefault(a => Has(a, abi)) is { } own) return own;
        string[] processors = ["arm64-v8a", "armeabi-v7a", "armeabi", "x86_64", "x86"];
        return released.FirstOrDefault(a => Has(a, "universal")) ?? released.FirstOrDefault(a => !processors.Any(p => Has(a, p)));
    }

    static readonly HttpClient web = Client();

    static HttpClient Client()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5), MaxResponseContentBufferSize = 500 << 20 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("QuackDroid");
        return client;
    }

    /// <summary>False for a private repository and for one that does not exist: GitHub tells a stranger the same about both.</summary>
    public static async Task<bool> Public(string repo, CancellationToken ct)
    {
        using var answer = await web.GetAsync("https://api.github.com/repos/" + repo, ct);
        if (answer.StatusCode == System.Net.HttpStatusCode.NotFound) return false;
        answer.EnsureSuccessStatusCode();
        return true;
    }

    /// <summary>The newest release with an APK; null when there is none. A repository can release its other programs
    /// on their own, so the one GitHub calls latest need not be the Android one.</summary>
    public static async Task<AppRelease> Latest(string repo, CancellationToken ct)
    {
        async Task<string> Get(string what)
        {
            using var answer = await web.GetAsync($"https://api.github.com/repos/{repo}/{what}", ct);
            if (answer.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            answer.EnsureSuccessStatusCode();
            return await answer.Content.ReadAsStringAsync(ct);
        }
        // The list only when needed: GitHub allows a stranger 60 questions an hour.
        return await Get("releases/latest") is { } latest && Parse(latest, repo) is { } found ? found
            : await Get("releases?per_page=100") is { } all ? Newest(all, repo) : null;
    }

    /// <summary>The first in GitHub's list, newest first, that has an APK and is meant for everyone.</summary>
    public static AppRelease Newest(string json, string repo)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.EnumerateArray()
                .Where(r => !(r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True)
                    && !(r.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True))
                .Select(r => Parse(r.GetRawText(), repo)).FirstOrDefault(r => r != null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    public static async Task Download(AppRelease release, Apk apk, string folder, CancellationToken ct, Action<long, long> progress = null)
    {
        var file = Path.Combine(folder, apk.Name);
        // Ends a download that has stopped moving; a slow one goes on.
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(TimeSpan.FromMinutes(1));
        using (var answer = await web.GetAsync(apk.Url, HttpCompletionOption.ResponseHeadersRead, stall.Token))
        {
            answer.EnsureSuccessStatusCode();
            var size = answer.Content.Headers.ContentLength ?? 0;
            await using var from = await answer.Content.ReadAsStreamAsync(stall.Token);
            await using var to = File.Create(file);
            var buffer = new byte[1 << 17];
            var told = Stopwatch.StartNew();
            long done = 0;
            while (true)
            {
                int n;
                try { n = await from.ReadAsync(buffer, stall.Token); }
                // A connection lost halfway, not a full disk: the caller tells the two apart by type.
                catch (IOException ex) { throw new HttpRequestException(ex.Message, ex); }
                if (n == 0) break;
                stall.CancelAfter(TimeSpan.FromMinutes(1));
                await to.WriteAsync(buffer.AsMemory(0, n), stall.Token);
                if ((done += n) > 500 << 20) throw new IOException(L.T("The download is damaged. Try again later."));
                if (told.ElapsedMilliseconds < 250) continue;
                progress?.Invoke(done, size);
                told.Restart();
            }
        }
        if (apk.Digest?.StartsWith("sha256:", StringComparison.Ordinal) != true) return;
        await using var stream = File.OpenRead(file);
        if (!Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).Equals(apk.Digest[7..], StringComparison.OrdinalIgnoreCase))
            throw new IOException(L.T("The download is damaged. Try again later."));
    }
}
