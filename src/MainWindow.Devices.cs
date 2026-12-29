using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

namespace QuackDroid;

public partial class MainWindow
{
    // ---- Device ----

    async Task Start()
    {
        ShowNotice(L.T("Starting adb"), "", [], null, null);
        if (await Task.Run(Adb.Find) == null)
        {
            // A phone set to "File transfer" needs no adb: keep looking for one.
            poll.Start();
#if DEBUG
            if (Adb.Fake == null || Demo.State == "noadb")
#endif
            {
                ShowAdbMissing();
                return;
            }
        }
        try
        {
            if (Adb.Exe != null && Adb.TooOld((await Adb.Run(default, "version")).Out))
                ShowError(L.T("This adb is old: a tampered device could write files outside the folder you copy to. Update Google’s platform-tools."));
            await Task.Run(Adb.StartServer);
            ShowDevice();
            await FindDevices();
            // After a moment: adb may find them by itself, and they would be listed twice.
            (searchFrom, lostUntil) = (DateTime.Now.AddSeconds(2), DateTime.Now.AddSeconds(30));
            poll.Start();
        }
        catch (Exception ex)
        {
            ShowNotice(L.T("adb did not start"), ex.Message, [], L.T("Try again"), Start);
            poll.Start();
        }
    }

    bool adbInstallTried;

    void ShowAdbMissing()
    {
        var about = L.T("QuackDroid needs adb, a free tool from Google.");
        // Once: if winget did not manage it, the steps by hand are what is left.
        if (File.Exists(Mirror.Winget) && !adbInstallTried)
        {
            ShowNotice(L.T("adb is missing"), about + " " + L.T("QuackDroid can install it with Windows’ own installer (winget)."), [], L.T("Install adb"), InstallAdb);
            AddNoticeLink(L.T("Do it by hand"), async () => { adbInstallTried = true; await Start(); });
            return;
        }
        ShowNotice(L.T("adb is missing"), about,
            [L.T("Download “SDK Platform-Tools for Windows” and unzip it."), L.T("Put the platform-tools folder in {0}", AppContext.BaseDirectory.TrimEnd('\\')), L.T("Press “Try again”.")],
            L.T("Try again"), Start);
        if (File.Exists(Mirror.Winget)) AddNoticeLink(L.T("Install adb"), async () => await InstallAdb());
        AddNoticeLink(L.T("Open the download page"), () => Process.Start(new ProcessStartInfo("https://developer.android.com/tools/releases/platform-tools") { UseShellExecute = true }));
    }

