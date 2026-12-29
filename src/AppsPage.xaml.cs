using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace QuackDroid;

public partial class AppsPage : UserControl
{
    List<AndroidApp> apps = [];
    /// <summary>The device the list belongs to; null when there is no list.</summary>
    string listed;

    /// <summary>The window runs the work: one operation at a time, with progress, Cancel and errors.</summary>
    internal Func<Func<CancellationToken, Task>, Task> Run;
    internal Func<string> Serial, PcFolder;
    internal Func<bool> Idle;
    internal Action<string> Working;
    /// <summary>Throws when apps must not be changed right now.</summary>
    internal Action MayChange;
    /// <summary>The list has to be read again once the work is over.</summary>
    internal Action Changed;
    /// <summary>Something was written to the PC.</summary>
    internal Func<Task> Saved;

    /// <summary>The repositories under My apps, and how to keep a change to them.</summary>
    internal Func<List<string>> Mine;
    /// <summary>Shows how far a download is: its title, the bytes so far and in all (0 when not known).</summary>
    internal Action<string, long, long> Downloaded;
    /// <summary>Shows what is being done, with more about it and how much of it is done (0 to 1).</summary>
    internal Action<string, string, double> Step;
    /// <summary>Says in the footer what was done.</summary>
    internal Action<string> Said;
    internal Action<List<string>> KeepMine;
    /// <summary>Asks, saying where the file is from, then installs.</summary>
    internal Func<string, string, Task> Install;

    record Own(string Repo, string Under, bool Found)
    {
        public string Title => Repo[(Repo.IndexOf('/') + 1)..];
        public string Line => Repo + "  \u00B7  " + Under;
        public string InstallName => L.T("Install") + " " + Title;
        public string RemoveName => L.T("Remove from this list") + " " + Title;
    }

    // GitHub allows few questions an hour: an answer is kept for a few minutes.
    readonly Dictionary<string, (DateTime At, Own Row)> asked = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>GitHub did not answer, so nothing says that the repository is public: its name is not shown.</summary>
    static readonly Own Unknown = new("", "", false);
    int mineAsked;

