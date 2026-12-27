using System.Text.Json;
using System.Text.RegularExpressions;

namespace DriveExtractor.Core;

public enum PartState { Complete, Available, Downloading, Damaged, Missing }
public record PartStatus(string Label, PartState State, string Detail);

public static class Downloads
{
    private static readonly string[] Suffixes = [".crdownload", ".part", ".partial", ".download", ".tmp"];
    public static bool Partial(string path) => Suffixes.Any(s => path.EndsWith(s, StringComparison.OrdinalIgnoreCase));

    // Browsers keep a write handle open. An abandoned partial file does not.
    public static bool InUse(string path)
    {
        try { using var f = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read); return false; }
        catch (IOException) { return File.Exists(path); }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static bool Busy(string zip)
    {
        if (Partial(zip) || Suffixes.Any(s => File.Exists(zip + s))) return true;
        if (InUse(zip)) return true;
        // Firefox reserves the final name with an empty file and writes to a differently named .part file.
        var info = new FileInfo(zip);
        return info is { Exists: true, Length: 0 } && info.Directory!.EnumerateFiles("*.part").Any(f => InUse(f.FullName));
    }

    // The first download to wait for in a file or folder about to be imported.
    public static string? Waiting(string path, bool subfolders)
    {
        if (!Directory.Exists(path)) return Busy(path) ? path : null;
        var options = new EnumerationOptions { RecurseSubdirectories = subfolders, AttributesToSkip = FileAttributes.ReparsePoint };
        return Directory.EnumerateFiles(path, "*", options).FirstOrDefault(f => Partial(f) &&
            Path.GetFileName(f).Contains(".zip", StringComparison.OrdinalIgnoreCase) && InUse(f));
    }

    public static IEnumerable<string> Warnings(IEnumerable<Archive> archives)
    {
        foreach (var a in archives)
        {
            // A crafted ZIP can declare sizes whose sum overflows a long.
            decimal expanded = a.Members.Sum(m => (decimal)m.Length);
            if (expanded > 100L << 30 || expanded > 100L << 20 && expanded / Math.Max(1, a.Size) > 200)
                yield return $"{a.Name} expands to {expanded:N0} bytes ({expanded / Math.Max(1, a.Size):N0}×). Check the source and available storage.";
            if (a.Members.Any(m => m.Parts.Length > 60) || a.Members.Count > 250000)
                yield return $"{a.Name} contains unusually deep folders or more than 250,000 entries.";
        }
    }

    private static string PartLabel(string series, int number) => (series.Length > 0 ? series + "-" : "") + $"{number:000}";

    public static string[] Missing(IEnumerable<string> names) => names.Select(Preview.PartOf).OfType<PartName>()
        .Where(p => p.Number.HasValue).GroupBy(p => (p.Download.ToUpperInvariant(), p.Series)).SelectMany(set =>
        {
            var numbers = set.Select(p => p.Number!.Value).ToHashSet();
            return Enumerable.Range(1, numbers.Max()).Where(i => !numbers.Contains(i)).Select(i => PartLabel(set.Key.Series, i));
        }).ToArray();