    void AddNoticeLink(string text, Action click)
    {
        NoticeText.Inlines.Add(" ");
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(text));
        link.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Ink");
        link.Click += (_, _) => click();
        NoticeText.Inlines.Add(link);
    }

    async Task InstallAdb()
    {
        if (busy) return;
        adbInstallTried = true;
        ShowNotice(L.T("Installing adb"), L.T("Follow the window that opened."), [], null, null);
        // Blocked or broken on this PC: the steps by hand come next.
        await Guard(async () =>
        {
            ShowWork(true, L.T("Installing adb"));
            try { await Mirror.Install(Token, "Google.PlatformTools"); } catch (System.ComponentModel.Win32Exception) { }
        });
        if (!closing) await Start();
    }

    /// <summary>Shows the file browser, or what to do when there is no usable device.</summary>
    void ShowDevice()
    {
        WifiButton.Visibility = device == null ? Visibility.Collapsed : Visibility.Visible;
        ShowFooter();
        AppList.Forget();
        Optimizer.Forget();
        Phone.Heading("\uE8EA", device?.Model ?? L.T("Android device"), "", true);
        HomeName.Text = DeviceName.Text = device?.Model;
        HomeFacts.Text = "";
        Facts.ItemsSource = facts = [];
        BatteryCard.Visibility = Visibility.Collapsed;
        DisconnectButton.Visibility = device?.Wireless == true ? Visibility.Visible : Visibility.Collapsed;
        Places.ItemsSource = DevicePlaces.ItemsSource = null;
        Phone.ShowStores(null);
        ShowPage();
        remote?.Follow(Serial, device?.Model);
        if (Serial != null) return;
        if (device == null && Adb.Exe == null && !Faked) ShowAdbMissing();
        else if (device == null)
        {
            ShowNotice(L.T("Connect an Android device"), L.T("Looking for devices…") + "\n" + L.T("Without USB debugging: unlock the phone and choose “File transfer”."), [], null, null);
            NoticeCards.Visibility = Visibility.Visible;
        }
        else if (locked)
            ShowNotice(L.T("Unlock the device"), L.T("Then choose “File transfer” again, or plug it in again."), [], null, null);
        else if (device.Mtp && !device.NotAllowed && Adb.Exe == null && !Faked) ShowAdbMissing();
        else if (device.Mtp && !device.NotAllowed)
            ShowNotice(L.T("This needs USB debugging"), L.T("Copying files works without it."),
                [L.T("Settings, About (on a TV: System, About): press the build number seven times."), L.T("In Developer options, turn on USB debugging."), L.T("Accept “Allow USB debugging” on its screen.")], null, null);
        else if (device.State == "unauthorized" || device.NotAllowed)
        {
            ShowNotice(device.Model == device.Serial ? L.T("Allow this PC on the device") : L.T("Allow this PC on {0}", device.Model), L.T("The device is connected and waiting for your permission."),
                [L.T("Unlock the device."), L.T("Accept “Allow USB debugging”. Tick “Always allow” to skip this next time.")], null, null);
            NoticeHint.Visibility = NoticePhone.Visibility = Visibility.Visible;
        }
        else
            ShowNotice(L.T("The device is not answering"), L.T("adb reports it as “{0}”.", device.State),
                [L.T("Unlock the device and check the cable or the Wi-Fi."), L.T("Turn USB or Wireless debugging off and on again.")], null, null);
    }

    void ShowNotice(string title, string text, string[] steps, string button, Func<Task> action)
    {
        ShowPage();
        NoticeTitle.Text = title;
        NoticeText.Text = text;
        NoticeSteps.ItemsSource = steps.Select((x, i) => new Step(i + 1, x));
        NoticeButton.Content = button;
        NoticeButton.Visibility = button == null ? Visibility.Collapsed : Visibility.Visible;
        NoticeCards.Visibility = NoticeHint.Visibility = NoticePhone.Visibility = Visibility.Collapsed;
        noticeAction = action;
    }

    async void NoticeClicked(object sender, RoutedEventArgs e) => await noticeAction();

    async Task FindDevices(string prefer = null)
    {
        if (busy || polling || closing) return;
        polling = true;
        try
        {
            List<Device> found = [], all = [];
            Exception broken = null;
            prefer ??= device?.Serial;
            try
            {
                if (Adb.Exe != null || Faked)
                {
                    found = all = await Adb.Devices();
                    (found, prefer) = Reconnect.Once(all, await Reconnect.Pairs(all), prefer);
                }
            }
            catch (Exception ex) { broken = ex; }
            found = await WithMtp(found, Adb.Exe != null && broken == null);
            // A phone on File transfer still shows when adb does not work.
            if (broken != null && !found.Any(d => d.Mtp)) throw broken;
            if (busy || closing) return;
            if (pollFailed && !copyFailed) ErrorBar.Visibility = Visibility.Collapsed;
            pollFailed = false;
            var next = found.Find(d => d.Serial == prefer) ?? found.Find(d => d.Serial == device?.Serial) ?? found.Find(d => Mtp.SamePhone(device, d)) ?? found.Find(d => d.Ready) ?? found.FirstOrDefault();
            // Only one that worked: a failed attempt is listed for a moment too. Wireless debugging being turned off and on takes a while.
            if (Devices.Items.Cast<Device>().Any(d => d.Wireless && d.Ready && !all.Any(f => f.Serial == d.Serial && f.State != "offline")))
                (searchFrom, lostUntil) = (DateTime.Now.AddSeconds(5), DateTime.Now.AddMinutes(2));
            if (!found.SequenceEqual(Devices.Items.Cast<Device>()) || next != device)
            {
                updating = true;
                Devices.ItemsSource = found;
                Devices.SelectedItem = next;
                updating = false;
            }
            Devices.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            // Only a real change reloads: another device coming or going must not move the user.
            if (next != device && next?.Same(device) != true) await UseDevice(next);
            else
            {
                device = next;
                await CheckStorages();
            }
        }
        catch (Exception ex) { if (!pollFailed) ShowError(ex.Message); pollFailed = true; }
        finally { polling = false; }
    }

    static bool Faked =>
