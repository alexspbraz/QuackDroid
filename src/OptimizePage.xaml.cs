using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuackDroid;

public partial class OptimizePage : UserControl
{
    class Pick(Bloat app) : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        bool chosen;
        public Bloat App => app;
        public bool Chosen { get => chosen; set { chosen = value; PropertyChanged?.Invoke(this, new(nameof(Chosen))); } }
        public string Package => app.Package;
        public string Name => app.Name;
        public string Under => app.Loses ?? app.Why ?? app.Package;
        public string Spoken => Under.Length > 0 ? Name + ", " + Under : Name;
        public string RestoreName => L.T("Restore") + " " + Name;
    }

    Phone phone;
    /// <summary>The device the page shows; null when it shows none.</summary>
    string listed;
    List<Pick> picks = [];

    /// <summary>The window runs the work: one operation at a time, with Cancel and errors.</summary>
    internal Func<Func<CancellationToken, Task>, Task> Run;
    internal Func<string> Serial;
    internal Func<bool> Idle;
    /// <summary>Throws when the device must not be changed right now.</summary>
    internal Action MayChange;
    internal Action<string> Working;
    internal Action<string, string, double> Step;

    public ICommand Refresh { get; }
    public ICommand Remove { get; }
    public ICommand Clear { get; }

    public OptimizePage()
    {
        Command Do(Func<CancellationToken, Task> work, Func<bool> can) => new(() => Run(work), () => Idle?.Invoke() == true && listed != null && can());
        Refresh = new Command(() => Run(ct => Load(Serial(), ct)), () => Idle?.Invoke() == true);
        Remove = Do(RemoveChosen, () => picks.Any(p => p.Chosen));
        Clear = Do(ClearCaches, () => true);
        InitializeComponent();
        DataContext = this;
        Ticked(null, null);
    }

    /// <summary>Which Restore button had the keyboard: its neighbour takes it over.</summary>
    int restored = -1;

    internal void FocusFirst()
    {
        UpdateLayout();
        var at = Math.Min(restored, Off.Items.Count - 1);
        if (at >= 0 && Off.ItemContainerGenerator.ContainerFromIndex(at) is DependencyObject row && Find<Button>(row) is { } button) button.Focus();
        else RefreshButton.Focus();
    }

    static T Find<T>(DependencyObject under) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(under); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(under, i);
            if ((child as T ?? Find<T>(child)) is { } found) return found;
        }
        return null;
    }

    /// <summary>The device went away or changed.</summary>
    internal void Forget()
    {
        if (listed != Serial()) Show(null, null);
    }

    internal async Task Load(string serial, CancellationToken ct)
    {
        Working(L.T("Reading the app list"));
        Status.Text = "";
        try { Show(await Optimize.Read(serial, ct), serial); }
        catch (IOException ex) { Show(null, null); Why.Text = ex.Message; Failed.Visibility = Visibility.Visible; }
    }

    void Show(Phone found, string serial)
    {
        // What was ticked stays ticked when the same device is read again.
        var ticked = serial != null && serial == listed ? picks.Where(p => p.Chosen).Select(p => p.Package).ToHashSet() : [];
        (phone, listed) = (found, serial);
        Failed.Visibility = Visibility.Collapsed;
        Body.Visibility = found == null ? Visibility.Collapsed : Visibility.Visible;
        picks = found == null ? [] : [.. found.Present.Select(b => new Pick(b) { Chosen = ticked.Contains(b.Package) })];
        About.Text = found == null ? "" : (found.Brand == null ? L.T("No list for this brand. Showing common apps.") : L.T("Preinstalled apps on this {0} device", found.Brand));
        var safe = picks.Where(p => p.App.Loses == null).ToList();
        var feature = picks.Except(safe).ToList();
        (Safe.ItemsSource, Feature.ItemsSource) = (safe, feature);
        SafePart.Visibility = safe.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FeaturePart.Visibility = feature.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Nothing.Visibility = picks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Off.ItemsSource = found?.Off.Select(b => new Pick(b)).ToList();
        OffPart.Visibility = found?.Off.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowSpeed();
        ShowDns();
        Ticked(null, null);
    }

    /// <summary>What the device has: another value than the three is said, not rounded to one of them.</summary>
    void ShowSpeed()
    {
        var speed = phone?.Speed;
        foreach (var choice in new[] { SpeedOff, SpeedFast, SpeedNormal }) choice.IsChecked = (string)choice.Tag == speed;
        SpeedText.Text = speed is null or "0" or "0.5" or "1" ? ""
            : speed.Length == 0 ? L.T("Set to different values on the device.") : L.T("Set to {0}× on the device.", speed);
        SpeedText.Visibility = SpeedText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowDns()
    {
        DnsRow.Visibility = phone?.Sdk >= 28 ? Visibility.Visible : Visibility.Collapsed;
        Ads.IsChecked = phone?.Provider == Optimize.AdBlocker;
        DnsText.Text = (phone?.Provider is { } other && other != Optimize.AdBlocker ? L.T("The device uses {0} now.", other) + " " : "")
            + L.T("Uses AdGuard DNS, which sees the sites you visit. YouTube ads stay. Local network addresses may stop working.");
    }

    List<Pick> SafePicks => [.. picks.Where(p => p.App.Loses == null)];

    void SelectAllClicked(object sender, RoutedEventArgs e)
    {
        var safe = SafePicks;
        var on = !safe.All(p => p.Chosen);
        foreach (var pick in safe) pick.Chosen = on;
        Ticked(null, null);
    }

    async void AdsClicked(object sender, RoutedEventArgs e)
    {
        var on = Ads.IsChecked == true;
        await Run(async ct =>
        {
            MayChange();
            var serial = listed;
            // Read again: it may have been changed on the device since the page was read.
            var before = await Optimize.Read(serial, ct);
            // Someone else's provider is not turned off from here.
            if (!on && before.Provider != Optimize.AdBlocker) { await Load(serial, default); return; }
            if (on && before.Provider is { } other && other != Optimize.AdBlocker
                && !Dialog.Confirm(Window.GetWindow(this), L.T("Replace the DNS provider?"), L.T("The device uses {0} now.", other) + " " + L.T("Turning ad blocking off won’t bring it back."), L.T("Replace"))) return;
            Status.Text = "";
            Working(on ? L.T("Turning on ad blocking") : L.T("Turning off ad blocking"));
            try { await Optimize.BlockAds(serial, on, before, ct); }
            finally { await Load(serial, default); }
        });
        // Not done, so the switch must not say it is.
        ShowDns();
    }

    void Ticked(object sender, RoutedEventArgs e)
    {
        var safe = SafePicks;
        AllButton.Content = safe.Count > 0 && safe.All(p => p.Chosen) ? L.T("Select none") : L.T("Select all");
        var n = picks.Count(p => p.Chosen);
        RemoveButton.Content = n == 0 ? L.T("Turn off") : L.N(n, "Turn off 1 app", "Turn off {0} apps");
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>What is lost first and in full, then the rest by name: all of them, not the first few.</summary>
    static string Question(List<Bloat> chosen)
    {
        var parts = new List<string>();
        var losing = chosen.Where(a => a.Loses != null).Select(a => a.Loses.Length > 0 ? $"{a.Name}: {a.Loses}" : a.Name).ToList();
        if (losing.Count > 0) parts.Add(L.T("You lose:") + "\n" + string.Join("\n", losing));
        var rest = chosen.Where(a => a.Loses == null).Select(a => a.Name).ToList();
        if (rest.Count > 0) parts.Add((losing.Count > 0 ? L.T("Also:") + " " : "") + string.Join(", ", rest));
        parts.Add(L.T("You can restore them. Some may ask you to sign in again."));
        return string.Join("\n\n", parts);
    }

    async Task RemoveChosen(CancellationToken ct)
    {
        MayChange();
        var (serial, sdk, chosen) = (listed, phone.Sdk, picks.Where(p => p.Chosen).Select(p => p.App).ToList());
        if (!Dialog.Confirm(Window.GetWindow(this), L.N(chosen.Count, "Turn off 1 app?", "Turn off {0} apps?"), Question(chosen), L.T("Turn off"))) return;
        restored = -1;
        List<Bloat> refused = [];
        try
        {
            await Optimize.RemoveAll(serial, chosen, sdk, refused, (app, i) =>
            {
                Step(L.T("Removing {0}", app.Name), L.T("{0} of {1}", i + 1, chosen.Count), (double)i / chosen.Count);
            }, ct);
        }
        finally
        {
            // Also after a failure: the page must show what did happen.
            await Load(serial, default);
            if (listed != null)
            {
                // What the device says is gone, also after Cancel or a failure.
                var done = chosen.Count(a => phone.Off.Any(b => b.Package == a.Package));
                var said = done > 0 ? L.N(done, "1 app removed", "{0} apps removed") : "";
                if (refused.Count > 0) said = (said + " " + L.T("Not allowed on this device: {0}", string.Join(", ", refused.Select(a => a.Name)))).Trim();
                Status.Text = said;
            }
        }
    }

    async void RestoreClicked(object sender, RoutedEventArgs e)
    {
        var app = ((Pick)((Button)sender).DataContext).App;
        restored = phone.Off.IndexOf(app);
        await Run(async ct =>
        {
            MayChange();
            var serial = listed;
            Working(L.T("Restoring {0}", app.Name));
            var back = false;
            try
            {
                await Optimize.Restore(serial, app.Package, phone.Installed.Contains(app.Package), ct);
                back = true;
            }
            finally
            {
                await Load(serial, default);
                if (back && listed != null) Status.Text = L.T("Restored {0}", app.Name);
            }
        });
    }

    async void RestoreAllClicked(object sender, RoutedEventArgs e)
    {
        var apps = phone.Off.ToList();
        await Run(async ct =>
        {
            MayChange();
            var serial = listed;
            List<string> failed = [];
            var done = 0;
            try
            {
                foreach (var app in apps)
                {
                    ct.ThrowIfCancellationRequested();
                    Working(L.T("Restoring {0}", app.Name));
                    try { await Optimize.Restore(serial, app.Package, phone.Installed.Contains(app.Package), ct); done++; }
                    catch (IOException ex) { failed.Add($"{app.Name}: {ex.Message}"); }
                }
            }
            finally
            {
                await Load(serial, default);
                if (listed != null) Status.Text = L.N(done, "1 app restored", "{0} apps restored");
            }
            if (failed.Count > 0) throw new IOException(string.Join("\n", failed));
        });
    }

    async void SpeedClicked(object sender, RoutedEventArgs e)
    {
        var value = (string)((RadioButton)sender).Tag;
        await Run(async ct =>
        {
            MayChange();
            Status.Text = "";
            var serial = listed;
            Working(L.T("Changing the animation speed"));
            // Also when it stops halfway: the three may then differ.
            try { await Optimize.SetSpeed(serial, value, ct); }
            finally { await Load(serial, default); }
        });
        // Not done, so the choice must not say it is.
        ShowSpeed();
    }

    async Task ClearCaches(CancellationToken ct)
    {
        MayChange();
        Status.Text = "";
        Working(L.T("Clearing app caches"));
        var freed = await Optimize.ClearCaches(listed, ct);
        Status.Text = freed > 0 ? L.T("Freed {0}", Format.Size(freed)) : L.T("There was no cache to clear.");
    }
}
