using System.IO.Compression;
using System.Text;
using DriveExtractor.Core;
using DriveExtractor;

static string MakeZip(string path, params (string Name, string Data)[] entries)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
    foreach (var (name, data) in entries)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        entry.LastWriteTime = new DateTimeOffset(2015, 6, 12, 12, 15, 0, TimeSpan.Zero);
        using var output = entry.Open();
        output.Write(Encoding.UTF8.GetBytes(data));
    }
    return path;
}

static void Check(bool success, string label)
{
    if (!success) throw new Exception($"Failed: {label}");
    Console.WriteLine($"PASS  {label}");
}

static bool Throws<T>(Action action) where T : Exception
{
    try { action(); return false; }
    catch (T) { return true; }
}

var demo = args.Length == 2 && args[0] == "--sample";
var root = demo ? Path.GetFullPath(args[1]) : Directory.CreateTempSubdirectory("drive-tests-").FullName;
try
{
    if (args is ["--verify-release", var releaseDirectory])
    {
        await UpdateTests.Verify(Path.GetFullPath(releaseDirectory), root);
        return;
    }

    var part1 = MakeZip(Path.Combine(root, "Photos-20260321T105957Z-001.zip"),
        ("My Drive/Travel/Notes.txt", "original"), ("My Drive/Travel/Paris/café.txt", "un café"),
        ("My Drive/Travel/Paris/Itinerary.txt", "day 1"), ("My Drive/Invoices/2025.csv", "Total,12"),
        ("My Drive/Empty/", ""), ("Readme.txt", "a sample"));
    var part3 = MakeZip(Path.Combine(root, "parts", "Photos-20260321T105957Z-003.ZIP"),
        ("my drive/Travel/notes.txt", "another copy"), ("My Drive/Travel/Paris/Day 2.txt", "day 2"),
        ("My Drive/Invoices/2026.csv", "Total,15"), ("My Drive/Travel/Rome/Map.txt", "piazza"),
        ("My Drive/Zero.txt", ""));
    if (demo) return;

    const string history = "# History\r\n## 1.1.1\r\nNew\r\n## 1.1\r\n### Changes\r\n- **Ready**\r\n\r\n## 1.0\r\nFirst";
    var versions = ReleaseNotes.ReadHistory(history, "1.1.0").ToArray();
    Check(versions.Length == 2 && versions[0] == new ReleaseNotes("1.1", "### Changes\r\n- **Ready**") &&
        versions[1] == new ReleaseNotes("1.0", "First"), "Release history preserves Markdown and hides future versions");
    Check(ReleaseNotes.DisplayVersion("1.0.0") == "1.0" && ReleaseNotes.DisplayVersion("1.0.1") == "1.0.1",
        "Show major and minor, retaining nonzero patches");
    var settingsFile = Path.Combine(root, "prefs", "settings.json");
    var defaults = Preferences.Load(settingsFile);
    Check(defaults.IncludeSubfolders && defaults.PreserveDates && !defaults.OpenWhenDone &&
          defaults.Theme == AppTheme.System && defaults.Preview == PreviewMode.Automatic &&
          defaults.DestinationParent(part1, null) == root, "Fresh settings preserve existing behavior");
    var changed = new Preferences
    {
        IncludeSubfolders = false, OpenWhenDone = true, PreserveDates = false,
        Theme = AppTheme.Dark, Preview = PreviewMode.Expanded, OutputDirectory = Path.Combine(root, "parts")
    };
    changed.Save(settingsFile);
    Check(Preferences.Load(settingsFile) == changed, "All six settings survive a restart");
    Check(changed.DestinationParent(part1, null) == changed.OutputDirectory &&
          changed.DestinationParent(part1, root) == root, "Per-job destination overrides saved default");
    defaults.Save(settingsFile);
    Check(Preferences.Load(settingsFile) == defaults, "Saved defaults replace earlier choices");
    File.WriteAllText(settingsFile, """{"Preview":100}""");
    Check(Throws<System.Text.Json.JsonException>(() => Preferences.Load(settingsFile)), "Reject invalid saved preview mode");
    Check(Importer.Scan([root], [], includeSubfolders: false).Archives.Single().Path == part1 &&
          Importer.Scan([root, part3], [], includeSubfolders: false).Archives.Count == 2,
          "Top-level scan still allows manually added nested ZIPs");

    var scan = Importer.Scan([root, part1, part3], []);
    Check(scan.Archives.Count == 2 && scan.Errors.Count == 0, "Recursive folder scan, mixed case and duplicate imports");
    var plan = MergePlan.Create(scan.Archives);
    Check(plan.GapWarning?.Contains("002") == true, "Missing middle part");
    var drive = plan.Root.Children.Single(n => n.Name == "My Drive");
    Check(defaults.ExpandedFolders(plan).Single() == drive &&
          !(defaults with { Preview = PreviewMode.Collapsed }).ExpandedFolders(plan).Any() &&
          changed.ExpandedFolders(plan).ToHashSet().SetEquals(plan.Folders.Where(f => f.Children.Count > 0)),
          "Preview modes expand the expected folders");
    Check(drive.Sources.SetEquals([0, 1]) && drive.Children.Count == 4, "Folders merge across parts and report both sources");
    Check(plan.FileCount == 10 && plan.Renamed == 1, "Preview counts");
    var destination = Extractor.NextDestination(root);
    Extractor.Extract(plan, destination);
    string Output(string path) => Path.Combine(destination, path);
    Check(File.GetLastWriteTimeUtc(Output("Readme.txt")).Year == 2015, "Original file date preserved");
    string fresh = Path.Combine(root, "fresh");
    Extractor.Extract(plan, fresh, preserveDates: false);
    Check(File.GetLastWriteTimeUtc(Path.Combine(fresh, "Readme.txt")) > DateTime.UtcNow.AddMinutes(-1),
          "New file gets extraction date when date preservation is off");
    Check(File.ReadAllText(Output("My Drive/Travel/Notes.txt")) == "original" &&
          File.ReadAllText(Output("My Drive/Travel/notes (2).txt")) == "another copy", "Duplicate names keep both contents");
    Check(File.ReadAllText(Output("My Drive/Travel/Paris/café.txt")) == "un café" &&
          File.ReadAllText(Output("My Drive/Travel/Paris/Day 2.txt")) == "day 2", "Unicode and nested paths");
    Check(Directory.Exists(Output("My Drive/Empty")) && new FileInfo(Output("My Drive/Zero.txt")).Length == 0,
        "Empty folders and zero-byte files");
    Check(Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length) == plan.Root.Bytes,
        "Actual output matches preview size");
    Check(Throws<IOException>(() => Extractor.Extract(plan, destination)) &&
          Extractor.NextDestination(root).EndsWith("(2)"), "Existing output untouched");

    var travel = drive.Children.Single(n => n.Name == "Travel");
    var folderDrop = Path.Combine(root, "folder-drop");
    Extractor.Extract(plan, folderDrop, selection: travel);
    Check(Directory.GetFileSystemEntries(folderDrop).Single() == Path.Combine(folderDrop, "Travel") &&
          File.ReadAllText(Path.Combine(folderDrop, "Travel", "Paris", "Day 2.txt")) == "day 2" &&
          File.ReadAllText(Path.Combine(folderDrop, "Travel", "Notes.txt")) == "original",
          "Folder drag includes only its subtree and combines files from both ZIPs");

    var renamed = travel.Children.Single(n => n.Renamed);
    var fileDrop = Path.Combine(root, "file-drop");
    Extractor.Extract(plan, fileDrop, selection: renamed);
    Check(File.ReadAllText(Directory.GetFileSystemEntries(fileDrop).Single()) == "another copy" &&
          File.Exists(Path.Combine(fileDrop, "notes (2).txt")), "File drag preserves the preview name");

    var emptyDrop = Path.Combine(root, "empty-drop");
    Extractor.Extract(plan, emptyDrop, selection: drive.Children.Single(n => n.Name == "Empty"));
    Check(Directory.Exists(Path.Combine(emptyDrop, "Empty")), "Empty folders can be dragged out");

    var collision = MakeZip(Path.Combine(root, "conflict.zip"), ("test", "data"), ("test/more", "nested"),
        ("test.txt", "a"), ("test.txt", "b"), ("test.txt", "c"));
    var collisionPlan = MergePlan.Create([Archive.Read(collision)]);
    var second = Extractor.NextDestination(root);
    Extractor.Extract(collisionPlan, second);
    Check(File.ReadAllText(Path.Combine(second, "test (2)")) == "data" &&
          File.ReadAllText(Path.Combine(second, "test (3).txt")) == "c", "File vs folder and repeated entries");
    int n = 0;
    foreach (var path in new[] { "../outside", @"dir\..\outside", "/absolute", "C:/file", "dir/file:stream", "aux.txt", "file. " })
    {
        var unsafeZip = MakeZip(Path.Combine(root, $"bad{n++}.zip"), (path, "x"));
        Check(Throws<InvalidDataException>(() => Archive.Read(unsafeZip)), $"Reject {path}");
    }

    var bad = Path.Combine(root, "damaged.zip");
    File.WriteAllText(bad, "invalid");
    var partial = Importer.Scan([part1, bad], []);
    Check(partial.Archives.Count == 1 && partial.Errors.Count == 1, "Report unreadable ZIPs and keep valid ones");
    var next = Extractor.NextDestination(root);
    bool Clean() => !Path.Exists(next) && !Directory.EnumerateDirectories(root, ".drive-*").Any();
    File.SetLastWriteTimeUtc(part3, DateTime.UtcNow.AddMinutes(-5));
    Check(Throws<IOException>(() => Extractor.Extract(plan, next)) && Clean(), "Reject changed part and roll back earlier writes");
    var corrupt = MakeZip(Path.Combine(root, "crc.zip"), ("file.txt", "UNIQUE-CONTENT"));
    var bytes = File.ReadAllBytes(corrupt);
    bytes[bytes.AsSpan().IndexOf("UNIQUE-CONTENT"u8)] ^= 1;
    File.WriteAllBytes(corrupt, bytes);
    var damagedPlan = MergePlan.Create([Archive.Read(corrupt)]);
    Check(Throws<InvalidDataException>(() => Extractor.Extract(damagedPlan, next)) && Clean(), "CRC error and cleanup");
    using var cts = new CancellationTokenSource();
    Check(Throws<OperationCanceledException>(() => Extractor.Extract(collisionPlan, next, new CancelProgress(cts), cts.Token)) &&
          Clean(), "Cancellation before publication removes staged files");
}
finally
{
    if (!demo) Directory.Delete(root, true);
}

sealed class CancelProgress(CancellationTokenSource cts) : IProgress<Transfer>
{
    public void Report(Transfer value) => cts.Cancel();
}