#if DEBUG
        Adb.Fake != null;
#else
        false;
#endif

    // The serial number behind each network address, asked once.
    readonly Dictionary<string, string> numbers = [];
    // Cheap devices share a serial number; the id of the current start tells them apart.
    readonly Dictionary<string, string> boots = [];

    /// <summary>The device's own serial number, the same over USB and Wi-Fi; null when it does not say.</summary>
    async Task<string> NumberOf(string serial)
    {
        try
        {
            var said = (await Adb.Quick(serial, "getprop ro.serialno; cat /proc/sys/kernel/random/boot_id", default)).Split('\n', StringSplitOptions.TrimEntries);
            boots[serial] = said.ElementAtOrDefault(1) ?? "";
            return numbers[serial] = said[0];
        }
        catch (Exception ex) when (ex is IOException or Win32Exception or OperationCanceledException) { return null; }
    }

    List<MtpDevice> lastMtp = [];
    Task<List<MtpDevice>> listing;
    readonly Dictionary<string, DateTime> mtpSince = [];

    /// <summary>Also asked while busy or closing: an unplug is what frees a window waiting on a phone that stopped answering.</summary>
    async Task LetGoOfPhonesThatLeft()
    {
        listing ??= Task.Run(Mtp.Devices);
        try
        {
            lastMtp = await listing.WaitAsync(TimeSpan.FromSeconds(5));
            listing = null;
            MtpSide.LeaveAllBut(lastMtp.Select(d => d.Id));
        }
        catch (TimeoutException) { } // asked again, not a second time beside it
        catch (Exception) { listing = null; }
    }

    /// <summary>Adds the phones that are only reachable as "File transfer".</summary>
    async Task<List<Device>> WithMtp(List<Device> found, bool adbRunning)
    {
        // Nothing here may stop adb's devices showing. A driver that hangs or fails leaves the last answer.
        await LetGoOfPhonesThatLeft();
        var mtp = Mtp.Settled(lastMtp, found, adbRunning, mtpSince, DateTime.Now);
        if (mtp.Count == 0) return found;
        foreach (var d in mtp) mtpSerials[d.Id] = d.UsbSerial;
        List<string> wireless = [];
        foreach (var d in found.Where(d => d.Ready && d.Wireless))
            try
            {
                if (!numbers.TryGetValue(d.Serial, out var number)) numbers[d.Serial] = number = (await Adb.Quick(d.Serial, "getprop ro.serialno", default)).Trim();
                wireless.Add(number);
            }
            catch (Exception ex) when (ex is IOException or Win32Exception or OperationCanceledException) { }
        return Mtp.Merge(found, mtp, wireless);
    }

    /// <summary>Quietly, for remembered network devices that are not there: at start, when one drops, and on coming back to the window.</summary>
    async void ReconnectLost()
    {
#if DEBUG
        if (Adb.Fake != null) return;
#endif
        // Not while a dialog is open: it may be connecting the same device.
        if (Adb.Exe == null || search != null || busy || closing || !poll.IsEnabled || settings.Network.Count == 0 || DialogOpen || DateTime.Now < searchFrom) return;
        var dropped = DateTime.Now < lostUntil;
        using var stopped = search = new CancellationTokenSource();
        try
        {
            foreach (var address in settings.Network.ToList())
            {
                if (closing || stopped.IsCancellationRequested) return;
                // Each its own time: one slow device must not cost the others their turn.
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopped.Token);
                limit.CancelAfter(TimeSpan.FromMinutes(1));
                string now = null;
                try { now = await Reconnect.Back(address, dropped, limit.Token); }
                catch (Exception ex) when (ex is IOException or Win32Exception or OperationCanceledException) { }
                if (now == null) continue;
                lostUntil = default;
                if (now != address)
                {
                    settings.Network = Reconnect.Remember(settings.Network, now);
                    Store();
                }
                await FindDevices();
            }
        }
        finally
        {
            searchFrom = DateTime.Now.AddSeconds(dropped ? 10 : 20);
            search = null;
        }
    }

    int checks;

    /// <summary>A card or drive plugged in or pulled out shows by itself. At every third look: "sm" starts a whole Java program on the device.</summary>
    async Task CheckStorages()
    {
        // A locked phone: look again until it shows its storage.
        if (device is { Mtp: true, Ready: true } waiting && (locked || places.Count == 0) && !busy && !queue.Busy && ++checks % 3 == 0)
        {
            try
            {
                // A phone that does not answer must not stop the looking for devices.
                using var limit = new CancellationTokenSource(10_000);
                if ((await new MtpFiles(waiting.Serial["mtp:".Length..]).Places([], limit.Token)).Count > 0 && waiting == device) await UseDevice(waiting);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            return;
        }
        if (Serial is not { } serial || busy || places.Count == 0 || ++checks % 3 != 0) return;
        List<Place> now;
        try { now = await Adb.Volumes(serial); }
        catch (IOException) { return; }
        if (busy || serial != Serial || now.Select(p => p.Path).ToHashSet().SetEquals(places.Skip(1).Select(p => p.Path))) return;
        await Guard(LoadPlaces);
    }

    async void DeviceChosen(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Devices.SelectedItem as Device == device) return;
        if (busy)
        {
            updating = true;
            Devices.SelectedItem = device;
            updating = false;
            Status.Text = Wait;
            return;
        }
        await UseDevice((Device)Devices.SelectedItem);
    }

    async Task UseDevice(Device d)
    {
        device = d;
        places = [];
        locked = false;
        Phone.Reset("/sdcard");
        Status.Text = "";
        ShowDevice();
        if (Serial != null) await NumberOf(Serial);
        if (device != d) return;
        if (Drive != null) await Guard(async () =>
        {
            // Plugged in again: what was known of it may be of before.
            if (d.Mtp && !queue.Busy) await MtpSide.For(d.Serial["mtp:".Length..]).Reset();
            await LoadPlaces();
            if (places.Count == 0)
            {
                locked = true;
                ShowDevice();
                return;
            }
            // The folder of last time may not exist on this device.
            if (settings.DeviceFolder is { } last && (last == Folders.Drives || Folders.Inside(last, places)))
                try { await Phone.Go(last); return; }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            // A camera or card reader may have no internal storage.
            await Phone.Go(Folders.Inside("/sdcard", places) ? "/sdcard" : places[0].Path);
        }, Phone);
        // Files is all such a phone offers. Only from Home: whoever is elsewhere is busy there.
        if (d is { Mtp: true } && Drive != null && Nav(settings.Page) == NavHome) NavFiles.IsChecked = true;
        await OpenPage();
    }

    /// <summary>Reads the storages again. Whoever asks may be the first to notice that a drive is gone, so the pane follows here.</summary>
    async Task LoadPlaces()
    {
        // Locked or gone meanwhile.
        if (Drive is not { } drive) return;
        var before = places;
        places = await drive.Places(before, Token);
        // Without an answer only the pinned folders get a button.
        // Over MTP this would wait for the file being copied: what was known stays.
        try { if (!(device is { Mtp: true } && queue.Busy)) common = await drive.Existing(places, Token); }
        catch (IOException) { common = []; }
        Phone.ShowShortcuts();
        Phone.ShowCrumbs();
        ShowPlaces();
        bool Gone(string dir) => Folders.Gone(dir, before, places);
        // The open folder left with its drive, or the open list has changed. With one storage left this leads to that one.
        if (Phone.Dir == Folders.Drives || Gone(Phone.Dir)) await Phone.Go(Folders.Drives, remember: false);
        Phone.Forget(Gone);
    }

    void ShowPlaces()
    {
        var root = Adb.Crumbs(Phone.Dir, places)[0].Path;
        var cards = places.Select(p => new PlaceCard(p, p.Path == root)).ToList();
        DevicePlaces.ItemsSource = cards;
        // On Home nothing is "open": a highlighted card would look like a setting.
        Places.ItemsSource = cards.Select(c => c with { Current = false }).ToList();
        Phone.ShowStores(cards);
    }

    async Task ConnectWireless()
    {
        search?.Cancel();
        var d = new ConnectDialog(this, settings.Network, address => { settings.Network.Remove(address); Store(); });
        if (d.ShowDialog() != true) return;
        settings.Network = Reconnect.Remember(settings.Network, d.Connected);
        Store();
        // A search already under way would not know which device to prefer.
        while (polling) await Task.Delay(50);
        await FindDevices(d.Serial ?? d.Connected);
    }
}
