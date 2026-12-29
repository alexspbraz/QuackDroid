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
    // ---- Search, sizes, favourites ----

    async Task Search(FilePane pane, string typed = null)
    {
        var (serial, dir, phone) = (Serial, pane.Dir, pane == Phone);
        var window = new SearchWindow(this, pane.CrumbsOf(dir)[^1].Label, (text, ct) => phone
            ? Extras.SearchDevice(serial, dir, text, ct)
            : Task.Run(() => Extras.SearchPc(dir, text, ct), ct), typed);
        if (window.ShowDialog() != true) return;
        // Not ParentOf: that stops at the top of a storage, which can itself be what was found.
        await pane.Go(phone ? Adb.Parent(window.Picked) : LocalFiles.Parent(window.Picked));
        pane.Select(phone ? window.Picked[(window.Picked.LastIndexOf('/') + 1)..] : Path.GetFileName(window.Picked));
    }

    async Task AddUp(FilePane pane)
    {
        var (serial, dir, ct) = (Serial, pane.Dir, Token);
        var names = pane.Files.Items.Cast<Row>().Where(x => x.Entry.IsDir).Select(x => x.Name).ToList();
        Dictionary<string, long> sizes = [];
        try
        {
            for (var i = 0; i < names.Count; i++)
            {
                ShowWork(true, L.T("Adding up {0}", names[i]), L.T("{0} of {1}", i + 1, names.Count), (double)i / names.Count);
                var path = pane.Join(dir, names[i]);
                long? size = null;
                if (pane == Phone) size = await Extras.DeviceSize(serial, path, ct);
                else
                    try { size = await Task.Run(() => Extras.PcSize(path, ct), ct).WaitAsync(ct); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                if (size != null) sizes[names[i]] = size.Value;
            }
        }
        // Cancelled: what was added up so far is still worth showing.
        finally { if (pane.Dir == dir) pane.ShowSizes(sizes); }
    }

    Task Pin(Favourite f)
    {
        if (!settings.Favourites.Contains(f)) settings.Favourites.Add(f);
        Store();
        Status.Text = L.T("Pinned {0}", f.Name);
        (f.OnDevice ? Phone : Pc).ShowShortcuts();
        return Task.CompletedTask;
    }

    /// <summary>A share that has no drive letter: the list of drives cannot show it, so it is pinned once opened.</summary>
    async Task OpenShare()
    {
        if (Dialog.AskName(this, L.T("Network folder, like \\\\server\\share"), "", L.T("Open")) is not { } typed) return;
        typed = typed.Trim(' ', '"').TrimEnd('\\');
        if (LocalFiles.ShareRoot(typed) == null) throw new IOException(L.T("Type the server and the shared folder, like \\\\server\\share."));
        await Pc.Go(typed);
        await Pin(new(Pc.Dir, false));
    }

    // The device's common folders repeat on each storage: hidden once, hidden on all.
    static Favourite HiddenAs(bool onDevice, string path) => new(onDevice ? path[(path.LastIndexOf('/') + 1)..] : path, onDevice);

    bool IsHidden(bool onDevice, string path) => settings.Hidden.Contains(HiddenAs(onDevice, path));

    IEnumerable<(string Label, string Path)> BuiltIn(bool onDevice) => onDevice ? Folders.Shortcuts(Phone.Dir, places, common) : pcFolders;

    (string, Action) Takeaway(FilePane pane, bool onDevice, string path)
    {
        void Done() { Store(); pane.ShowShortcuts(); }
        var cases = onDevice ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var pin = settings.Favourites.FirstOrDefault(f => f.OnDevice == onDevice && f.Path.Equals(path, cases));
        // A pinned built-in folder has one button for both, so one step has to take it away.
        var builtIn = BuiltIn(onDevice).Any(x => x.Path.Equals(path, cases));
        return (builtIn ? L.T("Hide") : L.T("Unpin"), () =>
        {
            settings.Favourites.Remove(pin);
            if (builtIn) settings.Hidden.Add(HiddenAs(onDevice, path));
            Done();
        });
    }

    void ShowPins(UIElement button, FilePane pane, bool onDevice)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        // A TextBlock header: an underscore in a folder name is not a shortcut key.
        MenuItem Item(ItemsControl into, string text, Action click)
        {
            var item = new MenuItem { Header = new TextBlock { Text = text } };
            if (click != null) item.Click += (_, _) => click();
            into.Items.Add(item);
            return item;
        }
        foreach (var x in pane.Overflow) Item(menu, x.Label, async () => await Act(() => pane.Go(x.Path), pane));
        if (!onDevice) Item(menu, L.T("Open network folder…"), async () => await Act(OpenShare, pane));
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var here = new Favourite(pane.Dir, onDevice);
        var pins = settings.Favourites.Where(f => f.OnDevice == onDevice).ToList();
        if (pane.Dir.Length > 0 && !pins.Contains(here)) Item(menu, L.T("Pin this folder"), () => Pin(here));
        if (pins.Count > 0 && menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
        foreach (var f in pins)
            Item(menu, f.Path, async () => await Act(() => pane.Go(f.Path), pane));
        if (pins.Count > 0)
        {
            menu.Items.Add(new Separator());
            var unpin = Item(menu, L.T("Unpin"), null);
            foreach (var f in pins) Item(unpin, f.Path, () => { settings.Favourites.Remove(f); Store(); pane.ShowShortcuts(); });
        }
        // A built-in button there is no room for cannot be right-clicked.
        var builtIns = BuiltIn(onDevice).Select(x => x.Path).ToHashSet();
        var cramped = pane.Overflow.Where(x => builtIns.Contains(x.Path)).ToList();
        if (cramped.Count > 0)
        {
            if (menu.Items.Count > 0 && menu.Items[^1] is not Separator) menu.Items.Add(new Separator());
            var hide = Item(menu, L.T("Hide"), null);
            foreach (var x in cramped) Item(hide, x.Label, Takeaway(pane, onDevice, x.Path).Item2);
        }
        if (settings.Hidden.Any(f => f.OnDevice == onDevice))
            Item(menu, L.T("Show hidden folders"), () => { settings.Hidden.RemoveAll(f => f.OnDevice == onDevice); Store(); pane.ShowShortcuts(); });
        // On the list of drives there is nothing to pin: a button that does nothing looks broken.
        if (menu.Items.Count > 0 && menu.Items[^1] is Separator) menu.Items.RemoveAt(menu.Items.Count - 1);
        if (menu.Items.Count == 0) Item(menu, L.T("No pinned folders yet"), null).IsEnabled = false;
        menu.IsOpen = true;
    }

    // ---- Changing things on this PC ----

    async Task MakePcFolder()
    {
        var dir = Pc.Dir;
        if (Dialog.AskName(this, L.T("New folder on this PC"), "", L.T("Create")) is not { } n) return;
        await Task.Run(() => LocalFiles.MakeFolder(dir, n));
        await Pc.Go(dir, select: n);
    }

    async Task RenamePc()
    {
        var dir = Pc.Dir;
        if (Pc.Chosen is not [var x] || Dialog.AskName(this, L.T("Rename"), x.Name, L.T("Rename")) is not { } n || n == x.Name) return;
        NotWhileCopying();
        await Task.Run(() => LocalFiles.Rename(dir, x.Name, n));
        await Pc.Go(dir, select: n);
    }

    async Task DeletePc()
    {
        var dir = Pc.Dir;
        var chosen = Pc.Chosen;
        if (chosen.Count == 0 || dir.Length == 0) return;
        var bin = LocalFiles.HasRecycleBin(dir);
        if (!Dialog.Confirm(this, bin ? L.N(chosen.Count, "Move 1 item to the Recycle Bin?", "Move {0} items to the Recycle Bin?") : L.N(chosen.Count, "Delete 1 item permanently?", "Delete {0} items permanently?"),
            (bin ? "" : L.T("This drive has no Recycle Bin.") + "\n\n") + Names([.. chosen.Select(x => x.Name)]), bin ? L.T("Move to Recycle Bin") : L.T("Delete"))) return;
        NotWhileCopying();
        var ct = Token;
        var window = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        try
        {
            ShowWork(true, L.T("Deleting"));
            await Task.Run(() =>
            {
                foreach (var x in chosen)
                {
                    ct.ThrowIfCancellationRequested();
                    LocalFiles.Delete(Path.Combine(dir, x.Name), bin, window);
                }
            });
        }
        catch
        {
            // As on the device: a new limit, and a failed refresh must not hide what went wrong.
            stop = new(15000);
            try { await Pc.Go(dir); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { }
            throw;
        }
        await Pc.Go(dir);
        Status.Text = bin ? L.N(chosen.Count, "1 item moved to the Recycle Bin", "{0} items moved to the Recycle Bin") : L.N(chosen.Count, "1 item deleted", "{0} items deleted");
    }

    /// <summary>The strip with progress and Cancel, for anything longer than opening a folder.</summary>
    void ShowWork(bool on, string name = "", string figures = "", double part = 0)
    {
        working = on;
        Devices.IsEnabled = !on;
        if (on) ShowStrip(name, figures, part);
        else ShowCopy();
        CommandManager.InvalidateRequerySuggested();
    }

    // The figures get the room they need and the name what is left, so that the time left is not cut off a small window.
    void FitStrip(object sender, SizeChangedEventArgs e)
    {
        var room = StripColumn.ActualWidth - 24 - 80;
        TransferFigures.MaxWidth = Math.Max(0, room - 120);
        TransferName.MaxWidth = Math.Clamp(room - TransferFigures.ActualWidth, 120, 300);
    }

    void ShowStrip(string name, string figures = "", double part = 0, string cancel = null)
    {
        TransferStrip.Visibility = name == null ? Visibility.Collapsed : Visibility.Visible;
        TransferName.Text = name;
        TransferFigures.Text = figures;
        Progress.Value = part;
        CancelButton.Content = cancel ?? L.T("Cancel");
        ShowQueue();
        CancelButton.IsEnabled = !closing;
        Taskbar.ProgressState = name == null ? TaskbarItemProgressState.None : part > 0 ? TaskbarItemProgressState.Normal : TaskbarItemProgressState.Indeterminate;
        Taskbar.ProgressValue = part;
        ShowFooter();
    }

    // A copy stays visible, and can be cancelled, when its device goes away.
    void ShowFooter() => Footer.Visibility = Drive != null || queue.Busy || closing || working && adbInstallTried && Adb.Exe == null ? Visibility.Visible : Visibility.Collapsed;

    // ---- Browsing ----

    /// <summary>Offers Cancel when a folder takes long to open.</summary>
    async Task<List<Entry>> Opening(Task<List<Entry>> list)
    {
        if (await Task.WhenAny(list, Task.Delay(1500)) != list && !working) ShowWork(true, queue.Busy && device is { Mtp: true } ? L.T("Waiting for the copy") : L.T("Opening the folder"));
        return await list;
    }

    void PlaceClicked(object sender, RoutedEventArgs e) => OpenStore(((PlaceCard)((Button)sender).DataContext).Place.Path);

    async void OpenStore(string path)
    {
        NavFiles.IsChecked = true;
        await Act(() => Phone.Go(path), Phone);
    }

    // ---- Changing things on the device ----

    // Asked again right before the change: the buttons may not know yet.
    void NotWhileCopying()
    {
        if (queue.Busy) throw new IOException(L.T("Wait for the copy to finish, or cancel it first."));
    }

    async Task MakeFolder()
    {
        var dir = Phone.Dir;
        var n = Dialog.AskName(this, L.T("New folder"), "", L.T("Create"));
        if (n == null) return;
        NotWhileCopying();
        if (!Adb.ValidName(n)) throw new IOException(L.T("That name is not allowed."));
        await Drive.MakeFolder(dir, n, Token);
        await Phone.Go(dir, select: n);
    }

    async Task RenameChosen()
    {
        if (Drive == null || Phone.Chosen is not [var x]) return;
        var dir = Phone.Dir;
        if (Adb.Protected(dir)) throw new IOException(L.T("Items in this folder cannot be renamed here."));
        var n = Dialog.AskName(this, L.T("Rename"), x.Name, L.T("Rename"));
        if (n == null || n == x.Name) return;
        NotWhileCopying();
        if (!Adb.ValidName(n)) throw new IOException(L.T("That name is not allowed."));
        await Drive.Rename(dir, x.Name, n, Token);
        await Phone.Go(dir, select: n);
    }

    async Task DeleteChosen()
    {
        var chosen = Phone.Chosen;
        var dir = Phone.Dir;
        if (Drive == null || chosen.Count == 0) return;
        if (Adb.Protected(dir)) throw new IOException(L.T("Items in this folder cannot be deleted here."));
        if (!Dialog.Confirm(this, L.N(chosen.Count, "Delete 1 item from the device?", "Delete {0} items from the device?"), L.T("This can’t be undone.") + "\n\n" + Names([.. chosen.Select(x => x.Name)]), L.T("Delete"))) return;
        NotWhileCopying();
        var (drive, ct) = (Drive, Token);
        // Cancel stops between items: a folder half deleted is worse than one more deleted. A device that stopped answering gets 15 s.
        using var hung = new CancellationTokenSource();
        using var onCancel = ct.Register(() => hung.CancelAfter(15000));
        try
        {
            for (int i = 0; i < chosen.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                ShowWork(true, L.T("Deleting {0}", chosen[i].Name), L.T("{0} of {1}", i + 1, chosen.Count), (double)i / chosen.Count);
                await drive.Delete(Adb.Join(dir, chosen[i].Name), hung.Token);
            }
        }
        catch
        {
            // A new limit: the old one may be cancelled, and a device that is gone must not hang the refresh.
            stop = new(15000);
            try { await Phone.Go(dir); } catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
            throw;
        }
        await LoadPlaces();
        await Phone.Go(dir);
        Status.Text = L.N(chosen.Count, "1 item deleted", "{0} items deleted");
    }
}
