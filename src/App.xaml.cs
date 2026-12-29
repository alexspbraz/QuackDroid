using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace QuackDroid;

public partial class App : Application
{
    // Mallard: green head for actions and selection, yellow bill for how full a card is. Everything else stays grey.
    static readonly (string Key, string Dark, string Light)[] Palette =
    [
        ("Bg", "#1C1F1E", "#FFFFFF"), ("Side", "#151716", "#F1F3F2"), ("Raised", "#282C2A", "#FFFFFF"),
        ("Edge", "#24FFFFFF", "#26101A16"), ("Hover", "#12FFFFFF", "#0F101A16"), ("Pressed", "#20FFFFFF", "#1F101A16"),
        ("Text", "#ECEFED", "#17201D"), ("Soft", "#B4BBB8", "#4B5651"), ("Muted", "#929A96", "#646E69"),
        ("Accent", "#0F6B54", "#0F6B54"), ("OnAccent", "#FFFFFF", "#FFFFFF"), ("OnAccentSoft", "#D2E8E0", "#D2E8E0"),
        ("Ink", "#5CC9AA", "#0F6B54"), ("Selected", "#21423A", "#D8EDE6"), ("SelectedEdge", "#00FFFFFF", "#00FFFFFF"), ("Bill", "#FFD23F", "#FFD23F"), ("BillTrack", "#40FFFFFF", "#40FFFFFF"),
        ("DangerInk", "#F2958A", "#A93226"), ("DangerFill", "#B23A2E", "#B23A2E"), ("DangerBg", "#3B2422", "#FBE9E7"),
    ];

