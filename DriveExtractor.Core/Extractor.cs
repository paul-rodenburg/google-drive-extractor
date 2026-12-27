using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace DriveExtractor.Core;

public record Transfer(string Path, long Bytes, int Completed, string Archive = "");
public enum Conflict { NewFolder, KeepBoth, Skip, Replace, Newer, Different }
public record ExtractionOptions(bool PreserveDates = true, int Workers = 1, Conflict Conflict = Conflict.NewFolder,
    bool ReadBack = false, bool Nested = false, bool PhotoDates = false,
    Dictionary<string, Conflict>? Decisions = null, bool Quiet = false);
public record Published(Node File, string RelativePath, bool Skipped);

// The staging folder is kept so that the same job can continue once the drive returns.
public sealed class DriveUnavailableException(string root, Exception failure)
    : IOException($"{root} is no longer available. Reconnect it and resume the job.", failure);

public static partial class Extractor
{
    // Replaceable so tests can simulate unplugging a drive.
    public static Func<string, bool> DriveReady { get; set; } = Directory.Exists;
    private static string? MissingDrive(MergePlan plan, string parent) => plan.Archives.Select(a => a.Path).Append(parent)
        .Select(Path.GetPathRoot).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault(root => !DriveReady(root));

    public static string NextDestination(string parent, string name = "Drive download")
    {
        if (Archive.InvalidName(name)) throw new InvalidDataException("Choose a valid Windows folder name.");
        return Path.Combine(parent, Preview.UniqueName(name, candidate => Path.Exists(Path.Combine(parent, candidate))));
    }

