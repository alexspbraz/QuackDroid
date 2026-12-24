using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QuackDroid;

/// <summary>Records through scrcpy, which unlike Android's own recorder takes a frame rate, has sound and no 3 minute limit.
/// It writes straight to the PC.</summary>
static partial class ScrcpyRecorder
{
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AttachConsole(int processId);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FreeConsole();
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetConsoleCtrlHandler(nint handler, [MarshalAs(UnmanagedType.Bool)] bool add);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GenerateConsoleCtrlEvent(uint control, uint group);

    /// <summary>Returns when the recording is over: stopped, the device gone, or after an hour.</summary>
    /// <param name="stop">Ends it, and the file is finished first.</param>
    public static async Task Record(string scrcpy, string serial, string file, List<string> options, CancellationToken stop)
    {
        var psi = new ProcessStartInfo(scrcpy) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(scrcpy) };
        // The limit ends one that nothing else could: this app killed while recording leaves scrcpy running unseen.
        foreach (var a in (string[])["-s", serial, "--no-window", "--no-audio-playback", "--time-limit=3600", "--record=" + file, .. options]) psi.ArgumentList.Add(a);
        psi.Environment["ADB"] = Adb.Exe;
        // A child inherits "ignore Ctrl+C" from whatever started this app, and could then never be asked to stop.
        HearInterrupt();
        using var process = Process.Start(psi);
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
        try { await process.WaitForExitAsync(stop); }
        catch (OperationCanceledException)
        {
            // Its console is not there yet in the first moments.
            for (var i = 0; i < 20 && !Interrupt(process) && !process.HasExited; i++) await Task.Delay(100, CancellationToken.None);
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException)
            {
                // Not its process tree: the adb server can be a child.
                try { process.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                // Gone, or its file could not be removed.
                await Task.Run(() => process.WaitForExit(5000), CancellationToken.None);
            }
        }
        string end;
        lock (said) end = string.Join("\n", said);
        // Its exit code does not tell: a device unplugged is an error with a whole file.
        if (end.Contains("Recording complete")) return;
        if (new FileInfo(file) is { Exists: true, Length: > 0 }) throw new IOException(L.T("The recording did not finish properly and may not play: {0}", file) + "\n" + end);
        File.Delete(file);
        throw new IOException(stop.IsCancellationRequested ? L.T("Nothing was recorded: it was stopped before the recording had started.") : L.T("The device could not record its screen.") + " " + end);
    }

    /// <summary>Undoes what Interrupt leaves on. Before a child starts, which inherits it.</summary>
    internal static void HearInterrupt() => SetConsoleCtrlHandler(0, false);

    /// <summary>Ctrl+C, the only way to ask scrcpy to finish its file. It has a hidden console of its own, borrowed for the moment.</summary>
    internal static bool Interrupt(Process process)
    {
        FreeConsole();
        if (process.HasExited || !AttachConsole(process.Id)) return false;
        // This app is on that console too for now, and must not obey the signal itself. Left on: the signal can arrive late.
        SetConsoleCtrlHandler(0, true);
        GenerateConsoleCtrlEvent(0, 0);
        FreeConsole();
        return true;
    }
}
