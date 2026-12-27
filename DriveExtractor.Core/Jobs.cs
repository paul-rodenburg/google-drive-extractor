using System.Text;
using System.Text.Json;

namespace DriveExtractor.Core;

public record Job(Guid Id, string Target, ExtractionOptions Options, Recipe Recipe);
public record Recent(DateTime When, string[] Paths);
public record ReportRow(string Source, string Original, string Output, string Result);
public record History(DateTime When, string Target, string Status, ReportRow[] Rows)
{
    public static History Create(IReadOnlyList<Archive> originals, MergePlan plan, string target,
        List<Published>? published, string? error = null)
    {
        var entries = plan.FilesBySource.SelectMany(list => list)
            .ToDictionary(n => (n.Sources.Single(), n.Entry!.Index));
        var results = published?.ToDictionary(r => r.File);
        List<ReportRow> rows = [];
        for (int i = 0; i < originals.Count; i++)
        foreach (var m in originals[i].Members.Where(m => !m.Directory))
        {
            var node = entries.GetValueOrDefault((i, m.Index));
            var result = node == null ? null : results?.GetValueOrDefault(node);
            var path = result?.RelativePath ?? node?.RelativePath ?? "";
            string state = node == null ? "Excluded" : result == null ? "Not published" : result.Skipped ? "Skipped" :
                path != m.Original.Replace('/', '\\') ? "Renamed" : "Extracted";
            rows.Add(new(originals[i].Path, m.Original, path, state));
        }
        if (error != null) rows.Add(new("", "", target, error));
        return new(DateTime.Now, target, error ?? $"{published!.Count(r => !r.Skipped):N0} extracted, " +
            $"{rows.Count(r => r.Result is "Skipped" or "Excluded"):N0} skipped", rows.ToArray());
    }

    public void Export(string path)
    {
        static string Quote(string s)
        {
            if (s.TrimStart() is [ '=' or '+' or '-' or '@', .. ]) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        using var stream = new FileStream(path, FileMode.CreateNew);
        using var writer = new StreamWriter(stream, new UTF8Encoding(true));
        writer.WriteLine("ZIP,Original,Destination,Output,Result");
        foreach (var r in Rows)
            writer.WriteLine(string.Join(",", new[] { r.Source, r.Original, Target, r.Output, r.Result }.Select(Quote)));
    }
}

public static class Records
{
    public static void Save<T>(string file, T data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = File.Create(temporary)) JsonSerializer.Serialize(stream, data);
            File.Move(temporary, file, true);
        }
        finally { File.Delete(temporary); }
    }

    public static T Read<T>(string file)
    {
        using var input = File.OpenRead(file);
        return JsonSerializer.Deserialize<T>(input) ?? throw new InvalidDataException("Empty job record.");
    }
}

public static class CommandLine
{
    public const string Help = """
        DriveExtractor --extract OUTPUT [options] ZIP_OR_FOLDER ...
        DriveExtractor --verify ZIP_OR_FOLDER ...
        Options: --merge keep|skip|replace|newer|different   --workers 1..8   --exclude "*.tmp;desktop.ini"
                 --flatten   --deduplicate   --repair   --report FILE.csv   --no-dates   --read-back   --nested
        OUTPUT is a new directory unless --merge is set. All inputs are one collection.
        """;

    public static int Run(string[] args, TextWriter log)
    {
        try
        {
            if (args is ["--help"]) { log.WriteLine(Help); return 0; }
            if (args.Length < 2 || args[0] is not ("--extract" or "--verify")) throw new ArgumentException(Help);
            bool verify = args[0] == "--verify";
            string target = verify ? "" : Path.GetFullPath(args[1]);
            var options = new ExtractionOptions();
            List<string> inputs = [];
            string patterns = "";
            string? report = null;
            bool flat = false, repair = false, deduplicate = false;
            for (int i = verify ? 1 : 2; i < args.Length; i++)
            {
                string Value() => ++i < args.Length ? args[i] : throw new ArgumentException(Help);
                switch (args[i])
                {
                    case "--workers":
                        if (!int.TryParse(Value(), out int workers) || workers is < 1 or > 8) throw new ArgumentException(Help);
                        options = options with { Workers = workers };
                        break;
                    case "--merge":
                        options = options with { Conflict = Value() switch
                        {
                            "keep" => Conflict.KeepBoth, "skip" => Conflict.Skip, "replace" => Conflict.Replace,
                            "newer" => Conflict.Newer, "different" => Conflict.Different,
                            _ => throw new ArgumentException(Help)
                        }};
                        break;
                    case "--exclude": patterns = Value(); break;
                    case "--report": report = Path.GetFullPath(Value()); break;
                    case "--flatten": flat = true; break;
                    case "--repair": repair = true; break;
                    case "--deduplicate": deduplicate = true; break;
                    case "--no-dates": options = options with { PreserveDates = false }; break;
                    case "--read-back": options = options with { ReadBack = true }; break;
                    case "--nested": options = options with { Nested = true }; break;
                    default:
                        if (args[i].StartsWith("--")) throw new ArgumentException(Help);
                        inputs.Add(args[i]);
                        break;
                }
            }
            if (inputs.Count == 0) throw new ArgumentException(Help);
            var scan = Importer.Scan(inputs, [], repairNames: repair);
            if (scan.Errors.Count != 0) throw new InvalidDataException(string.Join(Environment.NewLine, scan.Errors));
            if (verify)
            {
                Extractor.Verify(scan.Archives, default);
                log.WriteLine($"Verified {scan.Archives.Count} ZIPs.");
                return 0;
            }
            if (report != null && Path.Exists(report)) throw new IOException("Choose a new report filename.");
            var plan = MergePlan.Create(scan.Archives).Exclude(patterns);
            if (plan.GapWarning != null) log.WriteLine(plan.GapWarning);
            if (flat) plan = plan.Flatten();
            if (deduplicate)
            {
                var skip = Extractor.Duplicates(plan, default).SelectMany(g => g.Skip(1)).ToHashSet();
                plan = plan.Map(n => skip.Contains(n) ? null : n.RelativePath);
            }
            List<Published> files;
            try { files = Extractor.Run(plan, target, options); }
            catch (Exception ex)
            {
                if (report != null) History.Create(scan.Archives, plan, target, null, ex.Message).Export(report);
                throw;
            }
            var history = History.Create(scan.Archives, plan, target, files);
            if (report != null) history.Export(report);
            log.WriteLine($"{history.Status} — {target}");
            return 0;
        }
        catch (Exception ex) { log.WriteLine(ex.Message); return 1; }
    }
}
