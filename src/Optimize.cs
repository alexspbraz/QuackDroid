using System.Globalization;
using System.Text.RegularExpressions;

namespace QuackDroid;

/// <param name="Loses">What stops working without it; null when nothing is missed, empty when the name says it.</param>
/// <param name="Why">For one that loses nothing: why it can go.</param>
/// <param name="OwnData">Holds what the user made: it is turned off or left, never removed.</param>
record Bloat(string Package, string Name, string Loses = null, string Why = null, bool OwnData = false);

/// <param name="Present">Listed apps that are on and can be turned off.</param>
/// <param name="Off">Listed apps that are off, or removed, and can be brought back.</param>
/// <param name="Speed">The animation scale, 1 when never set; empty when the three differ.</param>
/// <param name="DnsMode">Android's private_dns_mode, and Dns the name set with it; "null" when never set.</param>
record Phone(string Brand, int Sdk, string Speed, List<Bloat> Present, List<Bloat> Off, HashSet<string> Installed, string DnsMode = "null", string Dns = "null")
{
    /// <summary>The provider the device is held to; null when it chooses by itself.</summary>
    public string Provider => DnsMode == "hostname" ? Dns : null;
}

/// <summary>Turns preinstalled apps off, in a way that can always be taken back, and two tweaks that do something.</summary>
static class Optimize
{
    // Picked by hand; package facts from Universal Android Debloater Next Generation (GPL-3.0).
    // Never here: launchers, keyboards, phone, messages, camera, gallery, account, find-my-device, security, anything others need.
    static Bloat Ads(string package, string name) => new(package, name, Why: L.T("Ads"));
    static Bloat Data(string package, string name) => new(package, name, Why: L.T("Usage tracking"));
    static Bloat Installer(string package, string name) => new(package, name, Why: L.T("Installs sponsored apps"));
    static Bloat Service(string package, string name) => new(package, name, Why: L.T("Background service"));
    static Bloat Extra(string package, string name) => new(package, name, Why: L.T("Tips or shop demo"));

    static List<Bloat> Common() =>
    [
        new("com.facebook.katana", "Facebook", ""),
        Service("com.facebook.appmanager", "Facebook App Manager"),
        Service("com.facebook.services", "Facebook Services"),
        Service("com.facebook.system", "Facebook Installer"),
        Service("com.netflix.partner.activation", "Netflix Activation"),
        new("com.netflix.mediaclient", "Netflix", ""),
        new("com.linkedin.android", "LinkedIn", ""),
        new("com.microsoft.skydrive", "OneDrive", L.T("OneDrive backup and files")),
        new("com.microsoft.appmanager", "Link to Windows", L.T("Linking the phone to a Windows PC")),
        new("com.google.android.videos", "Google TV", L.T("Films bought from Google")),
        new("com.google.android.apps.tachyon", "Google Meet", L.T("Meet video calls")),
        new("com.google.android.youtube", "YouTube", ""),
        new("com.google.android.apps.youtube.music", "YouTube Music", ""),
        new("com.google.android.apps.magazines", "Google News", ""),
        new("com.google.android.apps.fitness", "Google Fit", "", OwnData: true),
        new("com.google.android.apps.subscriptions.red", "Google One", ""),
        new("com.google.android.apps.chromecast.app", "Google Home", ""),
    ];

