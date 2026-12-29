using System.Net;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using QRCoder;

namespace QuackDroid;

public partial class ConnectDialog : Window
{
    /// <summary>A device used before: its address, and the host shown for it.</summary>
    record Old(string Key, string Value)
    {
        public string Spoken => L.T("Connect") + " " + Value;
    }

    public ConnectDialog(Window owner, IReadOnlyList<string> known = null, Action<string> forget = null)
    {
        this.forget = forget;
        InitializeComponent();
        Owner = owner;
        Closed += (_, _) => StopScanning();
        Known.ItemsSource = (known ?? []).Select(a => new Old(a, a[..Math.Max(a.LastIndexOf(':'), 0)])).ToList();
        Before.Visibility = Known.Items.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        (Known.Items.Count > 0 ? TabKnown : TabQr).IsChecked = true;
        // Only once it is on screen: showing a code starts asking adb.
        Loaded += (_, _) => ShowTab();
    }

    readonly Action<string> forget;

    void ForgetClicked(object sender, RoutedEventArgs e)
    {
        var address = (string)((Button)sender).CommandParameter;
        forget?.Invoke(address);
        Known.ItemsSource = Known.Items.Cast<Old>().Where(x => x.Key != address).ToList();
    }

    /// <summary>The address that was connected to.</summary>
    public string Connected { get; private set; }
    /// <summary>What adb lists the device as, when that is not the address.</summary>
    public string Serial { get; private set; }

    void TabChecked(object sender, RoutedEventArgs e)
    {
        // The pages are not there yet while the first tab is checked from the markup.
        if (IsLoaded) ShowTab();
        else Pages();
    }

