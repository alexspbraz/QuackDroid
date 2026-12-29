using System.Diagnostics;

namespace QuackDroid;

/// <summary>Shows and controls the device's screen with scrcpy, a separate free program.</summary>
static class Mirror
{
    public const string Download = "https://github.com/Genymobile/scrcpy/releases/latest";

    // Windows' own installer, by full path so nothing else on PATH can stand in for it.
    public static string Winget => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");

    /// <summary>Installs a winget package (scrcpy, or adb) in a window of its own, where winget shows its progress and asks its questions.</summary>
    public static async Task Install(CancellationToken ct, string id = "Genymobile.scrcpy")
    {
        var psi = new ProcessStartInfo(Winget) { UseShellExecute = true };
        foreach (var a in new[] { "install", "--id", id, "--exact", "--source", "winget" }) psi.ArgumentList.Add(a);
        using var process = Process.Start(psi);
        // Cancel stops the waiting only: half an installation is worse than a whole one.
        await process.WaitForExitAsync(ct);
    }

    /// <summary>Folders a downloaded zip leaves next to the app: "scrcpy", or its own name, once or twice over.</summary>
    internal static IEnumerable<string> Unzipped(string app)
    {
        try
        {
            var found = Directory.GetDirectories(app, "scrcpy*").OrderDescending(StringComparer.OrdinalIgnoreCase).ToList();
            return [.. found, .. found.SelectMany(d => Directory.GetDirectories(d, "scrcpy*"))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Full path of scrcpy.exe, or null: next to the app, from winget, or on PATH.</summary>
    /// <remarks>Off the window's thread: PATH can name a lost network drive.</remarks>
    public static string Find() => Find(new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links"),
        }
        // A copy unzipped beside the app comes after the installed one.
        .Concat(Unzipped(AppContext.BaseDirectory))
        // Read again from the registry: installed after the app started.
        .Concat(new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine }
            .SelectMany(t => (Environment.GetEnvironmentVariable("PATH", t) ?? "").Split(';'))));

    /// <summary>Full paths only: an empty or relative entry would mean whichever folder the app was started from.</summary>
    public static string Find(IEnumerable<string> folders) => folders.Select(d => d.Trim(' ', '"'))
        .Where(Path.IsPathFullyQualified)
        .Select(d => Path.Combine(d, "scrcpy.exe")).FirstOrDefault(File.Exists);

    /// <summary>Opens its window. Only a failure in the first seconds is reported: after that the window speaks for itself.</summary>
    public static async Task Start(string scrcpy, string serial, string title, List<string> options, CancellationToken ct)
    {
#if DEBUG
        if (Adb.Fake != null) return;
#endif
        var psi = new ProcessStartInfo(scrcpy) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(scrcpy) };
        foreach (var a in (string[])["-s", serial, "--window-title", title, .. options]) psi.ArgumentList.Add(a);
        // The same adb as this app: two versions would keep restarting each other's server.
        psi.Environment["ADB"] = Adb.Exe;
        var process = Process.Start(psi);
        var said = new List<string>();
        void Collect(object _, DataReceivedEventArgs e)
        {
            if (e.Data == null) return;
            lock (said) { said.Add(e.Data); if (said.Count > 8) said.RemoveAt(0); }
        }
        process.OutputDataReceived += Collect;
        process.ErrorDataReceived += Collect;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(4000);
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            if (ct.IsCancellationRequested)
            {
                try { process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                throw;
            }
            // It can be gone while something it started still holds its output.
            if (!process.HasExited) return;
        }
        if (process.ExitCode == 0) return;
        string why;
        lock (said) why = string.Join("\n", said);
        // A PC with no sound device: shown without sound rather than not at all.
        if (!options.Contains("--no-audio") && why.Contains("Could not open audio device")) await Start(scrcpy, serial, title, [.. options, "--no-audio"], ct);
        else throw new IOException(L.T("The screen could not be shown.") + " " + why);
    }
}
