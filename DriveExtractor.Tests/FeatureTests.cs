using DriveExtractor.Core;
using DriveExtractor;
using System.Diagnostics;
using System.Net;
using System.IO.Compression;

internal static class FeatureTests
{
    static void Check(bool success, string title)
    {
        if (!success) throw new Exception(title);
        Console.WriteLine("PASS  " + title);
    }
    public static void Performance()
    {
        var clock = Stopwatch.StartNew();
        var members = Enumerable.Range(0,200000).Select(i =>
        {
            string path = $"folder{i/500}/file{i}.bin";
            return new Member(i,path,path.Split('/'),false,16L << 20,0);
        }).ToArray();
        var archive = new Archive("takeout-20261224T120000Z-001.zip",1000,DateTime.UtcNow,members);
        var plan = MergePlan.Create([archive]);
        var elapsed = clock.Elapsed;
        var mapped = Recipe.Capture(plan).Build([archive]);
        Check(mapped.FileCount == members.Length && mapped.Root.Bytes == (16L << 20)*members.Length &&
            mapped.Folders.Count == 400 && clock.Elapsed < TimeSpan.FromMinutes(2),
            $"200,000 simulated files (3 TiB), initial preview {elapsed.TotalSeconds:0.00}s, with rebuild {clock.Elapsed.TotalSeconds:0.00}s");
        Check(Downloads.Warnings([archive]).Any(),"Warn about excessive expansion");
        clock.Restart();
        var filtered = plan.Exclude("*1.bin");
        var picked = plan.SelectItems(plan.Root.Children.Take(200).SelectMany(n => n.Leaves()).ToHashSet(),false);
        Check(filtered.FileCount == 180000 && picked.FileCount == 100000 && clock.Elapsed < TimeSpan.FromMinutes(1),
            $"Filter and select within 200,000 files {clock.Elapsed.TotalSeconds:0.00}s");

        string root = Directory.CreateTempSubdirectory("drive-performance-").FullName;
        try
        {
            // Real ZIP64 archives: one with many entries, one with an entry over 4 GiB that stays small on disk.
            var many = Path.Combine(root,"many.zip");
            using (var zip = ZipFile.Open(many,ZipArchiveMode.Create))
                for (int i = 0; i < 100000; i++)
                    using (var stream = zip.CreateEntry($"folder{i/1000}/file{i}.txt",CompressionLevel.NoCompression).Open()) stream.WriteByte((byte)i);
            clock.Restart();
            var entries = Archive.Read(many);
            var preview = MergePlan.Create([entries]);
            Check(preview.FileCount == 100000 && clock.Elapsed < TimeSpan.FromMinutes(1),$"Import a ZIP with 100,000 entries {clock.Elapsed.TotalSeconds:0.00}s");
            var subset = preview.SelectItems(preview.Root.Children.Take(5).SelectMany(n => n.Leaves()).ToHashSet(),false);
            clock.Restart();
            Check(Extractor.Run(subset,Path.Combine(root,"output"),new()).Count == 5000 && clock.Elapsed < TimeSpan.FromMinutes(1),
                $"Extract 5,000 small files {clock.Elapsed.TotalSeconds:0.00}s");
            var large = Path.Combine(root,"large.zip");
            const long length = (4L << 30) + 1;
            using (var zip = ZipFile.Open(large,ZipArchiveMode.Create))
            using (var stream = zip.CreateEntry("large.bin",CompressionLevel.Fastest).Open())
            {
                var block = new byte[1 << 20];
                for (long left = length; left > 0; left -= block.Length) stream.Write(block,0,(int)Math.Min(left,block.Length));
            }
            clock.Restart();
            var big = Archive.Read(large);
            Extractor.Verify([big],default);
            Check(big.Members.Single().Length == length && clock.Elapsed < TimeSpan.FromMinutes(2),$"Verify a file over 4 GiB {clock.Elapsed.TotalSeconds:0.00}s");
        }
        finally { Directory.Delete(root,true); }
    }

