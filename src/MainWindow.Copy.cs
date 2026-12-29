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

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);
    bool awake;

    void ShowQueue()
    {
        // The PC must not go to sleep in the middle of a copy. ES_CONTINUOUS, plus ES_SYSTEM_REQUIRED while copying.
        if (awake != queue.Busy) SetThreadExecutionState(0x80000000 | ((awake = queue.Busy) ? 1u : 0));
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

    async void RetryClicked(object sender, RoutedEventArgs e)
    {
        // Not while something is being deleted, renamed or installed.
        if (closing) return;
        if (busy) { Status.Text = Wait; return; }
        // As one operation: finding the device takes a moment, and nothing may be deleted or renamed meanwhile.
        await Guard(async () =>
        {
            var plans = retry.ToList();
            DismissError(sender, e);
            foreach (var plan in plans)
            {
                // The connection the job was made on may be gone while the same phone is there on another.
                if (plan.Route.Serial is { } was && await SameDevice(was) is { } now && was != now)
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
        });
        ShowCopy();
    }

    /// <summary>The connection to use for the device that "was" led to: that one if it still works, else another with the same serial number.</summary>
    async Task<string> SameDevice(string was)
    {
        var ready = Devices.Items.Cast<Device>().Where(d => d.Ready && !d.Mtp).Select(d => d.Serial).ToList();
        if (ready.Contains(was)) return was;
        // Unknown, as for a device never looked at: only the port of a network address may differ.
        if (numbers.GetValueOrDefault(was) is not { Length: > 0 } number) return Serial is { } open && Reconnect.SamePlace(was, open) ? open : null;
        foreach (var serial in ready.OrderByDescending(s => s == Serial))
            if (await NumberOf(serial) == number && boots.GetValueOrDefault(serial) == boots.GetValueOrDefault(was)) return serial;
        return null;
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
                Names([.. plan.Conflicts.Keys.Select(route.To.NameOf)]) + "\n\n" + L.T("{0} of {1} have changed.", plan.Changed.Count, plan.Conflicts.Count)
                + (plan.Newer > 0 ? "\n" + L.T("Newer at the destination: {0}. “Only changed” keeps those, “Replace all” does not.", plan.Newer) : "")) is not { } replace) return;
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
        var d = new OpenFileDialog { Multiselect = true, Title = L.T("Copy to {0}", Phone.Dir) };
        if (d.ShowDialog(this) == true) await Upload(d.FileNames);
    }

    async Task PickFolder()
    {
        var d = new OpenFolderDialog { Title = L.T("Copy to {0}", Phone.Dir) };
        if (d.ShowDialog(this) == true) await Upload([d.FolderName]);
    }

    async Task DownloadChosen()
    {
        var chosen = Phone.ChosenPaths;
        var d = new OpenFolderDialog { Title = L.T("Copy to another folder") };
        if (d.ShowDialog(this) == true) await Transfer(Drive.Pull(), chosen, d.FolderName);
    }
}
