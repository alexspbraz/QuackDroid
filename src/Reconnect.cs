using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;

namespace QuackDroid;

/// <summary>Brings back devices that were connected over the network: their port changes every time wireless debugging starts.</summary>
static class Reconnect
{
    static string Host(string address) => address[..Math.Max(address.LastIndexOf(':'), 0)];

    /// <summary>Two network addresses of one device: only the port differs.</summary>
    public static bool SamePlace(string a, string b) => Host(a).Length > 0 && Host(a) == Host(b);

    /// <summary>The newest first, one for each device's address, five at most.</summary>
    public static List<string> Remember(List<string> saved, string address) =>
        [address, .. saved.Where(a => Host(a) != Host(address)).Take(4)];

    /// <summary>What a settings file may hold, edited by hand or not: one for each device, five at most, and nothing adb could take for an option.</summary>
    public static List<string> Usable(IEnumerable<string> saved) =>
        [.. saved.Where(a => a != null && Host(a).Length > 0 && a[0] != '-' && !a.Any(char.IsWhiteSpace)).DistinctBy(Host).Take(5)];

    /// <summary>The saved addresses with no connected device, whether that one is listed by address or by the name adb found it by.</summary>
    public static List<string> Missing(IEnumerable<string> saved, IReadOnlyCollection<string> serials, string services)
    {
        var there = serials.Where(s => s.Contains(':')).Select(Host).ToHashSet();
        foreach (var line in services.Split('\n'))
            // The name can hold a space: adb adds " (2)" to one it has seen before.
            if (Regex.Match(line.TrimEnd(), @"^(.+?)\s+_adb\S*\s+(\S+:\d+)$") is { Success: true } m && serials.Any(s => s.StartsWith(m.Groups[1].Value + "._adb")))
                there.Add(Host(m.Groups[2].Value));
        return [.. saved.Where(a => Host(a).Length > 0 && !there.Contains(Host(a)))];
    }

    /// <summary>What adb lists the device at this address as: an address, on whatever port, or the name it found it by. Null when it is not there.</summary>
    public static string Listed(string address, IEnumerable<string> serials, string services) => serials.FirstOrDefault(s => Missing([address], [s], services).Count == 0);

    /// <summary>Every entry adb has for this one phone: the serial itself, and the other one when it is listed twice.</summary>
    public static List<string> Entries(string serial, IReadOnlyCollection<string> serials, string services) =>
        [serial, .. Doubles(serials, services).Where(d => d.Address == serial || d.Name == serial).Select(d => d.Address == serial ? d.Name : d.Address)];

    /// <summary>Addresses listed beside the name adb found the same device by: one phone showing twice.</summary>
    public static List<(string Address, string Name)> Doubles(IReadOnlyCollection<string> serials, string services) =>
        [.. from line in services.Split('\n')
            let m = Regex.Match(line.TrimEnd(), @"^(.+?)\s+_adb\S*\s+(\S+:\d+)$")
            where m.Success && serials.Contains(m.Groups[2].Value)
            let name = serials.FirstOrDefault(s => s.StartsWith(m.Groups[1].Value + "._adb"))
            where name != null
            select (m.Groups[2].Value, name)];

    /// <summary>The same, told by the serial number that the name holds. The list adb found the device in can lag behind the connection.</summary>
    /// <param name="numbers">The serial number each address answered with.</param>
    public static List<(string Address, string Name)> ByNumber(IReadOnlyCollection<string> serials, IReadOnlyDictionary<string, string> numbers) =>
        [.. from n in numbers
            where n.Value.Length > 0 && serials.Contains(n.Key)
            let name = serials.FirstOrDefault(s => s.StartsWith($"adb-{n.Value}-", StringComparison.Ordinal) && s.Contains("._adb"))
            where name != null
            select (n.Key, name)];

    static string pairsFor;
    static List<(string Address, string Name)> pairs = [];
    static readonly Dictionary<string, string> numbers = [];

    /// <summary>Doubles, asking adb only when that can have changed: this runs every two seconds.</summary>
    public static async Task<List<(string Address, string Name)>> Pairs(List<Device> found)
    {
        List<string> serials = [.. found.Select(d => d.Serial)];
        // Another device may come back on the same address.
        foreach (var gone in numbers.Keys.Except(serials).ToList()) numbers.Remove(gone);
        if (!serials.Any(s => s.Contains("._adb")) || !serials.Any(s => s.Contains(':'))) return [];
        var now = string.Join('\n', serials.Order());
        using var limit = new CancellationTokenSource(5000);
        try
        {
            if (now != pairsFor || pairs.Count == 0)
            {
                pairs = Doubles(serials, (await Adb.Run(limit.Token, "mdns", "services")).Out);
                pairsFor = now;
            }
            foreach (var d in found.Where(d => d.Ready && d.Serial.Contains(':') && !numbers.ContainsKey(d.Serial) && !pairs.Any(p => p.Address == d.Serial)))
                numbers[d.Serial] = (await Adb.Quick(d.Serial, "getprop ro.serialno", limit.Token)).Trim();
        }
        // Asked again at the next look.
        catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
        return [.. (now == pairsFor ? pairs : []).Union(ByNumber(serials, numbers))];
    }