    void Pages()
    {
        static Visibility If(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        QrPage.Visibility = If(TabQr.IsChecked == true);
        CodePage.Visibility = If(TabCode.IsChecked == true);
        KnownPage.Visibility = If(TabKnown.IsChecked == true);
        ConnectButton.IsDefault = TabKnown.IsChecked == true;
        PairButton.IsDefault = TabCode.IsChecked == true;
    }

    void ShowTab()
    {
        Pages();
        // What was said belongs to the tab that was left.
        StopScanning();
        Say("", "Text");
        if (TabQr.IsChecked == true) { TabQr.Focus(); Scan(); }
        else if (TabCode.IsChecked == true) PairAddress.Focus();
        else Address.Focus();
    }

    async void KnownClicked(object sender, RoutedEventArgs e)
    {
        var address = (string)((Button)sender).CommandParameter;
        var host = address[..Math.Max(address.LastIndexOf(':'), 0)];
        StopScanning();
        using var cts = scanning = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        Busy(true);
        Say(L.T("Connecting to {0}…", host), "Text");
        string now = null;
        try
        {
            async Task<string> Listed() => Reconnect.Listed(address, (await Adb.Devices()).Where(d => d.State != "offline").Select(d => d.Serial), (await Adb.Run(cts.Token, "mdns", "services")).Out);
            // There already, or else looked for on its old port and on new ones. Meanwhile adb may have found it by itself.
            now = await Listed() ?? await Reconnect.Back(address, true, cts.Token) ?? await Listed();
            // A TV asks for permission each time unless told not to, and the search above only takes one that does not ask.
            if (now == null && address.EndsWith(":5555"))
            {
                await Adb.Wireless("connected to", "connect", address);
                now = address;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or System.ComponentModel.Win32Exception) { }
        finally { Busy(false); }
        if (scanning != cts) return;
        scanning = null;
        if (now == null) { Say(L.T("Could not reach {0}. Turn on Wireless debugging on the device, or type its address below.", host), "DangerInk"); return; }
        // Only an address can be connected to again later.
        (Connected, Serial) = (now.Contains(':') ? now : address, now);
        if (IsVisible) DialogResult = true;
    }

    async void ConnectClicked(object sender, RoutedEventArgs e)
    {
        if (!Filled(Address)) return;
        // Their messages share one line, and only one of them can be what the user is doing now.
        StopScanning();
        var address = Adb.WithPort(Address.Text.Trim());
        if (!await Try(L.T("Connecting to {0}…", address), "connected to", "connect", address) || !IsVisible) return;
        Connected = address;
        DialogResult = true;
    }

    async void PairClicked(object sender, RoutedEventArgs e)
    {
        if (!Filled(PairAddress) || !Filled(Code)) return;
        var address = PairAddress.Text.Trim();
        if (await Try(L.T("Pairing…"), "Successfully paired", "pair", address, Code.Text.Trim()))
            AskPort(address[..Math.Max(address.LastIndexOf(':'), 0)], L.T("Paired. If the device does not appear by itself, connect with the address on the main Wireless debugging screen."));
    }

    /// <summary>Paired: the port to connect to is all that is left to type, and that is on another tab.</summary>
    void AskPort(string host, string text)
    {
        TabKnown.IsChecked = true;
        Say(text, "Text");
        Address.Text = host + ":";
        Address.Focus();
        Address.CaretIndex = Address.Text.Length;
    }

    // The wait for a scan, until it is over or something else takes its place.
    CancellationTokenSource scanning;

    void StopScanning()
    {
        var old = scanning;
        scanning = null;
        old?.Cancel();
    }

    void QrClicked(object sender, RoutedEventArgs e) => Scan();

    /// <summary>Shows a code and waits for a device to read it: it then announces itself on the network, and is paired with the code's password.</summary>
    async void Scan()
    {
        using var cts = scanning = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        const string Letters = "abcdefghijkmnpqrstuvwxyz23456789";
        var name = "quack-" + RandomNumberGenerator.GetString(Letters, 8);
        var password = RandomNumberGenerator.GetString(Letters, 12);
        QrImage.Source = Picture(Adb.PairingCode(name, password));
        QrPanel.Visibility = Visibility.Visible;
        QrButton.Visibility = Visibility.Collapsed;
        Say(L.T("Waiting for the device to scan the code…"), "Text");
        string paired = null;
        try
        {
            string address = null;
            while (address == null)
            {
                await Task.Delay(1000, cts.Token);
                var (code, o, err) = await Adb.Run(cts.Token, "mdns", "services");
                cts.Token.ThrowIfCancellationRequested();
                // An old adb cannot look for devices: say so now, not that nobody scanned the code.
                if (code != 0) throw new IOException((err + o).Trim());
                address = Adb.PairingAddress(o, name);
            }
            // Scanned: from here the time is for pairing and connecting.
            cts.CancelAfter(TimeSpan.FromMinutes(1));
            if (await Try(L.T("Pairing…"), "Successfully paired", "pair", address, password))
            {
                paired = address[..address.LastIndexOf(':')];
                await ConnectPaired(paired, cts.Token);
            }
        }
        catch (OperationCanceledException) { if (scanning == cts) Say(L.T("No device scanned the code. Show a new one."), "DangerInk"); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { if (scanning == cts) Say(ex.Message, "DangerInk"); }
        // A newer code has taken the place of this one: leave it alone.
        if (scanning != cts && scanning != null) return;
        QrPanel.Visibility = Visibility.Collapsed;
        QrButton.Visibility = Visibility.Visible;
        if (scanning != cts) return;
        scanning = null;
        if (paired == null || Connected != null) return;
        // Whatever went wrong after pairing, out of time included.
        AskPort(paired, L.T("Paired. To connect, type the port after the colon. It is shown on the Wireless debugging screen."));
    }

    /// <summary>Paired is not yet connected, and not every device appears by itself: finds where it listens and connects.</summary>
    async Task ConnectPaired(string host, CancellationToken ct)
    {
        Say(L.T("Connecting to {0}…", host), "Text");
        // Asked once: looking for the port is quicker than waiting for a device to announce itself.
        if (Adb.ConnectAddress((await Adb.Run(ct, "mdns", "services")).Out, host) is { } found && await Connect(found)) return;
        // Some phones never answer the search: look for the open port on the address it paired from.
        // Only a local one: the address comes from the network, and no other computer should be searched.
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && Adb.IsLocal(ip))
        {
            // Twice: a phone saving power can miss a whole batch.
            for (var pass = 0; pass < 2; pass++)
            {
                Say(L.T("Looking for the port on {0}…", host), "Text");
                // Android picks the port at random from this range.
                foreach (var port in await Task.Run(() => Adb.OpenPorts(ip, 30000, 60999, ct), ct))
                {
                    ct.ThrowIfCancellationRequested();
                    if (await Connect(host + ":" + port)) return;
                    // Or it stays in the device list, offline. Also when the window was closed meanwhile.
                    await Adb.Run(default, "disconnect", host + ":" + port);
                }
            }
        }
    }

    /// <summary>Connects and closes the window, or says why not.</summary>
    async Task<bool> Connect(string address)
    {
        if (!await Try(L.T("Connecting to {0}…", address), "connected to", "connect", address)) return false;
        Connected = address;
        if (IsVisible) DialogResult = true;
        return true;
    }

    internal static BitmapImage Picture(string text)
    {
        using var data = QRCodeGenerator.GenerateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = new MemoryStream(new PngByteQRCode(data).GetGraphic(8));
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        return image;
    }

    bool Filled(TextBox box)
    {
        if (box.Text.Trim().Length > 0) return true;
        Say(box == Code ? L.T("Fill in the pairing code.") : L.T("Fill in the IP address and port, for example 192.168.1.20:37000."), "DangerInk");
        box.Focus();
        return false;
    }

    async Task<bool> Try(string doing, string success, params string[] args)
    {
        Busy(true);
        // This cannot be stopped halfway, and what it says must not land on another tab.
        Tabs.IsEnabled = false;
        Say(doing, "Text");
        try { await Adb.Wireless(success, args); return true; }
        catch (Exception ex) { Say(ex.Message, "DangerInk"); return false; }
        finally { Busy(false); Tabs.IsEnabled = true; }
    }

    void Busy(bool on) => ConnectButton.IsEnabled = PairButton.IsEnabled = QrButton.IsEnabled = Known.IsEnabled = !on;

    void Say(string text, string brush)
    {
        Result.Text = text;
        Result.SetResourceReference(ForegroundProperty, brush);
    }
}