    static List<Bloat> Xiaomi() =>
    [
        Ads("com.miui.msa.global", "MSA (system ads)"),
        Ads("com.miui.systemAdSolution", "MIUI ad service"),
        Data("com.miui.analytics", "MIUI Analytics"),
        Data("com.miui.daemon", "MIUI Daemon"),
        Data("com.miui.bugreport", "Mi Feedback"),
        Data("com.miui.miservice", "Services & feedback"),
        Ads("com.micredit.in", "Mi Credit"),
        new("com.xiaomi.mipicks", "GetApps", L.T("App store")),
        new("com.miui.hybrid", "Quick Apps", L.T("Apps that run without installing")),
        new("com.miui.android.fashiongallery", "Wallpaper Carousel", L.T("Changing lock screen pictures")),
        new("com.miui.yellowpage", "Yellow Pages", L.T("Business phone numbers from Xiaomi")),
        new("com.miui.cleaner", "Cleaner", ""),
        new("com.mi.globalbrowser", "Mi Browser", L.T("Web browser")),
        new("com.xiaomi.midrop", "ShareMe", L.T("Sharing files with other phones")),
        new("com.miui.videoplayer", "Mi Video", L.T("Video player")),
        new("com.miui.player", "Mi Music", L.T("Music player")),
        new("com.miui.notes", "Notes", L.T("Notes kept in this app"), OwnData: true),
        new("com.miui.calculator", L.T("Calculator"), ""),
        new("com.miui.compass", "Compass", ""),
        new("com.miui.fm", "FM Radio", ""),
        new("com.miui.screenrecorder", L.T("Screen Recorder"), L.T("Recording the screen on the phone")),
        new("com.xiaomi.scanner", "Scanner", L.T("Scanning codes and documents")),
    ];

    static List<Bloat> Samsung() =>
    [
        Installer("com.aura.oobe.samsung.gl", "AppCloud"),
        Installer("com.dti.samsung", "Mobile Services Manager"),
        Installer("com.samsung.android.app.omcagent", "Recommended Apps"),
        Installer("com.samsung.android.mapsagent", "App recommendations"),
        Data("com.samsung.android.rubin.app", "Customization Service"),
        Extra("com.samsung.android.app.tips", "Tips"),
        new("com.samsung.android.game.gamehome", "Game Launcher", L.T("Game mode")),
        new("com.samsung.android.arzone", "AR Zone", L.T("Camera effects")),
        new("com.samsung.android.aremoji", "AR Emoji", L.T("Camera effects")),
        new("com.samsung.android.kidsinstaller", "Samsung Kids installer", L.T("Setting up Samsung Kids")),
        new("com.sec.android.app.sbrowser", "Samsung Internet", L.T("Web browser")),
        new("com.samsung.android.bixby.agent", "Bixby", L.T("Bixby assistant")),
        new("com.samsung.android.bixby.wakeup", "Bixby wake-up", L.T("Waking Bixby by voice")),
        new("com.samsung.android.visionintelligence", "Bixby Vision", L.T("Recognising things with the camera")),
        new("com.samsung.android.app.spage", "Samsung Free", L.T("News page left of the home screen")),
        new("com.sec.android.app.shealth", "Samsung Health", L.T("Step and health tracking"), OwnData: true),
        new("com.samsung.android.voc", "Samsung Members", L.T("Samsung support and diagnostics")),
    ];

    static List<Bloat> Oppo() =>
    [
        Ads("com.opos.ads", "Ad service"),
        Ads("com.opos.cs", "Hot Apps"),
        Ads("com.oplus.commercial", "Commercial service"),
        Data("com.oplus.statistics.rom", "User Experience Program"),
        new("com.heytap.pictorial", "Lock Screen Magazine", L.T("Changing lock screen pictures")),
        new("com.heytap.browser", "HeyTap Browser", L.T("Web browser")),
        new("com.nearme.browser", "Browser", L.T("Web browser")),
        new("com.heytap.market", "App Market", L.T("App store")),
        new("com.oppo.market", "OPPO App Market", L.T("App store")),
        new("com.heytap.cloud", "HeyTap Cloud", L.T("Cloud backup from the maker")),
        new("com.heytap.music", "Music", L.T("Music player")),
        new("com.coloros.video", "Video", L.T("Video player")),
        new("com.oplus.games", "Games", L.T("Game mode")),
        new("com.coloros.gamespace", "Game Space", L.T("Game mode")),
        new("com.coloros.compass2", "Compass", ""),
        new("com.oneplus.brickmode", "Zen Mode", ""),
    ];

    static List<Bloat> Motorola() =>
    [
        Installer("com.dti.motorola", "Mobile Services Manager"),
        Installer("com.aura.oobe.motorola", "AppCloud"),
        Installer("com.motorola.brapps", "Motorola Apps"),
        Ads("com.motorola.ccc.notification", "Motorola Notifications"),
        Extra("com.motorola.demo", L.T("Demo mode")),
        new("com.motorola.genie", "Device Help", L.T("Motorola help and hardware checks")),
        new("com.motorola.help", "Moto Help", L.T("Motorola help and hardware checks")),
        new("com.motorola.gamemode", "Gametime", L.T("Game mode")),
        new("com.motorola.fmplayer", "FM Radio", ""),
    ];