    // Held while the app runs, so that the installer and uninstaller ask for it to be closed first (installer.iss).
    System.Threading.Mutex running;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // For release.ps1, without a window.
        if (e.Args is ["--sign", var keyFile, var file])
        {
            var done = 0;
            try { Update.Sign(keyFile, file); }
            catch (Exception ex) when (ex is IOException or System.Security.Cryptography.CryptographicException or ArgumentException) { done = 1; }
            Shutdown(done);
            return;
        }
        if (e.Args is ["--newkey", var made, var publicFile])
        {
            File.WriteAllText(publicFile, Update.NewKey(made));
            Shutdown(0);
            return;
        }
        if (e.Args.Contains("--selftest"))
        {
            var pages = SelfTest.Pages();
            Shutdown(Task.Run(() => SelfTest.Run(e.Args, pages)).Result);
            return;
        }
        // Refused when a copy run as administrator already holds it, which then does the job.
        var first = true;
        try { running = new System.Threading.Mutex(false, "QuackDroid", out first); }
        catch (UnauthorizedAccessException) { }
        var light = false;
#if DEBUG
        light = Demo.Start(e.Args);
        if (e.Args.Contains("--uitest"))
        {
            UiTest.Start(e.Args);
            return;
        }
#endif
        // Two windows would save over each other's settings. A first one that is closing has no window left, and does not count.
        if (!first && !e.Args.Contains("--demo") && Raise())
        {
            Shutdown();
            return;
        }
        var saved = Settings.Load(Settings.Default);
        // Before anything with words in it. The self-test above stays English.
        L.Start(saved.Language);
        var telling = false;
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            // The timers keep running behind the message: an error that repeats must not pile up windows.
            if (telling) return;
            telling = true;
            var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuackDroid", "errors.log");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(log));
                // An error that comes back every day must not fill the disk.
                if (new FileInfo(log) is { Exists: true, Length: > 1 << 20 }) File.Delete(log);
                File.AppendAllText(log, $"{DateTime.Now:s} {x.Exception}\n");
            }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException) { }
            MessageBox.Show(L.T("Something went wrong: {0}\n\nDetails are in {1}\nThat file may include file and device names.", x.Exception.Message, log), "QuackDroid", MessageBoxButton.OK, MessageBoxImage.Warning);
            telling = false;
            // Failed while starting: without a window the app would run on unseen.
            if (MainWindow is not { IsVisible: true }) Shutdown(1);
        };
        forceLight = light;
        ApplyTheme(saved.Theme, saved.Accent);
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.InvokeAsync(() => ApplyTheme(theme, accent));
        Task.Run(Thumbnails.Sweep);
        Task.Run(QuackDroid.MainWindow.SweepOpened);
        new MainWindow().Show();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindowAsync(nint window, int how);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);

    static bool Raise()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        foreach (var other in System.Diagnostics.Process.GetProcessesByName(me.ProcessName))
            using (other)
                if (other.Id != me.Id && other.MainWindowHandle is var window && window != 0)
                {
                    ShowWindowAsync(window, 9); // SW_RESTORE
                    SetForegroundWindow(window);
                    return true;
                }
        return false;
    }

    bool forceLight;
    string theme, accent;

    internal void ApplyTheme(string chosenTheme, string chosenAccent)
    {
        (theme, accent) = (chosenTheme, chosenAccent);
        var dark = !forceLight && (theme == "Dark" || theme != "Light"
            && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0);
        ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        foreach (var (key, d, l) in Palette)
            Resources[key] = SystemParameters.HighContrast ? HighContrast(key) : (Brush)new BrushConverter().ConvertFromString(dark ? d : l);
        if (!SystemParameters.HighContrast)
        {
            var preset = Accents.All.FirstOrDefault(a => a.Name == accent);
            var basis = preset.Name == Accents.Windows ? SystemParameters.WindowGlassColor : (Color)ColorConverter.ConvertFromString(preset.Base ?? Accents.All[0].Base);
            var s = Accents.Shades(Color.FromRgb(basis.R, basis.G, basis.B), dark, ((SolidColorBrush)Resources["Bg"]).Color);
            foreach (var (key, colour) in new[] { ("Accent", s.Accent), ("Ink", s.Ink), ("Selected", s.Selected), ("OnAccentSoft", s.OnSoft) })
                Resources[key] = new SolidColorBrush(colour);
        }
        // The logo sits on a dark tile whatever the theme, so it takes a bright version of the accent.
        var logo = SystemParameters.HighContrast ? Logo.Orange
            : Logo.Vivid(((SolidColorBrush)Resources["Accent"]).Color);
        Resources["Logo"] = Logo.Draw(logo);
        // The accents of the built-in controls follow the app, not the Windows accent colour.
        foreach (var key in new[] { "AccentFillColorDefaultBrush", "TextControlFocusedBorderBrush", "TextControlBorderBrushFocused", "TextControlElevationBorderFocusedBrush", "AccentTextFillColorPrimaryBrush", "ComboBoxItemPillFillBrush" })
            Resources[key] = Resources["Ink"];
        // Not in high contrast: the mark inside keeps its own system colour, which must stand out from the fill.
        foreach (var key in new[] { "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke", "RadioButtonCheckOuterEllipseCheckedFillPointerOver", "RadioButtonOuterEllipseCheckedStrokePointerOver",
            "RadioButtonCheckOuterEllipseCheckedFillPressed", "RadioButtonCheckOuterEllipseCheckedStrokePressed", "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked",
            "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPointerOver", "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundStrokeCheckedPressed" })
            if (SystemParameters.HighContrast) Resources.Remove(key);
            else Resources[key] = Resources["Ink"];
        Resources["TextControlSelectionHighlightColor"] = Resources["AccentFillColorSelectedTextBackgroundBrush"] = Resources["Accent"];
    }

    static Brush HighContrast(string key) => key switch
    {
        // Selected too: the text on it keeps the window's colour, so an outline marks it instead.
        "Bg" or "Side" or "Raised" or "DangerBg" or "Selected" => SystemColors.WindowBrush,
        "Accent" or "SelectedEdge" or "DangerFill" => SystemColors.HighlightBrush,
        "OnAccent" or "OnAccentSoft" or "Bill" => SystemColors.HighlightTextBrush,
        "Hover" or "Pressed" or "BillTrack" => Brushes.Transparent,
        _ => SystemColors.WindowTextBrush,
    };
}
