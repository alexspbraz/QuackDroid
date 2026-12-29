#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace QuackDroid;

/// <summary>Debug builds only: "--uitest log [--real SERIAL --adb PATH] [--no-adb]" drives the real window, off the screen, and
/// answers its questions. Without --real the phone and adb are invented.</summary>
static class UiTest
{
    public static bool Running, NoAdb, Hand;
    public static readonly List<string> Asked = [];
    public static Replace Replacing = Replace.All;
    public static string Name = "", AdbPath;

    public static void Start(string[] args)
    {
        Running = true;
        var real = Array.IndexOf(args, "--real") is >= 0 and var i ? args[i + 1] : null;
        NoAdb = args.Contains("--no-adb");
        Hand = args.Contains("--hand");
        AdbPath = Array.IndexOf(args, "--adb") is >= 0 and var a ? args[a + 1] : null;
        var log = args[Array.IndexOf(args, "--uitest") + 1];
        File.WriteAllText(log, "");
        var app = Application.Current;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        ((App)app).ApplyTheme("Dark", "Green");
        app.Dispatcher.BeginInvoke(async () =>
        {
            void Say(string line) => File.AppendAllText(log, line + "\n");
            try
            {
                if (real == null && !NoAdb) await MainWindow.ClipboardAndOpen(Say);
                if (real == null) await MainWindow.Scenarios(Say);
                else await MainWindow.RealPhone(Say, real);
                Say("PASS");
            }
            catch (Exception ex) { Say("FAIL " + ex); }
            app.Shutdown();
        });
    }
}
#endif