    // vivo, Huawei and the rest: never here are phone, contacts, gallery, keyboards, find-my-phone, security, push or account services.
    static List<Bloat> Vivo() =>
    [
        Ads("com.vivo.cota", "Recommendations"),
        Data("com.bbk.iqoo.logsystem", "User Experience Service"),
        Data("com.vivo.feedback", "Feedback"),
        Data("com.vivo.nps", "Experience survey"),
        Extra("com.vivo.demovideo", "Demo video"),
        Extra("com.vivo.space", "vivo website"),
        Extra("com.iqoo.website", "iQOO website"),
        new("com.vivo.appstore", "V-Appstore", L.T("App store")),
        new("com.vivo.browser", "vivo Browser", L.T("Web browser")),
        new("com.vivo.magazine", "Lock Screen Poster", L.T("Changing lock screen pictures")),
        new("com.vivo.easyshare", "EasyShare", L.T("Sharing files with other phones")),
        new("com.bbk.cloud", "vivoCloud", L.T("Cloud backup from the maker")),
        new("com.vivo.voicewakeup", "Voice wake-up", L.T("Voice assistant")),
        new("com.vivo.compass", "Compass", ""),
        new("com.vivo.weather", L.T("Weather"), ""),
    ];

    static List<Bloat> Huawei() =>
    [
        Data("com.huawei.bd", "User Experience"),
        Data("com.huawei.betaclub", "BetaClub"),
        Ads("com.huawei.mycenter", "Member Center"),
        Ads("com.huawei.hwsearch", "Petal Search widget"),
        Extra("com.huawei.tips", "Tips"),
        Extra("com.huawei.android.tips", "Tips"),
        Extra("com.huawei.userguide", "User Guide"),
        new("com.hihonor.appmarket", "HONOR App Market", L.T("App store")),
        new("com.huawei.browser", "Huawei Browser", L.T("Web browser")),
        new("com.huawei.music", "Huawei Music", L.T("Music player")),
        new("com.huawei.himovie.overseas", "Huawei Video", L.T("Video player")),
        new("com.huawei.gameassistant", "Game Suite", L.T("Game mode")),
        new("com.hihonor.gameassistant", "Game Suite", L.T("Game mode")),
        new("com.huawei.magazine", "Magazine unlock", L.T("Changing lock screen pictures")),
        new("com.hihonor.magazine", "Magazine unlock", L.T("Changing lock screen pictures")),
        new("com.huawei.hicloud", "Huawei Cloud", L.T("Cloud backup from the maker")),
        new("com.huawei.vassistant", "HiVoice", L.T("Voice assistant")),
        new("com.huawei.intelligent", "Huawei Assistant", L.T("News page left of the home screen")),
        new("com.huawei.health", "Huawei Health", L.T("Step and health tracking"), OwnData: true),
        new("com.hihonor.notepad", "Notepad", L.T("Notes kept in this app"), OwnData: true),
        new("com.hihonor.calculator", L.T("Calculator"), ""),
        new("com.hihonor.compass", "Compass", ""),
        new("com.huawei.compass", "Compass", ""),
        new("com.hihonor.android.fmradio", "FM Radio", ""),
    ];

    static List<Bloat> Transsion() =>
    [
        Data("com.transsion.trancare", "Trancare"),
        Data("com.transsion.statisticalsales", "Sales Statistics"),
        Data("com.transsion.stasticalsales", "Sales Statistics"),
        Ads("net.bat.store", "AHA Games"),
        Ads("com.transsnet.moreplus", "More+"),
        Installer("com.transsnet.store", "Palm Store"),
        Extra("com.transsion.tips", "Tips"),
        new("com.transsion.phoenix", "Phoenix Browser", L.T("Web browser")),
        new("com.talpa.hibrowser", "Hi Browser", L.T("Web browser")),
        new("com.transsion.magazineservice.hios", "Lock screen magazine", L.T("Changing lock screen pictures")),
        new("com.transsion.magazineservice.xos", "Lock screen magazine", L.T("Changing lock screen pictures")),
        new("com.transsion.aivoiceassistant", "Folax", L.T("Voice assistant")),
        new("com.transsion.magicshow", "Video player", ""),
        new("com.infinix.xshare", "XShare", L.T("Sharing files with other phones")),
        new("com.transsion.phonemaster", "Phone Master", ""),
        new("com.transsion.calculator", L.T("Calculator"), ""),
    ];

