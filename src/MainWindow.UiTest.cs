#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace QuackDroid;

partial class MainWindow
{
    static MainWindow Unseen()
    {
        var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
        w.Show();
        w.Left = -30000;
        return w;
    }

    static async Task Until(Func<bool> ok, string what, int seconds = 40)
    {
        for (var clock = Stopwatch.StartNew(); !ok(); await Task.Delay(100))
            if (clock.Elapsed.TotalSeconds > seconds) throw new Exception("never: " + what);
    }

    static Window banner;

    /// <summary>"--hand": tells the person at the PC what to do with the cable, over everything, without taking the keyboard.</summary>
    static void Tell(string text)
    {
        if (banner == null)
        {
            banner = new Window { Width = 900, Height = 220, Topmost = true, ShowActivated = false, WindowStyle = WindowStyle.ToolWindow,
            Title = "QuackDroid cable test", WindowStartupLocation = WindowStartupLocation.CenterScreen };
            banner.Closed += (_, _) => banner = null;
        }
        banner.Content = new TextBlock { Text = text, FontSize = 36, TextWrapping = TextWrapping.Wrap, Margin = new(24),
            Foreground = System.Windows.Media.Brushes.White, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        banner.Background = System.Windows.Media.Brushes.Black;
        banner.Show();
        System.Media.SystemSounds.Exclamation.Play();
    }

    static void Check(bool ok, string what) { if (!ok) throw new Exception("wrong: " + what); }

    bool Quiet => !busy && !queue.Busy && queue.Finished.IsEmpty && !stale;
    string Shown => Status.Text + " | " + (ErrorBar.Visibility == Visibility.Visible ? ErrorText.Text : "");
    List<string> Listed => [.. Phone.Files.Items.Cast<Row>().Select(r => r.Name)];

    void Pick(params string[] names)
    {
        Phone.Files.SelectedItems.Clear();
        foreach (Row row in Phone.Files.Items) if (names.Contains(row.Name)) Phone.Files.SelectedItems.Add(row);
        Check(Phone.Chosen.Count == names.Length, "selected " + string.Join(' ', names) + " among " + string.Join(' ', Listed));
    }

    async Task Do(Func<Task> run)
    {
        await Until(() => !busy, "idle before an action");
        await Act(run, Phone);
        await Until(() => Quiet, "idle after an action; " + Shown);
    }

    async Task Go(string dir) => await Do(() => Phone.Go(dir));

    async Task Press(System.Windows.Input.ICommand command, Func<bool> done, string what)
    {
        await Until(() => command.CanExecute(null), what + " can be pressed");
        command.Execute(null);
        await Until(() => done() && !busy, what);
    }

    /// <summary>Copies, renames and deletes in "dir", which must be an empty folder of its own.</summary>
    async Task CopyThrough(Action<string> say, string dir)
    {
        var pc = Directory.CreateTempSubdirectory("quackui").FullName;
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(pc, "up", "Folder", "Inner")).Parent!.FullName;
            File.WriteAllText(Path.Combine(source, "a.txt"), "one");
            File.WriteAllBytes(Path.Combine(source, "Inner", "b.bin"), new byte[3 << 20]);
            var back = Directory.CreateDirectory(Path.Combine(pc, "back")).FullName;

            await Go(dir);
            await Do(() => Upload([source]));
            Check(Listed.Contains("Folder") && !copyFailed, "upload; " + Shown);
            Pick("Folder");
            await Press(Phone.Open, () => Phone.Dir.EndsWith("/Folder"), "double-click opens a folder");
            Check(Listed.Contains("a.txt") && Listed.Contains("Inner"), "the folder's contents: " + string.Join(' ', Listed));
            await Press(Phone.Back, () => Phone.Dir == dir, "Back");
            await Press(Phone.Forward, () => Phone.Dir == dir + "/Folder", "Forward");
            await Press(Phone.Up, () => Phone.Dir == dir, "Up");
            await Press(Phone.Refresh, () => Listed.Contains("Folder"), "Refresh");
            say("ui navigate ok");

            File.WriteAllText(Path.Combine(source, "a.txt"), "two!");
            foreach (var (choice, expected) in new[] { (Replace.None, "one"), (Replace.Changed, "two!") })
            {
                UiTest.Replacing = choice;
                UiTest.Asked.Clear();
                await Do(() => Upload([source]));
                Check(UiTest.Asked.Count == 1 && !copyFailed, choice + " asks once; " + Shown);
                await Do(() => Transfer(Drive.Pull(), [dir + "/Folder/a.txt"], back));
                Check(File.ReadAllText(Path.Combine(back, "a.txt")) == expected, choice + " leaves " + expected);
                File.Delete(Path.Combine(back, "a.txt"));
            }
            UiTest.Replacing = Replace.All;
            say("ui replace and skip ok");

            await Do(() => Transfer(Drive.Pull(), [dir + "/Folder"], back));
            Check(File.ReadAllText(Path.Combine(back, "Folder", "a.txt")) == "two!" && new FileInfo(Path.Combine(back, "Folder", "Inner", "b.bin")).Length == 3 << 20, "folder copied back");
            say("ui copy back ok");

            UiTest.Name = "Made";
            await Do(MakeFolder);
            Check(Listed.Contains("Made"), "new folder; " + Shown);
            Pick("Made");
            UiTest.Name = "made";
            await Do(RenameChosen);
            Check(Listed.Contains("made") && !Listed.Contains("Made"), "rename to another case: " + string.Join(' ', Listed) + "; " + Shown);
            Pick("made", "Folder");
            await Do(DeleteChosen);
            Check(Listed.Count == 0, "delete two: " + string.Join(' ', Listed) + "; " + Shown);
            say("ui new folder, rename, delete ok");
        }
        finally { Directory.Delete(pc, true); }
    }

    public static async Task ClipboardAndOpen(Action<string> say)
    {
        var sent = new List<string>();
        Mtp.Fake = ([], new SelfTest.FakeStore());
        Adb.Fake = (a, ct) =>
        {
            if (a[0] == "devices") return Task.FromResult((0, "List of devices attached\nfake device model:Test\n", ""));
            sent.Add(a[^1]);
            return Demo.Answer(a, ct);
        };
        var w = Unseen();
        var pc = Directory.CreateTempSubdirectory("quackclip").FullName;
        try
        {
            await Until(() => w.device != null && w.places.Count > 0 && w.Quiet, "the device");
            int Placed() => sent.Count(c => c.StartsWith("if [ -e"));
            await w.Go("/sdcard/Download");
            w.Pick("platform-notes.txt");
            await w.Press(w.PhoneCopy, () => w.clip.Paths?.Count == 1, "copy");
            await w.Press(w.PhonePaste, () => Placed() == 1, "paste");
            Check(sent.Last(c => c.StartsWith("if [ -e")).Contains("platform-notes (2).txt"), "a taken name gets a number: " + w.Shown);
            w.Pick("platform-notes.txt");
            await w.Press(w.PhoneCut, () => w.clip.Cut, "cut");
            await w.Go("/storage/1234-ABCD/Films");
            await w.Press(w.PhonePaste, () => Placed() == 2 && w.clip.Paths == null, "paste a cut");
            say("ui copy, cut and paste on the device ok");

            await w.Go("/sdcard/Download");
            foreach (var (name, how) in new[] { ("platform-notes.txt", "open "), ("field-recorder.apk", "show ") })
            {
                var before = UiTest.Asked.Count;
                w.Pick(name);
                await w.Do(w.OpenFromDevice);
                Check(UiTest.Asked.Count == before + 1 && UiTest.Asked[^1].StartsWith(how) && UiTest.Asked[^1].EndsWith(name), how + name + ": " + w.Shown);
                var file = new FileInfo(UiTest.Asked[^1][how.Length..]);
                Check(file.Exists && file.IsReadOnly == (how == "open "), "read only only when opened: " + name);
                file.IsReadOnly = false;
                file.Directory!.Delete(true);
            }
            say("ui open from the device ok");

            await w.Do(() => w.Pc.Go(pc));
            w.Pick("platform-notes.txt");
            await w.Press(w.PhoneCopy, () => !w.clip.Cut && w.clip.Paths?.Count == 1, "copy to the PC");
            w.PcPaste.Execute(null);
            await Until(() => File.Exists(Path.Combine(pc, "platform-notes.txt")) && w.Quiet, "pasted on the PC; " + w.Shown);
            say("ui paste onto the PC ok");
        }
        finally
        {
            w.Close();
            Directory.Delete(pc, true);
        }
    }

    public static async Task Scenarios(Action<string> say)
    {
        var store = new SelfTest.FakeStore { Room = 64L << 30 };
        store.Put("Internal/Test/");
        store.Put("Internal/DCIM/x.jpg", "x");
        var one = new MtpDevice("one", "Phone B", "BBB2");
        Mtp.Fake = ([], store);
        var adbList = "";
        if (!UiTest.NoAdb) Adb.Fake = (a, ct) => a[0] == "devices" ? Task.FromResult((0, "List of devices attached\n" + adbList, "")) : Demo.Answer(a, ct);
        var w = Unseen();

        await Until(() => w.NoticeShown, "a notice with no device");
        say("ui no device: " + w.Heading);
        Mtp.Fake = ([one], store);
        await Until(() => w.device is { Mtp: true } && w.Drive != null && w.places.Count > 0 && w.Quiet, "the phone plugged in later");
        Check(w.NavFiles.IsChecked == true, "Files page opens");
        say("ui phone appears ok");
        await w.CopyThrough(say, "/sdcard/Test");

        // Two queued copies: the window stays usable during the first, and cancelling is heard.
        var pc = Directory.CreateTempSubdirectory("quackui").FullName;
        try
        {
            var files = new[] { "q1.bin", "q2.bin" }.Select(n => Path.Combine(pc, n)).ToArray();
            foreach (var f in files) File.WriteAllBytes(f, new byte[400]);
            await w.Go("/sdcard/Test");
            store.Slow = 30;
            await w.Do(() => Task.CompletedTask);
            await w.Act(() => w.Upload([files[0]]), w.Phone);
            var waited = Stopwatch.StartNew();
            await w.Act(() => w.Upload([files[1]]), w.Phone);
            say($"ui second copy was accepted after {waited.ElapsedMilliseconds} ms");
            await Until(() => w.queue.Busy && !w.busy, "two copies queued");
            var clock = Stopwatch.StartNew();
            var places = w.LoadPlaces();
            await Until(() => places.IsCompleted, "storages during a copy", 2);
            say($"ui storages during a copy: {clock.ElapsedMilliseconds} ms");
            w.CancelClicked(w, null);
            w.CancelClicked(w, null);
            await Until(() => w.Quiet, "cancelled", 60);
            store.Slow = 0;
            Check(!store.Names("Internal/Test").Contains("part"), "no part left: " + store.Names("Internal/Test"));
            say("ui queue and cancel ok: " + (store.Names("Internal/Test") is { Length: > 0 } left ? left : "nothing left"));
            foreach (var n in new[] { "q1.bin", "q2.bin" }) if (store.Find("Internal/Test/" + n) != null) store.Delete(store.Find("Internal/Test/" + n).Id, false);

            // The cable goes in the middle of a copy, comes back, and Retry finishes it.
            w.DismissError(w, null);
            await w.Go("/sdcard/Test");
            store.Slow = 20;
            await w.Act(() => w.Upload([files[0]]), w.Phone);
            await Until(() => w.queue.Busy, "copying");
            await Task.Delay(300);
            Mtp.Fake = ([], store);
            store.FailAt = 1;
            await Until(() => w.copyFailed && w.device == null && w.Quiet, "the copy fails and the phone leaves");
            say("ui unplugged: " + w.ErrorText.Text.ReplaceLineEndings(" "));
            store.FailAt = 0;
            store.Slow = 0;
            store.Delete(store.Find("Internal/Test").Id, true);
            store.Put("Internal/Test/");
            Mtp.Fake = ([one with { Id = "another-port" }], store);
            await Until(() => w.device is { Mtp: true } && w.places.Count > 0 && w.Quiet, "plugged in again");
            Check(w.RetryButton.Visibility == Visibility.Visible, "Retry offered");
            w.RetryClicked(w, null);
            await Until(() => w.Quiet && store.Find("Internal/Test/q1.bin") is { Data.Length: 400 }, "Retry finishes on the new port; " + w.Shown);
            say("ui unplug and retry ok");

            // Locked, then unlocked; Retry while locked keeps the job.
            await w.Go("/sdcard/Test");
            store.Slow = 20;
            File.WriteAllBytes(files[1], new byte[400]);
            await w.Act(() => w.Upload([files[1]]), w.Phone);
            await Until(() => w.queue.Busy, "copying");
            await Task.Delay(300);
            Mtp.Fake = ([], store);
            store.FailAt = 1;
            await Until(() => w.copyFailed && w.device == null && w.Quiet, "failed again");
            store.FailAt = 0;
            store.Slow = 0;
            store.Locked = true;
            Mtp.Fake = ([one with { Id = "third-port" }], store);
            await Until(() => w.locked && w.Quiet, "locked is noticed");
            say("ui locked: " + w.Heading);
            w.RetryClicked(w, null);
            await Until(() => w.Quiet, "retry while locked ends");
            say("ui retry while locked: " + w.Shown.ReplaceLineEndings(" "));
            Check(!w.Shown.Contains("Object reference"), "no crash text");
            store.Locked = false;
            await Until(() => !w.locked && w.places.Count > 0 && w.Quiet, "unlocked is noticed");
            if (store.Find("Internal/Test/q2.bin") == null)
            {
                Check(w.RetryButton.Visibility == Visibility.Visible, "the job is still there to retry");
                w.RetryClicked(w, null);
            }
            await Until(() => w.Quiet && store.Find("Internal/Test/q2.bin") is { Data.Length: 400 }, "finished after unlock; " + w.Shown);
            say("ui lock, unlock, retry ok");

            // The phone stops answering: while listing, and in the middle of a copy.
            w.DismissError(w, null);
            await w.Go("/sdcard/Test");
            store.Hang = new(false);
            _ = w.Act(() => w.Phone.Go("/sdcard"), w.Phone);
            await Until(() => w.busy && w.working, "the strip with Cancel shows");
            w.CancelClicked(w, null);
            await Until(() => !w.busy, "Cancel frees the window", 10);
            say("ui stuck listing cancelled");
            store.Hang.Set();
            store.Hang = null;
            await w.Go("/sdcard/Test");
            store.Delete(store.Find("Internal/Test").Id, true);
            store.Put("Internal/Test/");
            var hang = store.Hang = new(false);
            await w.Act(() => w.Upload([files[0]]), w.Phone);
            await Until(() => w.queue.Busy, "stuck copy");
            await Task.Delay(500);
            Mtp.Fake = ([], store);
            await Until(() => w.copyFailed && w.Quiet && w.device == null, "the stuck copy ends when the phone leaves");
            say("ui stuck copy let go: " + w.ErrorText.Text.ReplaceLineEndings(" "));
            store.Hang = null;
            hang.Set();
            await Task.Delay(500);
            Mtp.Fake = ([one with { Id = "third-port" }], store);
            await Until(() => w.device is { Mtp: true } && w.places.Count > 0 && w.Quiet, "the same port again");
            w.RetryClicked(w, null);
            await Until(() => w.Quiet && store.Find("Internal/Test/q1.bin") is { Data.Length: 400 }, "Retry on the same port; " + w.Shown);
            say("ui stuck phone, same port again ok");
        }
        finally { Directory.Delete(pc, true); }

        if (!UiTest.NoAdb)
        {
            // Another phone over adb; the chosen one is the File transfer phone, which then allows debugging.
            w.NavSettings.IsChecked = true;
            adbList = "AAA1 device model:Phone_A\nBBB2 unauthorized\n";
            await Until(() => w.Devices.Items.Count == 2 && w.Quiet, "two phones");
            w.Devices.SelectedItem = w.Devices.Items.Cast<Device>().First(d => d.Mtp);
            await Until(() => w.device is { Mtp: true } && w.Quiet, "B chosen");
            Check(w.NavSettings.IsChecked == true, "not pulled away from Settings");
            adbList = "AAA1 device model:Phone_A\nBBB2 device model:Phone_B\n";
            await Until(() => w.device is { Mtp: false } && w.Quiet, "B moves to adb");
            Check(w.device.Serial == "BBB2", "the same phone stays chosen, not " + w.device.Serial);
            say("ui two phones ok");
        }

        // Closing in the middle of a copy asks, stops it and leaves no part.
        if (w.device is not { Mtp: true })
        {
            adbList = "";
            await Until(() => w.device is { Mtp: true } && w.places.Count > 0 && w.Quiet, "back on File transfer");
        }
        w.NavFiles.IsChecked = true;
        var last = Path.GetTempFileName();
        File.WriteAllBytes(last, new byte[2000]);
        await w.Go("/sdcard/Test");
        store.Slow = 20;
        await w.Act(() => w.Upload([last]), w.Phone);
        await Until(() => w.queue.Busy && !w.busy, "copying");
        await Task.Delay(300);
        UiTest.Asked.Clear();
        var gone = false;
        w.Closed += (_, _) => gone = true;
        w.Close();
        await Until(() => gone, "the window closes");
        File.Delete(last);
        Check(UiTest.Asked.Count == 1 && store.Find("Internal/Test/" + Path.GetFileName(last)) == null, "asked, and no part: " + store.Names("Internal/Test"));
        say("ui close during a copy ok");
    }

    bool NoticeShown => Notice.Visibility == Visibility.Visible;
    string Heading => NoticeTitle.Text;

        /// <summary>The same window on a real phone, inside a new folder of its own, removed afterwards.</summary>
        public static async Task RealPhone(Action<string> say, string serial)
        {
            var w = Unseen();
            await Until(() => w.device is { Ready: true } && w.places.Count > 0 && w.Quiet, "the phone appears", 90);
            say($"real: listed as {w.device.Link}, {w.Devices.Items.Count} device(s), {w.places.Count} storage(s)");
            var name = "QuackDroidMtpTest-" + Guid.NewGuid().ToString("N")[..8];
            await w.Go("/sdcard");
            UiTest.Name = name;
            await w.Do(w.MakeFolder);
            var dir = "/sdcard/" + name;
            var pc = Directory.CreateTempSubdirectory("quackreal").FullName;
            try
            {
                await w.CopyThrough(say, dir);

                // The cable goes during a copy: switching the USB mode drops and reconnects the phone.
                var big = Path.Combine(pc, "big.bin");
                // A hand needs longer than a script to reach the cable.
                var size = UiTest.Hand ? 3L << 30 : 1L << 30;
                using (var f = File.Create(big)) f.SetLength(size);
                async Task Unplug()
                {
                    if (UiTest.Hand) { Tell("PULL THE CABLE NOW"); return; }
                    var psi = new ProcessStartInfo(UiTest.AdbPath) { UseShellExecute = false, CreateNoWindow = true };
                    foreach (var a in new[] { "-s", serial, "shell", "nohup sh -c 'sleep 1; svc usb setFunctions; sleep 20; svc usb setFunctions mtp' >/dev/null 2>&1 &" }) psi.ArgumentList.Add(a);
                    using var p = Process.Start(psi);
                    await p.WaitForExitAsync();
                }
                // "--skip-upload": the upload round passed already, so the file is only put there for the others.
                var rounds = new[] { "upload", "download", "replace" };
                if (Environment.GetCommandLineArgs().Contains("--skip-upload"))
                {
                    rounds = Environment.GetCommandLineArgs().Contains("--only-replace") ? ["replace"] : rounds[1..];
                    await w.Go(dir);
                    await w.Act(() => w.Upload([big]), w.Phone);
                    await Until(() => w.Quiet && !w.copyFailed, "the file is put there", 600);
                }
                foreach (var round in rounds)
                {
                    w.DismissError(w, null);
                    await w.Go(dir);
                    var down = Path.Combine(pc, "down");
                    if (Directory.Exists(down)) Directory.Delete(down, true); // the round before leaves its file
                    Directory.CreateDirectory(down);
                    // The replace round sends a file of another size over the one already there.
                    if (round == "replace") using (var f = File.OpenWrite(big)) f.SetLength(size + 1);
                    UiTest.Replacing = Replace.All;
                    await w.Act(() => round != "download" ? w.Upload([big]) : w.Transfer(w.Drive.Pull(), [dir + "/big.bin"], down), w.Phone);
                    await Until(() => w.queue.Busy && !w.busy, "copying");
                    await Task.Delay(3000);
                    Check(w.queue.Busy, "still copying when unplugged");
                    await Unplug();
                    await Until(() => w.device == null || !w.device.Ready, "the phone leaves", UiTest.Hand ? 180 : 30);
                    await Until(() => w.copyFailed, "the " + round + " fails", 90);
                    say($"real {round} unplugged: {w.ErrorText.Text.ReplaceLineEndings(" ")}");
                    if (UiTest.Hand) Tell("Plug the cable back in and choose File transfer. Nothing after 15 seconds? On the Retroid pick No data transfer, then File transfer again");
                    await Until(() => w.device is { Ready: true } && w.places.Count > 0 && w.Quiet, "the phone comes back", UiTest.Hand ? 600 : 90);
                    if (UiTest.Hand) Tell("Got it. Leave the cable in and wait.");
                    say($"real {round}: phone back");
                    Check(Directory.GetFiles(down, "*", SearchOption.AllDirectories).Length == 0, "no part on the PC");
                    say($"real {round}: reading the folder");
                    await w.Go(dir);
                    say($"real {round}: left behind: {string.Join(' ', w.Listed)}");
                    if (round == "replace") Check(w.Phone.Files.Items.Cast<Row>().Any(r => r.Name == "big.bin" && r.Entry.Size == size), "the old file is untouched");
                    Check(w.RetryButton.Visibility == Visibility.Visible, "Retry offered");
                    say($"real {round}: retrying");
                    w.RetryClicked(w, null);
                    await Until(() => w.Quiet && !w.copyFailed, "Retry finishes the " + round, 600);
                    Check(round != "download" || new FileInfo(Path.Combine(down, "big.bin")).Length == size, "whole file");
                    say($"real {round} unplug and retry ok");
                }
            }
            catch (Exception ex)
            {
                say($"real: stopped, busy={w.busy} copying={w.queue.Busy} device={w.device?.Link} shown={w.Shown}\n{ex.Message}");
                throw;
            }
            finally
            {
                w.DismissError(w, null);
                await Until(() => w.Quiet && w.Drive != null, "idle for the clean up", 90);
                using var limit = new CancellationTokenSource(60_000);
                await w.Drive.Delete(dir, limit.Token).WaitAsync(limit.Token);
                say("real: test folder removed");
                if (UiTest.Hand) Tell("Cable test finished. You can use the Retroid again.");
                await Task.Delay(UiTest.Hand ? 8000 : 0);
                Directory.Delete(pc, true);
                w.Close();
            }
        }
}
#endif
