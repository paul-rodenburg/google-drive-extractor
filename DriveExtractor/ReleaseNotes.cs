using System.Text.RegularExpressions;

namespace DriveExtractor;

internal sealed record ReleaseNotes(string Version, string Markdown)
{
    // Do not display the zero patch component, but keep meaningful patch numbers.
    public static string DisplayVersion(string number) =>
        System.Version.TryParse(number, out var version) && version.Build == 0 && version.Revision <= 0
            ? version.ToString(2) : number;

    private static readonly Regex Heading = new(
        @"^##[ \t]+(\d+\.\d+(?:\.\d+)?)[ \t]*\r?$", RegexOptions.Multiline);

    public static IEnumerable<ReleaseNotes> ReadHistory(string history, string current)
    {
        var headings = Heading.Matches(history);
        var installed = System.Version.Parse(current);
        if (installed.Build < 0) installed = new(installed.Major, installed.Minor, 0);
        for (int i = 0; i < headings.Count; i++)
        {
            var heading = headings[i];
            string number = heading.Groups[1].Value;
            if (!System.Version.TryParse(number, out var version) || version > installed) continue;
            int start = heading.Index + heading.Length;
            int end = i + 1 < headings.Count ? headings[i + 1].Index : history.Length;
            yield return new(DisplayVersion(number), history[start..end].Trim());
        }
    }
}
