using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;

namespace QuackDroid;

/// <summary>Not a record: two lines with the same text are still two lines to select, copy and scroll to.</summary>
class LogLine(string text)
{
    public string Text => text;
    public bool Bad => Logs.Matches(Text, 2, "");
    public override string ToString() => Text;

    // Taken apart only for the lines that are looked at.
    Match parts;
    Match Parts => parts ??= Regex.Match(text, @"^\S+ (\S+) ([VDIWEF])/(.*?)\(\s*(\d+)\): ?(.*)$");
    public string Time => Parts.Groups[1].Value;
    public string Letter => Parts.Groups[2].Value;
    public string Tag => Parts.Groups[3].Value.TrimEnd();
    /// <summary>A line of another shape is all message.</summary>
    public string Message => Parts.Success ? Parts.Groups[5].Value : text;
    public string Whole => Parts.Success ? $"{Tag} ({Parts.Groups[4].Value}): {Message}" : text;
}

/// <summary>What a line of "logcat -v time" is: "12-23 18:00:00.000 E/Tag( 123): message".</summary>
static class Logs
{
    /// <param name="level">0 everything, 1 warnings and worse, 2 errors and worse, 3 crashes.</param>
    public static bool Matches(string line, int level, string text)
    {
        if (text.Length > 0 && !line.Contains(text, StringComparison.OrdinalIgnoreCase)) return false;
        return level switch
        {
            1 => Regex.IsMatch(line, @"^\S+ \S+ [WEF]/"),
            2 => Regex.IsMatch(line, @"^\S+ \S+ [EF]/"),
            // A Java crash, a native one, or an app that stopped answering.
            3 => Regex.IsMatch(line, @"^\S+ \S+ (F/|E/AndroidRuntime|./DEBUG\b)|^\S+ \S+ E/ActivityManager.*ANR in"),
            _ => true,
        };
    }

