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

/// <summary>One storage card in the sidebar.</summary>
record PlaceCard(Place Place, bool Current)
{
    // 224 x 84, with the corner of a memory card cut off, except on built-in storage.
    static readonly Geometry Plain = Geometry.Parse("M8,0.5 H216 A7.5,7.5 0 0 1 223.5,8 V76 A7.5,7.5 0 0 1 216,83.5 H8 A7.5,7.5 0 0 1 0.5,76 V8 A7.5,7.5 0 0 1 8,0.5 Z");
    static readonly Geometry Cut = Geometry.Parse("M8,0.5 H202 L223.5,22 V76 A7.5,7.5 0 0 1 216,83.5 H8 A7.5,7.5 0 0 1 0.5,76 V8 A7.5,7.5 0 0 1 8,0.5 Z");

    public Geometry Shape => Place.Kind == PlaceKind.SdCard ? Cut : Plain;
    public int[] Contacts => Place.Kind == PlaceKind.SdCard ? [1, 2, 3, 4, 5] : [];
    public bool Known => Place.Total > 0;
    public string Free => Known ? L.T("{0} free", Format.Size(Place.Free)) : L.T("Size unknown");
    public string Total => Known ? L.T("of {0}", Format.Size(Place.Total)) : "";
    public double Used => Known ? 1 - (double)Place.Free / Place.Total : 0;
    public bool Full => Used > 0.95;
    public string Short => Place.Kind == PlaceKind.Internal ? L.T("Internal") : Place.Name;
    public string Spoken => Current ? L.T("{0}, open now", Sizes) : Sizes;
    string Sizes => Known ? L.T("{0}, {1} free of {2}", Place.Name, Format.Size(Place.Free), Format.Size(Place.Total)) : Place.Name;
    /// <summary>With the path, which tells apart what a name cannot.</summary>
    public string Tip => Spoken + "\n" + Place.Path;
    public override string ToString() => Spoken;
}

record Step(int Number, string Text);

