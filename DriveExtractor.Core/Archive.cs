using System.IO.Compression;
using System.Text.RegularExpressions;

namespace DriveExtractor.Core;

public record Member(int Index, string Original, string[] Parts, bool Directory, long Length, uint Crc);

public record Archive(string Path, long Size, DateTime Changed, IReadOnlyList<Member> Members)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public int FileCount => Members.Count(m => !m.Directory);

    public static Archive Read(string path, CancellationToken token = default)
    {
        var info = new FileInfo(path);
        using var zip = ZipFile.OpenRead(path);
        var members = new List<Member>();
        foreach (var item in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = item.FullName.Replace('\\', '/');
            bool folder = name.EndsWith('/') || (item.ExternalAttributes & 16) != 0;
            string[] parts = name.TrimEnd('/').Split('/');
            if (parts.Length > 256 || parts.Any(InvalidName))
                throw new InvalidDataException($"Unsupported Windows path “{name}”.");
            if (item.IsEncrypted || (item.ExternalAttributes >> 16 & 0xF000) == 0xA000 ||
                (item.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Encrypted entries and links are unsupported (“{name}”).");
            if (item.Length < 0 || (folder && item.Length != 0))
                throw new InvalidDataException($"Invalid size for “{name}”.");
            members.Add(new(members.Count, item.FullName, parts, folder, item.Length, item.Crc32));
        }
        if (members.Count == 0) throw new InvalidDataException("This ZIP is empty.");
        return new(path, info.Length, info.LastWriteTimeUtc, members);
    }

    private static readonly char[] InvalidChars = System.IO.Path.GetInvalidFileNameChars();
    private static readonly Regex Device = new(
        @"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool InvalidName(string part) =>
        part.Length is 0 or > 255 || part.EndsWith('.') || part.EndsWith(' ') ||
        part.IndexOfAny(InvalidChars) >= 0 || Device.IsMatch(part.Split('.')[0].TrimEnd(' '));
}

public record ImportResult(List<Archive> Archives, List<string> Errors);

public static class Importer
{
    public static ImportResult Scan(IEnumerable<string> paths, IEnumerable<Archive> existing,
        IProgress<string>? progress = null, CancellationToken token = default, bool includeSubfolders = true)
    {
        List<Archive> archives = [..existing];
        var seen = archives.Select(a => a.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pending = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = includeSubfolders, AttributesToSkip = FileAttributes.ReparsePoint,
            MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = false
        };
        foreach (string input in paths)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string full = Path.GetFullPath(input);
                if (Directory.Exists(full))
                {
                    progress?.Report($"Looking for ZIPs in {Path.GetFileName(full)}");
                    foreach (var file in Directory.EnumerateFiles(full, "*.zip", options))
                    {
                        token.ThrowIfCancellationRequested();
                        pending.Add(file);
                    }
                }
                else if (full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) pending.Add(full);
                else errors.Add($"{Path.GetFileName(full)} is not a ZIP file.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add($"{input} — {ex.Message}");
            }
        }

        if (pending.Count == 0 && errors.Count == 0) errors.Add("No ZIP files found in this selection.");
        foreach (string file in pending)
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(file)) continue;
            progress?.Report($"Reading {Path.GetFileName(file)}");
            try { archives.Add(Archive.Read(file, token)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add($"{Path.GetFileName(file)} — {ex.Message}");
            }
        }
        archives.Sort((a, b) =>
        {
            int order = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return order != 0 ? order : StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path);
        });
        return new(archives, errors);
    }
}
