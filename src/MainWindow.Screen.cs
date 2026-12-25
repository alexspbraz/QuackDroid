using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace QuackDroid;

/// <summary>The Screen page: screenshots, recordings, the live screen and what was captured last.</summary>
public partial class MainWindow
{
    readonly DispatcherTimer recordClock = new() { Interval = TimeSpan.FromSeconds(0.5) };
    readonly Stopwatch recorded = new();
    /// <summary>Set while scrcpy records; null while Android's own recorder does.</summary>
    CancellationTokenSource scrcpyStop;
    bool hasScrcpy;
    Action showRecordChoices;

    // ---- Screen ----

    /// <summary>Where logs and saved apps go: the folder the PC side shows.</summary>
    string CaptureFolder => Pc.Dir.Length > 0 ? Pc.Dir : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    /// <summary>Where screenshots and recordings go: chosen once, on the Screen page.</summary>
    string ShotFolder => Directory.Exists(settings.CaptureFolder) ? settings.CaptureFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.Create);

    /// <summary>Off the window's thread: a network folder that is gone takes long to say so.</summary>
    Task<string> NewCapture(string kind, string extension) => Task.Run(() => Extras.NewFile(ShotFolder, kind, extension, DateTime.Now)).WaitAsync(Token);

    async Task TakeScreenshot()
    {
        ShowWork(true, L.T("Taking a screenshot"));
        var taken = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".png");
        try
        {
            await Extras.Screenshot(Serial, taken, Token);
            var file = await NewCapture("screenshot", settings.ShotFormat == "jpg" ? "jpg" : "png");
            await Task.Run(() => Capture.SavePicture(taken, file, settings.ShotScale));
            Captured(file);
            if (InPc(file)) await Pc.Go(Pc.Dir);
        }
        finally { File.Delete(taken); }
    }

    void Captured(string file)
    {
        settings.LastShot = file;
        Store();
        ShowScreenPage();
        Status.Text = L.T("Saved {0}", file);
    }

    /// <summary>Whether the PC side shows the folder of file, and so has to be read again.</summary>
    bool InPc(string file) => Pc.Dir == Path.GetDirectoryName(file);

    void ShowRecording(bool on)
    {
        RecordButton.Content = on ? L.T("Stop and save") : L.T("Start recording");
        RecordButton.Tag = on ? "\uE71A" : null;
        RecordButton.SetResourceReference(StyleProperty, on ? "Danger" : "Outlined");
        RecordRow.SetResourceReference(Border.BackgroundProperty, on ? "DangerBg" : "Raised");
        RecordRow.SetResourceReference(Border.BorderBrushProperty, on ? "DangerFill" : "Edge");
        RecordLive.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        RecordMore.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        if (on) RecordMore.IsChecked = false;
        recorded.Restart();
        ShowRecordTime();
        if (on) recordClock.Start();
        else recordClock.Stop();
        // Seen from every page while a recording runs.
        NavScreen.Tag = recording.Remote != null ? "\uE7C8" : "\uE722";
        AutomationProperties.SetName(NavScreen, recording.Remote != null ? L.T("Screen, recording") : L.T("Screen"));
    }

    void ShowRecordTime()
    {
        // The 3 minutes are Android's own limit; scrcpy has none worth showing.
        var limited = scrcpyStop == null;
        var seconds = limited ? Math.Min(recorded.Elapsed.TotalSeconds, 180) : recorded.Elapsed.TotalSeconds;
        RecordTime.Text = $"{(int)seconds / 60}:{(int)seconds % 60:00}" + (limited ? " / 3:00" : "");
        RecordBar.Value = seconds;
        RecordBar.Visibility = limited ? Visibility.Visible : Visibility.Collapsed;
    }

    static bool IsPicture(string file) => Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";

    /// <summary>The last capture, if it is still there. Only pictures and videos: the path comes from a file anyone could edit.</summary>
    string LastCapture => settings.LastShot is { } f && (IsPicture(f) || f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) && File.Exists(f) ? f : null;

    (string File, ImageSource Picture, string About) ReadLastCapture()
    {
        if (LastCapture is not { } file) return default;
        try
        {
            var about = Format.Size(new FileInfo(file).Length);
            if (!IsPicture(file)) return (file, null, about);
            var (picture, width, height) = Thumbnails.Decode(file, 600);
            return (file, picture, picture == null ? about : $"{width} × {height} · {about}");
        }
        // A damaged or locked file keeps its name and buttons, without a picture. It can fail in many ways.
        catch (Exception) { return (file, null, ""); }
    }

    /// <summary>The folder and the last capture. Read off the window's thread: a large picture or a lost network folder takes a while.</summary>
    async void ShowScreenPage()
    {
        var asked = (settings.CaptureFolder, settings.LastShot);
        var (folder, (file, picture, about), scrcpy) = await Task.Run(() => (ShotFolder, ReadLastCapture(), Mirror.Find()));
        hasScrcpy = scrcpy != null;
        showRecordChoices?.Invoke();
        // Changed meanwhile: a newer call shows that.
        if (asked != (settings.CaptureFolder, settings.LastShot)) return;
        FolderText.Text = L.T("Saved to {0}", folder);
        LastPanel.Visibility = file == null ? Visibility.Collapsed : Visibility.Visible;
        NoCapture.Visibility = file == null ? Visibility.Visible : Visibility.Collapsed;
        LastPicture.Source = picture;
        LastName.Text = Path.GetFileName(file);
        LastAbout.Text = about;
        LastVideo.Visibility = file == null || IsPicture(file) ? Visibility.Collapsed : Visibility.Visible;
    }

    void Launch(ProcessStartInfo start)
    {
        try { Process.Start(start)?.Dispose(); }
        catch (Win32Exception ex) { ShowError(ex.Message); }
    }

    void OpenLastClicked(object sender, RoutedEventArgs e)
    {
        if (LastCapture is { } file) Launch(new(file) { UseShellExecute = true });
        else ShowScreenPage();
    }

    async void CopyLastClicked(object sender, RoutedEventArgs e)
    {
        if (LastCapture is not { } file) { ShowScreenPage(); return; }
        try
        {
            if (IsPicture(file) && await Task.Run(() => Thumbnails.Decode(file, 0).Picture) is { } picture) Clipboard.SetImage(picture);
            else Clipboard.SetFileDropList([file]);
            Status.Text = L.T("Copied");
        }
        // Another program can hold the clipboard, and a damaged picture fails in many ways.
        catch (Exception ex) { ShowError(ex.Message); }
    }

    void ShowLastClicked(object sender, RoutedEventArgs e)
    {
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        // A Windows path cannot hold a quote, so this cannot end early.
        if (LastCapture is { } file) Launch(new(explorer, $"/select,\"{file}\""));
        else ShowScreenPage();
    }

    void OpenFolderClicked(object sender, RoutedEventArgs e) => Launch(new(ShotFolder) { UseShellExecute = true });

    void ChangeFolderClicked(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Save screenshots and recordings to"), InitialDirectory = ShotFolder };
        if (d.ShowDialog(this) != true) return;
        settings.CaptureFolder = d.FolderName;
        SettingsFolder.Text = ShotFolder;
        Store();
        ShowScreenPage();
    }

    /// <summary>One line says each row's choices; opening it shows them. A choice is kept for next time.</summary>
    void ShowCaptureOptions()
    {
        void Row(Panel panel, TextBlock summary, FrameworkElement more, string title, params ComboBox[] boxes)
        {
            void Say()
            {
                summary.Text = string.Join(" · ", boxes.Where(b => b.Visibility == Visibility.Visible).Select(b => (string)((ComboBoxItem)b.SelectedItem).Content));
                AutomationProperties.SetName(more, L.T("Settings for {0}: {1}", title, summary.Text));
            }
            foreach (var box in boxes)
            {
                panel.Children.Add(box);
                box.SelectionChanged += (_, _) => Say();
            }
            Say();
        }
        ComboBox Pick<T>(string name, T current, Action<T> keep, params (T Value, string Label)[] choices)
        {
            var box = new ComboBox { MinWidth = 150, Height = 32, Margin = new(0, 8, 8, 0) };
            AutomationProperties.SetName(box, name);
            foreach (var (value, label) in choices) box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            // A hand-edited file may hold anything: what is shown is what is used.
            if (!choices.Any(c => Equals(c.Value, current))) keep(current = choices[0].Value);
            box.SelectedIndex = Array.FindIndex(choices, c => Equals(c.Value, current));
            box.SelectionChanged += (_, _) => { keep((T)((ComboBoxItem)box.SelectedItem).Tag); Store(); };
            return box;
        }
        (int, string)[] quality(int low, int mid, int high) => [(0, L.T("Automatic quality")), (low, L.T("{0} Mbps", low)), (mid, L.T("{0} Mbps", mid)), (high, L.T("{0} Mbps", high))];
        Row(ShotOptions, ShotSummary, ShotMore, L.T("Screenshot"),
            Pick(L.T("Screenshot format"), settings.ShotFormat, v => settings.ShotFormat = v, ("png", "PNG"), ("jpg", "JPEG")),
            Pick(L.T("Screenshot size"), settings.ShotScale, v => settings.ShotScale = v, (100, L.T("Full size")), (50, L.T("Half size")), (25, L.T("Quarter size"))));
        var fps = Pick(L.T("Recording frame rate"), settings.RecordFps, v => settings.RecordFps = v, (0, L.T("Any frame rate")), (30, L.T("{0} fps", 30)), (60, L.T("{0} fps", 60)), (120, L.T("{0} fps", 120)));
        ComboBox[] recordBoxes =
        [
            Pick(L.T("Recording resolution"), settings.RecordSide, v => settings.RecordSide = v, (0, L.T("Full resolution")), (1080, "1080p"), (720, "720p")),
            Pick(L.T("Recording quality"), settings.RecordMbps, v => settings.RecordMbps = v, quality(4, 8, 16)),
            fps,
        ];
        fps.Visibility = Visibility.Collapsed;
        Row(RecordOptions, RecordSummary, RecordMore, L.T("Recording"), recordBoxes);
        var get = new Button { Content = L.T("Install scrcpy to choose the frame rate and record sound"), Margin = new(0, 8, 0, 0) };
        get.SetResourceReference(StyleProperty, "Outlined");
        get.Click += async (_, _) => { await Act(async () => await InstallScrcpy(), Phone); ShowScreenPage(); };
        RecordOptions.Children.Add(get);
        showRecordChoices = () =>
        {
            fps.Visibility = hasScrcpy ? Visibility.Visible : Visibility.Collapsed;
            get.Visibility = hasScrcpy ? Visibility.Collapsed : Visibility.Visible;
            RecordSummary.Text = string.Join(" · ", recordBoxes.Where(b => b.Visibility == Visibility.Visible).Select(b => (string)((ComboBoxItem)b.SelectedItem).Content));
            AutomationProperties.SetName(RecordMore, L.T("Settings for {0}: {1}", L.T("Recording"), RecordSummary.Text));
        };
        Row(MirrorOptions, MirrorSummary, MirrorMore, L.T("Live screen"),
            Pick(L.T("Live screen resolution"), settings.MirrorSize, v => settings.MirrorSize = v, (0, L.T("Full resolution")), (1920, "1080p"), (1280, "720p")),
            Pick(L.T("Live screen quality"), settings.MirrorMbps, v => settings.MirrorMbps = v, quality(4, 8, 16)),
            Pick(L.T("Live screen frame rate"), settings.MirrorFps, v => settings.MirrorFps = v, (0, L.T("Any frame rate")), (30, L.T("{0} fps", 30)), (60, L.T("{0} fps", 60)), (120, L.T("{0} fps", 120))));
        recordClock.Tick += (_, _) => ShowRecordTime();
    }

    async Task OpenScreen()
    {
        var scrcpy = await Task.Run(Mirror.Find) ?? await InstallScrcpy();
        if (scrcpy == null) return;
        ShowWork(true, L.T("Opening the device’s screen"));
        await Mirror.Start(scrcpy, Serial, device.Model, Capture.MirrorOptions(settings.MirrorSize, settings.MirrorMbps, settings.MirrorFps), Token);
    }

    RemoteWindow remote;
    // The TV remote is a window of its own, not a dialog: it must not stop closing or reconnecting.
    bool DialogOpen => OwnedWindows.Cast<Window>().Any(w => w != remote);

    void RemoteClicked(object sender, RoutedEventArgs e)
    {
        if (remote == null)
        {
            remote = new RemoteWindow { Owner = this };
            remote.Closed += (_, _) => remote = null;
            remote.KeepAwake.IsChecked = settings.KeepAwake;
            remote.KeepAwake.Click += (_, _) => { settings.KeepAwake = remote.KeepAwake.IsChecked == true; Store(); };
            remote.Follow(Serial, device?.Model);
            remote.Show();
        }
        else remote.Activate();
    }

    /// <summary>Offers to install scrcpy. Returns where it is, or null if it is still not there.</summary>
    async Task<string> InstallScrcpy()
    {
        var about = L.T("The live screen and recording with sound need scrcpy, a separate free program.");
        if (File.Exists(Mirror.Winget))
        {
            if (!Dialog.Confirm(this, L.T("scrcpy is needed"), about + " " + L.T("Install it now with Windows’ own installer (winget)?"), L.T("Install scrcpy"), loses: false)) return null;
            ShowWork(true, L.T("Installing scrcpy. Follow the window that opened."));
            // Blocked or broken on this PC: the download page is still there.
            try { await Mirror.Install(Token); } catch (Win32Exception) { }
            if (await Task.Run(Mirror.Find) is { } installed) return installed;
        }
        if (Dialog.Confirm(this, L.T("scrcpy is needed"), about + " " + L.T("Download the Windows zip, unzip it into the folder that opens, then press the button again."), L.T("Open the download page"), loses: false))
            foreach (var target in (string[])[AppContext.BaseDirectory, Mirror.Download])
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
        return null;
    }

    async Task StopRecorder()
    {
        if (stopSent) return;
        stopSent = true;
        if (scrcpyStop is { } stopping)
        {
            stopping.Cancel();
            return;
        }
        try { stopSent = await Extras.StopRecording(recording.Serial, recording.Remote); }
        catch { stopSent = false; throw; }
    }

    async Task StopClicked()
    {
        Status.Text = L.T("Saving the recording…");
        try
        {
            await StopRecorder();
            // What is left is copying it to the PC.
            if (stopSent) recordClock.Stop();
            else if (recording.Remote != null) Status.Text = L.T("The recording is still starting or already saving.");
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    async Task StartRecording()
    {
        await Extras.NeedScreen(Serial, Token);
        var (serial, remote) = (Serial, Extras.RecordingPath());
        var file = await NewCapture("recording", "mp4");
        var screen = settings.RecordSide > 0 ? Capture.ScreenSize(await Adb.Quick(serial, "dumpsys window displays | grep -m1 cur=; wm size", Token)) : null;
        var scrcpy = await Task.Run(Mirror.Find);
        // Closed meanwhile: scrcpy would go on recording with nobody to stop it.
        Token.ThrowIfCancellationRequested();
        stopSent = false;
        recording = (serial, remote, Task.CompletedTask);
        scrcpyStop = scrcpy == null ? null : new();
        recording.Done = scrcpy == null
            ? Extras.Record(serial, remote, file, Capture.RecordOptions(screen, settings.RecordSide, settings.RecordMbps))
            : ScrcpyRecorder.Record(scrcpy, serial, file, Capture.MirrorOptions(Capture.LongSide(screen, settings.RecordSide), settings.RecordMbps, settings.RecordFps), scrcpyStop.Token);
        ShowRecording(true);
        Status.Text = scrcpy == null ? L.T("Recording the device’s screen. It stops by itself after 3 minutes.") : L.T("Recording the device’s screen. Press “Stop and save” when you are done.");
        WatchRecording(recording.Done, file);
    }

    async void WatchRecording(Task done, string file)
    {
        string failed = null;
        try { await done; }
        catch (Exception ex) { failed = ex.Message; }
        // Before the PC side is read again: the button must not offer to stop what is over.
        recording = default;
        ShowRecording(false);
        scrcpyStop?.Dispose();
        scrcpyStop = null;
        CommandManager.InvalidateRequerySuggested();
        if (failed != null)
        {
            Status.Text = "";
            ShowError(failed);
            return;
        }
        // Also while closing: the next start shows it.
        Captured(file);
        if (InPc(file)) await Guard(() => Pc.Go(Pc.Dir));
    }
}