    public static long? AvailableBytes(string destination)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(destination))!;
        return root.StartsWith(@"\\") ? null : new DriveInfo(root).AvailableFreeSpace;
    }

    public static void Extract(MergePlan plan, string destination, IProgress<Transfer>? progress = null,
        CancellationToken token = default, bool preserveDates = true, Node? selection = null)
    {
        if (selection != null)
            plan = plan.Map(n => selection.Contains(n)
                ? n.RelativePath[(selection.RelativePath.Length - selection.Name.Length)..] : null);
        Run(plan, destination, new(preserveDates), progress, token);
    }

    public static List<Published> Run(MergePlan plan, string destination, ExtractionOptions options,
        IProgress<Transfer>? progress = null, CancellationToken token = default, Guid? job = null,
        Func<bool>? suspend = null, ManualResetEventSlim? gate = null)
    {
        token.ThrowIfCancellationRequested();
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        bool merge = options.Conflict != Conflict.NewFolder;
        if (merge && options.Nested) throw new InvalidOperationException("Choose a new folder to unpack embedded ZIPs.");
        var parent = merge ? destination : Path.GetDirectoryName(destination) ?? throw new IOException("Choose a parent folder.");
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
        if (!merge && Path.Exists(destination)) throw new IOException("The output folder already exists. Choose a new location.");
        if (plan.Root.Children.Count == 0) throw new IOException("There are no items to extract.");
        if (!Enum.IsDefined(options.Conflict)) throw new ArgumentException("Unknown conflict policy.");

        var id = job ?? Guid.NewGuid();
        var staging = Path.Combine(parent, $".drive-{id:N}");
        bool resume = job.HasValue && Directory.Exists(staging);
        if (!resume && Path.Exists(staging)) throw new IOException("Temporary folder already exists.");
        if (merge) RejectLink(parent);
        var files = plan.FilesBySource.SelectMany(list => list).ToList();
        var ready = new HashSet<Node>();
        if (resume)
        {
            ValidateTree(plan, staging, files);
            var buffer = new byte[128 * 1024];
            foreach (var node in files)
            {
                string path = Output(staging, node.RelativePath);
                if (!File.Exists(path)) continue;
                try
                {
                    using var input = File.OpenRead(path);
                    CopyChecked(input, Stream.Null, node.Entry!, buffer, token, gate);
                    ready.Add(node);
                }
                catch (InvalidDataException) { File.Delete(path); }
            }
        }
        long bytes = plan.Root.Bytes - ready.Sum(n => n.Bytes);
        if (AvailableBytes(parent) < bytes)
            throw new IOException($"Insufficient free space on {parent}. Need {bytes:N0} bytes.");
        Directory.CreateDirectory(staging);
        bool publishing = false;
        try
        {
            foreach (var folder in plan.Folders)
            {
                token.ThrowIfCancellationRequested();
                var path = Output(staging, folder.RelativePath);
                Directory.CreateDirectory(path);
                RejectLink(path);
            }

            var clock = Stopwatch.StartNew();
            long written = plan.Root.Bytes - bytes;
            int completed = ready.Count;
            ForSources(plan, options.Workers, token, (i, zip, buffer) =>
            {
                foreach (var node in plan.FilesBySource[i])
                {
                    token.ThrowIfCancellationRequested();
                    gate?.Wait(token);
                    var entry = CheckedEntry(zip, node.Entry!);
                    if (ready.Contains(node)) continue;
                    string path = Output(staging, node.RelativePath);
                    using (var input = entry.Open())
                    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        CopyChecked(input, output, node.Entry!, buffer, token, gate, count =>
                        {
                            if (options.Quiet && count >= 32768) Thread.Sleep(4);
                            lock (clock)
                            {
                                written += count;
                                if (clock.ElapsedMilliseconds < 80) return;
                                progress?.Report(new(node.RelativePath, written, completed, plan.Archives[i].Name));
                                clock.Restart();
                            }
                        });
                    if (options.PreserveDates) File.SetLastWriteTimeUtc(path, entry.LastWriteTime.UtcDateTime);
                    lock (clock) completed++;
                }
            });
            progress?.Report(new("", written, completed));
            if (options.ReadBack)
            {
                var buffer = new byte[128 * 1024];
                foreach (var node in files)
                {
                    token.ThrowIfCancellationRequested();
                    if (clock.ElapsedMilliseconds > 80)
                    {
                        progress?.Report(new(node.RelativePath, written, completed, "Verifying output"));
                        clock.Restart();
                    }
                    using var input = File.OpenRead(Output(staging, node.RelativePath));
                    CopyChecked(input, Stream.Null, node.Entry!, buffer, token, gate);
                }
            }
            gate?.Wait(token);
            token.ThrowIfCancellationRequested();
            if (options.PhotoDates)
                Downloads.RestorePhotoDates(files.Select(n => Output(staging, n.RelativePath)), token);
            if (options.Nested)
            {
                string nestedStage = Path.Combine(parent, $".nested-{Guid.NewGuid():N}");
                Directory.CreateDirectory(nestedStage);
                try
                {
                    // Track only the added folders so cancellation preserves the original stage.
                    ExpandNested(files, staging, options, token, gate, progress, nestedStage);
                }
                finally { Directory.Delete(nestedStage, true); }
            }
            publishing = true;
            if (merge) return PublishMerge(plan, staging, destination, options);
            Directory.Move(staging, destination);
            return files.Select(n => new Published(n, n.RelativePath, false)).ToList();
        }
        catch (Exception failure)
        {
            if (!publishing && failure is OperationCanceledException && suspend?.Invoke() == true) throw;
            if (failure is RecoveryException) throw;
            if (!publishing && job.HasValue && failure is IOException or UnauthorizedAccessException &&
                MissingDrive(plan, parent) is string root) throw new DriveUnavailableException(root, failure);
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception cleanup)
            {
                throw new IOException($"{failure.Message}\nCould not remove temporary folder {staging}. {cleanup.Message}", failure);
            }
            throw;
        }
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Cannot extract through a link at {path}.");
    }

    private static string Output(string root, string relative)
    {
        string path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A ZIP entry points outside the output folder.");
        return path;
    }

    private static void ValidateTree(MergePlan plan, string staging, List<Node> files)
    {
        RejectLink(staging);
        var allowed = files.Concat(plan.Folders).ToDictionary(n => Output(staging, n.RelativePath), StringComparer.OrdinalIgnoreCase);
        void Visit(string directory)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                RejectLink(path);
                bool folder = Directory.Exists(path);
                if (!allowed.TryGetValue(path, out var node) || node.IsFolder != folder)
                    throw new IOException($"Unexpected item in the checkpoint folder. Check {path}.");
                if (folder) Visit(path);
            }
        }
        Visit(staging);
    }

    private sealed class RecoveryException(string message) : IOException(message);

    private static List<Published> PublishMerge(MergePlan plan, string staging, string target, ExtractionOptions options)
    {
        var results = new List<Published>();
        var restore = new Stack<Action>();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = plan.Archives.Select(a => a.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string backup = Path.Combine(staging, Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var folder in plan.Folders)
            {
                string path = Output(target, folder.RelativePath);
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                    restore.Push(() => Directory.Delete(path));
                }
                RejectLink(path);
            }
            foreach (var file in plan.FilesBySource.SelectMany(list => list))
            {
                string path = Output(target, file.RelativePath);
                var policy = options.Decisions?.GetValueOrDefault(file.RelativePath, options.Conflict) ?? options.Conflict;
                if (!Enum.IsDefined(policy) || policy == Conflict.NewFolder) throw new InvalidDataException("Invalid merge choice.");
                if (Path.Exists(path))
                {
                    RejectLink(path);
                    if (policy == Conflict.Skip ||
                        (policy == Conflict.Newer && File.Exists(path) && File.GetLastWriteTimeUtc(path) >= file.Entry!.Modified) ||
                        (policy == Conflict.Different && File.Exists(path) && SameContents(path, Output(staging, file.RelativePath))))
                    {
                        results.Add(new(file, file.RelativePath, true));
                        continue;
                    }
                    if (policy == Conflict.KeepBoth)
                    {
                        var dir = Path.GetDirectoryName(path)!;
                        path = Path.Combine(dir, Preview.UniqueName(file.Name, name =>
                            Path.Exists(Path.Combine(dir, name)) || File.Exists(Path.Combine(staging, Path.GetRelativePath(target, Path.Combine(dir, name))))));
                    }
                    else if (Directory.Exists(path) || sources.Contains(path) || reserved.Contains(path))
                        throw new IOException($"Cannot replace {path}.");
                    else
                    {
                        Directory.CreateDirectory(backup);
                        string old = Path.Combine(backup, Guid.NewGuid().ToString("N"));
                        File.Move(path, old);
                        restore.Push(() => File.Move(old, path));
                    }
                }
                File.Move(Output(staging, file.RelativePath), path);
                restore.Push(() => File.Delete(path));
                reserved.Add(path);
                results.Add(new(file, Path.GetRelativePath(target, path), false));
            }
        }
        catch (Exception failure)
        {
            try { while (restore.TryPop(out var action)) action(); }
            catch (Exception rollback)
            {
                throw new RecoveryException($"{failure.Message} Recovery incomplete. Keep {staging} for recovery. {rollback.Message}");
            }
            throw;
        }
        try { Directory.Delete(staging, true); }
        catch (Exception ex) { throw new RecoveryException($"Merge completed. Remove temporary files at {staging}. {ex.Message}"); }
        return results;
    }

    private static void ForSources(MergePlan plan, int workers, CancellationToken token,
        Action<int, ZipArchive, byte[]> process)
    {
        void Read(int i)
        {
            token.ThrowIfCancellationRequested();
            var source = plan.Archives[i];
            using var zip = Open(source);
            try { process(i, zip, new byte[128 * 1024]); }
            catch (InvalidDataException e) { throw new InvalidDataException($"{source.Name} — {e.Message}", e); }
        }
        if (workers <= 1 || plan.Archives.Count < 2)
        {
            for (int i = 0; i < plan.Archives.Count; i++) Read(i);
            return;
        }
        try
        {
            Parallel.For(0, plan.Archives.Count, new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(workers, 1, 8), CancellationToken = token
            }, Read);
        }
        catch (AggregateException ex) { throw ex.Flatten().InnerExceptions[0]; }
    }

    private static ZipArchive Open(Archive source)
    {
        var info = new FileInfo(source.Path);
        var zip = ZipFile.OpenRead(source.Path);
        try
        {
            if (info.Length != source.Size || info.LastWriteTimeUtc != source.Changed || zip.Entries.Count != source.EntryCount)
                throw new IOException($"{source.Name} changed since import. Remove it and add it again.");
            return zip;
        }
        catch { zip.Dispose(); throw; }
    }

    private static ZipArchiveEntry CheckedEntry(ZipArchive zip, Member member)
    {
        var entry = zip.Entries[member.Index];
        if (entry.FullName != member.Original || entry.Length != member.Length || entry.Crc32 != member.Crc)
            throw new IOException($"ZIP entry changed since import — {member.Original}.");
        return entry;
    }

    public static byte[] ReadPreview(Archive source, Member member, int limit)
    {
        if (member.Length > limit) throw new IOException($"Preview limited to {limit / 1024 / 1024} MB.");
        using var zip = Open(source);
        using var input = CheckedEntry(zip, member).Open();
        using var output = new MemoryStream((int)member.Length);
        CopyChecked(input, output, member, new byte[81920], default, null);
        return output.ToArray();
    }

    public static void Verify(IReadOnlyList<Archive> archives, CancellationToken token,
        IProgress<string>? progress = null)
    {
        var buffer = new byte[128 * 1024];
        foreach (var a in archives)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(a.Name);
            using var zip = Open(a);
            try
            {
                foreach (var m in a.Members.Where(m => !m.Directory))
                {
                    token.ThrowIfCancellationRequested();
                    using var input = CheckedEntry(zip, m).Open();
                    CopyChecked(input, Stream.Null, m, buffer, token, null);
                }
            }
            catch (InvalidDataException ex) { throw new InvalidDataException($"{a.Name} — {ex.Message}", ex); }
        }
    }

    public static List<Node[]> Duplicates(MergePlan plan, CancellationToken token)
    {
        var candidates = plan.FilesBySource.SelectMany(list => list).GroupBy(n => (n.Bytes, n.Entry!.Crc))
            .Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
        var hashes = new Dictionary<string, List<Node>>();
        ForSources(plan, 1, token, (i, zip, buffer) =>
        {
            foreach (var node in plan.FilesBySource[i].Where(candidates.Contains))
            {
                token.ThrowIfCancellationRequested();
                using var input = CheckedEntry(zip, node.Entry!).Open();
                using var hash = SHA256.Create();
                using var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
                CopyChecked(input, sink, node.Entry!, buffer, token, null);
                sink.FlushFinalBlock();
                string key = Convert.ToHexString(hash.Hash!);
                if (!hashes.TryGetValue(key, out var list)) hashes[key] = list = [];
                list.Add(node);
            }
        });
        return hashes.Values.Where(g => g.Count > 1).Select(g => g.ToArray()).ToList();
    }

    private static void CopyChecked(Stream input, Stream output, Member member, byte[] buffer,
        CancellationToken token, ManualResetEventSlim? gate, Action<int>? progress = null)
    {
        long remaining = member.Length;
        uint crc = uint.MaxValue;
        int count;
        while ((count = input.Read(buffer)) > 0)
        {
            token.ThrowIfCancellationRequested();
            gate?.Wait(token);
            if (count > remaining) throw new InvalidDataException($"Invalid size for {member.Original}.");
            output.Write(buffer, 0, count);
            for (int j = 0; j < count; j++) crc = CrcTable[(byte)(crc ^ buffer[j])] ^ (crc >> 8);
            remaining -= count;
            progress?.Invoke(count);
        }
        if (remaining != 0 || ~crc != member.Crc) throw new InvalidDataException($"Damaged file — {member.Original}.");
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(index =>
    {
        uint value = (uint)index;
        for (int bit = 0; bit < 8; bit++)
            value = (value >> 1) ^ ((value & 1) == 1 ? 0xEDB88320u : 0u);
        return value;
    }).ToArray();
}
