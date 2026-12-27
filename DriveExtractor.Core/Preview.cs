using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace DriveExtractor.Core;

public record SourceStamp(string Path, long Size, DateTime Changed);
public record OutputItem(int Source, int Index, string Path);
public record Recipe(SourceStamp[] Sources, OutputItem[] Items)
{
    public static Recipe Capture(MergePlan plan, Func<Node, string?>? map = null)
    {
        var items = new List<OutputItem>();
        foreach (var node in plan.FilesBySource.SelectMany(list => list)
                     .Concat(plan.Folders.Where(f => f.Children.Count == 0)))
        {
            string? path = map == null ? node.RelativePath : map(node);
            if (path == null) continue;
            foreach (int source in node.Sources)
                items.Add(new(source, node.Entry?.Index ?? -1, path));
        }
        return new(plan.Archives.Select(a => new SourceStamp(a.Path, a.Size, a.Changed)).ToArray(), items.ToArray());
    }

    public Archive[] Reopen(CancellationToken token)
    {
        return Sources.Select(stamp =>
        {
            var a = Archive.Read(stamp.Path, token, true);
            if (stamp.Size != a.Size || stamp.Changed != a.Changed)
                throw new IOException($"{a.Name} has changed. Import it again.");
            return a;
        }).ToArray();
    }

    public MergePlan Build(IReadOnlyList<Archive> archives)
    {
        var original = archives.Select(a => a.Members.Where(m => !m.Directory).ToDictionary(m => m.Index)).ToArray();
        var lists = archives.Select(_ => new List<Member>()).ToArray();
        foreach (var item in Items)
        {
            var parts = item.Path.Replace('/', '\\').Split('\\');
            if (parts.Length > 256 || parts.Any(Archive.InvalidName))
                throw new InvalidDataException($"Unsupported output path “{item.Path}”. Use a relative Windows path.");
            var entry = item.Index < 0 ? new Member(-1, item.Path, parts, true, 0, 0)
                : original[item.Source][item.Index] with { Parts = parts };
            lists[item.Source].Add(entry);
        }
        return MergePlan.Create(archives.Select((a, i) => a with { Members = lists[i] }).ToArray());
    }
}

public record PartName(string Download, string Series, int? Number);

public static class Preview
{
    // Photos-20260321T105957Z-001.zip, or Photos-20260321T105957Z-1-001.zip in newer downloads.
    private static readonly Regex Part = new(@"^((.+)\d{8}T\d{6}Z)(?:-(\d{1,2}))?(?:-(\d{3,5}))?\.zip$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static PartName? PartOf(string name) => Part.Match(name) is { Success: true } match
        ? new(match.Groups[1].Value, match.Groups[3].Value, match.Groups[4].Success ? int.Parse(match.Groups[4].Value) : null) : null;

    public static string? Download(string name) =>
        Part.Match(name) is { Success: true } match ? match.Groups[1].Value : null;

    public static string JobTitle(string name) => name.StartsWith("takeout-", StringComparison.OrdinalIgnoreCase) ? "Google Takeout" :
        Part.Match(name).Groups[2].Value.TrimEnd('-', '_', ' ') is { Length: > 0 } prefix
            ? prefix : Path.GetFileNameWithoutExtension(name);

    public static IEnumerable<IGrouping<string, Archive>> Groups(IEnumerable<Archive> archives, bool separate) =>
        archives.GroupBy(a => separate ? Download(a.Name) ?? "Other ZIPs" : "All ZIPs", StringComparer.OrdinalIgnoreCase);

    public static MergePlan Map(this MergePlan plan, Func<Node, string?> map) =>
        Recipe.Capture(plan, map).Build(plan.Archives);

    public static MergePlan Exclude(this MergePlan plan, string patterns)
    {
        var rules = patterns.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return rules.Length == 0 ? plan : plan.Map(n => n.RelativePath.Split('\\')
            .Any(part => rules.Any(r => FileSystemName.MatchesSimpleExpression(r, part))) ? null : n.RelativePath);
    }

    public static bool Contains(this Node node, Node descendant) => node == descendant ||
        descendant.RelativePath.StartsWith(node.RelativePath + "\\", StringComparison.OrdinalIgnoreCase);

    public static MergePlan Edit(this MergePlan plan, Node node, string? newPath)
    {
        if (newPath?.Replace('/', '\\').StartsWith(node.RelativePath + "\\", StringComparison.OrdinalIgnoreCase) == true)
            throw new InvalidDataException("A folder cannot be moved inside itself.");
        return plan.Map(n => !node.Contains(n) ? n.RelativePath :
            newPath == null ? null : newPath + n.RelativePath[node.RelativePath.Length..]);
    }

    public static MergePlan Flatten(this MergePlan plan) => plan.Map(n => n.IsFolder ? null : n.Name);

    public static IEnumerable<Node> Leaves(this Node node) =>
        node.Children.Count == 0 ? [node] : node.Children.SelectMany(Leaves);

    public static MergePlan SelectItems(this MergePlan plan, HashSet<Node> leaves, bool drag, HashSet<Node>? folders = null)
    {
        if (!drag) return plan.Map(n => leaves.Contains(n) ? n.RelativePath : null);
        // Emit the highest fully selected subtrees. Give colliding roots distinct names.
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new Dictionary<Node, string>();
        void Visit(Node node)
        {
            if ((node.Children.Count == 0 || folders?.Contains(node) == true) && node.Leaves().All(leaves.Contains))
            {
                string name = UniqueName(node.Name, x => !roots.Add(x));
                foreach (var leaf in node.Leaves())
                    paths.Add(leaf, name + leaf.RelativePath[node.RelativePath.Length..]);
            }
            else foreach (var child in node.Children) Visit(child);
        }
        foreach (var child in plan.Root.Children) Visit(child);
        return plan.Map(n => paths.GetValueOrDefault(n));
    }

    public static string UniqueName(string original, Func<string, bool> used)
    {
        string ext = Archive.PathExtension(original);
        string name = original;
        for (int i = 2; used(name); i++)
        {
            string suffix = $" ({i}){ext}";
            int keep = Math.Min(original.Length - ext.Length, 255 - suffix.Length);
            if (keep > 0 && char.IsHighSurrogate(original[keep - 1])) keep--;
            name = original[..keep] + suffix;
        }
        return name;
    }
}