public partial class MainWindow : Window, INotifyPropertyChanged
{
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(2) }, watch = new() { Interval = TimeSpan.FromMilliseconds(500) }, forget = new() { Interval = TimeSpan.FromSeconds(8) };
    string news;
    readonly TransferQueue queue = new();
    readonly Settings settings = Remember ? Settings.Load(Settings.Default) : new();
    // The search for remembered devices under way, when the next may start, and until when to keep trying by itself.
    CancellationTokenSource search;
    DateTime searchFrom, lostUntil;

    // Demo runs must not overwrite the real settings.
    static bool Remember
    {
        get
        {
#if DEBUG
            if (Adb.Fake != null || UiTest.Running) return false;
#endif
            return true;
        }
    }
    Device device;
    List<Place> places = [];
    // The usual folders this device has.
    string[] common = [];
    // The PC's own folder buttons.
    List<(string Label, string Path)> pcFolders = [];
    bool busy, polling, updating, working, copying, pollFailed, copyFailed, closing, closed;
    CancellationTokenSource stop;
    Func<Task> noticeAction;
    // What a drag that started in the device pane carries.
    (IDeviceFiles From, string[] Paths) dragged;

    const string DeviceFiles = "quack-device-files";

    /// <summary>The adb serial of the device that is shown: null for one reached as "File transfer" only.</summary>
    string Serial => device is { Ready: true, Mtp: false } d ? d.Serial : null;
    /// <summary>The files of the device that is shown; null when there is none, or it shows none.</summary>
    IDeviceFiles Drive => device is not { Ready: true } d || locked ? null : d.Mtp ? new MtpFiles(d.Serial["mtp:".Length..]) : new AdbFiles(d.Serial);
    /// <summary>An MTP device that lists no storage.</summary>
    bool locked;
    /// <summary>A copy to an MTP device ended and its list was not read again yet.</summary>
    bool stale;
    /// <summary>The USB serial of each MTP device seen, to know one again that was plugged in elsewhere.</summary>
    readonly Dictionary<string, string> mtpSerials = [];
    CancellationToken Token => stop?.Token ?? default;

    bool FilesIdle() => Drive != null && !working && !closing;

    /// <summary>For the self-test: whether opening, going back and dragging work in both panes with this device.</summary>
    internal bool PanesWork(Device d)
    {
        device = d;
        var work = Pc.Idle() && Phone.Idle();
        device = null;
        return work;
    }

    public FilePane PcPane => Pc;
    public FilePane PhonePane => Phone;
    public ICommand CopyToDevice { get; }
    public ICommand CopyToPc { get; }
    public ICommand UploadFiles { get; }
    public ICommand UploadFolder { get; }
    public ICommand Download { get; }
    public ICommand NewFolder { get; }
    public ICommand Rename { get; }
    public ICommand Delete { get; }
    public ICommand Connect { get; }
    public ICommand Install { get; }
    public ICommand PcNewFolder { get; }
    public ICommand PcRename { get; }
    public ICommand PcDelete { get; }
    public ICommand ToggleThumbnails { get; }
    public bool ThumbnailsOn => settings.Thumbnails;
    public event PropertyChangedEventHandler PropertyChanged;
    // Every job that failed since the error bar was last cleared.
    readonly List<Plan> retry = [];
    // The work under way, which closing waits for.
    Task current = Task.CompletedTask;
    // Open the page again when the work under way is over: it could not load, or what it shows has changed.
    bool reopen;
    static string Wait => L.T("Something else is still running. Try again when it is done.");
    public ICommand PcSearch { get; }
    public ICommand PhoneSearch { get; }
    public ICommand PcSizes { get; }
    public ICommand PhoneSizes { get; }
    public ICommand PcPin { get; }
    public ICommand PhonePin { get; }
    public ICommand Screenshot { get; }
    public ICommand Record { get; }
    public ICommand ShowScreen { get; }
    public ICommand ChooseFiles { get; }
    public ICommand InstallApk { get; }
    public ICommand Camera { get; }
    public ICommand Disconnect { get; }
    public ICommand CopyDetails { get; }
    List<Fact> facts = [];
    // The recording under way: which device, its file there, and the task that fetches it.
    (string Serial, string Remote, Task Done) recording;
    bool stopSent;

    public MainWindow()
    {
        bool Idle() => Serial != null && !working && !closing;
        // Not on the list of drives: there is no folder there to put anything in or take anything from.
        bool InDevice() => FilesIdle() && Phone.Dir != Folders.Drives;
        // Files on the device do not change under a running copy.
        bool Still() => FilesIdle() && !queue.Busy;
        Command Do(Func<Task> run, Func<bool> can, Func<FilePane> pane) => new(() => Act(run, pane()), can);

        CopyToDevice = Do(() => Upload(Pc.ChosenPaths), () => InDevice() && Pc.Dir.Length > 0 && Pc.Files.SelectedItems.Count > 0, () => Pc);
        CopyToPc = Do(() => Transfer(Drive.Pull(), Phone.ChosenPaths, Pc.Dir), () => InDevice() && Pc.Dir.Length > 0 && Phone.Files.SelectedItems.Count > 0, () => Phone);
        // Their shortcuts work in the whole window, but only while the files are shown.
        UploadFiles = Do(PickFiles, () => InDevice() && Browser.IsVisible, () => Phone);
        UploadFolder = Do(PickFolder, InDevice, () => Phone);
        Download = Do(DownloadChosen, () => InDevice() && Browser.IsVisible && Phone.Files.SelectedItems.Count > 0, () => Phone);
        NewFolder = Do(MakeFolder, () => Still() && InDevice(), () => Phone);
        Rename = Do(RenameChosen, () => Still() && InDevice() && Phone.Files.SelectedItems.Count == 1, () => Phone);
        Delete = Do(DeleteChosen, () => Still() && InDevice() && Phone.Files.SelectedItems.Count > 0, () => Phone);
        Install = Do(() => InstallApks(Pc.ChosenPaths), () => Idle() && Pc.Dir.Length > 0 && Pc.Chosen is { Count: > 0 } c && c.All(x => !x.IsDir && Adb.IsApk(x.Name)), () => Pc);
        bool InFolder() => !working && !closing && !queue.Busy && Pc.Dir.Length > 0;
        PcNewFolder = Do(MakePcFolder, InFolder, () => Pc);
        PcRename = Do(RenamePc, () => InFolder() && Pc.Files.SelectedItems.Count == 1, () => Pc);
        PcDelete = Do(DeletePc, () => InFolder() && Pc.Files.SelectedItems.Count > 0, () => Pc);
        ToggleThumbnails = new Command(async () =>
        {
            settings.Thumbnails = !settings.Thumbnails;
            PropertyChanged?.Invoke(this, new(nameof(ThumbnailsOn)));
            foreach (var pane in new[] { Pc, Phone })
                if (pane.Dir.Length > 0 && (pane == Pc || Serial != null)) await Act(() => pane.Go(pane.Dir), pane);
        }, () => !busy && !working && !closing);
        PcSearch = Do(() => Search(Pc), () => !working && !closing && Pc.Dir.Length > 0, () => Pc);
        PhoneSearch = Do(() => Search(Phone), () => InDevice() && Serial != null, () => Phone);
        PcSizes = Do(() => AddUp(Pc), () => !working && !closing && Pc.Dir.Length > 0, () => Pc);
        PhoneSizes = Do(() => AddUp(Phone), () => InDevice() && Serial != null, () => Phone);
        PcPin = Do(() => Pin(new(Pc.Dir, false)), () => !closing && Pc.Dir.Length > 0, () => Pc);
        PhonePin = Do(() => Pin(new(Phone.Dir, true)), InDevice, () => Phone);
        Screenshot = Do(TakeScreenshot, Idle, () => Phone);
        // Stopping works during other work too.
        Record = new Command(() => recording.Remote != null ? StopClicked() : Act(StartRecording, Phone), () => recording.Remote != null ? !closing : Idle());
        ShowScreen = Do(OpenScreen, Idle, () => Phone);
        Connect = new Command(ConnectWireless, () => Adb.Exe != null && !working && !closing);
        ChooseFiles = Do(PickToSend, Idle, () => Phone);
        InstallApk = Do(PickApk, Idle, () => Phone);
        Camera = new Command(OpenCamera, Idle);
        Disconnect = Do(DisconnectDevice, () => Idle() && !queue.Busy && recording.Remote == null && device.Wireless, () => Phone);
        CopyDetails = Do(CopyFacts, () => Idle() && facts.Count > 0, () => Phone);

        InitializeComponent();
        Activated += (_, _) => ReconnectLost();
        ShowCaptureOptions();
        ShowUpdates();
        DataContext = this;
        // The buttons sit inside a pane but belong to the window.
        ((FrameworkElement)Pc.Tools).DataContext = ((FrameworkElement)Phone.Tools).DataContext = this;

        Pc.Heading("\uE7F4", L.T("This PC"), Environment.MachineName, false);
        Phone.Heading("\uE8EA", L.T("Android device"), "", true);
        Pc.Pins = b => ShowPins(b, Pc, false);
        Phone.Pins = b => ShowPins(b, Phone, true);
        Pc.Takeaway = path => Takeaway(Pc, false, path);
        Phone.Takeaway = path => Takeaway(Phone, true, path);
        Phone.PickStore = OpenStore;
        IEnumerable<(string, string)> Pinned(bool device) => settings.Favourites.Where(f => f.OnDevice == device).Select(f => (f.Name, f.Path));
        Pc.Shortcuts = () => BuiltIn(false).Where(x => !IsHidden(false, x.Path)).Select(x => (x.Label, x.Path)).Concat(Pinned(false));
        Phone.Shortcuts = () => BuiltIn(true).Where(x => !IsHidden(true, x.Path)).Concat(Pinned(true).Where(x => Folders.Present(x.Item2, places)));
        LogList.PcFolder = () => CaptureFolder;
        Optimizer.Serial = () => Serial;
        Optimizer.Idle = Idle;
        Optimizer.MayChange = NotWhileCopying;
        Optimizer.Run = work => Act(() => work(Token), Phone);
        Optimizer.Working = name => ShowWork(true, name);
        Optimizer.Step = (name, figures, part) => ShowWork(true, name, figures, part);
        AppList.Serial = () => Serial;
        AppList.Idle = Idle;
        AppList.Changed = () => reopen = true;
        AppList.PcFolder = () => CaptureFolder;
        AppList.Working = name => ShowWork(true, name);
        AppList.Step = (name, figures, part) => ShowWork(true, name, figures, part);
        AppList.Said = text => Status.Text = text;
        var downloading = new System.Diagnostics.Stopwatch();
        AppList.Downloaded = (name, done, size) =>
        {
            if (done == 0) downloading.Restart();
            ShowWork(true, name, size > 0 ? Moved(done, size, downloading.Elapsed) : Format.Size(done), size > 0 ? Math.Min(1, (double)done / size) : 0);
        };
        AppList.MayChange = NotWhileCopying;
        AppList.Run = work => Act(() => work(Token), Phone);
        AppList.InstallButton.Command = InstallApk;
        AppList.Mine = () => settings.MyApps;
        AppList.KeepMine = list => { settings.MyApps = list; Store(); };
        AppList.Install = (file, from) => InstallApks([file], from);
        AppList.Saved = async () => { if (Pc.Dir.Length > 0) await Pc.Go(Pc.Dir); };

        Pc.Idle = Phone.Idle = FilesIdle;
        Pc.Run = run => Act(run, Pc);
        // Off the window's thread: a sleeping disk or a lost network drive can take seconds.
        Pc.List = d =>
        {
            var window = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            return Opening(Task.Run(() =>
            {
                // A share with a password and no saved sign-in: Windows asks for it.
                if (LocalFiles.ShareRoot(d) is { } root && !Directory.Exists(d)) LocalFiles.Connect(root, window);
                return LocalFiles.List(d);
            }).WaitAsync(Token));
        };
        Pc.Clean = d => LocalFiles.Clean(d, Pc.Dir);
        Pc.ParentOf = LocalFiles.Parent;
        Pc.Join = Path.Combine;
        Pc.CrumbsOf = LocalFiles.Crumbs;
        Pc.EmptyHint = L.T("Drop files from the device here to copy them");
        Pc.Drag = items =>
        {
            if (Pc.Dir.Length > 0) DragDrop.DoDragDrop(Pc.Files, new DataObject(DataFormats.FileDrop, items.Select(x => Path.Combine(Pc.Dir, x.Name)).ToArray()), DragDropEffects.Copy);
        };
        Pc.Accepts = data => dragged.Paths != null && data.GetDataPresent(DeviceFiles) && FilesIdle() && !busy && Pc.Dir.Length > 0 ? L.T("Copy to {0}", LocalFiles.Crumbs(Pc.Dir)[^1].Label) : null;
        Pc.Take = _ =>
        {
            var (from, paths) = dragged;
            var to = Pc.Dir;
            return () => Transfer(from.Pull(), paths, to);
        };
        Pc.Picture = (x, path, ct) => settings.Thumbnails && Thumbnails.Supported(x.Name, x.Size, false) ? () => Thumbnails.Load(null, path, x, ct) : null;
        // Not while copying: previews would take bandwidth from the files being copied.
        Phone.Picture = (x, path, ct) => settings.Thumbnails && Serial is { } s && !queue.Busy && Thumbnails.Supported(x.Name, x.Size, true)
            ? () => queue.Busy ? Task.FromResult<ImageSource>(null) : Thumbnails.Load(s, path, x, ct) : null;
        Pc.Widths = settings.PcColumns;
        Phone.Widths = settings.DeviceColumns;
        Pc.Setup(L.T("Files on this PC"), Menu("PcMenu"), new(PcDelete, Key.Delete, ModifierKeys.None), new(PcRename, Key.F2, ModifierKeys.None),
            new(PcNewFolder, Key.N, ModifierKeys.Control | ModifierKeys.Shift));

        Phone.Run = run => Act(run, Phone);
        Phone.List = d => Drive is not { } drive ? throw new IOException(L.T("No device is connected.")) : d == Folders.Drives ? Task.FromResult(Folders.List(places)) : Opening(drive.List(d, Token));
        Phone.Clean = d => Folders.Clean(d, places);
        Phone.ParentOf = d => Folders.Parent(d, places);
        Phone.Describe = (dir, x) => Folders.Describe(dir, x, places);
        Phone.Join = (d, n) => Folders.Join(d, n, places);
        Phone.CrumbsOf = PhoneCrumbs;
        Phone.OpenFile = DownloadChosen;
        Phone.Refreshing = LoadPlaces;
        Phone.EmptyHint = L.T("Drop files here to copy them to the device");
        Phone.Drag = items =>
        {
            if (Phone.Dir == Folders.Drives) return;
            dragged = (Drive, [.. items.Select(x => Adb.Join(Phone.Dir, x.Name))]);
            try { DragDrop.DoDragDrop(Phone.Files, new DataObject(DeviceFiles, "files"), DragDropEffects.Copy); }
            finally { dragged = default; }
        };
        Phone.Accepts = data => data.GetDataPresent(DataFormats.FileDrop) && InDevice() && !busy ? L.T("Copy to {0}", PhoneCrumbs(Phone.Dir)[^1].Label) : null;
        Phone.Take = data => data.GetData(DataFormats.FileDrop) is string[] files ? () => Upload(files) : null;
        Phone.Setup(L.T("Files on the device"), Menu("PhoneMenu"), new(Delete, Key.Delete, ModifierKeys.None), new(Rename, Key.F2, ModifierKeys.None),
            new(NewFolder, Key.N, ModifierKeys.Control | ModifierKeys.Shift));

        // Nobody sees a minimized window; devices catch up within two seconds of coming back, storages within six.
        poll.Tick += async (_, _) => { if (busy || closing) { await LetGoOfPhonesThatLeft(); return; } if (WindowState == WindowState.Minimized) return; await FindDevices(); if (DateTime.Now < lostUntil) ReconnectLost(); };
        forget.Tick += (_, _) => { forget.Stop(); if (Status.Text == news) Status.Text = ""; };
        watch.Tick += async (_, _) => { ShowCopy(); await ShowFinished(); };
        PlaceWindow();
        ShowRail();
        ShowSettings();
        Nav(settings.Page).IsChecked = true;
        // Read once, and off the window's thread: a folder redirected to a lost network drive can take a minute.
        Loaded += async (_, _) =>
        {
            pcFolders = await Task.Run(() => LocalFiles.Common().ToList());
            Pc.ShowShortcuts();
        };
        Loaded += async (_, _) =>
        {
            watch.Start();
            await Guard(async () =>
            {
                // The folder of last time may be gone, or on a network drive that takes a minute to say so.
                if (settings.PcFolder is { } last)
                    try
                    {
                        await Task.Run(() => LocalFiles.List(LocalFiles.Clean(last, ""))).WaitAsync(TimeSpan.FromSeconds(3));
                        await Pc.Go(last, remember: false);
                        return;
                    }
                    catch (Exception) { }
                await Pc.Go(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), remember: false);
            });
            await Start();
        };
        Closing += (_, e) =>
        {
            if (closed || !working && !queue.Busy && recording.Remote == null)
            {
                stop?.Cancel();
                Pc.StopPictures();
                Phone.StopPictures();
                // An answer from adb still on its way must not start the log again.
                closing = true;
                Keep();
                return;
            }
            e.Cancel = true;
            // Asked after this event: a window cannot close itself from inside it.
            if (!closing) Dispatcher.InvokeAsync(StopAndClose);
        };
        Closed += (_, _) => LogList.Stop();
    }

    List<(string Label, string Path)> PhoneCrumbs(string dir) => Folders.Crumbs(dir, places, device?.Model ?? L.T("Android device"));

    void PlaceWindow()
    {
        // A small or strongly scaled screen has less room than the design asks for; the window must still fit on it.
        var room = SystemParameters.WorkArea;
        (MinWidth, MinHeight) = (Math.Min(MinWidth, room.Width), Math.Min(MinHeight, room.Height));
        (Width, Height) = (Math.Min(Width, room.Width), Math.Min(Height, room.Height));
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (settings.Fits(screens, MinWidth, MinHeight))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top, Width, Height) = (settings.Left, settings.Top, settings.Width, settings.Height);
        }
        if (settings.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>At once, not only when the window closes: a crash must not cost a choice.</summary>
    void Store() { if (Remember) settings.Save(Settings.Default); }

    void Keep()
    {
        // The self-test closes a window it never showed.
        if (!Remember || !IsLoaded) return;
        var r = RestoreBounds;
        if (!r.IsEmpty) (settings.Left, settings.Top, settings.Width, settings.Height) = (r.Left, r.Top, r.Width, r.Height);
        settings.Maximized = WindowState == WindowState.Maximized;
        // A pane that has not opened anything yet must not replace the folder of last time.
        if (Pc.Files.ItemsSource != null) settings.PcFolder = Pc.Dir;
        if (Serial != null && Phone.Files.ItemsSource != null) settings.DeviceFolder = Phone.Dir;
        settings.Save(Settings.Default);
    }

    // ---- Search, sizes, favourites ----

    async Task Search(FilePane pane)
    {
        var (serial, dir, phone) = (Serial, pane.Dir, pane == Phone);
        var window = new SearchWindow(this, pane.CrumbsOf(dir)[^1].Label, (text, ct) => phone
            ? Extras.SearchDevice(serial, dir, text, ct)
            : Task.Run(() => Extras.SearchPc(dir, text, ct), ct));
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

    // ---- Pages ----

    RadioButton Nav(string page) => page switch
    {
        "Files" => NavFiles, "Logs" => NavLogs, "Apps" => NavApps, "Optimize" => NavOptimize, "Screen" => NavScreen, "Device" => NavDevice, "Settings" => NavSettings, _ => NavHome,
    };

    async void NavChecked(object sender, RoutedEventArgs e)
    {
        // The name, "NavFiles" and so on: the label is translated.
        settings.Page = ((RadioButton)sender).Name[3..];
        ShowPage();
        await OpenPage();
    }

    void StripClicked(object sender, MouseButtonEventArgs e) => NavFiles.IsChecked = true;

    /// <summary>Settings are always there; every other page needs a device and shows what to do without one.</summary>
    void ShowPage()
    {
        var page = Nav(settings.Page);
        var ready = Serial != null;
        var files = Drive != null && page == NavFiles;
        static Visibility If(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = If(page == NavSettings);
        Notice.Visibility = If(!ready && !files && page != NavSettings);
        Browser.Visibility = If(files);
        AppList.Visibility = If(ready && page == NavApps);
        Optimizer.Visibility = If(ready && page == NavOptimize);
        ScreenPage.Visibility = If(ready && page == NavScreen);
        LogList.Visibility = If(ready && page == NavLogs);
        // The log is read only while it is looked at.
        if (ready && page == NavLogs) LogList.Start(Serial);
        else LogList.Stop();
        DevicePage.Visibility = If(ready && page == NavDevice);
        HomePage.Visibility = If(ready && page == NavHome);
        ShowTitle();
    }

    /// <summary>The folder while the files are shown, otherwise the page.</summary>
    void ShowTitle()
    {
        var page = Nav(settings.Page);
        Title = (Serial == null && !(Drive != null && page == NavFiles) && page != NavSettings ? "" : (page == NavFiles ? PhoneCrumbs(Phone.Dir)[^1].Label : page.Content) + " - ") + "QuackDroid";
    }

    async Task OpenPage()
    {
        var page = Nav(settings.Page);
        if (page == NavSettings) SettingsFolder.Text = await Task.Run(() => ShotFolder);
        if (page == NavApps) AppList.ShowMine();
        if (Serial is not { } serial) return;
        if (page == NavApps)
        {
            if (busy) reopen = true;
            else await Guard(() => AppList.Load(serial, Token));
        }
        else if (page == NavOptimize)
        {
            if (busy) reopen = true;
            else await Guard(() => Optimizer.Load(serial, Token));
        }
        else if (page == NavScreen) ShowScreenPage();
        else if (page == NavHome)
            try
            {
                var lines = (await Extras.DeviceInfo(serial, default)).Split('\n');
                if (serial != Serial) return;
                HomeFacts.Text = string.Join("  ·  ", lines.Skip(1).Take(2).Append(new Device(serial, "device", "").Link));
            }
            catch (Exception ex) when (ex is IOException or Win32Exception) { }
        else if (page == NavDevice)
            try
            {
                var (found, level, about) = Extras.Details(await Adb.Quick(serial, Extras.DetailsCommand, default));
                if (serial != Serial) return;
                Facts.ItemsSource = facts = [new(L.T("Connection"), new Device(serial, "device", "").Link), .. found];
                BatteryCard.Visibility = level == null ? Visibility.Collapsed : Visibility.Visible;
                (BatteryLevel.Text, BatteryBar.Value, BatteryAbout.Text) = ($"{level}%", level ?? 0, about);
                CommandManager.InvalidateRequerySuggested();
            }
            catch (Exception ex) when (ex is IOException or Win32Exception) { }
    }

    void ShowRail()
    {
        var small = settings.RailCollapsed;
        // Wider than usual when a translated label needs it.
        (Rail.MinWidth, Rail.Width) = small ? (44, 44) : (84, double.NaN);
        Resources["NavLabels"] = small ? Visibility.Collapsed : Visibility.Visible;
        var label = small ? L.T("Expand the menu") : L.T("Collapse the menu");
        // Points the way the menu will move.
        RailButton.Tag = small ? "\uE76C" : "\uE76B";
        RailButton.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(RailButton, label);
    }

    void RailClicked(object sender, RoutedEventArgs e)
    {
        settings.RailCollapsed = !settings.RailCollapsed;
        ShowRail();
    }

    // ---- Settings ----

    void ShowSettings()
    {
        void Changed()
        {
            ((App)Application.Current).ApplyTheme(settings.Theme, settings.Accent);
            Store();
        }
        RadioButton Add(Panel list, string group, string label, bool on, Action pick, string style)
        {
            var choice = new RadioButton { GroupName = group, Content = label, IsChecked = on, Style = (Style)FindResource(style) };
            // With its heading: "System default" alone does not say of what.
            System.Windows.Automation.AutomationProperties.SetName(choice, $"{group}, {label}");
            choice.Checked += (_, _) => { pick(); Changed(); };
            list.Children.Add(choice);
            return choice;
        }
        foreach (var (t, label) in new[] { ("System", L.T("System default")), ("Light", L.T("Light")), ("Dark", L.T("Dark")) })
            Add(Themes, L.T("Theme"), label, settings.Theme == t, () => settings.Theme = t, "Segment");
        foreach (var (name, basis) in Accents.All)
        {
            var choice = Add(AccentList, L.T("Accent colour"), AccentLabel(name), settings.Accent == name, () => settings.Accent = name, basis == null ? "Segment" : "Dot");
            choice.ToolTip = AccentLabel(name);
            // "Windows" says what its colour is better than a dot would.
            if (basis == null) (choice.Content, choice.VerticalAlignment) = ("Windows", VerticalAlignment.Center);
            else choice.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(basis));
        }
        var languages = L.All(L.Folder);
        var picked = settings.Language == "en" || languages.ContainsKey(settings.Language ?? "") ? settings.Language : "System";
        foreach (var (tag, label) in languages.Select(x => (x.Key, x.Value.GetValueOrDefault(L.NameKey) is { Length: > 0 } n ? n : x.Key))
            .OrderBy(x => x.Item2).Prepend(("en", "English")).Prepend(("System", L.T("System default"))))
        {
            var item = new ComboBoxItem { Content = label, Tag = tag };
            LanguageList.Items.Add(item);
            if (tag.Equals(picked, StringComparison.OrdinalIgnoreCase)) LanguageList.SelectedItem = item;
        }
        LanguageList.SelectionChanged += (_, _) => { settings.Language = (string)((ComboBoxItem)LanguageList.SelectedItem).Tag; Changed(); };
    }

    static string AccentLabel(string name) => name switch
    {
        "Green" => L.T("Green"),
        "Blue" => L.T("Blue"),
        "Purple" => L.T("Purple"),
        "Pink" => L.T("Pink"),
        "Orange" => L.T("Orange"),
        "Grey" => L.T("Grey"),
        Accents.Windows => L.T("Windows accent colour"),
        _ => name,
    };

    ContextMenu Menu(string key)
    {
        var menu = (ContextMenu)FindResource(key);
        menu.DataContext = this;
        return menu;
    }

    /// <summary>Closes once the running copy has stopped and its unfinished file is gone.</summary>
    async Task StopAndClose()
    {
        if (closing) return;
        if (DialogOpen || !Dialog.Confirm(this, L.T("Stop and close?"), queue.Busy ? L.T("Files are still being copied. The unfinished one is removed; those already copied stay.")
            : recording.Remote != null ? L.T("The screen is being recorded. The recording is saved first.") : L.T("Something is still running."), L.T("Stop and close")))
        {
            restartToUpdate = false;
            return;
        }
        closing = true;
        stop?.Cancel();
        queue.Cancel();
        ShowStrip(L.T("Stopping"));
        // A cancelled copy ends at once. One still there is stuck in a phone that stopped answering.
        if (await Task.WhenAny(queue.Idle, Task.Delay(15000)) != queue.Idle) MtpSide.LeaveAllBut([]);
        await queue.Idle;
        // An item being deleted or uninstalled is finished, not cut off halfway, and unfinished files are removed.
        // WhenAny: its failure is shown elsewhere.
        await Task.WhenAny(current);
        if (recording.Remote != null)
        {
            var (_, remote, done) = recording;
            try
            {
                try { await StopRecorder(); }
                catch (Exception ex) { throw new IOException(Extras.StillThere(ex.Message, remote)); }
                await done;
            }
            // Whatever it is: the window must still close, and the user was told the recording would be saved.
            catch (Exception ex) { Dialog.Tell(this, L.T("The recording was not saved"), ex.Message); }
        }
        while (queue.Finished.TryDequeue(out var r))
            if (r.Problem) Dialog.Tell(this, L.T("A copy did not finish"), r.Message);
        closed = true;
        Close();
    }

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
            ShowNotice(L.T("This needs USB debugging"), L.T("Turn on USB debugging in Developer options."), [], null, null);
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
        Places.ItemsSource = DevicePlaces.ItemsSource = cards;
        Phone.ShowStores(cards);
    }

    async Task ConnectWireless()
    {
        search?.Cancel();
        var d = new ConnectDialog(this, settings.Network);
        if (d.ShowDialog() != true) return;
        settings.Network = Reconnect.Remember(settings.Network, d.Connected);
        Store();
        // A search already under way would not know which device to prefer.
        while (polling) await Task.Delay(50);
        await FindDevices(d.Serial ?? d.Connected);
    }

    // ---- Running things ----

    /// <summary>Something the user asked for in a pane: old messages go, and the list gets the keyboard back.</summary>
    async Task Act(Func<Task> run, FilePane pane)
    {
        if (closing) return;
        if (busy) { Status.Text = Wait; return; }
        Status.Text = "";
        if (!copyFailed) ErrorBar.Visibility = Visibility.Collapsed;
        await Guard(run, pane);
    }

    /// <summary>One operation at a time, copies aside; every failure ends up on the error bar.</summary>
    async Task Guard(Func<Task> run, FilePane focus = null)
    {
        if (busy || closing) return;
        busy = true;
        using var cts = stop = new CancellationTokenSource();
        // A list that reloads on its own only takes the keyboard back if it had it.
        focus ??= new[] { Pc, Phone }.FirstOrDefault(p => p.ListFocused);
        var had = Keyboard.FocusedElement;
        try { await (current = run()); }
        catch (OperationCanceledException) { Status.Text = L.T("Cancelled"); }
        catch (Exception ex) { ShowError(ex.Message); }
        finally
        {
            busy = false;
            stop = null;
            if (Status.Text == Wait) Status.Text = "";
            ShowWork(false);
            ShowPlaces();
            ShowTitle();
            // A device can appear while the Wi-Fi dialog is open; the dialog keeps the focus.
            if (!DialogOpen)
                if (focus is { IsVisible: true }) focus.FocusList();
                // The button that started it was disabled meanwhile, which takes the keyboard away. Later: it is not enabled again yet.
                else _ = Dispatcher.InvokeAsync(() =>
                {
                    if (Keyboard.FocusedElement is null or Window && had is not (null or Window) && !had.Focus())
                    {
                        if (Optimizer.IsVisible) Optimizer.FocusFirst();
                        else AppList.FocusList();
                    }
                }, DispatcherPriority.ContextIdle);
        }
        if (!reopen) return;
        reopen = false;
        await OpenPage();
    }

    void ShowError(string message)
    {
        // The news that a copy failed stays until it is dismissed.
        ErrorText.Text = copyFailed ? ErrorText.Text + "\n\n" + message : message;
        ErrorBar.Visibility = Visibility.Visible;
    }

    void DismissError(object sender, RoutedEventArgs e)
    {
        copyFailed = false;
        retry.Clear();
        RetryButton.Visibility = Visibility.Collapsed;
        ErrorBar.Visibility = Visibility.Collapsed;
    }

    void CancelClicked(object sender, RoutedEventArgs e)
    {
        if (working) stop?.Cancel();
        else queue.Cancel();
    }

    record Job(Plan Plan, bool Now, string Name, string Detail, string Path, string Remove, bool Can);

    // What the list shows, and whether it is open. Only the user opens it: by itself it would cover the next Copy button.
    List<(Plan, bool)> listed = [];
    bool queueOpen;
    // The running job the user removed: it stays listed until it has cleaned up, and a second click must not reach the next one.
    Plan stopping;

    void ShowQueue()
    {
        var jobs = queue.Busy && !closing ? queue.Jobs : [];
        if (jobs.Count == 0) queueOpen = false;
        var waiting = jobs.Count(j => !j.Now);
        QueueButton.Content = waiting > 0 ? L.T("Queue ({0})", waiting) : L.T("Queue");
        QueueButton.Visibility = jobs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Green while something waits or the list is open: that is what draws the eye to it.
        QueueButton.Style = (Style)FindResource(waiting > 0 || queueOpen ? "Primary" : "Outlined");
        QueuePanel.Visibility = queueOpen ? Visibility.Visible : Visibility.Collapsed;
        // Rebuilt only on a change: this runs twice a second and would take the keyboard's place away.
        if (jobs.SequenceEqual(listed)) return;
        listed = jobs;
        var at = QueueList.IsKeyboardFocusWithin ? Enumerable.Range(0, QueueList.Items.Count).FirstOrDefault(i => Row(i)?.IsKeyboardFocusWithin == true) : -1;
        QueueList.ItemsSource = jobs.Select(j => Describe(j.Plan, j.Now)).ToList();
        if (at < 0 || jobs.Count == 0) return;
        // Back to the same place for the keyboard; past a row that is cancelling, or up to Close when there is no other.
        QueueList.UpdateLayout();
        at = Math.Min(at, jobs.Count - 1);
        if (!((Job)QueueList.Items[at]).Can) at++;
        if (at < jobs.Count) Row(at)?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        else QueueHide.Focus();
    }

    FrameworkElement Row(int i) => (FrameworkElement)QueueList.ItemContainerGenerator.ContainerFromIndex(i);

    Job Describe(Plan plan, bool now)
    {
        // By the job's own route: it may be for another device than the one selected now.
        var windows = plan.Route.ToWindows;
        var place = windows ? L.T("This PC") : Devices.Items.Cast<Device>().FirstOrDefault(d => IsTarget(plan, d))?.Model;
        var folder = plan.Target.TrimEnd('/', '\\').Split('/', '\\')[^1];
        var to = place == null ? plan.Target : folder.Length == 0 ? place : place + ", " + folder;
        var going = now && plan == stopping;
        var what = going ? L.T("Cancelling") : now ? L.T("Copying now") : L.N(plan.Files.Count, "1 file", "{0} files");
        return new(plan, now, plan.Label, what + " → " + to, plan.Target,
            now ? L.T("Cancel this one") : L.N(plan.Files.Count, "Remove “{1}” (1 file)", "Remove “{1}” ({0} files)", plan.Label), !going);
    }

    void QueueClicked(object sender, RoutedEventArgs e)
    {
        queueOpen = !queueOpen;
        ShowQueue();
    }

    void QueueHideClicked(object sender, RoutedEventArgs e)
    {
        QueueClicked(sender, e);
        QueueButton.Focus();
    }

    void QueueKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        QueueHideClicked(sender, e);
        e.Handled = true;
    }

    // The rows move up under the pointer, and focus moves to the next one: a double click or a held key must not take that too.
    void QueueClickAgain(object sender, MouseButtonEventArgs e) => e.Handled = e.ClickCount > 1;

    void QueueKeyHeld(object sender, KeyEventArgs e) => e.Handled = e.IsRepeat && e.Key is Key.Enter or Key.Space;

    void QueueRemoveClicked(object sender, RoutedEventArgs e)
    {
        var job = (Job)((FrameworkElement)sender).DataContext;
        queue.Remove(job.Plan);
        if (job.Now) (stopping, listed) = (job.Plan, []);
        ShowCopy();
    }

    void RetryClicked(object sender, RoutedEventArgs e)
    {
        // Not while something is being deleted, renamed or installed.
        if (closing) return;
        if (busy) { Status.Text = Wait; return; }
        var plans = retry.ToList();
        DismissError(sender, e);
        foreach (var plan in plans)
        {
            // Wireless debugging picks another port each time it starts, and the job still holds the old one.
            if (plan.Route.Serial is { } was && Serial is { } now && was != now && Reconnect.SamePlace(was, now))
                plan.Route = plan.Route.ToWindows ? AdbSide.PullRoute(now) : AdbSide.PushRoute(now);
            // The same phone in another USB port has another id.
            // Its own id being back is enough; a phone without a serial number has nothing else.
            var there = plan.Route.Device is not { } id ? null
                : Devices.Items.Cast<Device>().Any(d => d.Serial == "mtp:" + id && d.Ready) ? id
                : device is { Mtp: true, Ready: true, UsbSerial: { } number } shown && mtpSerials.GetValueOrDefault(id) == number ? shown.Serial["mtp:".Length..]
                : null;
            if (there != null)
            {
                // Not Drive: the phone may be locked right now, and the job must not be lost.
                var files = new MtpFiles(there);
                plan.Route = plan.Route.ToWindows ? files.Pull() : files.Push();
            }
            queue.Add(plan);
        }
        ShowCopy();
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

    // ---- Copying ----

    internal static string Names(IReadOnlyCollection<string> n) => string.Join("\n", n.Take(8)) + (n.Count > 8 ? "\n" + L.N(n.Count - 8, "and 1 more", "and {0} more") : "");

    // By the jobs there are now: the last progress report can be behind, and Cancel drops them all.
    string CancelAll() => queue.Jobs.Count > 1 ? L.T("Cancel all") : null;

    /// <summary>Progress of the copy queue, unless the strip is needed for something else.</summary>
    void ShowCopy()
    {
        ShowQueue();
        if (working || closing) return;
        var on = queue.Busy;
        if (on != copying) CommandManager.InvalidateRequerySuggested();
        copying = on;
        if (!on) ShowStrip(null);
        else if (queue.Current is not { } p) ShowStrip(L.T("Preparing to copy"), cancel: CancelAll());
        else
        {
            var figures = L.T("{0} of {1}", Format.Size(p.Done), Format.Size(p.Total));
            if (p.Speed >= 1) figures += $", {Format.Size((long)p.Speed)}/s";
            if (p.Eta is { } eta) figures += ", " + L.T("{0} left", Format.Time(eta));
            var name = p.Count > 1 ? L.T("Copying ({1} of {2}) {0}", p.File, p.Index, p.Count) : L.T("Copying {0}", p.File);
            ShowStrip(name, figures, p.Total > 0 ? Math.Clamp((double)p.Done / p.Total, 0, 1) : 0, CancelAll());
        }
    }

    async Task ShowFinished()
    {
        if (busy || closing || !queue.Finished.TryDequeue(out var r)) return;
        var plan = r.Plan;
        // Reported whatever happens to the refresh: the device may be gone.
        if (r.Problem) { ShowError(r.Message); copyFailed = true; }
        else
        {
            var done = Status.Text = r.Message.Replace("\n", ". ");
            // Old news after a while, counted from the latest copy. A note of skipped files stays.
            forget.Stop();
            news = done;
            if (!r.Keep) forget.Start();
        }
        if (r.Retry != null) retry.Add(r.Retry);
        RetryButton.Visibility = retry.Count > 0 && copyFailed ? Visibility.Visible : Visibility.Collapsed;
        if (plan.Route.ToWindows)
        {
            if (plan.Target == Pc.Dir) await Guard(() => Pc.Go(Pc.Dir));
        }
        // Over MTP the list waits for the file being sent, so it is read again when the queue is done.
        else if (IsTarget(plan, device) && device.Mtp && queue.Busy) stale = true;
        else if (IsTarget(plan, device))
            await Guard(async () =>
            {
                await LoadPlaces();
                if (plan.Target == Phone.Dir) await Phone.Go(Phone.Dir);
            });
        if (stale && !queue.Busy && device is { Mtp: true })
        {
            stale = false;
            await Guard(async () =>
            {
                await LoadPlaces();
                if (Drive != null) await Phone.Go(Phone.Dir);
            });
        }
    }

    static bool IsTarget(Plan plan, Device d) =>
        d != null && (plan.Route.Device is { } id ? d.Serial == "mtp:" + id : d.Serial == (plan.Route.To as AdbSide)?.Serial);

    /// <summary>Scans, asks about anything that would be left out or replaced, then queues the copy.</summary>
    async Task Transfer(Route route, IReadOnlyList<string> sources, string to)
    {
        if (sources.Count == 0) return;
        var ct = Token;
        ShowWork(true, L.T("Checking files"));
        // Reading a PC folder can block, and cancelling must not wait for it.
        var plan = await Task.Run(() => Plan.Prepare(route, sources, to, ct)).WaitAsync(ct);
        ShowWork(false);
        if (plan.Skipped.Count > 0 && !Dialog.Confirm(this, L.N(plan.Skipped.Count, "1 item cannot be copied", "{0} items cannot be copied"), Names(plan.Skipped), L.T("Copy the rest"), loses: false)) return;
        if (plan.Conflicts.Count > 0)
        {
            if (Dialog.AskReplace(this, plan.Conflicts.Count == 1 ? L.T("This file already exists") : L.T("{0} files already exist", plan.Conflicts.Count),
                Names([.. plan.Conflicts.Keys.Select(route.To.NameOf)]) + "\n\n" + L.T("Changed (a newer date, or another size with the same date): {0} of {1}.", plan.Changed.Count, plan.Conflicts.Count)
                + (plan.Newer > 0 ? "\n" + L.T("Newer at the destination: {0}. “Only changed” keeps those, “Replace all” does not.", plan.Newer) : "") + "\n" + L.T("Each file is only replaced once its new copy is complete.")) is not { } replace) return;
            plan.Overwrite = replace != Replace.None;
            plan.ChangedOnly = replace == Replace.Changed;
        }
        if (plan.Files.Count + plan.Dirs.Count == 0) { Status.Text = L.T("Nothing to copy"); return; }
        if (closing) return;
        queue.Add(plan);
        ShowCopy();
    }

    // The list of drives is no folder; the buttons are off there, and this holds for anything that slips past them.
    Task Upload(string[] files) => Phone.Dir == Folders.Drives ? Task.CompletedTask : Transfer(Drive.Push(), files, Phone.Dir);

    async Task PickFiles()
    {
        var d = new OpenFileDialog { Multiselect = true, Title = L.T("Upload to {0}", Phone.Dir) };
        if (d.ShowDialog(this) == true) await Upload(d.FileNames);
    }

    async Task PickFolder()
    {
        var d = new OpenFolderDialog { Title = L.T("Upload to {0}", Phone.Dir) };
        if (d.ShowDialog(this) == true) await Upload([d.FolderName]);
    }

    async Task DownloadChosen()
    {
        var chosen = Phone.ChosenPaths;
        var d = new OpenFolderDialog { Title = L.T("Download to") };
        if (d.ShowDialog(this) == true) await Transfer(Drive.Pull(), chosen, d.FolderName);
    }

    // ---- From Home ----

    async Task PickToSend()
    {
        var d = new OpenFileDialog { Multiselect = true, Title = L.T("Choose files") };
        if (d.ShowDialog(this) == true) await Send(d.FileNames);
    }

    async Task PickApk()
    {
        var d = new OpenFileDialog { Multiselect = true, Title = L.T("Install an app"), Filter = "APK|*.apk" };
        if (d.ShowDialog(this) == true) await InstallApks(d.FileNames);
    }

    /// <summary>APK files are installed, everything else is copied to the device's Download folder.</summary>
    async Task Send(string[] files)
    {
        if (Serial == null) return;
        var apks = files.Where(f => Adb.IsApk(f) && File.Exists(f)).ToArray();
        // The copy first: it only joins the queue, and an install that fails must not lose it.
        await Transfer(AdbSide.PushRoute(Serial), [.. files.Except(apks)], "/sdcard/Download");
        await InstallApks(apks);
    }

    void DragSend(object sender, DragEventArgs e)
    {
        var ok = Serial != null && !busy && !working && !closing && e.Data.GetDataPresent(DataFormats.FileDrop) && !e.Data.GetDataPresent(DeviceFiles);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (ok) Status.Text = L.T("Release to send to the device");
    }

    async void DropSend(object sender, DragEventArgs e)
    {
        DragSend(sender, e);
        DragApkLeft(sender, e);
        if (e.Effects != DragDropEffects.Copy || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        // Lets the program the files came from go before any question is asked.
        await Dispatcher.Yield(DispatcherPriority.Background);
        await Act(() => Send(files), Phone);
    }

    async Task OpenCamera()
    {
        NavFiles.IsChecked = true;
        await Act(async () =>
        {
            // Not every device keeps its photos in a Camera folder.
            try { await Phone.Go("/sdcard/DCIM/Camera"); }
            catch (IOException) { await Phone.Go("/sdcard/DCIM"); }
        }, Phone);
    }

    Task CopyFacts()
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, facts.Select(f => $"{f.Label}: {f.Value}")));
            Status.Text = L.T("Copied");
        }
        // Another program is using the clipboard.
        catch (System.Runtime.InteropServices.ExternalException ex) { Status.Text = ex.Message; }
        return Task.CompletedTask;
    }

    /// <summary>Forgets the device too, or the app would bring it straight back.</summary>
    async Task DisconnectDevice()
    {
        NotWhileCopying();
        var serial = Serial;
        search?.Cancel();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(15000);
        // Before disconnecting: it is how adb's name for the device leads to its saved address.
        var services = (await Adb.Run(limit.Token, "mdns", "services")).Out;
        // One phone can be connected twice, by address and by name, and only one of them is shown.
        var entries = Reconnect.Entries(serial, [.. (await Adb.Devices()).Select(d => d.Serial)], services);
        // The device's own word for its address counts only when adb knows just a name.
        var ip = entries.Any(s => s.Contains(':')) ? null : facts.Find(f => f.Label == L.T("IP address"))?.Value;
        var (code, o, err) = await Adb.Run(limit.Token, "disconnect", serial);
        if (code != 0) throw new IOException((err + o).Trim());
        settings.Network = [.. Reconnect.Missing(settings.Network, entries, services).Where(a => ip == null || !a.StartsWith(ip + ":", StringComparison.Ordinal))];
        Store();
        foreach (var other in entries.Skip(1)) await Adb.Run(limit.Token, "disconnect", other);
    }

    // ---- Installing ----

    static string[] Apks(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] f && f.All(Adb.IsApk) ? f : null;

    void DragApk(object sender, DragEventArgs e)
    {
        var ok = Serial != null && !busy && !working && !closing && Apks(e) != null;
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (ok) Status.Text = L.T("Release to install");
    }

    // Files over a text box: the box would refuse them before the page is asked. Text still goes to the box.
    void DragApkFirst(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) DragApk(sender, e);
    }

    void DropApkFirst(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) DropApk(sender, e);
    }

    void DragApkLeft(object sender, DragEventArgs e) => Status.Text = "";

    async void DropApk(object sender, DragEventArgs e)
    {
        DragApkLeft(sender, e);
        e.Handled = true;
        // Never left at its default, which includes Move: Explorer could then delete the dropped files.
        e.Effects = DragDropEffects.None;
        if (Serial == null || Apks(e) is not { } files) return;
        e.Effects = DragDropEffects.Copy;
        // Lets the program the files came from go before any question is asked.
        await Dispatcher.Yield(DispatcherPriority.Background);
        await Act(() => InstallApks(files), Phone);
    }

    /// <summary>"12 MB of 57 MB, 8 MB/s, 6 s left"</summary>
    static string Moved(long done, long size, TimeSpan took)
    {
        var text = L.T("{0} of {1}", Format.Size(done), Format.Size(size));
        var speed = took.TotalSeconds >= 1 ? done / took.TotalSeconds : 0;
        if (speed < 1) return text;
        text += $", {Format.Size((long)speed)}/s";
        return size > done ? text + ", " + L.T("{0} left", Format.Time(TimeSpan.FromSeconds((size - done) / speed))) : text;
    }

    /// <param name="from">Where a file was downloaded from; null for the user's own.</param>
    async Task InstallApks(string[] files, string from = null)
    {
        var serial = Serial;
        if (serial == null || files.Length == 0) return;
        // A folder can be called x.apk too: copied over, it would stay on the device.
        if (await Task.Run(() => files.FirstOrDefault(f => !File.Exists(f))) is { } missing) throw new IOException(L.T("{0} (not found)", Path.GetFileName(missing)));
        var names = Names([.. files.Select(Path.GetFileName)]);
        if (!Dialog.Confirm(this, L.T("Install on {0}?", device.Model), names + (from == null ? "" : "\n" + from) + "\n\n" + L.T("An app already installed is updated and keeps its data. Only install apps you trust."), L.T("Install"), loses: false)) return;
        reopen = true;
        var model = device.Model;
        for (var i = 0; i < files.Length; i++)
        {
            var (file, name) = (files[i], Path.GetFileName(files[i]));
            var which = files.Length > 1 ? L.T("{0} of {1}", i + 1, files.Length) + " \u00B7 " : "";
            var size = await Task.Run(() => new FileInfo(file) is { Exists: true } f ? f.Length : 0);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var copying = L.T("Copying {0} to {1}", name, model);
            ShowWork(true, copying, which + Format.Size(size));
            await Adb.Install(serial, file, Token, copied =>
            {
                if (copied is { } done) ShowWork(true, copying, which + Moved(done, size, clock.Elapsed), size > 0 ? Math.Min(1, (double)done / size) : 0);
                else ShowWork(true, L.T("Installing {0} on {1}", name, model), which + L.T("The device is installing it. This can take a minute."), 1);
            });
        }
        Status.Text = files.Length == 1 ? L.T("Installed {0}", Path.GetFileName(files[0])) : L.T("Installed {0} apps", files.Length);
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
        try
        {
            for (int i = 0; i < chosen.Count; i++)
            {
                ShowWork(true, L.T("Deleting {0}", chosen[i].Name), L.T("{0} of {1}", i + 1, chosen.Count), (double)i / chosen.Count);
                await Drive.Delete(Adb.Join(dir, chosen[i].Name), Token);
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