    /// <summary>Queues a log until it ends, keeping the newest lines.</summary>
    public static async Task Fill(TextReader log, ConcurrentQueue<string> into, bool crashesOnly, int keep)
    {
        try
        {
            while (await log.ReadLineAsync() is { } line)
            {
                // Before the cap: the system lines around a crash must not push it out.
                if (crashesOnly && !Matches(line, 3, "")) continue;
                into.Enqueue(line);
                // The window is behind: the oldest lines would be thrown away anyway.
                while (into.Count > keep) into.TryDequeue(out _);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }
}

/// <summary>The device's log as it is written. Reading runs only while the page is shown.</summary>
public partial class LogsPage : UserControl
{
    // shortcut: the last 5000 lines only, keep a file on disk if longer histories are ever wanted.
    internal const int Keep = 5000;
    readonly Queue<LogLine> all = new();
    readonly ObservableCollection<LogLine> shown = [];
    // A new one for each reader: one that was just stopped must not add to the next log.
    internal ConcurrentQueue<string> incoming = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    Process reader;
    string reading, device;
    bool crashesOnly;
    bool paused;

    internal Func<string> PcFolder;

    /// <summary>0 everything, 1 warnings and worse, 2 errors and worse, 3 crashes.</summary>
    int Picks => Levels == null ? 0 : Math.Max(0, Levels.Children.Cast<RadioButton>().ToList().FindIndex(x => x.IsChecked == true));

    public LogsPage()
    {
        InitializeComponent();
        List.ItemsSource = shown;
        // With what they choose: "Errors" alone does not say of what.
        foreach (RadioButton x in Levels.Children) System.Windows.Automation.AutomationProperties.SetName(x, L.T("Which lines") + ", " + x.Content);
        timer.Tick += (_, _) => Drain();
        List.InputBindings.Add(new KeyBinding(new Command(() => { List.UnselectAll(); return Task.CompletedTask; }, () => true), Key.Escape, ModifierKeys.None));
        List.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, _) =>
        {
            var chosen = List.SelectedItems.Cast<LogLine>().ToHashSet();
            if (chosen.Count == 0) return;
            try { Clipboard.SetText(string.Join(Environment.NewLine, shown.Where(chosen.Contains).Select(x => x.Text))); }
            // Another program is using the clipboard.
            catch (System.Runtime.InteropServices.ExternalException ex) { Status.Text = ex.Message; }
        }));
        Show();
    }

    internal void Start(string serial)
    {
        if (reading == serial && crashesOnly == (Picks == 3)) return;
        Stop();
        // A new log that starts paused looks like an empty one.
        if (paused) Pause(false);
        all.Clear();
        shown.Clear();
        Show();
        Status.Text = "";
#if DEBUG
        if (Adb.Fake != null) return;
#endif
        reading = device = serial;
        crashesOnly = Picks == 3;
        var psi = new ProcessStartInfo(Adb.Exe)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
            // As in Adb.Run: it may start the daemon, which keeps its folder in use.
            WorkingDirectory = Path.GetDirectoryName(Adb.Exe),
        };
        // Crashes have a history of their own on the device, which everyday chatter does not push out.
        string[] from = crashesOnly ? ["-b", "crash,system"] : ["-T", "500"];
        foreach (var a in (string[])["-s", serial, "logcat", "-v", "time", .. from]) psi.ArgumentList.Add(a);
        try { reader = Process.Start(psi); }
        catch (Win32Exception ex) { Status.Text = ex.Message; reading = null; return; }
        Read(reader);
        timer.Start();
        Show();
    }

    async void Read(Process process)
    {
        var (log, into, crashes) = (process.StandardOutput, incoming, crashesOnly);
        // Off the window's thread: a busy log would leave it no time for anything else.
        await Task.Run(() => Logs.Fill(log, into, crashes, Keep));
        if (process != reader) return;
        Drain();
        timer.Stop();
        Status.Text = L.T("The log stopped. Open the page again to restart it.");
        reading = null;
        Show();
    }

    internal void Stop()
    {
        timer.Stop();
        reading = null;
        var old = reader;
        reader = null;
        incoming = new();
        if (old == null) return;
        try { old.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        old.Dispose();
    }

    internal void Drain()
    {
        if (paused || incoming.IsEmpty) return;
        var atEnd = List.SelectedItems.Count == 0;
        var (level, text) = (Picks, Filter.Text.Trim());
        LogLine last = null;
        // Only what is there now: a log that writes faster than this reads would never let go of the window.
        for (var left = incoming.Count; left > 0 && incoming.TryDequeue(out var line); left--)
        {
            var item = new LogLine(line);
            all.Enqueue(item);
            if (all.Count > Keep && shown.Count > 0 && ReferenceEquals(all.Peek(), shown[0])) shown.RemoveAt(0);
            if (all.Count > Keep) all.Dequeue();
            if (Logs.Matches(line, level, text)) shown.Add(last = item);
        }
        Show();
        // Not while something is selected: the list must hold still to be read or copied.
        if (atEnd && last != null) ToEnd();
    }

    /// <summary>Down only: ScrollIntoView also moves sideways, which hides the time and the level of every line.</summary>
    void ToEnd() => Viewer(List)?.ScrollToBottom();

    static ScrollViewer Viewer(DependencyObject under)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(under); i++)
            if (VisualTreeHelper.GetChild(under, i) is var child && (child as ScrollViewer ?? Viewer(child)) is { } found) return found;
        return null;
    }

    /// <summary>Apart from Status, which is read aloud and holds what must not be overwritten four times a second.</summary>
    void Show()
    {
        var lines = shown.Count == 0 ? L.T("Nothing to show yet") : L.N(shown.Count, "1 line", "{0} lines");
        // The word as well as the dot: colour alone says nothing to some people.
        Count.Text = paused ? "\u25CB " + L.T("Paused") + " \u00B7 " + lines : reading != null ? "\u25CF " + L.T("Live") + " \u00B7 " + lines : lines;
    }

    void ShowPicked(object sender, SelectionChangedEventArgs e)
    {
        var line = List.SelectedItem as LogLine;
        Picked.Visibility = line == null ? Visibility.Collapsed : Visibility.Visible;
        PickedText.Text = line?.Whole ?? "";
    }

    void Refilter()
    {
        if (List == null) return;
        var (level, text) = (Picks, Filter.Text.Trim());
        shown.Clear();
        foreach (var x in all.Where(x => Logs.Matches(x.Text, level, text))) shown.Add(x);
        Show();
        ToEnd();
    }

    void LevelChanged(object sender, RoutedEventArgs e)
    {
        // Into or out of crashes: another part of the device's log is read.
        if (reading != null && crashesOnly != (Picks == 3)) Start(device);
        else Refilter();
    }

    void FilterChanged(object sender, TextChangedEventArgs e)
    {
        FilterHint.Visibility = Filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Refilter();
    }

    void PauseClicked(object sender, RoutedEventArgs e)
    {
        Pause(!paused);
        Drain();
        Show();
    }

    void Pause(bool on)
    {
        paused = on;
        PauseButton.Content = on ? L.T("Resume") : L.T("Pause");
        PauseButton.Tag = on ? "\uE768" : "\uE769";
    }

    void ClearClicked(object sender, RoutedEventArgs e)
    {
        incoming.Clear();
        all.Clear();
        shown.Clear();
        Show();
        Status.Text = "";
    }

    /// <summary>Saves what is shown, so a filtered view saves only that.</summary>
    void SaveClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var usual = Extras.NewFile(PcFolder(), "log", "txt", DateTime.Now);
            var ask = new Microsoft.Win32.SaveFileDialog { InitialDirectory = PcFolder(), FileName = Path.GetFileName(usual), Filter = "TXT|*.txt" };
            if (ask.ShowDialog(Window.GetWindow(this)) != true) return;
            var file = ask.FileName;
            File.WriteAllLines(file, shown.Select(x => x.Text));
            Status.Text = L.T("Saved {0}", file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }
}
