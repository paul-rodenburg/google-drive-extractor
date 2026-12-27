namespace DriveExtractor.Core;

public sealed class Node(string name, string relativePath, Member? entry = null)
{
    public string Name { get; } = name;
    public string RelativePath { get; } = relativePath;
    public Member? Entry { get; } = entry;
    public bool IsFolder => Entry == null;
    public bool Renamed => Entry != null && RelativePath != Entry.Original.Replace('/', Path.DirectorySeparatorChar);
    public int FileCount { get; internal set; }
    public SortedSet<int> Sources { get; } = [];
    public long Bytes { get; internal set; }
    public List<Node> Children { get; } = [];
}

public sealed record MergePlan(IReadOnlyList<Archive> Archives, Node Root, List<Node>[] FilesBySource,
    List<Node> Folders, int Renamed, string? GapWarning)
{
    public int FileCount => FilesBySource.Sum(files => files.Count);

    public static MergePlan Create(IReadOnlyList<Archive> archives, CancellationToken token = default)
    {
        Node root = new("", "");
        List<Node> folders = [];
        var files = archives.Select(_ => new List<Node>()).ToArray();
        var children = new Dictionary<Node, Dictionary<string, Node>>();
        var nextSuffix = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int renamed = 0;

        Dictionary<string, Node> Index(Node parent)
        {
            if (!children.TryGetValue(parent, out var map))
                children[parent] = map = new(StringComparer.OrdinalIgnoreCase);
            return map;
        }

        // Reserve directories first. A file that shares a folder's name must move aside.
        for (int i = 0; i < archives.Count; i++)
        foreach (var item in archives[i].Members)
        {
            token.ThrowIfCancellationRequested();
            var parent = root;
            root.Bytes = checked(root.Bytes + item.Length);
            for (int j = 0; j < item.Parts.Length - (item.Directory ? 0 : 1); j++)
            {
                var name = item.Parts[j];
                var map = Index(parent);
                if (!map.TryGetValue(name, out var folder))
                {
                    folder = new(name, Path.Combine(parent.RelativePath, name));
                    map.Add(name, folder);
                    parent.Children.Add(folder);
                    folders.Add(folder);
                }
                folder.Sources.Add(i);
                folder.Bytes += item.Length;
                if (!item.Directory) folder.FileCount++;
                parent = folder;
            }
        }

        for (int i = 0; i < archives.Count; i++)
        foreach (var item in archives[i].Members)
        {
            token.ThrowIfCancellationRequested();
            if (item.Directory) continue;
            var parent = root;
            for (int j = 0; j < item.Parts.Length - 1; j++)
                parent = Index(parent)[item.Parts[j]];
            var map = Index(parent);
            string name = item.Parts[^1];
            if (map.ContainsKey(name))
            {
                string key = Path.Combine(parent.RelativePath, name);
                int number = nextSuffix.GetValueOrDefault(key, 2);
                string ext = Path.GetExtension(name);
                if (ext.Length > 240) ext = "";
                string stem = name[..(name.Length - ext.Length)];
                do
                {
                    string tail = $" ({number++}){ext}";
                    int keep = Math.Min(255 - tail.Length, stem.Length);
                    if (keep > 0 && char.IsHighSurrogate(stem[keep - 1])) keep--;
                    name = stem[..keep] + tail;
                } while (map.ContainsKey(name));
                nextSuffix[key] = number;
                renamed++;
            }
            var file = new Node(name, Path.Combine(parent.RelativePath, name), item) { Bytes = item.Length };
            file.Sources.Add(i);
            parent.Children.Add(file);
            map.Add(name, file);
            files[i].Add(file);
        }

        foreach (var parent in children.Keys)
        {
            token.ThrowIfCancellationRequested();
            parent.Children.Sort((a, b) => a.IsFolder != b.IsFolder
                ? b.IsFolder.CompareTo(a.IsFolder)
                : StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        }
        return new(archives, root, files, folders, renamed, FindGap(archives));
    }

    private static string? FindGap(IEnumerable<Archive> archives)
    {
        var parts = archives.Select(a => Preview.PartOf(a.Name)).OfType<PartName>().Where(p => p.Number.HasValue);
        foreach (var group in parts.GroupBy(p => p.Series.Length > 0 ? $"{p.Download}-{p.Series}" : p.Download, StringComparer.OrdinalIgnoreCase))
        {
            int expected = 1;
            foreach (var number in group.Select(p => p.Number!.Value).Distinct().Order())
            {
                if (number > expected) return $"Part {expected:000} may be missing from {group.Key}.";
                expected = number + 1;
            }
        }
        return null;
    }
}