    async Task<Own> Ask(string repo)
    {
        if (asked.TryGetValue(repo, out var was) && DateTime.Now - was.At < TimeSpan.FromMinutes(5)) return was.Row;
        Own row;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var release = await MyApps.Latest(repo, cts.Token);
            // No row for what is not public.
            row = release != null ? new(repo, release.Tag, true) : await MyApps.Public(repo, cts.Token) ? new(repo, L.T("No release with an APK yet"), false) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return Unknown;
        }
        asked[repo] = (DateTime.Now, row);
        return row;
    }

    internal async void ShowMine()
    {
        // GitHub is asked only while the list is looked at.
        if (Mine == null || GetTab.IsChecked != true) return;
        var (now, repos) = (++mineAsked, Mine().ToList());
        NoMine.Visibility = repos.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        var rows = (await Task.WhenAll(repos.Select(Ask))).Where(r => r != null).ToList();
        // A newer list was asked for meanwhile.
        if (now != mineAsked) return;
        var unreached = rows.RemoveAll(r => r == Unknown) > 0;
        if (unreached) MineStatus.Text = L.T("Could not reach GitHub.");
        else if (MineStatus.Text == L.T("Could not reach GitHub.")) MineStatus.Text = "";
        NoMine.Visibility = rows.Count > 0 || unreached ? Visibility.Collapsed : Visibility.Visible;
        if (!rows.SequenceEqual(MyList.Items.Cast<Own>())) MyList.ItemsSource = rows;
    }

    void RepoKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AddClicked(sender, e);
    }

    async void AddClicked(object sender, RoutedEventArgs e)
    {
        // Enter in the box comes here too, also while the last one is still being checked.
        if (!AddButton.IsEnabled) return;
        if (MyApps.Repo(RepoBox.Text) is not { } repo)
        {
            MineStatus.Text = L.T("Not a GitHub repository: {0}", RepoBox.Text.Trim());
            return;
        }
        // A disabled button would lose the keyboard.
        RepoBox.Focus();
        AddButton.IsEnabled = false;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (!await MyApps.Public(repo, cts.Token))
            {
                MineStatus.Text = L.T("Not a public repository: {0}", repo);
                return;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            MineStatus.Text = L.T("Could not reach GitHub.");
            return;
        }
        finally { AddButton.IsEnabled = true; }
        MineStatus.Text = "";
        // Not what was typed meanwhile.
        if (MyApps.Repo(RepoBox.Text) == repo) RepoBox.Text = "";
        // It may have been private a moment ago.
        asked.Remove(repo);
        KeepMine([.. Mine().Union([repo], StringComparer.OrdinalIgnoreCase)]);
        ShowMine();
    }

    void RemoveClicked(object sender, RoutedEventArgs e)
    {
        var own = (Own)((Button)sender).DataContext;
        KeepMine([.. Mine().Where(a => a != own.Repo)]);
        RepoBox.Focus();
        ShowMine();
    }

    // In the window's queue like all other work: the device stays the same, and Cancel and closing stop the download.
    async void InstallMineClicked(object sender, RoutedEventArgs e)
    {
        var own = (Own)((Button)sender).DataContext;
        if (Serial() is { } serial) await Run(ct => InstallMine(serial, own, ct));
    }

    async Task InstallMine(string serial, Own own, CancellationToken ct)
    {
        Working(L.T("Downloading {0}…", own.Title));
        var folder = Path.Combine(Path.GetTempPath(), "quackdroid-apk-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Asked again: a newer one may be out since the list was shown.
            var release = await MyApps.Latest(own.Repo, ct) ?? throw new IOException(L.T("No release with an APK yet"));
            var abis = (await Adb.Quick(serial, "getprop ro.product.cpu.abilist", ct)).Trim().Split(',');
            var apk = MyApps.Pick(release.Apks, abis) ?? throw new IOException(L.T("Nothing in this release fits this device."));
            Directory.CreateDirectory(folder);
            var title = L.T("Downloading {0}…", own.Title);
            Downloaded(title, 0, 0);
            await MyApps.Download(apk, folder, ct, (done, size) => Downloaded(title, done, size));
            await Install(Path.Combine(folder, apk.Name), $"github.com/{release.Repo} {release.Tag}" + (apk.Digest == null ? "\n" + L.T("GitHub gave no checksum for this file.") : ""));
        }
        // A time limit also ends as "cancelled", which only the user can do.
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested) { throw new IOException(L.T("Could not reach GitHub.")); }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public ICommand Refresh { get; }
    public ICommand Save { get; }
    public ICommand Uninstall { get; }
    public ICommand Open { get; }

    List<AndroidApp> Chosen => [.. List.SelectedItems.Cast<AndroidApp>()];

    public AppsPage()
    {
        Command Do(Func<CancellationToken, Task> work, Func<bool> can) => new(() => Run(work), () => Idle?.Invoke() == true && can());
        Refresh = Do(ct => Load(Serial(), ct), () => true);
        Save = Do(SaveChosen, () => List.SelectedItems.Count > 0);
        Uninstall = Do(UninstallChosen, () => List.SelectedItems.Count > 0);
        Open = Do(OpenChosen, () => List.SelectedItems.Count == 1);
        InitializeComponent();
        // Set here: both views exist by now.
        InstalledTab.IsChecked = true;
        DataContext = this;
    }

    /// <summary>The device went away or changed.</summary>
    internal void Forget()
    {
        if (listed != Serial()) Show([], null, "");
    }

    internal async Task Load(string serial, CancellationToken ct)
    {
        Working(L.T("Reading the app list"));
        try
        {
            var found = await Apps.List(serial, ct).WaitAsync(ct);
            Show(found, serial, "");
        }
        // Said here, not on the error bar: that may still tell why the work before this failed.
        catch (IOException ex) { Show([], null, L.T("The app list could not be read.") + " " + ex.Message); }
    }

    void Show(List<AndroidApp> found, string serial, string status)
    {
        (apps, listed, Status.Text) = (found, serial, status);
        // Said in words: a number alone tells a screen reader nothing.
        System.Windows.Automation.AutomationProperties.SetName(Count, L.N(found.Count, "1 app", "{0} apps"));
        Count.Text = serial == null ? "" : found.Count.ToString();
        FilterChanged(null, null);
    }

    void FilterChanged(object sender, TextChangedEventArgs e)
    {
        var text = Filter.Text.Trim();
        FilterHint.Visibility = Filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        List.ItemsSource = apps.Where(a => a.Package.Contains(text, StringComparison.OrdinalIgnoreCase) || a.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        // Nothing before the list is read, or when it could not be: the line below says so.
        EmptyText.Text = listed == null || List.Items.Count > 0 ? "" : apps.Count > 0 ? L.T("No name here contains “{0}”", text) : L.T("No installed apps on this device yet");
    }

    internal void FocusList()
    {
        if (GetTab.IsChecked == true) GetTab.Focus();
        else List.Focus();
    }

    CancellationTokenSource reading;

    /// <summary>Read when one app is picked. Beside the other work, not in its queue: it only looks.</summary>
    async void ShowDetails(string serial, AndroidApp app)
    {
        reading?.Cancel();
        SideFacts.ItemsSource = null;
        if (app == null || serial == null) return;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        reading = cts;
        try
        {
            // Arrowing down the list must not ask about every app passed.
            await Task.Delay(200, cts.Token);
            var text = await Apps.DetailsText(serial, app.Package, cts.Token);
            if (!cts.IsCancellationRequested) SideFacts.ItemsSource = Apps.Details(text);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or System.ComponentModel.Win32Exception) { }
        finally { if (reading == cts) reading = null; }
    }

    void ShowChosen(object sender, SelectionChangedEventArgs e)
    {
        var chosen = Chosen;
        ShowDetails(listed, chosen is [var only] ? only : null);
        Side.Visibility = chosen.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoneText.Visibility = chosen.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (chosen.Count == 0) return;
        SideIcons.ItemsSource = chosen.Where(a => a.Icon != null).Take(4).Select(a => a.Icon).ToList();
        if (chosen is [var one])
        {
            SideTitle.Text = one.Title;
            SideText.Text = one.Package + (one.Version.Length > 0 ? "\n" + L.T("Version {0}", one.Version) : "");
        }
        else
        {
            SideTitle.Text = L.T("{0} apps selected", chosen.Count);
            // Uninstalling asks again, with every name.
            SideText.Text = MainWindow.Names([.. chosen.Select(a => a.Title)]);
        }
        OpenButton.Visibility = chosen.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ViewChosen(object sender, RoutedEventArgs e)
    {
        var get = GetTab.IsChecked == true;
        InstalledView.Visibility = Count.Visibility = RefreshButton.Visibility = get ? Visibility.Collapsed : Visibility.Visible;
        GetView.Visibility = get ? Visibility.Visible : Visibility.Collapsed;
        if (get) ShowMine();
    }

    void RepoChanged(object sender, TextChangedEventArgs e) =>
        RepoHint.Visibility = RepoBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void ListKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || List.SelectedItems.Count == 0) return;
        List.UnselectAll();
        e.Handled = true;
    }

    async Task OpenChosen(CancellationToken ct)
    {
        if (Chosen is [var app]) await Apps.Open(listed, app.Package, ct);
    }

    async Task UninstallChosen(CancellationToken ct)
    {
        MayChange();
        var (serial, chosen) = (listed, Chosen);
        // With the package: any app can call itself anything.
        var names = MainWindow.Names([.. chosen.Select(a => a.ToString())]);
        if (!Dialog.Confirm(Window.GetWindow(this), chosen.Count == 1 ? L.T("Uninstall this app?") : L.T("Uninstall {0} apps?", chosen.Count),
            names + "\n\n" + L.T("The app’s data, including saves and settings, is deleted with it."), L.T("Uninstall"))) return;
        Changed();
        List<string> failed = [];
        for (var i = 0; i < chosen.Count; i++)
        {
            // Between apps only: one removal cannot be taken back halfway.
            ct.ThrowIfCancellationRequested();
            var which = chosen.Count > 1 ? L.T("{0} of {1}", i + 1, chosen.Count) + " \u00B7 " : "";
            Step(L.T("Uninstalling {0}", chosen[i].Title), which + L.T("The device is removing it."), (double)i / chosen.Count);
            try { await Apps.Uninstall(serial, chosen[i].Package, default); }
            catch (IOException ex) { failed.Add(ex.Message); }
        }
        if (failed.Count > 0) throw new IOException(string.Join("\n", failed));
        Said(chosen.Count == 1 ? L.T("Uninstalled {0}", chosen[0].Title) : L.T("Uninstalled {0} apps", chosen.Count));
    }

    async Task SaveChosen(CancellationToken ct)
    {
        MayChange();
        var (serial, chosen, owner) = (listed, Chosen, Window.GetWindow(this));
        var d = new OpenFolderDialog { Title = L.T("Save APK to"), InitialDirectory = PcFolder() };
        if (d.ShowDialog(owner) != true) return;
        var count = 0;
        foreach (var a in chosen)
        {
            Working(L.T("Saving {0}", a.Title));
            if (await Apps.Save(serial, a.Package, d.FolderName, t => Dialog.Confirm(owner, L.T("Replace what is there?"), t, L.T("Replace")), ct) != null) count++;
        }
        Status.Text = L.N(count, "1 app saved", "{0} apps saved");
        await Saved();
    }
}
