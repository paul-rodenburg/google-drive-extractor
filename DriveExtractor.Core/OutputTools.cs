using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace DriveExtractor.Core;

public static partial class Extractor
{
    public static long CheckpointSize(Job job, bool discard = false)
    {
        string parent = job.Options.Conflict == Conflict.NewFolder ? Path.GetDirectoryName(job.Target)! : job.Target;
        if (!Path.IsPathFullyQualified(parent)) throw new InvalidDataException("Invalid checkpoint path.");
        string root = Path.Combine(parent, $".drive-{job.Id:N}");
        if (!Directory.Exists(root)) return 0;
        RejectLink(parent);
        RejectLink(root);
        var known = job.Recipe.Items.Where(i=>i.Index >= 0).Select(i=>Output(root,i.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = new List<string>();
        var folders = new List<string>();
        long total = 0;
        void Visit(string directory)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                RejectLink(path);
                if (Directory.Exists(path)) Visit(path);
                else
                {
                    if (!known.Contains(path)) throw new IOException("Unexpected file in checkpoint. Inspect the folder manually.");
                    files.Add(path);
                    total += new FileInfo(path).Length;
                }
            }
            folders.Add(directory);
        }
        Visit(root);
        if (discard)
        {
            foreach (var file in files) File.Delete(file);
            foreach (var folder in folders) Directory.Delete(folder);
        }
        return total;
    }

    private static bool SameContents(string first, string second)
    {
        using var a = File.OpenRead(first);
        using var b = File.OpenRead(second);
        return a.Length == b.Length && SHA256.HashData(a).SequenceEqual(SHA256.HashData(b));
    }

    public static IEnumerable<string> Compare(MergePlan plan, string destination, CancellationToken token)
    {
        var buffer = new byte[128 * 1024];
        foreach (var folder in plan.Folders.Prepend(plan.Root))
        {
            string path = folder == plan.Root ? destination : Output(destination, folder.RelativePath);
            if (Path.Exists(path)) RejectLink(path);
            if (File.Exists(path)) throw new IOException($"Expected a folder at {path}.");
        }
        foreach (var node in plan.FilesBySource.SelectMany(list => list))
        {
            token.ThrowIfCancellationRequested();
            string path = Output(destination, node.RelativePath);
            string state = "New";
            if (Path.Exists(path))
            {
                RejectLink(path);
                if (Directory.Exists(path)) state = "Folder conflict";
                else
                {
                    using var file = File.OpenRead(path);
                    try
                    {
                        CopyChecked(file, Stream.Null, node.Entry!, buffer, token, null);
                        state = "Same size and CRC";
                    }
                    catch (InvalidDataException)
                    {
                        state = File.GetLastWriteTimeUtc(path) < node.Entry!.Modified ? "Different · incoming newer" : "Different";
                    }
                }
            }
            yield return $"{state}   {node.RelativePath}";
        }
    }

