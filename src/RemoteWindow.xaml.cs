using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace QuackDroid;

/// <summary>A TV remote: each button is one Android key, sent over adb.</summary>
public partial class RemoteWindow : Window
{
    readonly List<int> waiting = [];
    string serial;
    bool sending;
    Task<KeyHelper> helper;
    // Under 15 s, the shortest screen timeout Android offers.
    readonly DispatcherTimer awake = new() { Interval = TimeSpan.FromSeconds(10) };

    public RemoteWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => OkKey.Focus();
        awake.Tick += (_, _) => Ping();
        awake.Start();
        Closed += (_, _) => { awake.Stop(); StopHelper(); };
    }

    /// <summary>The device picked in the main window; null when there is none to send to.</summary>
    internal void Follow(string to, string name)
    {
        if (to != serial)
        {
            waiting.Clear();
            StopHelper();
            // Started ahead of the first press.
            helper = to == null ? null : KeyHelper.Start(to);
        }
        serial = to;
        DeviceName.Text = name;
        Pad.IsEnabled = Power.IsEnabled = to != null;
        Status.Text = to == null ? L.T("No device connected") : "";
        // At once: the screen may be about to switch off.
        Ping();
    }

    async void StopHelper()
    {
        var old = helper;
        helper = null;
        if (old != null) (await old)?.Dispose();
    }

    /// <summary>Key 0 is the unknown key: it does nothing but restart the screen timeout, and does not wake a device that was switched off.</summary>
    void Ping()
    {
        if (KeepAwake.IsChecked != true || serial == null || sending) return;
        waiting.Add(0);
        Send();
    }

    void Clicked(object sender, RoutedEventArgs e) => Press((Button)sender, false);

    // Esc is Back here, as on a TV, and does not close the window. Tab and Space still reach every button.
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var button = e.Key switch
        {
            Key.Up => UpKey, Key.Down => DownKey, Key.Left => LeftKey, Key.Right => RightKey,
            Key.Enter => OkKey, Key.Back or Key.Escape => BackKey, Key.Home => HomeKey, _ => null,
        };
        if (button == null || Keyboard.Modifiers != ModifierKeys.None) { base.OnPreviewKeyDown(e); return; }
        e.Handled = true;
        Flash(button);
        Press(button, e.IsRepeat);
    }

    static async void Flash(Button button)
    {
        button.Opacity = 0.6;
        await Task.Delay(120);
        button.ClearValue(OpacityProperty);
    }

    void Press(Button button, bool held)
    {
        // A held key must not go on moving after it is let go.
        if (serial == null || held && sending || waiting.Count >= 10) return;
        waiting.Add(int.Parse((string)button.CommandParameter));
        if (!sending) Send();
    }

    /// <summary>One command at a time. Keys pressed meanwhile go together in the next one, in order.</summary>
    async void Send()
    {
        sending = true;
        while (waiting.Count > 0 && serial is { } to)
        {
            var codes = string.Join(' ', waiting);
            waiting.Clear();
            try
            {
                var running = helper;
                if (running != null && await running is { } quick)
                {
                    // Not sent again: the keys may have arrived. The next ones go the slow way.
                    // A switched-off device says no to a ping, and the helper is fine. A helper that ended is not.
                    if (!await quick.Press(codes) && running == helper)
                    {
                        if (codes != "0" || quick.Ended) StopHelper();
                        // A ping is harmless twice, and one that comes late finds the device asleep.
                        if (codes == "0") await Adb.Quick(to, "input keyevent 0");
                    }
                }
                else await Adb.Quick(to, "input keyevent " + codes);
                if (to == serial) Status.Text = "";
            }
            catch (Exception ex) when (ex is IOException or Win32Exception) { waiting.Clear(); if (to == serial) Status.Text = ex.Message; }
        }
        sending = false;
    }
}
