using System.Text.RegularExpressions;

namespace DriveExtractor;

// Languages.tsv has one column per language, in the order of Codes. Rows with {0} also match finished
// messages, so errors and summaries can be translated where they are shown.
internal static class Localizer
{
    public static readonly string[] Codes = ["en", "nl", "de", "fr", "es", "ar", "bn", "zh", "hi", "id", "pt", "ur"];
    public static readonly string[] Names = ["English", "Nederlands", "Deutsch", "Français", "Español", "العربية", "বাংলা", "中文 (简体)", "हिन्दी", "Bahasa Indonesia", "Português", "اردو"];
    public static Dictionary<string, string[]> Catalog { get; } = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Languages.tsv"))
        .Where(row => row.Length > 0).Select(row => row.Split('\t')).ToDictionary(row => row[0]);
    public static int Language { get; set; }
    public static bool RightToLeft => Codes[Language] is "ar" or "ur";

    private static readonly Lazy<(Regex Pattern, string[] Row)[]> templates = new(() => Catalog.Values.Where(row => row[0].Contains("{0}"))
        .OrderByDescending(row => row[0].Length).Select(row => (new Regex("^" +
            Regex.Replace(Regex.Escape(row[0]), @"\\\{(\d)}", "(?<p$1>.+?)") + "$",
            RegexOptions.Singleline | RegexOptions.CultureInvariant), row)).ToArray());

    public static string L(string value)
    {
        if (Language == 0 || string.IsNullOrWhiteSpace(value)) return value;
        if (Catalog.TryGetValue(value, out var row)) return row[Language];
        if (value.Contains('\n')) return string.Join("\n", value.Split('\n').Select(L));
        foreach (var (pattern, template) in templates.Value)
            if (pattern.Match(value) is { Success: true } match)
                return Regex.Replace(template[Language], @"\{(\d)}", m => L(match.Groups["p" + m.Groups[1].Value].Value));
        return value;
    }
}