    static List<Bloat> Sony() =>
    [
        Data("com.sonymobile.anondata", "Usage statistics"),
        Data("com.sonyericsson.idd.agent", "Usage statistics"),
        Data("com.sonymobile.advancedlogging", "Advanced Logging"),
        Data("com.sonymobile.indeviceintelligence", "Xperia Intelligence"),
        Extra("com.sonymobile.retaildemo", "Retail demo"),
        Extra("com.sonymobile.getmore.client", "Xperia Tips"),
        Extra("com.sonyericsson.xhs", "Xperia Lounge"),
        new("com.sonymobile.xperiaweather", L.T("Weather"), ""),
        new("com.sonymobile.xperiatransfermobile", "Xperia Transfer", L.T("Sharing files with other phones")),
        new("com.sonyericsson.fmradio", "FM Radio", ""),
    ];

    static List<Bloat> Asus() =>
    [
        Data("com.asus.loguploader", "Log Tool"),
        Data("com.asus.userfeedback", "ZenUI Help"),
        Data("com.asus.openbeta2", "Beta program"),
        Data("com.asus.sysmonitor", "Device Health"),
        Extra("com.asus.tips", "Tips"),
        Extra("com.asus.livedemoservice", L.T("Demo mode")),
        new("com.asus.weathertime", "ASUS Weather", ""),
        new("com.asus.calculator", L.T("Calculator"), ""),
        new("com.asus.soundrecorder", "Sound Recorder", ""),
        new("com.asus.ia.asusapp", "MyASUS", L.T("Support from the maker")),
    ];

    static List<Bloat> Pixel() =>
    [
        Extra("com.google.android.apps.tips", "Pixel Tips"),
        new("com.google.android.apps.recorder", "Recorder", "", OwnData: true),
    ];

    static List<Bloat> Lg() =>
    [
        Data("com.lge.mlt", "LG MLT"),
        Data("com.lge.myplace", "My Place"),
        Extra("com.lge.qhelp", "Quick Help"),
        new("com.lge.lgworld", "LG SmartWorld", L.T("App store")),
        new("com.lge.music", "Music", L.T("Music player")),
        new("com.lge.videoplayer", "Video", L.T("Video player")),
        new("com.lge.email", "LG Email", "", OwnData: true),
        new("com.lge.qmemoplus", "QuickMemo+", L.T("Notes kept in this app"), OwnData: true),
        new("com.lge.lifetracker", "LG Health", L.T("Step and health tracking"), OwnData: true),
        new("com.lge.fmradio", "FM Radio", ""),
        new("com.lge.hifirecorder", "Audio Recorder", ""),
    ];

    static List<Bloat> Nokia() =>
    [
        Data("com.evenwell.autoregistration", "Auto registration"),
        Data("com.evenwell.nps", "Survey"),
        Data("com.hmdglobal.datago", "Diagnostics"),
        Service("com.evenwell.PowerMonitor", "Power Monitor"),
        Extra("com.evenwell.retaildemoapp", "Retail demo"),
        new("com.hmdglobal.support", "My Phone", L.T("Support from the maker")),
    ];

    static List<Bloat> Tcl() =>
    [
        Installer("com.tct.tctsmartapprecommend", "Smart App Recommend"),
        Extra("com.tct.retaildemo", L.T("Demo mode")),
        Extra("com.tct.usercare", "Support Center"),
        Extra("com.tcl.usercare", "Support Center"),
        new("com.tct.android.browser", "Browser", L.T("Web browser")),
        new("com.tct.contentcenter", "Content panel", L.T("News page left of the home screen")),
        new("com.tct.compass", "Compass", ""),
    ];

