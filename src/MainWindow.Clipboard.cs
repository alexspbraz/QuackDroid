using System.Diagnostics;

namespace QuackDroid;

/// <summary>Copy, cut and paste between and within the two lists, and opening a file.</summary>
public partial class MainWindow
{
    // The app's own, not Windows': device paths mean nothing to other programs.
    (bool Phone, bool Cut, string Serial, List<string> Paths, List<bool> Folders) clip;

    Task Hold(FilePane pane, bool cut)
    {
        var chosen = pane.Chosen;
        clip = (pane == Phone, cut, pane == Phone ? Serial ?? device?.Serial : null, [.. pane.ChosenPaths], [.. chosen.Select(x => x.IsDir)]);
        Status.Text = L.N(chosen.Count, "1 item ready to paste", "{0} items ready to paste");
        return Task.CompletedTask;
    }

    async Task Paste(FilePane pane)
    {
        if (clip.Paths == null) return;
        var (fromPhone, cut, serial, paths, folders) = clip;
        if (!fromPhone)
        {
            if (pane == Phone) await Upload([.. paths]);
            return;
        }
        if (serial != (Serial ?? device?.Serial)) throw new IOException(L.T("Those files are on another device."));
        if (pane == Pc) await Transfer(Drive.Pull(), paths, Pc.Dir);
        else await PlaceOnDevice(paths, folders, cut);
    }

    async Task PlaceOnDevice(List<string> paths, List<bool> folders, bool move)
    {
        var (dir, serial, ct) = (Phone.Dir, Serial ?? throw new IOException(L.T("Moving and copying on the device needs USB debugging.")), Token);
        NotWhileCopying();
        if (dir == QuackDroid.Folders.Drives || Adb.Protected(dir) || move && paths.Any(p => Adb.Protected(Adb.Parent(p))))
            throw new IOException(L.T("That cannot be done in this folder."));
        if (paths.Any(p => dir == p || dir.StartsWith(p + "/"))) throw new IOException(L.T("A folder cannot go into itself."));
        var taken = (await Drive.List(dir, ct)).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // As with deleting: Cancel stops between items, and a device that stopped answering is given up on.
        using var hung = new CancellationTokenSource();
        using var onCancel = ct.Register(() => hung.CancelAfter(15000));
        string last = null;
        try
        {
            paths = [.. paths];
            folders = [.. folders];
            for (var i = 0; i < paths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var name = Adb.NameOf(paths[i]);
                // Moved to where it already is.
                if (move && Adb.Parent(paths[i]) == dir) continue;
                ShowWork(true, move ? L.T("Moving {0}", name) : L.T("Copying {0}", name), L.T("{0} of {1}", i + 1, paths.Count), (double)i / paths.Count);
                last = Adb.FreeName(name, folders[i], taken);
                var temp = Adb.Join(dir, ".quackadb-" + Guid.NewGuid().ToString("N")[..12] + ".part");
                try { await Adb.Shell(serial, Adb.PlaceCommand(paths[i], dir, last, move, temp), hung.Token); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException)
                {
                    try { await Adb.Quick(serial, "rm -rf " + Adb.Q(temp)); }
                    catch (Exception e) when (e is IOException or OperationCanceledException)
                    {
                        var left = L.T("An unfinished copy may be left at “{0}”. It can be deleted.", temp);
                        throw new IOException(ex is IOException ? ex.Message + "\n" + left : left);
                    }
                    throw;
                }
                taken.Add(last);
                // Moved: pasting again after a failure goes on with the rest.
                if (move && clip.Paths?.IndexOf(paths[i]) is >= 0 and var k)
                {
                    clip.Paths.RemoveAt(k);
                    clip.Folders.RemoveAt(k);
                }
            }
            if (move) clip = default;
        }
        finally
        {
            stop = new(15000);
            try { await Phone.Go(dir, select: last); await LoadPlaces(); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
    }

    Task OpenOnPc()
    {
        if (Pc.ChosenPaths is [var path]) Shell(path);
        return Task.CompletedTask;
    }

    static string OpenFolder => Path.Combine(Path.GetTempPath(), "QuackDroid-open");

    /// <summary>Copies the file to a temporary folder and opens that. Programs and documents that can run code are only shown.</summary>
    async Task OpenFromDevice()
    {
        if (Phone.Chosen is not [{ IsDir: false } file] || Drive is not { } drive) return;
        if (!Plan.ValidOnWindows(file.Name)) throw new IOException(L.T("{0} (name not allowed on Windows)", file.Name));
        var ct = Token;
        var folder = Directory.CreateDirectory(Path.Combine(OpenFolder, Guid.NewGuid().ToString("N")[..12])).FullName;
        var local = Path.Combine(folder, file.Name);
        ShowWork(true, L.T("Copying {0}", file.Name), Format.Size(file.Size));
        await drive.Pull().Copy(Phone.ChosenPaths[0], local, ct);
        if (!LocalFiles.CanOpen(file.Name))
        {
            LocalFiles.MarkFromOutside(local, file.Name, always: true);
            Show(local);
            Status.Text = L.T("Not opened. It is shown in Explorer.");
            return;
        }
        // Read only, so that an editor asks where to save instead of keeping changes in a folder that gets emptied.
        File.SetAttributes(local, FileAttributes.ReadOnly);
        Shell(local);
    }

    static void Show(string path)
    {
#if DEBUG
        if (UiTest.Running) { UiTest.Asked.Add("show " + path); return; }
#endif
        Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
    }

    static void Shell(string path)
    {
#if DEBUG
        if (UiTest.Running) { UiTest.Asked.Add("open " + path); return; }
#endif
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) { throw new IOException(ex.Message, ex); }
    }

    /// <summary>What was opened on earlier days.</summary>
    internal static void SweepOpened()
    {
        try
        {
            foreach (var folder in new DirectoryInfo(OpenFolder).GetDirectories())
                if (folder.LastWriteTime < DateTime.Now.AddDays(-1))
                    try
                    {
                        foreach (var file in folder.GetFiles()) file.IsReadOnly = false;
                        folder.Delete(true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