    private sealed class DriveHandler : HttpMessageHandler
    {
        private int busy;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var uri = request.RequestUri!;
            if (request.Headers.Authorization?.Parameter != "test" || uri.Host != "www.googleapis.com") throw new Exception("Wrong client request.");
            if (uri.AbsolutePath == "/drive/v3/files/denied" || uri.AbsolutePath == "/drive/v3/files/busy" && Interlocked.Increment(ref busy) == 1)
                return Task.FromResult(new HttpResponseMessage(uri.AbsolutePath.EndsWith("busy") ? HttpStatusCode.TooManyRequests : HttpStatusCode.Forbidden));
            string data = uri.AbsolutePath switch
            {
                "/drive/v3/files" when uri.Query.Contains("mixed") => """{"files":[{"id":"form","name":"Survey","mimeType":"application/vnd.google-apps.form"},{"id":"denied","name":"private.txt","mimeType":"text/plain"},{"id":"busy","name":"later.txt","mimeType":"text/plain"},{"id":"link","name":"Linked.txt","mimeType":"application/vnd.google-apps.shortcut","shortcutDetails":{"targetId":"txt","targetMimeType":"text/plain"}},{"id":"loop","name":"Loop","mimeType":"application/vnd.google-apps.shortcut","shortcutDetails":{"targetId":"mixed","targetMimeType":"application/vnd.google-apps.folder"}}]}""",
                "/drive/v3/files/mixed" => """{"id":"mixed","name":"Mixed","mimeType":"application/vnd.google-apps.folder"}""",
                "/drive/v3/files/busy" => "retried",
                "/drive/v3/files/txt" when !uri.Query.Contains("alt=media") => """{"id":"txt","name":"original.txt","mimeType":"text/plain"}""",
                "/drive/v3/files" when uri.Query.Contains("pageToken=") => """{"files":[{"id":"txt","name":"readme.docx","mimeType":"text/plain"}]}""",
                "/drive/v3/files" => """{"files":[{"id":"doc","name":"readme","mimeType":"application/vnd.google-apps.document"}],"nextPageToken":"a/b"}""",
                "/drive/v3/files/folder" => """{"id":"folder","name":"Trip","mimeType":"application/vnd.google-apps.folder"}""",
                "/drive/v3/files/doc/export" when uri.Query.Contains("wordprocessingml") => "export",
                "/drive/v3/files/txt" when uri.Query.Contains("alt=media") => "blob",
                _ => throw new Exception("Unexpected API path " + uri)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(data) });
        }
    }

    public static async Task Run(string root)
    {
        using var http = new HttpClient(new DriveHandler());
        var client = new DriveClient(http, _ => Task.FromResult("test"));
        var folder = await client.Get("https://drive.google.com/drive/folders/folder?usp=sharing",default);
        var output = (await client.Download([folder],root,null,default)).Target;
        Check(File.ReadAllText(Path.Combine(output,"Trip","readme.docx")) == "export" &&
            File.ReadAllText(Path.Combine(output,"Trip","readme (2).docx")) == "blob",
            "Drive folder link, pagination, Docs export, media and name conflicts");
        var mixed = await client.Download([await client.Get("mixed",default)],root,null,default);
        string mixedFolder = Path.Combine(mixed.Target,"Mixed");
        Check(File.ReadAllText(Path.Combine(mixedFolder,"later.txt")) == "retried" && File.ReadAllText(Path.Combine(mixedFolder,"Linked.txt")) == "blob" &&
            mixed.Skipped.Count == 3 && new[] { "Survey", "private.txt", "Loop" }.All(name => mixed.Skipped.Any(s => s.Contains(name))),
            "Drive follows shortcuts, retries rate limits and reports items it cannot download");
        try { DriveClient.ParseId("https://other.invalid/d/id"); throw new Exception("Accepted a non-Drive URL."); }
        catch (InvalidDataException) { Check(true,"Reject external Drive links"); }
        var zip = Path.Combine(root,"takeout-20261224T120000Z-001.zip");
        using (var z = ZipFile.Open(zip,ZipArchiveMode.Create))
        {
            void Write(string name,string body)
            {
                using var writer = new StreamWriter(z.CreateEntry("Takeout/Google Photos/old/" + name).Open());
                writer.Write(body);
            }
            Write("pic.jpg","picture");
            Write("metadata.json","""{"title":"Paris"}""");
            Write("pic.jpg.supplemental-metadata.json","""{"title":"pic.jpg","photoTakenTime":{"timestamp":"1609459200"}}""");
        }
        var album = Downloads.Albums(MergePlan.Create([Archive.Read(zip)]),default);
        var result = Path.Combine(root,"Photos restored");
        Extractor.Run(album,result,new(PhotoDates:true));
        var photo = Path.Combine(result,"Takeout","Google Photos","Paris","pic.jpg");
        Check(File.ReadAllText(photo)=="picture" && File.GetLastWriteTimeUtc(photo).Year == 2021,"Restore Takeout album and sidecar photo date");
        Check(Downloads.Missing([Path.GetFileName(zip), "takeout-20261224T120000Z-003.zip"]).SequenceEqual(["002"]),"Download set identifies gaps");
        File.WriteAllText(zip+".crdownload","");
        Check(Importer.Scan([zip],[]).Errors.Count==1,"Avoid an incomplete download");
        File.Delete(zip+".crdownload");
        File.WriteAllText(photo,"keep");
        var decisions = new Dictionary<string,Conflict> { [Path.GetRelativePath(result,photo)] = Conflict.Skip };
        var published = Extractor.Run(album,result,new(Conflict:Conflict.KeepBoth, Decisions:decisions));
        Check(File.ReadAllText(photo)=="keep" && published.Count(p=>p.Skipped)==1 &&
            published.Count(p=>p.RelativePath.Contains("(2)"))==2,"Individual conflicts override keep-both without changing the source");
        var invalid = new Preferences { ParallelJobs = 10 };
        var settings = Path.Combine(root,"invalid-settings.json");
        invalid.Save(settings);
        try { Preferences.Load(settings); throw new Exception("Invalid concurrency accepted."); }
        catch (System.Text.Json.JsonException) { Check(true,"Reject invalid concurrency in settings backups"); }
        Parts(Directory.CreateDirectory(Path.Combine(root,"part-status")).FullName);
        PhotoDates(Directory.CreateDirectory(Path.Combine(root,"photo-dates")).FullName);
        LostDrive(Directory.CreateDirectory(Path.Combine(root,"lost-drive")).FullName);
        Temporary(Directory.CreateDirectory(Path.Combine(root,"temporary")).FullName);
        Startup(Directory.CreateDirectory(Path.Combine(root,"startup")).FullName);
        KeyBindings();
        Languages();
    }

    static string Zip(string path, params (string Name,string Body)[] files)
    {
        using var zip = ZipFile.Open(path,ZipArchiveMode.Create);
        foreach (var (name,body) in files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(body);
        }
        return path;
    }

    static void Parts(string root)
    {
        Check(Downloads.Missing(["Trip-20261224T120000Z-1-001.zip","Trip-20261224T120000Z-1-003.zip","Trip-20261224T120000Z-2-001.zip"]).SequenceEqual(["1-002"]),
            "Numbered series do not hide or invent missing parts");
        string Name(int part) => Path.Combine(root,$"Trip-20261224T120000Z-{part:000}.zip");
        var first = Zip(Name(1),("a.txt","a"));
        Zip(Name(2),("b.txt","b"));
        File.WriteAllText(Name(3),"damaged");
        File.WriteAllText(Name(5) + ".crdownload","");
        Zip(Path.Combine(root,"Other-20261224T120000Z-009.zip"),("x","x"));
        var states = Downloads.Inspect([Archive.Read(first)],default);
        Check(states.Select(s => (s.Label,s.State)).SequenceEqual([("001",PartState.Complete),("002",PartState.Available),
            ("003",PartState.Damaged),("004",PartState.Missing),("005",PartState.Downloading)]),
            "Download overview separates complete, available, damaged, missing and downloading parts");
        var loading = Path.Combine(root,"loading.zip");
        using (var writer = new FileStream(loading,FileMode.Create,FileAccess.Write,FileShare.Read))
            Check(Downloads.Busy(loading) && Downloads.Waiting(loading,false) == loading,"A ZIP that is still being written counts as a download in progress");
        Check(!Downloads.InUse(loading) && Downloads.Waiting(root,true) == null,"An abandoned partial file does not block its folder");
    }

    static void PhotoDates(string root)
    {
        string At(string name) => Path.Combine(root,name);
        string sidecar = """{"title":"IMG_1.jpg","photoTakenTime":{"timestamp":"1609459200"}}""";
        string longName = "A photograph with a remarkably long file name.jpg";
        var media = new[] { "IMG_1.jpg","IMG_1(1).jpg","IMG_1-edited.jpg","IMG_1.mp4","IMG_2.png",longName };
        foreach (var name in media.Append("untouched.jpg")) File.WriteAllText(At(name),"x");
        File.WriteAllText(At("IMG_1.jpg.supplemental-metadata.json"),sidecar);
        File.WriteAllText(At("IMG_1.jpg(1).json"),sidecar);
        File.WriteAllText(At("IMG_2.png.supplemental-me.json"),sidecar.Replace("IMG_1.jpg","IMG_2.png"));
        File.WriteAllText(At(longName[..46] + ".json"),sidecar.Replace("IMG_1.jpg","unrelated title.jpg"));
        File.WriteAllText(At("broken.json"),"{");
        Downloads.RestorePhotoDates(Directory.GetFiles(root),default);
        Check(media.All(name => File.GetLastWriteTimeUtc(At(name)).Year == 2021) && File.GetLastWriteTimeUtc(At("untouched.jpg")).Year != 2021,
            "Photo dates cover copies, edits, motion videos and shortened Takeout names only");
        var album = Zip(At("album.zip"),("Google Fotos/a1/Metadaten.json","""{"title":"Berlin: 2021"}"""),("Google Fotos/a1/x.jpg","x"));
        Check(Downloads.Albums(MergePlan.Create([Archive.Read(album)]),default).Folders.Any(f => f.Name.StartsWith("Berlin")),
            "Rebuild albums from localized metadata with a Windows-safe title");
    }

    sealed class Unplug : IProgress<Transfer>
    {
        public void Report(Transfer value)
        {
            if (value.Completed == 0) return;
            Extractor.DriveReady = _ => false;
            throw new IOException("The device is not ready.");
        }
    }

    static void LostDrive(string root)
    {
        var plan = MergePlan.Create([Archive.Read(Zip(Path.Combine(root,"in.zip"),("one.txt","one"),("two.txt","two")))]);
        var id = Guid.NewGuid();
        string target = Path.Combine(root,"result"), stage = Path.Combine(root,$".drive-{id:N}");
        try
        {
            Extractor.Run(plan,target,new(),new Unplug(),job:id);
            throw new Exception("Continued without a drive.");
        }
        catch (DriveUnavailableException) { Check(Directory.Exists(stage) && !Directory.Exists(target),"A disconnected drive keeps the finished files staged"); }
        finally { Extractor.DriveReady = Directory.Exists; }
        Extractor.Run(plan,target,new(),job:id);
        Check(File.ReadAllText(Path.Combine(target,"two.txt")) == "two" && !Directory.Exists(stage),"The same job resumes after the drive returns");
    }

    static void Temporary(string root)
    {
        string Folder(string name)
        {
            string path = Directory.CreateDirectory(Path.Combine(root,name)).FullName;
            File.WriteAllText(Path.Combine(path,"data"),"1234");
            return path;
        }
        var active = Guid.NewGuid();
        string abandoned = Folder($".drive-{Guid.NewGuid():N}"), saved = Folder($".drive-{active:N}"), user = Folder(".drive-backup");
        string merge = Folder($".drive-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(merge,Guid.NewGuid().ToString("N")));
        var later = DateTime.UtcNow.AddMinutes(1);
        var leftover = TemporaryFiles.Find([root,root],new HashSet<Guid> { active },later);
        Check(leftover.Count == 1 && leftover[0] == new Leftover(abandoned,4),"Cleanup lists abandoned staging, not saved jobs, merge backups or user folders");
        Check(TemporaryFiles.Find([root],new HashSet<Guid>(),DateTime.UtcNow.AddDays(-1)).Count == 0,"Cleanup ignores recent staging folders");
        TemporaryFiles.Delete(leftover[0],later);
        Check(!Directory.Exists(abandoned) && Directory.Exists(saved) && Directory.Exists(user) && Directory.Exists(merge),"Cleanup deletes only the listed folder");
    }

    static void Startup(string root)
    {
        var file = Path.Combine(root,"launch.json");
        Records.Save(file,LaunchRecord.Next(null,"1.2.0").Healthy());
        var attempts = Enumerable.Range(0,3).Select(_ => LaunchRecord.Begin(file,"1.3.0")).ToArray();
        Check(!attempts[1].OfferRollback && attempts[2] is { OfferRollback: true, Previous: "1.2.0" },"Offer the previous version after two failed starts of an update");
        Records.Save(file,attempts[2].Healthy());
        Check(!LaunchRecord.Begin(file,"1.3.0").OfferRollback && LaunchRecord.Begin(file,"1.2.0").Previous == null,"A healthy start or a rollback clears the offer");
        File.WriteAllText(file,"{");
        Check(LaunchRecord.Begin(file,"1.3.0").Failures == 1,"A damaged launch record cannot block startup");
        var settings = Path.Combine(root,"settings.json");
        bool simple = Preferences.Load(settings).Simple;
        File.WriteAllText(settings,"{}");
        Check(simple && !Preferences.Load(settings).Simple,"New profiles start simplified and existing profiles keep the full interface");
    }

    static void KeyBindings()
    {
        var rename = Shortcuts.Actions.First(a => a.Name == "Rename the focused item");
        var filter = Shortcuts.Actions.First(a => a.Name == "Filter");
        var search = Shortcuts.Actions.First(a => a.Name == "Search the preview");
        Check(Shortcuts.Actions.Where(a => a.Default != "").All(a => Shortcut.Parse(a.Default) is { } key && key.ToString() == a.Default &&
            Shortcuts.Problem(a, key) == null && Shortcuts.Owner("", key) == a) && Shortcuts.Actions.All(a => Localizer.Catalog.ContainsKey(a.Name)),
            "Default shortcuts are valid, unique and translated");
        var f2 = Shortcut.Parse("F2")!.Value;
        var saved = Shortcuts.Set("", filter, f2);
        Check(Shortcuts.Owner(saved, f2) == filter && Shortcuts.For(saved, rename) == null && Shortcuts.Valid(saved), "Assigning a used shortcut removes it from the other action");
        Check(Shortcuts.Set(Shortcuts.Set(saved, rename, f2), filter, null) == "", "Restoring the defaults leaves nothing to save");
        Check(Shortcuts.For("Filter=Ctrl+F", search) == null, "A saved shortcut wins over a default");
        var equals = Shortcuts.Set("", filter, new Shortcut(187, true));
        Check(Shortcuts.For(equals, filter) == new Shortcut(187, true) && Shortcuts.Valid(equals), "Save shortcuts with symbols");
        Check(Shortcuts.Problem(filter, new Shortcut(46)) != null && Shortcuts.Problem(rename, new Shortcut(46)) == null &&
            Shortcuts.Problem(filter, new Shortcut('E')) != null && Shortcuts.Problem(filter, new Shortcut('C', true)) != null &&
            Shortcuts.Problem(filter, new Shortcut(13, true)) != null, "Reject reserved keys and plain letters");
        Check(!Shortcuts.Valid("Filter") && !Shortcuts.Valid("Filter=E") && !Shortcuts.Valid("Filter=F3\nVerify=F3") && Shortcuts.Valid("Retired action=F3"),
            "Reject damaged shortcut settings");
    }

    static void Languages()
    {
        static string[] Slots(string text) => System.Text.RegularExpressions.Regex.Matches(text,@"\{\d\}").Select(m => m.Value).Order().ToArray();
        var invalid = Localizer.Catalog.Values.Where(row => row.Length != Localizer.Codes.Length || row.Any(string.IsNullOrWhiteSpace) ||
            row.Any(text => !Slots(text).SequenceEqual(Slots(row[0])))).Select(row => row[0]).ToArray();
        Check(invalid.Length == 0,$"{Localizer.Catalog.Count} complete translation rows with matching placeholders {string.Join("; ",invalid)}");
        try
        {
            Localizer.Language = 2;
            Check(Localizer.L("Cancel extraction") == "Entpacken abbrechen" && Localizer.L("trip.zip changed since import. Remove it and add it again.").StartsWith("trip.zip wurde") &&
                Localizer.L("Could not save your jobs. Choose a parent folder.").EndsWith("Wähle einen übergeordneten Ordner.") &&
                Localizer.L("Canceled\n3 extracted, 1 skipped") == "Abgebrochen\n3 entpackt, 1 übersprungen" && Localizer.L("Holiday photos") == "Holiday photos",
                "Translate exact text, finished messages, nested errors and separate lines");
            var settings = Path.Combine(Path.GetTempPath(), $"drive-language-{Guid.NewGuid():N}.json");
            try
            {
                Check(Localizer.Codes.Length == 12 && Localizer.Codes.Select((code,index) =>
                {
                    Localizer.Language = index;
                    File.WriteAllText(settings, $$"""{"Language":"{{code}}"}""");
                    return Preferences.Load(settings).Language == code && Localizer.RightToLeft == (code is "ar" or "ur") &&
                        (index == 0 || Localizer.L("trip.zip is not a ZIP file.") is var text && text.Contains("trip.zip") && !text.Contains("is not"));
                }).All(ok => ok),"Save every language and translate finished messages in it");
            }
            finally { File.Delete(settings); }
        }
        finally { Localizer.Language = 0; }
    }
}