    static List<Bloat> Lenovo() =>
    [
        Data("com.zui.userexperience", "User Experience"),
        Data("com.zui.bugtogo", "Bug reports"),
        new("com.lenovo.leos.appstore", "Lenovo App Store", L.T("App store")),
        new("com.zui.browser", "Lenovo Browser", L.T("Web browser")),
        new("com.lenovo.leos.cloud.sync", "SYNCit", L.T("Cloud backup from the maker")),
        new("com.lenovo.levoice.trigger", "Voice wake-up", L.T("Voice assistant")),
    ];

    static List<Bloat> Zte() =>
    [
        Data("cn.nubia.owlsystem", "Data collection"),
        Ads("cn.nubia.identity", "Recommendations"),
        new("cn.nubia.neostore", "App Store", L.T("App store")),
        new("cn.nubia.browser", "nubia Browser", L.T("Web browser")),
        new("cn.nubia.hybrid", "Quick Apps", L.T("Apps that run without installing")),
        new("cn.nubia.cloud", "nubia Cloud", L.T("Cloud backup from the maker")),
        new("com.zte.videoplayer", "Video Player", L.T("Video player")),
        new("com.zte.assistant", "Voice Assistant", L.T("Voice assistant")),
        new("com.zte.weather", L.T("Weather"), ""),
    ];

    // A TV gets this list alone, whoever made it. Never here: home screens (but see the guard in Parse), remote pairing, setup, casting.
    static List<Bloat> Tv() =>
    [
        Data("com.miui.tv.analytics", "Mi TV Analytics"),
        Data("com.google.android.tv.bugreportsender", "Bug Report Sender"),
        Data("com.google.android.feedback", "Google Feedback"),
        Ads("com.sony.dtv.promos", "Sony promotions"),
        Ads("com.sony.dtv.sonyselect", "Sony Select"),
        Extra("com.sony.dtv.smarthelp", "Sony help"),
        new("com.netflix.ninja", "Netflix", ""),
        new("com.amazon.amazonvideo.livingroom", "Prime Video", ""),
        new("com.google.android.youtube.tv", "YouTube", ""),
        new("com.google.android.youtube.tvmusic", "YouTube Music", ""),
        new("com.apple.atve.androidtv.appletv", "Apple TV", ""),
        new("com.apple.atve.sony.appletv", "Apple TV", ""),
        new("com.google.android.videos", "Google TV", L.T("Films bought from Google")),
        new("com.google.android.play.games", "Play Games", L.T("Game achievements and saves")),
        new("com.google.android.backdrop", "Backdrop", L.T("Screensaver")),
        new("com.google.android.apps.tv.dreamx", "Ambient Mode", L.T("Screensaver")),
        new("com.mitv.tvhome.atv", "PatchWall", L.T("Xiaomi home screen")),
        new("com.mitv.tvhome.michannel", "Mi Channel", L.T("Xiaomi’s channel of suggestions")),
    ];

    /// <summary>The brand whose list fits, or null.</summary>
    public static string BrandOf(string manufacturer, string brand) => (manufacturer + " " + brand).ToLowerInvariant() switch
    {
        var s when Regex.IsMatch(s, "xiaomi|redmi|poco") => "Xiaomi",
        var s when s.Contains("samsung") => "Samsung",
        var s when Regex.IsMatch(s, "oppo|realme|oneplus") => "Oppo / Realme / OnePlus",
        var s when s.Contains("motorola") => "Motorola",
        var s when Regex.IsMatch(s, "vivo|iqoo") => "vivo / iQOO",
        var s when Regex.IsMatch(s, "huawei|honor") => "Huawei / Honor",
        var s when Regex.IsMatch(s, @"tecno|infinix|transsion|\bitel\b") => "Tecno / Infinix / itel",
        var s when s.Contains("sony") => "Sony",
        var s when s.Contains("asus") => "Asus",
        var s when s == "google google" => "Google Pixel",
        var s when Regex.IsMatch(s, @"\b(lge|lg)\b") => "LG",
        var s when Regex.IsMatch(s, "nokia|hmd") => "Nokia",
        var s when Regex.IsMatch(s, "tcl|alcatel") => "TCL / Alcatel",
        var s when s.Contains("lenovo") => "Lenovo",
        var s when Regex.IsMatch(s, "zte|nubia") => "ZTE / nubia",
        _ => null,
    };

