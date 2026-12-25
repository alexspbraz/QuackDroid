using System.ComponentModel;
using System.Diagnostics;

namespace QuackDroid;

/// <summary>helper\KeyServer.java, left running on the device so that each key is quick.</summary>
sealed class KeyHelper : IDisposable
{
    readonly Process shell;

    KeyHelper(Process shell) => this.shell = shell;

    /// <summary>Null where it cannot run: the caller then presses keys with "input", which is slower and works everywhere.</summary>
    public static async Task<KeyHelper> Start(string serial)
    {
        var local = Path.GetTempFileName();
        var remote = $"/data/local/tmp/.quack-keys-{Guid.NewGuid().ToString("N")[..12]}.dex";
        KeyHelper helper = null;
        try
        {
            using (var from = typeof(KeyHelper).Assembly.GetManifestResourceStream("KeyServer.dex"))
            using (var to = File.Create(local))
                from.CopyTo(to);
            using var limit = new CancellationTokenSource(15000);
            if ((await Adb.Run(limit.Token, "-s", serial, "push", local, remote)).Code != 0) return null;
            var psi = new ProcessStartInfo(Adb.Exe) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
            foreach (var a in (string[])["-s", serial, "shell", $"CLASSPATH={Adb.Q(remote)} app_process / KeyServer"]) psi.ArgumentList.Add(a);
            helper = new(await Task.Run(() => Process.Start(psi)));
            if (await helper.Line() == "ready") return helper;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or Win32Exception or InvalidOperationException) { }
        finally
        {
            File.Delete(local);
            // Loaded by now, or not going to be.
            try { await Adb.Quick(serial, $"rm -f {Adb.Q(remote)}"); } catch (Exception ex) when (ex is IOException or Win32Exception) { }
        }
        helper?.Dispose();
        return null;
    }

    public bool Ended => shell.HasExited;

    async Task<string> Line() => await shell.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));

    /// <summary>False when the keys may not have arrived.</summary>
    public async Task<bool> Press(string codes)
    {
        try
        {
            await shell.StandardInput.WriteLineAsync(codes);
            await shell.StandardInput.FlushAsync();
            return await Line() == "ok";
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException) { return false; }
    }

    public void Dispose()
    {
        // The end of its input ends the helper; killing adb covers a device that no longer listens.
        try { shell.StandardInput.Close(); if (!shell.WaitForExit(500)) shell.Kill(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception) { }
        shell.Dispose();
    }
}
