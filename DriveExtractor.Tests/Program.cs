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
    if (args is ["--performance"]) { FeatureTests.Performance(); return; }
    if (args is ["--list-releases"])
    {
        foreach (var v in await ReleaseCatalog.List(CancellationToken.None))
            Console.WriteLine($"{v.Version} · {v.Tag} · {v.Date:d} · prerelease={v.Prerelease} · installable={v.Installable}");
        return;
    }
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
    Check(Throws<InvalidDataException>(() => Extractor.Verify(damagedPlan.Archives, default)), "Preflight catches damaged file data");
    var workPath = MakeZip(Path.Combine(root, "Trip-20260322T105957Z-001.zip"),
        ("a/test.txt", "duplicate"), ("b/test.txt", "duplicate"), ("b/data.csv", "1,2"),
        ("empty1/", ""), ("empty2/", ""), ("c/skip.tmp", "x"), ("aux.txt", "converted"));
    var work = Archive.Read(workPath, repairNames: true);
    Check(work.Members.Last().Parts.Single() == "_aux.txt" &&
        Throws<InvalidDataException>(() => Archive.Read(Path.Combine(root, "bad0.zip"), repairNames: true)),
        "Windows repair preserves traversal protection");
    var original = MergePlan.Create([work]);
    Check(Preview.Groups([..scan.Archives, work, Archive.Read(collision)], true).Count() == 3 &&
        Preview.Groups([work, Archive.Read(collision)], false).Count() == 1, "Group timestamped collections and allow manual combining");
    var filtered = original.Exclude("*.tmp");
    var edited = filtered.Edit(filtered.Root.Children.First(), "moved");
    Check(edited.FileCount == 4 && edited.Folders.Any(f => f.Name == "moved") && original.FileCount == 5,
        "Exclusions and non-destructive folder rename preserve the original");
    Check(Throws<InvalidDataException>(() => edited.Edit(edited.Root.Children.First(), @"..\escape")),
        "Reject unsafe preview edits");
    Check(edited.Flatten().Folders.Count == 0 && edited.Flatten().Renamed == 1, "Flatten keeps duplicate filenames");
    var duplicates = Extractor.Duplicates(edited, default).Single();
    Check(duplicates.Length == 2 && duplicates.All(n => n.Name == "test.txt"), "Duplicate detection compares matching content");
    var selected = edited.SelectItems([.. duplicates], false);
    var drag = edited.SelectItems([.. duplicates], true);
    Check(selected.FileCount == 2 && selected.Folders.Count == 2 && drag.Folders.Count == 0 &&
        drag.Root.Children.Select(n => n.Name).ToHashSet().SetEquals(["test.txt", "test (2).txt"]),
        "Checked extraction preserves paths and drag gives colliding selections unique names");
    Check(Encoding.UTF8.GetString(Extractor.ReadPreview(work, duplicates[0].Entry!, 100)) == "duplicate" &&
          Throws<IOException>(() => Extractor.ReadPreview(work, duplicates[0].Entry!, 2)), "Bounded verified file preview");

    var job = new Job(Guid.NewGuid(), Path.Combine(root, "resumed"), new(), Recipe.Capture(edited));
    var record = Path.Combine(root, "pending.json");
    Records.Save(record, job);
    using var pause = new CancellationTokenSource();
    var stage = Path.Combine(root, $".drive-{job.Id:N}");
    Check(Throws<OperationCanceledException>(() => Extractor.Run(edited, job.Target, job.Options, new CancelProgress(pause),
        pause.Token, job.Id, () => true)) && Directory.Exists(stage) && !Directory.Exists(job.Target),
        "Saving an interrupted job keeps its staging area private to the job");
    File.WriteAllText(Path.Combine(stage, duplicates[0].RelativePath), "incomplete");
    job = Records.Read<Job>(record);
    var resumed = job.Recipe.Build(job.Recipe.Reopen(default));
    var outputFiles = Extractor.Run(resumed, job.Target, job.Options, job: job.Id);
    Check(outputFiles.Count == 4 && File.ReadAllText(Path.Combine(job.Target, duplicates[0].RelativePath)) == "duplicate" &&
        !Directory.Exists(stage), "Restart verifies completed files and rewrites partial contents");
    var existing = Path.Combine(job.Target, "_aux.txt");
    File.WriteAllText(existing, "old");
    var skipped = Extractor.Run(edited, job.Target, new(Conflict: Conflict.Skip));
    Check(skipped.All(r => r.Skipped) && File.ReadAllText(existing) == "old", "Skip existing files");
    var both = Extractor.Run(edited, job.Target, new(Conflict: Conflict.KeepBoth));
    Check(both.All(r => r.RelativePath != r.File.RelativePath) && File.ReadAllText(existing) == "old", "Keep both in existing destination");
    Extractor.Run(edited, job.Target, new(Conflict: Conflict.Replace));
    Check(File.ReadAllText(existing) == "converted", "Explicit replacement publishes verified contents");
    var report = History.Create([work], edited, job.Target, both);
    var csv = Path.Combine(root, "report.csv");
    report.Export(csv);
    Check(File.ReadAllText(csv).Contains("Excluded") && File.ReadAllText(csv).Contains("Renamed"),
        "CSV includes exclusions and changed destination names");
    var rollbackPath = MakeZip(Path.Combine(root, "rollback.zip"), ("first", "new"), ("second", "failure"));
    var rollback = Directory.CreateDirectory(Path.Combine(root, "rollback")).FullName;
    Directory.CreateDirectory(Path.Combine(rollback, "second"));
    File.WriteAllText(Path.Combine(rollback, "first"), "old");
    Check(Throws<IOException>(() => Extractor.Run(MergePlan.Create([Archive.Read(rollbackPath)]), rollback,
        new(Conflict: Conflict.Replace))) && File.ReadAllText(Path.Combine(rollback, "first")) == "old",
        "A later merge error restores earlier replacements");
    var cli = Path.Combine(root, "cli");
    Check(CommandLine.Run(["--extract", cli, "--repair", "--exclude", "*.tmp", "--deduplicate", "--flatten", workPath],
        Console.Out) == 0 && Directory.GetFiles(cli).Length == 3, "Command-line extraction applies selected transformations");
    Check(CommandLine.Run(["--verify", corrupt], TextWriter.Null) != 0, "CLI verification returns failure for bad ZIPs");
    var parallel = MergePlan.Create([work, Archive.Read(part1)]);
    Check(Extractor.Run(parallel, Path.Combine(root, "parallel"), new(Workers: 2)).Count == 10, "Parallel ZIP extraction");
    var moreSettings = defaults with { GroupDownloads = false, Notifications = true, OfferCleanup = true,
        WatchDownloads = true, Exclusions = "desktop.ini;*.tmp", Workers = 4 };
    moreSettings.Save(settingsFile);
    Check(Preferences.Load(settingsFile) == moreSettings, "New automation and performance settings survive restart");
    Check(Extractor.MissingParts([Archive.Read(part1)], [part1, part3, workPath]).SequenceEqual([part3]),
        "Missing parts match the exact Drive download stamp and exclude existing ZIPs");
    Check(Throws<InvalidDataException>(() => Extractor.NextDestination(root, @"..\bad")), "Reject unsafe output folder override");
    var inner = MakeZip(Path.Combine(root, "inner.zip"), ("Drive/Trip/report.txt", "first"),
        ("Drive/Trip/stops/list.txt", "second"));
    var innerPlan = MergePlan.Create([Archive.Read(inner)]).StripWrapper();
    Check(innerPlan.Root.Children.Any(n => n.Name == "report.txt") && innerPlan.Folders.Single().Name == "stops",
        "Strip only common outer directories");
    var combined = Path.Combine(root, "combined.zip");
    Extractor.CombineZip(edited, combined, default);
    var exported = Archive.Read(combined);
    Extractor.Verify([exported], default);
    Check(exported.FileCount == edited.FileCount && exported.Members.Any(m => m.Original == "moved/test.txt"),
        "Single ZIP export uses edited paths, filters and verified contents");
    Check(Throws<IOException>(() => Extractor.CombineZip(edited, combined, default)), "Combined ZIP never replaces an existing file");
    string outer = Path.Combine(root, "outer.zip");
    using (var zip = ZipFile.Open(outer, ZipArchiveMode.Create)) zip.CreateEntryFromFile(inner, "collection/inner.zip");
    string nestedOut = Path.Combine(root, "nested-result");
    Extractor.Run(MergePlan.Create([Archive.Read(outer)]), nestedOut, new(ReadBack: true, Nested: true));
    Check(File.Exists(Path.Combine(nestedOut, "collection/inner.zip")) &&
        File.ReadAllText(Path.Combine(nestedOut, "collection/inner/Drive/Trip/report.txt")) == "first",
        "Nested extraction verifies written bytes and preserves the embedded ZIP");
    string collisions = Path.Combine(root, "nested-collisions.zip");
    using (var zip = ZipFile.Open(collisions, ZipArchiveMode.Create))
    {
        zip.CreateEntry("inner/");
        zip.CreateEntryFromFile(inner, "inner.zip");
        zip.CreateEntryFromFile(inner, "inner (2).zip");
    }
    string expanded = Path.Combine(root, "nested-collisions");
    Extractor.Run(MergePlan.Create([Archive.Read(collisions)]), expanded, new(Nested: true));
    Check(Directory.GetDirectories(expanded).Length == 3 &&
        Directory.GetFiles(expanded, "report.txt", SearchOption.AllDirectories).Length == 2,
        "Embedded ZIPs reserve distinct folder names before publishing");
    var compare = Path.Combine(root, "compare");
    Extractor.Run(innerPlan, compare, new(ReadBack: true));
    Check(Extractor.Compare(innerPlan, compare, default).All(s => s.StartsWith("Same size")), "Compare output against ZIP size and CRC");
    var incoming = Path.Combine(compare, "report.txt");
    File.WriteAllText(incoming, "local");
    var newer = Extractor.Run(innerPlan, compare, new(Conflict: Conflict.Newer));
    Check(newer.All(f => f.Skipped) && File.ReadAllText(incoming) == "local", "Newer rule keeps newer or equal local files");
    var different = Extractor.Run(innerPlan, compare, new(Conflict: Conflict.Different));
    Check(different.Count(f => f.Skipped) == 1 && File.ReadAllText(incoming) == "first", "Different rule compares bytes and replaces only changed files");
    File.SetLastWriteTimeUtc(incoming, new DateTime(2001, 1, 1));
    Check(Extractor.Run(innerPlan, compare, new(Conflict: Conflict.Newer)).Count(f => !f.Skipped) == 1,
        "Incoming ZIP timestamp controls newer-only replacement");
    Check(Throws<InvalidOperationException>(() => Extractor.Run(innerPlan, compare, new(Conflict: Conflict.Replace, Nested: true))),
        "Nested output cannot overwrite an existing directory");
    using var cts = new CancellationTokenSource();
    Check(Throws<OperationCanceledException>(() => Extractor.Extract(collisionPlan, next, new CancelProgress(cts), cts.Token)) &&
          Clean(), "Cancellation before publication removes staged files");
    await FeatureTests.Run(root);
    await VersionTests.Run(Path.Combine(root, "versions"));
}
finally
{
    if (!demo) Directory.Delete(root, true);
}

sealed class CancelProgress(CancellationTokenSource cts) : IProgress<Transfer>
{
    public void Report(Transfer value) => cts.Cancel();
}
