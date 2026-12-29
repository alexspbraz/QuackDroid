using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace QuackDroid;

record Release(Version Version, string Zip, string Sum, string Sig);

/// <summary>New versions come from this project's GitHub releases, as made by release.ps1: a zip and its SHA-256.
/// The sum catches a damaged download. The signature, made with a key that is not on GitHub, catches a stolen account.</summary>
static class Update
{
    const string Repo = "alexspbraz/QuackDroid";
    /// <summary>The public half of the release key; release.ps1 signs with the other one.</summary>
    public const string Key = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEsv8h6rjiSriluvTWNod7hzw/48WubxmrTHulcfiVgnuR+GIM+mijgHTEtuPmlZp49Q9SVEOJNPjFoUY9LaPyoQ==";
    public static readonly Version Current = new(typeof(Update).Assembly.GetName().Version?.ToString(3) ?? "0.0.0");

    static string Folder => Path.Combine(Path.GetDirectoryName(Settings.Default), "update");
    static string Ready => Path.Combine(Folder, "QuackDroid.exe");

    /// <summary>The version that is downloaded and waits for the app to close.</summary>
    public static Version Waiting { get; private set; }

    static HttpClient Client()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("QuackDroid");
        return client;
    }

    /// <summary>The release in GitHub's answer, if it is newer than this app and has both files where they belong. Null otherwise.</summary>
    public static Release Parse(string json, Version current)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!Version.TryParse(root.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version)
                // Three parts, as release.ps1 makes them: anything else cannot be compared with this app's own.
                || version.Build < 0 || version.Revision >= 0 || version <= current) return null;
            string Asset(string ending) => (from a in root.GetProperty("assets").EnumerateArray()
                                            let url = a.GetProperty("browser_download_url").GetString()
                                            where a.GetProperty("name").GetString()?.EndsWith(ending, StringComparison.Ordinal) == true
                                               && url?.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.Ordinal) == true
                                            select url).FirstOrDefault();
            return Asset("-win-x64.zip") is { } zip && Asset("-win-x64.zip.sha256") is { } sum && Asset("-win-x64.zip.sig") is { } sig ? new(version, zip, sum, sig) : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>Null when this is the newest, also while nothing has been released.</summary>
    public static async Task<Release> Check(CancellationToken ct)
    {
        using var client = Client();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        ct = limit.Token;
        using var answer = await client.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
        if (answer.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        answer.EnsureSuccessStatusCode();
        return Parse(await answer.Content.ReadAsStringAsync(ct), Current);
    }

    public static bool SumMatches(byte[] data, string sumFile) =>
        sumFile.Split((char[])null, StringSplitOptions.RemoveEmptyEntries) is [var sum, ..] && Convert.ToHexString(SHA256.HashData(data)).Equals(sum, StringComparison.OrdinalIgnoreCase);

    public static bool Signed(byte[] data, string signature, string key)
    {
        try
        {
            using var check = ECDsa.Create();
            check.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            return check.VerifyData(data, Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return false; }
    }

    /// <summary>"--newkey file": writes a new release key and returns the public half to put in Key.</summary>
    public static string NewKey(string file)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using (var made = new StreamWriter(new FileStream(file, FileMode.CreateNew))) made.Write(key.ExportPkcs8PrivateKeyPem());
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    /// <summary>"--sign keyfile file": writes file.sig. Throws when the app would not accept it.</summary>
    public static void Sign(string keyFile, string file, string accepts = Key)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(File.ReadAllText(keyFile));
        var data = File.ReadAllBytes(file);
        var signature = Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256));
        if (!Signed(data, signature, accepts)) throw new CryptographicException("this key is not the one the app trusts");
        File.WriteAllText(file + ".sig", signature);
    }

    /// <summary>Ends a download that has stopped moving; a slow one goes on.</summary>
    static async Task<byte[]> Bytes(HttpClient client, string url, CancellationToken ct)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(TimeSpan.FromMinutes(1));
        using var answer = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
        answer.EnsureSuccessStatusCode();
        await using var from = await answer.Content.ReadAsStreamAsync(stall.Token);
        var all = new MemoryStream();
        var buffer = new byte[1 << 17];
        for (int n; (n = await from.ReadAsync(buffer, stall.Token)) > 0; all.Write(buffer, 0, n))
        {
            stall.CancelAfter(TimeSpan.FromMinutes(1));
            if (all.Length > 300 << 20) throw new IOException(L.T("The download is damaged. Try again later."));
        }
        return all.ToArray();
    }

    static string FailedMark => Path.Combine(Folder, "failed");

    /// <summary>The version that could not be put in place last time, or null.</summary>
    public static Version Failed
    {
        get
        {
            try { return File.Exists(FailedMark) && Version.TryParse(File.ReadAllText(FailedMark), out var v) && v > Current ? v : null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    public static void ForgetFailure()
    {
        try { File.Delete(FailedMark); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Only the one-file program of a release, in a folder that may be written to. A build of your own has its dll beside it.</summary>
    public static bool Possible()
    {
        if (Environment.ProcessPath is not { } exe || File.Exists(Path.Combine(AppContext.BaseDirectory, "QuackDroid.dll"))) return false;
        try
        {
            using var probe = new FileStream(Path.Combine(Path.GetDirectoryName(exe), Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static async Task Download(Release release, CancellationToken ct)
    {
        using var client = Client();
        var sum = System.Text.Encoding.UTF8.GetString(await Bytes(client, release.Sum, ct));
        var signature = System.Text.Encoding.UTF8.GetString(await Bytes(client, release.Sig, ct));
        var zip = await Bytes(client, release.Zip, ct);
        if (!Signed(zip, signature, Key)) throw new IOException(L.T("The update is not signed by QuackDroid. It was not installed."));
        if (!SumMatches(zip, sum)) throw new IOException(L.T("The download is damaged. Try again later."));
        Directory.CreateDirectory(Folder);
        using var archive = new ZipArchive(new MemoryStream(zip));
        // Only the program itself, under a name chosen here.
        var exe = archive.GetEntry("QuackDroid.exe") ?? throw new IOException(L.T("The download is damaged. Try again later."));
        exe.ExtractToFile(Ready + ".part", true);
        // A release packed with another version in it would be installed again at every start.
        var inside = FileVersionInfo.GetVersionInfo(Ready + ".part");
        if (new Version(inside.FileMajorPart, inside.FileMinorPart, inside.FileBuildPart) != release.Version) throw new IOException(L.T("The download is damaged. Try again later."));
        File.Move(Ready + ".part", Ready, true);
        Waiting = release.Version;
    }

    /// <summary>Puts a downloaded version in place of this one.
    /// Only as the app closes: a one-file program still reads from its own file while it runs.</summary>
    public static void Apply(bool restart)
    {
        if (Waiting == null || Environment.ProcessPath is not { } exe) return;
        // When it fails the app stays as it is, and still starts again if that was asked.
        try
        {
            Swap(Ready, exe);
            ForgetFailure();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Said at the next start: otherwise it downloads again every time, without a word.
            try { File.WriteAllText(FailedMark, Waiting.ToString(3)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        try { if (restart) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Windows lets a running program be renamed, not overwritten.</summary>
    public static void Swap(string ready, string exe)
    {
        var (old, next) = (exe + ".old", exe + ".new");
        // Beside the program first: from another drive this is a copy, which can stop halfway. After it there are only renames.
        File.Move(ready, next, true);
        File.Move(exe, old, true);
        try { File.Move(next, exe); }
        catch { File.Move(old, exe, true); throw; }
    }

    /// <summary>What the last update left behind.</summary>
    public static void Sweep()
    {
        if (Environment.ProcessPath is not { } exe) return;
        foreach (var left in new[] { exe + ".old", exe + ".new" })
            try { File.Delete(left); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
