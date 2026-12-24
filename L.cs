using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Markup;

namespace QuackDroid;

/// <summary>Translations. The English text is the key; anything missing or wrong stays English.
/// The first argument of T, and the two texts of N, must be plain literals: the self-test collects them.</summary>
static class L
{
    /// <summary>The key that holds the language's own name.</summary>
    public const string NameKey = "_language";
    static Dictionary<string, string> words = [];

    public static string T(string english, params object[] args)
    {
        var text = words.GetValueOrDefault(english, english);
        return args.Length == 0 ? text : string.Format(text, args);
    }

    /// <summary>One or many; the count is {0}.</summary>
    public static string N(long count, string one, string many, params object[] more) => T(count == 1 ? one : many, [count, .. more]);

    /// <summary>Where a translator can try a file without building.</summary>
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuackDroid", "Languages");

    public static void Start(string setting)
    {
        var all = All(Folder);
        Use(Chosen(setting, CultureInfo.CurrentUICulture.Name, all.Keys) is { } tag ? all[tag] : []);
    }

    public static void Use(Dictionary<string, string> file) => words = Usable(file);

    /// <summary>The built-in languages and those in folder, which win.</summary>
    public static Dictionary<string, Dictionary<string, string>> All(string folder)
    {
        Dictionary<string, Dictionary<string, string>> found = new(StringComparer.OrdinalIgnoreCase);
        void Add(string tag, string json)
        {
            if (tag != "template" && Parse(json) is { } file) found[tag] = file;
        }
        var app = Assembly.GetExecutingAssembly();
        foreach (var name in app.GetManifestResourceNames().Where(n => n.StartsWith("Languages/")))
            Add(Path.GetFileNameWithoutExtension(name), Embedded(name));
        string[] files = [];
        try { if (Directory.Exists(folder)) files = Directory.GetFiles(folder, "*.json"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var f in files)
            // One file that cannot be read must not hide the others.
            try { Add(Path.GetFileNameWithoutExtension(f), File.ReadAllText(f)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return found;
    }

    public static string Embedded(string name)
    {
        using var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(name));
        return reader.ReadToEnd();
    }

    /// <summary>null for a broken file.</summary>
    public static Dictionary<string, string> Parse(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json); }
        catch (JsonException) { return null; }
    }

    public static Dictionary<string, string> Usable(Dictionary<string, string> file) =>
        file.Where(x => !string.IsNullOrEmpty(x.Value) && Fits(x.Key, x.Value)).ToDictionary();

    /// <summary>The same placeholders as the English, and nothing string.Format would choke on.</summary>
    public static bool Fits(string english, string text)
    {
        static string Holes(string s) => string.Join(' ', Regex.Matches(s, @"\{[^{}]*\}").Select(m => m.Value).Distinct().Order());
        if (Holes(english) != Holes(text)) return false;
        try { _ = string.Format(text, new object[10]); return true; }
        catch (FormatException) { return false; }
    }

    /// <summary>The language file to use; null for English.</summary>
    /// <param name="setting">"System", "en" or a tag.</param>
    public static string Chosen(string setting, string culture, ICollection<string> tags)
    {
        if (setting == "en") return null;
        static string Language(string tag) => tag.Split('-')[0].ToLowerInvariant();
        bool Is(string tag, string other) => tag.Equals(other, StringComparison.OrdinalIgnoreCase);
        // A chosen file that is gone means the system's language again.
        return tags.FirstOrDefault(t => Is(t, setting ?? "")) ?? tags.FirstOrDefault(t => Is(t, culture))
            ?? tags.Where(t => Language(t) == Language(culture)).OrderBy(t => t.Length).ThenBy(t => t, StringComparer.Ordinal).FirstOrDefault();
    }
}

/// <summary>L.T for XAML.</summary>
public class TExtension(string english) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) => L.T(english);
}