    /// <summary>One entry for each phone: the one in use if it works, else the name. The other is only hidden, not disconnected:
    /// a copy, a recording or the live screen may be running over it.</summary>
    /// <returns>Also the serial to stay on, which is the same phone's other one if that one was hidden.</returns>
    public static (List<Device> Found, string Prefer) Once(List<Device> found, List<(string Address, string Name)> doubles, string prefer)
    {
        List<Device> left = [.. found];
        foreach (var (address, name) in doubles)
        {
            if (left.Find(d => d.Serial == address) is not { } a || left.Find(d => d.Serial == name) is not { } n) continue;
            var (stays, goes) = n.Ready && (!a.Ready || prefer != address) ? (n, a) : (a, n);
            left.Remove(goes);
            if (prefer == goes.Serial) prefer = stays.Serial;
        }
        return (Adb.Twins(left), prefer);
    }

    // When each host was last searched.
    static readonly Dictionary<string, DateTime> searched = [];

    /// <summary>Connects to the remembered device if it is not there. Null if it is, or if it cannot.</summary>
    /// <param name="dropped">It was there a moment ago, or the app just started: search now, however short ago the last search was.</param>
    public static async Task<string> Back(string address, bool dropped, CancellationToken ct)
    {
        var found = await Adb.Devices();
        var services = (await Adb.Run(ct, "mdns", "services")).Out;
        // adb keeps a dropped device listed as offline, and calls it "already connected".
        var offline = found.Any(d => d.Serial == address && d.State == "offline");
        if (Missing([address], [.. found.Where(d => d.State != "offline").Select(d => d.Serial)], services).Count == 0)
        {
            if (offline) await Disconnect(address);
            return null;
        }
        if (await To(address, offline, dropped, services, ct) is not { } now) return null;
        searched.Remove(Host(address));
        // adb may have found it by name meanwhile: one device, one entry.
        found = await Adb.Devices();
        services = (await Adb.Run(ct, "mdns", "services")).Out;
        if (Missing([now], [.. found.Where(d => d.Ready && d.Serial != now).Select(d => d.Serial)], services).Count > 0) return now;
        await Disconnect(now);
        return null;
    }

    /// <summary>On its old port or a new one.</summary>
    static async Task<string> To(string address, bool offline, bool dropped, string services, CancellationToken ct)
    {
        var host = Host(address);
        // Only a local address is ever searched: no other computer should be.
        var local = IPAddress.TryParse(host.Trim('[', ']'), out var ip) && Adb.IsLocal(ip);
        // Switched off or away: nothing to look for.
        if (local)
            using (var ping = new Ping())
                try { if ((await ping.SendPingAsync(ip, 1000)).Status != IPStatus.Success) return null; }
                catch (PingException) { return null; }
        if (offline) await Disconnect(address);
        if (await Connect(address, ct)) return address;
        if (!local) return null;
        if (Adb.ConnectAddress(services, host) is { } announced && announced != address && await Connect(announced, ct)) return announced;
        // Thousands of attempts: at most once a minute when only coming back to the window.
        if (!dropped && DateTime.Now - searched.GetValueOrDefault(host) < TimeSpan.FromMinutes(1)) return null;
        searched[host] = DateTime.Now;
        foreach (var port in await Task.Run(() => Adb.OpenPorts(ip, 30000, 60999, ct), ct))
            if (await Connect(host + ":" + port, ct)) return host + ":" + port;
        return null;
    }

    /// <summary>Only a device that already trusts this PC counts.</summary>
    static async Task<bool> Connect(string address, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(10000);
        try
        {
            if ((await Adb.Run(limit.Token, "connect", address)).Out.Contains("connected to")) return true;
        }
        catch (OperationCanceledException) { }
        // Or a failed attempt stays in the device list, offline. Also when cancelled.
        await Disconnect(address);
        ct.ThrowIfCancellationRequested();
        return false;
    }

    static async Task Disconnect(string address)
    {
        using var limit = new CancellationTokenSource(5000);
        try { await Adb.Run(limit.Token, "disconnect", address); }
        catch (OperationCanceledException) { }
    }
}