    public static List<Bloat> ListFor(string brand) =>
    [
        .. brand switch { "Android TV" => Tv(), "Xiaomi" => Xiaomi(), "Samsung" => Samsung(), "Oppo / Realme / OnePlus" => Oppo(), "Motorola" => Motorola(),
            "vivo / iQOO" => Vivo(), "Huawei / Honor" => Huawei(), "Tecno / Infinix / itel" => Transsion(), "Sony" => Sony(), "Asus" => Asus(),
            "Google Pixel" => Pixel(), "LG" => Lg(), "Nokia" => Nokia(), "TCL / Alcatel" => Tcl(), "Lenovo" => Lenovo(), "ZTE / nubia" => Zte(), _ => [] },
        .. brand == "Android TV" ? [] : Common(),
    ];

    static readonly string[] Scales = ["window_animation_scale", "transition_animation_scale", "animator_duration_scale"];

    /// <summary>One value for the three: "" when they differ. Never set means 1.</summary>
    static string Speed(IEnumerable<string> scales)
    {
        var all = scales.Select(s => s.Trim() is "null" or "" ? "1"
            : double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v.ToString(CultureInfo.InvariantCulture) : s.Trim()).Distinct().ToList();
        return all.Count == 1 ? all[0] : "";
    }

    public static string ReadCommand => "getprop ro.product.brand; getprop ro.product.manufacturer; getprop ro.build.version.sdk; " + string.Concat(Scales.Select(k => $"settings get global {k}; "))
        + "settings get global private_dns_mode; settings get global private_dns_specifier; echo \"tv=$(pm list features | grep -c android.software.leanback)\"; "
        + "echo \"home=$(cmd package resolve-activity --brief -a android.intent.action.MAIN -c android.intent.category.HOME 2>/dev/null | tail -n 1)\"; "
        + "echo ==all; pm list packages --user 0 -u; echo ==in; pm list packages --user 0; echo ==off; pm list packages --user 0 -d";

    public static Phone Parse(string text)
    {
        var parts = Regex.Split(text.Replace("\r", ""), @"^==\w+\n", RegexOptions.Multiline);
        HashSet<string> Set(int i) => [.. Apps.Parse(parts[i]).Select(a => a.Package)];
        // An empty list means the device did not say, not that there is nothing on it.
        if (parts.Length != 4 || parts[0].Split('\n') is not [var brand, var manufacturer, var sdk, var window, var transition, var animator, var dnsMode, var dns, var tv, var home, ..] || Set(2).Count == 0)
            throw new IOException(L.T("The app list could not be read."));
        var (all, installed, off) = (Set(1), Set(2), Set(3));
        var name = tv is "tv=0" or "tv=" ? BrandOf(manufacturer, brand) : "Android TV";
        // The home screen in use is never offered, whatever the list says.
        var known = home.Contains('/') && !home.StartsWith("home=android/");
        var list = ListFor(name).Where(b => known ? !home.StartsWith("home=" + b.Package + "/") : b.Package != "com.mitv.tvhome.atv").ToList();
        return new(name, int.TryParse(sdk, out var n) ? n : 0, Speed([window, transition, animator]),
            [.. list.Where(b => installed.Contains(b.Package) && !off.Contains(b.Package))],
            [.. list.Where(b => off.Contains(b.Package) || all.Contains(b.Package) && !installed.Contains(b.Package))],
            installed, dnsMode.Trim(), dns.Trim());
    }

    public static async Task<Phone> Read(string serial, CancellationToken ct) => Parse(await Adb.Quick(serial, ReadCommand, ct));

