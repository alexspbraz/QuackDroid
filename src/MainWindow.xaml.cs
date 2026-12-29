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
    public ICommand PcCopy { get; }
    public ICommand PcPaste { get; }
    public ICommand PhoneCopy { get; }
    public ICommand PhoneCut { get; }
    public ICommand PhonePaste { get; }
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
        Install = Do(() => InstallApks(Pc.ChosenPaths), () => Idle() && Pc.Dir.Length > 0 && Pc.Chosen is { Count: > 0 } c
            && (c.All(x => !x.IsDir && Adb.IsApk(x.Name)) || c is [{ IsDir: true } app] && File.Exists(Path.Combine(Pc.Dir, app.Name, "base.apk"))), () => Pc);
        bool InFolder() => !working && !closing && !queue.Busy && Pc.Dir.Length > 0;
        PcNewFolder = Do(MakePcFolder, InFolder, () => Pc);
        PcRename = Do(RenamePc, () => InFolder() && Pc.Files.SelectedItems.Count == 1, () => Pc);
        PcDelete = Do(DeletePc, () => InFolder() && Pc.Files.SelectedItems.Count > 0, () => Pc);
        PcCopy = Do(() => Hold(Pc, false), () => Pc.Dir.Length > 0 && Pc.Files.SelectedItems.Count > 0, () => Pc);
        PhoneCopy = Do(() => Hold(Phone, false), () => InDevice() && Phone.Files.SelectedItems.Count > 0, () => Phone);
        PhoneCut = Do(() => Hold(Phone, true), () => Still() && InDevice() && Phone.Files.SelectedItems.Count > 0, () => Phone);
        PcPaste = Do(() => Paste(Pc), () => !clip.Phone || clip.Serial == null ? false : InDevice() && Pc.Dir.Length > 0, () => Pc);
        PhonePaste = Do(() => Paste(Phone), () => clip.Paths != null && InDevice(), () => Phone);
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

        Pc.Heading("\uE7F4", L.T("This PC"), "", false);
        Phone.Heading("\uE8EA", L.T("Android device"), "", true);
        Pc.Pins = b => ShowPins(b, Pc, false);
        Phone.Pins = b => ShowPins(b, Phone, true);
        Pc.Takeaway = path => Takeaway(Pc, false, path);
        Phone.Takeaway = path => Takeaway(Phone, true, path);
        Phone.PickStore = OpenStore;
        Pc.SearchFor = async text => await Act(() => Search(Pc, text), Pc);
        Phone.SearchFor = async text => { if (InDevice() && Serial != null) await Act(() => Search(Phone, text), Phone); };
        PreviewKeyDown += SwitchKeys;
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
        AppList.InstallButton.Command = AppList.InstallTop.Command = InstallApk;
        AppList.Mine = () => settings.MyApps;
        AppList.KeepMine = list => { settings.MyApps = list; Store(); };
        AppList.Install = (file, from) => InstallApks([file], from);
        AppList.Saved = async () => { if (Pc.Dir.Length > 0) await Pc.Go(Pc.Dir); };

        Pc.Idle = Phone.Idle = FilesIdle;
        Pc.Run = run => Act(run, Pc);
        Pc.OpenFile = OpenOnPc;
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
            new(PcNewFolder, Key.N, ModifierKeys.Control | ModifierKeys.Shift),
            new(PcCopy, Key.C, ModifierKeys.Control), new(PcPaste, Key.V, ModifierKeys.Control));

        Phone.Run = run => Act(run, Phone);
        Phone.List = d => Drive is not { } drive ? throw new IOException(L.T("No device is connected.")) : d == Folders.Drives ? Task.FromResult(Folders.List(places)) : Opening(drive.List(d, Token));
        Phone.Clean = d => Folders.Clean(d, places);
        Phone.ParentOf = d => Folders.Parent(d, places);
        Phone.Describe = (dir, x) => Folders.Describe(dir, x, places);
        Phone.Join = (d, n) => Folders.Join(d, n, places);
        Phone.CrumbsOf = PhoneCrumbs;
        Phone.OpenFile = OpenFromDevice;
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
            new(NewFolder, Key.N, ModifierKeys.Control | ModifierKeys.Shift),
            new(PhoneCopy, Key.C, ModifierKeys.Control), new(PhoneCut, Key.X, ModifierKeys.Control), new(PhonePaste, Key.V, ModifierKeys.Control));

        // Nobody sees a minimized window; devices catch up within two seconds of coming back, storages within six.
        poll.Tick += async (_, _) => { if (busy || closing) { await LetGoOfPhonesThatLeft(); return; } if (WindowState == WindowState.Minimized) { if (queue.Busy) await LetGoOfPhonesThatLeft(); return; } await FindDevices(); if (DateTime.Now < lostUntil) ReconnectLost(); };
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

    void LogsClicked(object sender, RoutedEventArgs e) => NavLogs.IsChecked = true;

    /// <summary>Ctrl+1 to Ctrl+7 open the pages; F6 goes to the other file list.</summary>
    void SwitchKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F6 && Browser.IsVisible)
        {
            (Pc.ListFocused ? Phone : Pc).FocusList();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control || e.Key - Key.D1 is not (>= 0 and < 7 and var i)) return;
        new[] { NavHome, NavFiles, NavApps, NavOptimize, NavScreen, NavDevice, NavSettings }[i].IsChecked = true;
        e.Handled = true;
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
        if (await Task.WhenAny(current, Task.Delay(15000)) != current) MtpSide.LeaveAllBut([]);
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

    // ---- From Home ----

    async Task PickToSend()
    {
        var d = new OpenFileDialog { Multiselect = true, Title = L.T("Choose files") };
        if (d.ShowDialog(this) == true) await Send(d.FileNames);
    }

    async Task PickApk()
    {
        var d = new OpenFileDialog { Multiselect = true, Title = L.T("Install an app"), Filter = "APK|*.apk;*.apks;*.apkm" };
        if (d.ShowDialog(this) == true) await InstallApks(d.FileNames);
    }

    /// <summary>APK files are installed, everything else is copied to the device's Download folder.</summary>
    async Task Send(string[] files)
    {
        if (Serial == null) return;
        var apks = files.Where(Adb.Installable).ToArray();
        // The copy first: it only joins the queue, and an install that fails must not lose it.
        await Transfer(AdbSide.PushRoute(Serial), [.. files.Except(apks)], "/sdcard/Download");
        await InstallApks(apks);
    }

    void DragSend(object sender, DragEventArgs e)
    {
        var ok = Serial != null && !busy && !working && !closing && e.Data.GetDataPresent(DataFormats.FileDrop) && !e.Data.GetDataPresent(DeviceFiles);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (!ok) return;
        Status.Text = L.T("Release to copy to the device");
        DropZone.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Selected");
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
            Clipboard.SetText(string.Join(Environment.NewLine, facts
                // These details get pasted into forums and bug reports.
                .Where(f => f.Label != L.T("Serial number") && f.Label != L.T("IP address")).Select(f => $"{f.Label}: {f.Value}")));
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

    void DragApkLeft(object sender, DragEventArgs e)
    {
        Status.Text = "";
        DropZone.Fill = null;
    }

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
        if (await Task.Run(() => files.FirstOrDefault(f => !Adb.Installable(f))) is { } missing) throw new IOException(L.T("{0} (not found)", Path.GetFileName(missing)));
        var names = Names([.. files.Select(Path.GetFileName)]);
        if (!Dialog.Confirm(this, L.T("Install on {0}?", device.Model), names + (from == null ? "" : "\n" + from) + "\n\n" + L.T("An app already installed is updated and keeps its data. Only install apps you trust."), L.T("Install"), loses: false)) return;
        reopen = true;
        var model = device.Model;
        List<string> failed = [];
        for (var i = 0; i < files.Length; i++)
        {
            var (file, name) = (files[i], Path.GetFileName(files[i]));
            var which = files.Length > 1 ? L.T("{0} of {1}", i + 1, files.Length) + " \u00B7 " : "";
            var size = await Task.Run(() => new FileInfo(file) is { Exists: true } f ? f.Length : 0);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var copying = L.T("Copying {0} to {1}", name, model);
            ShowWork(true, copying, which + Format.Size(size));
            try
            {
                await Adb.Install(serial, file, Token, copied =>
                {
                    if (copied is { } done) ShowWork(true, copying, which + Moved(done, size, clock.Elapsed), size > 0 ? Math.Min(1, (double)done / size) : 0);
                    else ShowWork(true, L.T("Installing {0} on {1}", name, model), which + L.T("The device is installing it. This can take a minute."), 1);
                });
            }
            // The others are still tried.
            catch (IOException ex) { failed.Add(ex.Message); }
        }
        if (failed.Count > 0) throw new IOException(string.Join("\n", failed));
        Status.Text = files.Length == 1 ? L.T("Installed {0}", Path.GetFileName(files[0])) : L.T("Installed {0} apps", files.Length);
    }

}