    private static IEnumerable<string> Nearby(IEnumerable<Archive> archives) =>
        archives.Select(a => Path.GetDirectoryName(a.Path)!).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(folder =>
        {
            try { return Directory.GetFiles(folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        });

    // Verify the imported parts and explain gaps using files beside them, such as a part that failed to import.
    public static List<PartStatus> Inspect(IReadOnlyList<Archive> archives, CancellationToken token, IProgress<string>? progress = null)
    {
        var found = new List<(PartName? Part, PartStatus Status)>();
        var seen = archives.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var downloads = archives.Select(a => Preview.Download(a.Name)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        string Label(string name) => Preview.PartOf(name) is { Number: int n } part ? PartLabel(part.Series, n) : name;
        void Add(string name, PartState state, string detail = "") =>
            found.Add((Preview.PartOf(name), new(Label(name), state, detail.Length == 0 ? name : $"{name}\n{detail}")));
        foreach (var archive in archives)
        {
            try { Extractor.Verify([archive], token, progress); Add(archive.Name, PartState.Complete); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Add(archive.Name, PartState.Damaged, ex.Message); }
        }
        foreach (var path in Nearby(archives).OrderBy(Partial))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(path);
            bool partial = Partial(name);
            if (partial) name = Path.GetFileNameWithoutExtension(name);
            if (Preview.Download(name) is not string download || !downloads.Contains(download) || !seen.Add(name)) continue;
            if (partial || Busy(path)) { Add(name, PartState.Downloading); continue; }
            try { Archive.Read(path, token, true); Add(name, PartState.Available); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Add(name, PartState.Damaged, ex.Message); }
        }
        foreach (var set in found.Select(f => f.Part).OfType<PartName>().GroupBy(p => (p.Download.ToUpperInvariant(), p.Series)).ToList())
        {
            var numbers = set.Where(p => p.Number.HasValue).Select(p => p.Number!.Value).ToHashSet();
            for (int i = 1; i < numbers.DefaultIfEmpty().Max(); i++)
                if (!numbers.Contains(i))
                    found.Add((set.First() with { Number = i }, new(PartLabel(set.Key.Series, i), PartState.Missing, set.First().Download)));
        }
        return found.OrderBy(f => f.Part == null).ThenBy(f => f.Part?.Download, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Part?.Series).ThenBy(f => f.Part?.Number).Select(f => f.Status).ToList();
    }

    // Takeout writes photo.jpg.json, photo.jpg.supplemental-metadata.json (often cut short) and
    // photo.jpg(1).json for photo(1).jpg. Prefer this name over the title, which repeats for copies.
    private static IEnumerable<string> MediaNames(string sidecar, string? title)
    {
        string stem = Path.GetFileNameWithoutExtension(sidecar);
        string copy = Regex.Match(stem, @"\(\d+\)$").Value;
        stem = stem[..^copy.Length];
        string WithCopy(string name) => Path.GetFileNameWithoutExtension(name) + copy + Path.GetExtension(name);
        string suffix = Path.GetExtension(stem);
        if (suffix.Length > 1 && ".supplemental-metadata".StartsWith(suffix, StringComparison.OrdinalIgnoreCase))
            yield return WithCopy(Path.GetFileNameWithoutExtension(stem));
        yield return WithCopy(stem);
        if (title != null) yield return WithCopy(title);
    }

    // Only operate on files created in this extraction's private staging directory.
    public static void RestorePhotoDates(IEnumerable<string> paths, CancellationToken token)
    {
        var files = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = files.Where(f => !f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).ToLookup(f => Path.GetDirectoryName(f)!, StringComparer.OrdinalIgnoreCase);
        var dates = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in files.Where(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            if (new FileInfo(path).Length > 1024 * 1024) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
                var json = doc.RootElement;
                if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("photoTakenTime", out var time) ||
                    time.ValueKind != JsonValueKind.Object || !time.TryGetProperty("timestamp", out var stamp) ||
                    !long.TryParse(stamp.ToString(), out long seconds) || seconds is < -11644473600 or > 253402300799) continue;
                string? title = json.TryGetProperty("title", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
                if (title == null || Archive.InvalidName(title)) title = null;
                string folder = Path.GetDirectoryName(path)!;
                var names = MediaNames(Path.GetFileName(path), title).ToArray();
                string? actual = null;
                foreach (var candidate in names)
                    if (files.TryGetValue(Path.Combine(folder, candidate), out actual) && !actual.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) break;
                    else actual = null;
                if (actual == null && names[0].Length >= 40)
                {
                    // Takeout shortens long names. Accept an unambiguous match only.
                    var matches = folders[folder].Where(f => Path.GetFileName(f).StartsWith(names[0], StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                    if (matches.Length == 1) actual = matches[0];
                }
                if (actual != null) dates[actual] = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
            }
            catch (JsonException) { }
        }
        // Edited copies and the video half of a motion photo have no sidecar of their own.
        foreach (var (path, date) in dates.ToArray())
        {
            string stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
            foreach (var related in new[] { stem + "-edited" + Path.GetExtension(path), stem + ".mp4", stem + ".mov" })
                if (files.TryGetValue(related, out var actual)) dates.TryAdd(actual, date);
        }
        foreach (var (path, date) in dates) File.SetLastWriteTimeUtc(path, date);
    }

    // The album description is named metadata.json, Metadaten.json, métadonnées.json and so on.
    private static readonly Regex AlbumFile = new(@"^m[eé]ta\p{L}*(?:\(\d+\))?\.json$", RegexOptions.IgnoreCase);

    public static MergePlan Albums(MergePlan plan, CancellationToken token)
    {
        var mapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var used = plan.Folders.Select(n => n.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var node in plan.FilesBySource.SelectMany(l => l).Where(n =>
            AlbumFile.IsMatch(n.Name.Normalize()) && n.Bytes <= 1024 * 1024))
        {
            token.ThrowIfCancellationRequested();
            string folder = Path.GetDirectoryName(node.RelativePath)!;
            if (string.IsNullOrEmpty(folder)) continue;
            try
            {
                var data = Extractor.ReadPreview(plan.Archives[node.Sources.Single()], node.Entry!, 1024 * 1024);
                using var doc = JsonDocument.Parse(data);
                var json = doc.RootElement;
                if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("title", out var name) ||
                    name.ValueKind != JsonValueKind.String || name.GetString() is not string title ||
                    string.IsNullOrWhiteSpace(title) || json.TryGetProperty("photoTakenTime", out _)) continue;
                string parent = Path.GetDirectoryName(folder) ?? "";
                string clean = Archive.Repair(title);
                if (Path.GetFileName(folder).Equals(clean, StringComparison.OrdinalIgnoreCase)) continue;
                mapping[folder] = Path.Combine(parent, Preview.UniqueName(clean, x => !used.Add(Path.Combine(parent, x))));
            }
            catch (JsonException) { }
        }
        if (mapping.Count == 0) throw new InvalidDataException("No album folders with different titles in metadata.json were found.");
        return plan.Map(n =>
        {
            string path = n.RelativePath;
            for (var parent = Path.GetDirectoryName(path); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                if (mapping.TryGetValue(parent, out var output)) return output + path[parent.Length..];
            return path;
        });
    }
}