    static async Task<(bool Ok, string Said)> Do(string serial, string command, string success, CancellationToken ct = default)
    {
        // Changes to apps are never cancelled halfway; a device that dropped off must not hold the window forever.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            var (_, o, e) = await Adb.Run(limit.Token, "-s", serial, "shell", command);
            return ((o + e).Contains(success), (e + o).Trim());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException(L.T("The device is not answering.")); }
    }

    static void Listed(string package)
    {
        if (!Apps.ValidPackage(package)) throw new IOException(L.T("That is not a package name."));
    }

    /// <summary>Only a real "no" from the device: a lost connection must never lead to a removal.</summary>
    public static bool Refusal(string said) => said.Contains("SecurityException") || said.Contains("Cannot disable") || said.StartsWith("Failure [");

    /// <summary>The device answered and said no: the next app can still be tried.</summary>
    public class NotAllowed(string message) : IOException(message);

    /// <summary>Turns the app off. Where the maker refuses that, removes a preinstalled app for this user and keeps its files.
    /// Before Android 11 such a removal deletes the data (and Android 7 cannot undo it), so there it is never done.
    /// An app the user installed is never removed: nothing would be left to restore it from.</summary>
    public static async Task Remove(string serial, Bloat app, int sdk)
    {
        var package = app.Package;
        Listed(package);
        var (ok, said) = await Do(serial, "pm disable-user --user 0 " + package, "new state: disabled");
        if (!ok && sdk >= 30 && !app.OwnData && Refusal(said)
            && Apps.Parse((await Do(serial, "pm list packages --user 0 -s", "")).Said).Any(a => a.Package == package))
            (ok, said) = await Do(serial, "pm uninstall -k --user 0 " + package, "Success");
        if (ok) return;
        var why = $"{package}: {(Refusal(said) ? L.T("the device does not allow this.") + " " : "")}{said.Split('\n')[0]}";
        throw Refusal(said) ? new NotAllowed(why) : new IOException(why);
    }

    /// <summary>One refusal does not end the list; a device that is gone does.</summary>
    /// <param name="refused">Gets the apps the device would not let go of: the caller keeps them when the list is stopped.</param>
    public static async Task RemoveAll(string serial, IReadOnlyList<Bloat> apps, int sdk, List<Bloat> refused, Action<Bloat, int> next, CancellationToken ct)
    {
        for (var i = 0; i < apps.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            next(apps[i], i);
            try { await Remove(serial, apps[i], sdk); }
            catch (NotAllowed) { refused.Add(apps[i]); }
        }
    }

    public static async Task Restore(string serial, string package, bool installed, CancellationToken ct = default)
    {
        Listed(package);
        if (!installed)
        {
            var (back, why) = await Do(serial, "cmd package install-existing --user 0 " + package, "installed for user", ct);
            if (!back) throw new IOException($"{package}: {why}");
        }
        var (ok, said) = await Do(serial, "pm enable --user 0 " + package, "new state: enabled", ct);
        // One that was removed is back by now; the maker that refused to turn it off may refuse this too.
        if (!ok && installed) throw new IOException($"{package}: {(Refusal(said) ? L.T("the device does not allow turning it on from the PC.") + " " : "")}{said.Split('\n')[0]}");
    }

    public static async Task SetSpeed(string serial, string value, CancellationToken ct = default)
    {
        if (value is not ("0" or "0.5" or "1")) throw new ArgumentOutOfRangeException(nameof(value));
        var command = string.Join(" && ", Scales.Select(k => $"settings put global {k} {value}"));
        var (ok, said) = await Do(serial, command + " && echo done", "done", ct);
        if (!ok) throw new IOException(said.Contains("SECURE_SETTINGS")
            ? L.T("The device refused. On Xiaomi, turn on “USB debugging (Security settings)” in Developer options.")
            : said.Split('\n')[0]);
    }

    public const string AdBlocker = "dns.adguard-dns.com";
    const string Armed = "/data/local/tmp/.quack-dns";
    const string Before = "/data/local/tmp/.quack-dns-before";

    /// <summary>Holds the device to the ad-blocking DNS, or lets it choose again. A network that blocks it would leave the device
    /// without any names, and some have no menu to undo that: so a lookup is tried, and what was there comes back when it fails.</summary>
    public static async Task BlockAds(string serial, bool on, Phone before, CancellationToken ct = default)
    {
        async Task Send(string command, CancellationToken stop)
        {
            var (ok, said) = await Do(serial, command + " && echo done", "done", stop);
            if (!ok) throw new IOException(said.Contains("SECURE_SETTINGS")
                ? L.T("The device refused. On Xiaomi, turn on “USB debugging (Security settings)” in Developer options.")
                : said.Split('\n')[0]);
        }
        static string Set(string key, string value) => value == "null" || !Regex.IsMatch(value, @"^[A-Za-z0-9._-]+\z")
            ? $"settings delete global {key} >/dev/null" : $"settings put global {key} {value}";
        // Changes are not cancelled: a killed adb leaves the command running, and it could land after what undoes it.
        if (!on)
        {
            // What was set before this app turned it on, if it was this app.
            var (_, was) = await Do(serial, "cat " + Before + " 2>/dev/null", "", default);
            var (mode, name) = was.Split((char[])null, StringSplitOptions.RemoveEmptyEntries) is [var m, var n] && (n != AdBlocker || m != "hostname") ? (m, n) : ("null", "null");
            await Send(Set("private_dns_specifier", name) + " && " + Set("private_dns_mode", mode) + " && rm -f " + Before, default);
            return;
        }
        var restore = Set("private_dns_specifier", before.Dns) + "; " + Set("private_dns_mode", before.DnsMode);
        // The device takes it back by itself after a minute, unless told the lookup worked: the cable may be pulled
        // or the PC sleep before this program can. The token keeps an older timer off a later run.
        var token = Guid.NewGuid().ToString("N");
        var timer = $"echo {token} > {Armed} && {{ setsid sh -c 'sleep 60; [ \"$(cat {Armed})\" = {token} ] && {{ {restore}; rm -f {Armed}; }}' </dev/null >/dev/null 2>&1 & }}";
        var works = false;
        try
        {
            await Send(timer + " && " + Set("private_dns_specifier", AdBlocker) + " && " + Set("private_dns_mode", "hostname"), default);
            // A name never asked before, so the device's cache cannot answer for a DNS that does not work: these two services
            // answer for any label. The first wait lets the device take the setting up.
            // Well inside the minute: a check that ends after the device's own undo would report the old DNS as working.
            using var quick = CancellationTokenSource.CreateLinkedTokenSource(ct);
            quick.CancelAfter(40000);
            try { works = (await Do(serial, "sleep 4; for n in sslip.io nip.io sslip.io nip.io; do ping -c 1 -W 2 q$RANDOM$RANDOM.1.1.1.1.$n 2>&1 | grep -q '^PING' && echo resolved && break; sleep 2; done", "resolved", quick.Token)).Ok; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            if (works) await Send("rm -f " + Armed + ((before.DnsMode + before.Dns).All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') ? $" && echo {before.DnsMode} {before.Dns} > {Before}" : ""), default);
        }
        finally
        {
            // Also after Cancel or a failure halfway.
            if (!works)
                try { await Send(restore + "; rm -f " + Armed, default); }
                catch (IOException) { throw new IOException(L.T("No answer from the device. It will undo the DNS change within a minute.")); }
        }
        if (!works) throw new IOException(L.T("This network can’t reach AdGuard. Nothing changed."));
    }

    /// <summary>Free bytes gained, from "df, trim, df". Null when the device did not say.</summary>
    public static long? Freed(string output)
    {
        var free = Regex.Matches(output, @"^\S+\s+\d+\s+\d+\s+(\d+)\s+\d+%", RegexOptions.Multiline);
        return free.Count == 2 ? Math.Max(0, long.Parse(free[1].Groups[1].Value) - long.Parse(free[0].Groups[1].Value)) * 1024 : null;
    }

    public static async Task<long> ClearCaches(string serial, CancellationToken ct)
    {
        var (_, said) = await Do(serial, "df -k /data | tail -n 1; pm trim-caches 999G; df -k /data | tail -n 1", "", ct);
        if (said.Contains("Exception")) throw new IOException(L.T("This Android version does not allow that from the PC."));
        return Freed(said) ?? throw new IOException(said);
    }
}