    public static void CombineZip(MergePlan plan, string target, CancellationToken token)
    {
        if (plan.Root.Children.Count == 0) throw new InvalidDataException("Nothing selected.");
        var temp = target + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var result = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                foreach (var folder in plan.Folders.Where(f => f.Children.Count == 0))
                    result.CreateEntry(folder.RelativePath.Replace('\\', '/') + "/");
                ForSources(plan, 1, token, (i, zip, buffer) =>
                {
                    foreach (var node in plan.FilesBySource[i])
                    {
                        token.ThrowIfCancellationRequested();
                        var input = CheckedEntry(zip, node.Entry!);
                        var entry = result.CreateEntry(node.RelativePath.Replace('\\', '/'), CompressionLevel.Optimal);
                        entry.LastWriteTime = input.LastWriteTime;
                        using var reader = input.Open();
                        using var writer = entry.Open();
                        CopyChecked(reader, writer, node.Entry!, buffer, token, null);
                    }
                });
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, target);
        }
        finally { File.Delete(temp); }
    }

    // Expand once, in a separate tree so an interrupted job can still validate its checkpoint.
    private static void ExpandNested(List<Node> files, string staging, ExtractionOptions options,
        CancellationToken token, ManualResetEventSlim? gate, IProgress<Transfer>? progress, string nestedStage)
    {
        List<(string Source, string Target)> ready = [];
        HashSet<string> reserved = new(StringComparer.OrdinalIgnoreCase);
        long total = files.Sum(n => n.Bytes);
        foreach (var file in files.Where(n => n.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
        {
            var path = Output(staging, file.RelativePath);
            var nested = MergePlan.Create([Archive.Read(path, token, true)], token);
            var name = Archive.Repair(Path.GetFileNameWithoutExtension(path));
            string parent = Path.GetDirectoryName(path)!;
            string subfolder = Path.Combine(parent, Preview.UniqueName(name, candidate =>
            {
                string target = Path.Combine(parent, candidate);
                return Path.Exists(target) || !reserved.Add(target);
            }));
            progress?.Report(new(file.RelativePath, total, files.Count, "Unpacking embedded ZIP"));
            string source = Path.Combine(nestedStage, Guid.NewGuid().ToString("N"));
            Run(nested, source, options with { Nested = false }, token: token, gate: gate);
            ready.Add((source, subfolder));
        }
        token.ThrowIfCancellationRequested();
        foreach (var entry in ready) Directory.Move(entry.Source, entry.Target);
    }

    public static MergePlan StripWrapper(this MergePlan plan)
    {
        var parent = plan.Root;
        while (parent.Children.Count == 1 && parent.Children[0] is { IsFolder: true, Children.Count: > 0 } child)
            parent = child;
        if (parent == plan.Root) throw new InvalidOperationException("There is no shared outer folder to remove.");
        return plan.Map(n => n.RelativePath[(parent.RelativePath.Length + 1)..]);
    }

    public static IEnumerable<string> MissingParts(IEnumerable<Archive> archives, IEnumerable<string> candidates)
    {
        var existing = archives.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = existing.Select(Preview.Download).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string file in candidates)
        {
            var name = Path.GetFileName(file);
            if (Preview.Download(name) is string key && names.Contains(key) && existing.Add(name))
                yield return file;
        }
    }
}

public record Leftover(string Path, long Bytes);

// Staging folders left behind when a drive disappeared or Windows shut down mid-extraction.
public static class TemporaryFiles
{
    private static readonly Regex Stage = new(@"^\.(drive|nested|drive-download)-([0-9a-f]{32})$");

    public static List<Leftover> Find(IEnumerable<string> parents, IReadOnlySet<Guid> active, DateTime before)
    {
        var results = new List<Leftover>();
        foreach (var parent in parents.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
        {
            try
            {
                foreach (var folder in new DirectoryInfo(parent).EnumerateDirectories(".*"))
                    if (Stage.Match(folder.Name) is { Success: true } match && !active.Contains(Guid.ParseExact(match.Groups[2].Value, "N")) &&
                        Measure(folder, before) is long size) results.Add(new(folder.FullName, size));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return results;
    }

    // Null means the folder must stay: it is recent, contains links, or holds the originals of a failed merge.
    private static long? Measure(DirectoryInfo folder, DateTime before)
    {
        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint) || folder.CreationTimeUtc >= before || folder.LastWriteTimeUtc >= before) return null;
        if (folder.EnumerateDirectories().Any(d => Guid.TryParseExact(d.Name, "N", out _)) && folder.Name.StartsWith(".drive-") &&
            !folder.Name.StartsWith(".drive-download-")) return null;
        long total = 0;
        // Extracted files carry old dates from the ZIP, so creation time shows recent activity.
        foreach (var item in folder.EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint) || item.CreationTimeUtc >= before) return null;
            if (item is FileInfo file) total += file.Length;
        }
        return total;
    }

    public static void Delete(Leftover item, DateTime before)
    {
        var folder = new DirectoryInfo(item.Path);
        if (!Stage.IsMatch(folder.Name) || Measure(folder, before) == null) throw new IOException($"{item.Path} changed. It was not removed.");
        folder.Delete(true);
    }
}
