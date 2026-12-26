using System.Diagnostics;
using System.IO.Compression;

namespace DriveExtractor.Core;

public record Transfer(string Path, long Bytes, int Completed);

public static class Extractor
{
    public static string NextDestination(string parent)
    {
        const string name = "Drive download";
        string result = Path.Combine(parent, name);
        for (int i = 2; Path.Exists(result); i++)
            result = Path.Combine(parent, $"{name} ({i})");
        return result;
    }

    public static void Extract(MergePlan plan, string destination, IProgress<Transfer>? progress = null,
        CancellationToken token = default, bool preserveDates = true, Node? selection = null)
    {
        token.ThrowIfCancellationRequested();
        destination = Path.GetFullPath(destination);
        string parent = Path.GetDirectoryName(destination) ?? throw new IOException("Choose a parent folder.");
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
        if (Path.Exists(destination)) throw new IOException("The output folder already exists. Choose a new location.");
        string volume = Path.GetPathRoot(parent)!;
        long bytes = selection?.Bytes ?? plan.Root.Bytes;
        if (!volume.StartsWith(@"\\") && new DriveInfo(volume).AvailableFreeSpace < bytes)
            throw new IOException("There is not enough free space. Choose another drive.");

        // Stage on the destination volume. Only publish a complete, verified tree.
        string staging = Path.Combine(parent, $".drive-{Guid.NewGuid():N}");
        if (Path.Exists(staging)) throw new IOException("Temporary folder already exists.");
        Directory.CreateDirectory(staging);
        try
        {
            WriteFiles(plan, staging, progress, token, preserveDates, selection);
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
        }
        catch (Exception failure)
        {
            try { Directory.Delete(staging, true); }
            catch (Exception cleanup)
            {
                throw new IOException($"{failure.Message}\nCould not remove temporary folder {staging}. {cleanup.Message}", failure);
            }
            throw;
        }
    }

    private static void WriteFiles(MergePlan plan, string staging, IProgress<Transfer>? progress,
        CancellationToken token, bool preserveDates, Node? selection)
    {
        var folders = plan.Folders;
        var filesBySource = plan.FilesBySource;
        int pathStart = 0;
        if (selection != null)
        {
            pathStart = selection.RelativePath.Length - selection.Name.Length;
            folders = [];
            filesBySource = plan.Archives.Select(_ => new List<Node>()).ToArray();

            void Include(Node item)
            {
                token.ThrowIfCancellationRequested();
                if (!item.IsFolder)
                {
                    filesBySource[item.Sources.Single()].Add(item);
                    return;
                }
                folders.Add(item);
                foreach (var child in item.Children) Include(child);
            }

            Include(selection);
        }

        string Output(Node node)
        {
            string path = Path.GetFullPath(Path.Combine(staging, node.RelativePath[pathStart..]));
            if (!path.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A ZIP entry points outside the output folder.");
            return path;
        }

        foreach (var folder in folders)
        {
            token.ThrowIfCancellationRequested();
            var dir = Directory.CreateDirectory(Output(folder));
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Unexpected link at {folder.RelativePath}.");
        }

        var clock = Stopwatch.StartNew();
        var buffer = new byte[128 * 1024];
        long written = 0;
        int completed = 0;
        for (int i = 0; i < plan.Archives.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (selection != null && filesBySource[i].Count == 0) continue;
            Archive source = plan.Archives[i];
            using var zip = ZipFile.OpenRead(source.Path);
            var info = new FileInfo(source.Path);
            var changed = new IOException($"{source.Name} changed since import. Remove it and add it again.");
            if (info.Length != source.Size || info.LastWriteTimeUtc != source.Changed ||
                zip.Entries.Count != source.Members.Count) throw changed;

            foreach (var node in filesBySource[i])
            {
                token.ThrowIfCancellationRequested();
                var member = node.Entry!;
                var entry = zip.Entries[member.Index];
                if (entry.FullName != member.Original || entry.Length != member.Length ||
                    entry.Crc32 != member.Crc) throw changed;
                string path = Output(node);
                long remaining = entry.Length;
                uint crc = uint.MaxValue;
                using (var input = entry.Open())
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    int count;
                    while ((count = input.Read(buffer)) > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        if (count > remaining) throw new InvalidDataException($"Invalid size for {member.Original}.");
                        output.Write(buffer, 0, count);
                        for (int j = 0; j < count; j++)
                            crc = CrcTable[(byte)(crc ^ buffer[j])] ^ (crc >> 8);
                        remaining -= count;
                        written += count;
                        if (clock.ElapsedMilliseconds >= 80)
                        {
                            progress?.Report(new(node.RelativePath, written, completed));
                            clock.Restart();
                        }
                    }
                }
                if (remaining != 0 || ~crc != member.Crc)
                    throw new InvalidDataException($"Damaged file in {source.Name} — {member.Original}.");
                if (preserveDates) File.SetLastWriteTimeUtc(path, entry.LastWriteTime.UtcDateTime);
                completed++;
            }
        }
        progress?.Report(new("", written, completed));
    }

    // ZIP uses the reflected IEEE CRC-32 polynomial.
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(index =>
    {
        uint value = (uint)index;
        for (int bit = 0; bit < 8; bit++)
            value = (value >> 1) ^ ((value & 1) == 1 ? 0xEDB88320u : 0u);
        return value;
    }).ToArray();
}
