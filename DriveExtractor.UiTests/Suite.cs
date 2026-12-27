using System.IO;
using System.IO.Compression;
using System.Windows.Automation;
using DriveExtractor.Core;

namespace DriveExtractor.UiTests;

// Each suite has its own profile, files and app instance, so suites can run side by side.
internal sealed class Suite
{
    public static readonly string[] Names = ["basics", "queue", "saved", "workspace", "parts", "interface", "recovery"];
    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly string? executable;
    private readonly string root, profile, inputs;

    private Suite(string? executable)
    {
        this.executable = executable;
        root = Path.Combine(Path.GetTempPath(), $"DriveExtractor-UI-{id}");
        profile = Path.Combine(root, "Profile");
        inputs = Path.Combine(root, "Test ZIPs");
    }

    public static bool Run(string name, string? executable)
    {
        var suite = new Suite(executable);
        try
        {
            Directory.CreateDirectory(suite.profile);
            Directory.CreateDirectory(suite.inputs);
            File.WriteAllText(Path.Combine(suite.profile, "automatic-updates.txt"), "False");
            File.WriteAllText(Path.Combine(suite.profile, "settings.json"), """{"RestoreJobs":false,"IntroSeen":true}""");
            Action test = name switch
            {
                "basics" => suite.Basics,
                "queue" => suite.Queue,
                "saved" => suite.Saved,
                "workspace" => suite.Workspace,
                "parts" => suite.Parts,
                "interface" => suite.Interface,
                "recovery" => suite.Recovery,
                _ => throw new ArgumentException($"Unknown suite {name}.")
            };
            test();
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL  {name}: {ex}");
            return false;
        }
        finally
        {
            if (Directory.Exists(suite.root)) Directory.Delete(suite.root, true);
        }
    }

    private void Zip(string file, params (string Path, string Content)[] files)
    {
        using var zip = ZipFile.Open(Path.Combine(inputs, file), ZipArchiveMode.Create);
        foreach (var item in files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(item.Path).Open());
            writer.Write(item.Content);
        }
    }

    private void Launch(Action<AppSession> test, params string[] paths)
    {
        using var app = new AppSession(id, executable, paths);
        try { test(app); }
        catch { app.Dump(); throw; }
    }

    private void Basics()
    {
        Zip("Trip-20261224T120000Z-001.zip", ("Trip/Readme.txt", "Preview this sample"), ("Trip/Paris/Plan.txt", "France"));
        Zip("Trip-20261224T120000Z-002.zip", ("Trip/Rome/Plan.txt", "Italy"), ("Trip/Other.txt", "More"));

        Launch(app =>
        {
            app.Text("SourceCount", "ZIP files (2)");
            app.Ready();
            app.Text("Heading", "Trip");
            app.Text("Summary", "4 files");
            app.Invoke(@"Open:Trip\Paris");
            app.Get(@"Open:Trip\Paris\Plan.txt");
            app.Invoke(@"Open:Trip\Paris");
            app.Gone(@"Open:Trip\Paris\Plan.txt");
            Console.WriteLine("PASS  Import, merge, expand and collapse");

            app.Invoke(@"Open:Trip\Readme.txt");
            app.Text("DialogBody", "Preview this sample");
            app.Text("DialogBody", "ZIP 1");
            app.Dialog("Readme.txt");
            Console.WriteLine("PASS  Read file contents and ZIP attribution inside the preview dialog");

            app.Invoke("Verify");
            app.Dialog("Verification complete");
            Console.WriteLine("PASS  Verify ZIP contents");

            app.Invoke(@"Edit:Trip\Other.txt");
            app.Enter("EditPath", @"Trip\New.txt");
            app.Dialog("Rename or move", "PrimaryButton");
            app.Get(@"Open:Trip\New.txt");
            app.Gone(@"Open:Trip\Other.txt");
            Console.WriteLine("PASS  Rename a preview item");

            app.Enter("Search", "Plan.txt");
            app.Get(@"Open:Trip\Rome\Plan.txt");
            app.Get(@"Open:Trip\Paris\Plan.txt");
            app.Gone(@"Open:Trip\Readme.txt");
            app.Toggle("Select:Trip");
            app.Text("SelectionLabel", "2 checked");
            app.Enter("Search", "");
            app.Get(@"Open:Trip\Readme.txt");
            app.State("Select:Trip", ToggleState.Indeterminate);
            app.Toggle(@"Select:Trip\New.txt");
            app.Text("SelectionLabel", "3 checked");
            app.Text("ExtractLabel", "Extract selected");
            Console.WriteLine("PASS  Filtered folder selection excludes hidden files and retains partial state");

            app.Invoke("NewJobButton");
            app.Text("Heading", "Combine Drive ZIPs");
            app.Text("BatchButton", "(1)");
            app.Invoke("Job:Trip-20261224T120000Z-001.zip");
            app.Get(@"Open:Trip\New.txt");
            app.Text("SelectionLabel", "3 checked");
            Console.WriteLine("PASS  New job returns to import and the sidebar restores edits and selection");

            app.Invoke("ExtractButton");
            app.Text("CompletionSummary", "3 extracted, 1 skipped");
            app.Invoke("BackFromResult");
            app.Gone("BackFromResult");
            var target = Path.Combine(inputs, "Trip", "Trip");
            if (File.ReadAllText(Path.Combine(target, "Paris", "Plan.txt")) != "France" ||
                File.ReadAllText(Path.Combine(target, "Rome", "Plan.txt")) != "Italy" ||
                File.ReadAllText(Path.Combine(target, "New.txt")) != "More" ||
                Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length != 3)
                throw new Exception("Selected output does not match preview.");
            Console.WriteLine("PASS  Extract selected files from two ZIPs and verify actual output");

            app.Invoke("RemoveJob:Trip-20261224T120000Z-001.zip");
            app.Dialog("Remove job?", "PrimaryButton");
            app.Text("Heading", "Combine Drive ZIPs");
            app.Gone("Job:Trip-20261224T120000Z-001.zip");
            app.Gone("BatchButton");
            Console.WriteLine("PASS  Remove the active job from the sidebar and return to import");
            app.Invoke("ActivityTab");
            app.Named("Export CSV");
            app.InvokeNamed("Reopen");
            app.Get(@"Open:Trip\Other.txt");
            app.Gone(@"Open:Trip\New.txt");
            app.Ready();
            Console.WriteLine("PASS  Reopen a recent collection from History without changing the original ZIPs");

            app.Invoke("SettingsTab");
            app.State("IncludeSubfolders", ToggleState.On);
            app.Toggle("IncludeSubfolders");
            app.State("IncludeSubfolders", ToggleState.Off);
            app.Invoke("ViewNotes");
            app.Named("Version 1.1.1");
            app.Invoke("SettingsBack");
            app.Gone("UpdateStatus");
            app.Invoke("CheckUpdatesButton");
            app.Text("UpdateStatus", "Velopack installer");
            Console.WriteLine("PASS  Change settings and view release notes");
        }, inputs);

        Launch(app =>
        {
            app.Text("Heading", "Combine Drive ZIPs");
            app.Invoke("SettingsTab");
            app.State("IncludeSubfolders", ToggleState.Off);
            Console.WriteLine("PASS  Saved preferences survive restarting the app");
        });
    }

    private void Queue()
    {
        Zip("Trip-20261224T120000Z-001.zip", ("Trip/Readme.txt", "Preview this sample"), ("Trip/Paris/Plan.txt", "France"));
        Zip("Trip-20261224T120000Z-002.zip", ("Trip/Rome/Plan.txt", "Italy"), ("Trip/Other.txt", "More"));
        // An earlier result must not be overwritten.
        Directory.CreateDirectory(Path.Combine(inputs, "Trip"));
        Zip("Archive-20261224T130000Z-001.zip", ("First.txt", "duplicate"), ("Second.txt", "duplicate"));
        Zip("Spare-20261224T140000Z-001.zip", ("Ignored.txt", "remove this job"));
        File.WriteAllText(Path.Combine(inputs, "broken.zip"), "not an archive");
        File.WriteAllText(Path.Combine(profile, "settings.json"), """{"ParallelJobs":2,"RestoreJobs":false,"IntroSeen":true}""");
        Launch(app =>
        {
            app.Text("DialogBody", "broken.zip");
            app.Dialog("Some items could not be added");
            app.Text("BatchButton", "(3)");
            app.Get("Open:First.txt");
            app.Get("Open:Second.txt");
            Console.WriteLine("PASS  Report a corrupt ZIP and retain valid download groups");

            app.Invoke("Duplicates");
            app.Dialog("Choose copies to keep", "SecondaryButton");
            app.Text("Summary", "1 file ");
            app.Gone("Open:Second.txt");
            app.Menu("PreviewTools", "UndoButton");
            app.Get("Open:Second.txt");
            Console.WriteLine("PASS  Detect duplicate contents, keep one copy and undo");

            app.Invoke("Job:Trip-20261224T120000Z-001.zip");
            app.Enter("Search", "Readme");
            app.Get(@"Open:Trip\Readme.txt");
            app.Gone(@"Open:Trip\Other.txt");
            app.Invoke("Job:Archive-20261224T130000Z-001.zip");
            app.Get("Open:First.txt");
            app.Invoke("RemoveJob:Spare-20261224T140000Z-001.zip");
            app.Dialog("Remove job?", "PrimaryButton");
            app.Text("BatchButton", "(2)");
            app.Get("Open:First.txt");
            app.Invoke("Job:Trip-20261224T120000Z-001.zip");
            app.Get(@"Open:Trip\Readme.txt");
            app.Gone(@"Open:Trip\Other.txt");
            Console.WriteLine("PASS  Remove another job without losing the active job or per-job filters");

            app.Invoke("ExtractTab");
            app.Text("Heading", "Combine Drive ZIPs");
            app.Invoke("BatchButton");
            app.Text("DialogBody", "Trip-20261224");
            app.Dialog("Extract queue?", "PrimaryButton", anotherDialog: true);
            app.Named("Extraction complete");
            app.Text("CompletionSummary", "2 extracted, 0 skipped");
            app.Text("CompletionSummary", "4 extracted, 0 skipped");
            app.Invoke("BackFromResult");
            app.Gone("BackFromResult");
            app.Gone("BatchButton");
            app.Invoke("Job:Trip-20261224T120000Z-001.zip");
            app.Toggle(@"Select:Trip\Readme.txt");
            app.Text("BatchButton", "(1)");
            app.Invoke("BatchButton");
            app.Text("DialogBody", "1 checked");
            if (app.Get("DialogBody").Current.Name.Contains("Archive-"))
                throw new Exception("Completed unmodified job reappeared in the queue.");
            app.Dialog("Extract queue?");
            Console.WriteLine("PASS  Completed jobs stay out of the queue until changed");
            if (File.ReadAllText(Path.Combine(inputs, "Archive", "Second.txt")) != "duplicate" ||
                File.ReadAllText(Path.Combine(inputs, "Trip (2)", "Trip", "Readme.txt")) != "Preview this sample")
                throw new Exception("Batch extraction did not publish separate downloads.");
            Console.WriteLine("PASS  Extract two groups in parallel into separate folders without overwriting existing output");
        }, inputs);
    }

    private void Saved()
    {
        Zip("Trip-20261224T120000Z-001.zip", ("Trip/Readme.txt", "Preview this sample"), ("Trip/Paris/Plan.txt", "France"));
        Zip("Trip-20261224T120000Z-002.zip", ("Trip/Rome/Plan.txt", "Italy"), ("Trip/Other.txt", "More"));
        // Seed a real checkpoint rather than racing the UI to pause a tiny ZIP.
        var source = Path.Combine(inputs, "saved.zip");
        Zip("saved.zip", ("finished.txt", "complete"), ("interrupted.txt", "full file"));
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Update))
            zip.CreateEntryFromFile(Path.Combine(AppContext.BaseDirectory, "Sample.png"), "Sample.png");
        var recipe = Recipe.Capture(MergePlan.Create([Archive.Read(source)]));
        var job = new Job(Guid.NewGuid(), Path.Combine(root, "Resumed"), new(), recipe);
        var checkpoint = Path.Combine(profile, "Activity", $"pending-{job.Id:N}.json");
        Records.Save(checkpoint, job);
        var stage = Directory.CreateDirectory(Path.Combine(root, $".drive-{job.Id:N}")).FullName;
        File.WriteAllText(Path.Combine(stage, "finished.txt"), "complete");
        File.WriteAllText(Path.Combine(stage, "interrupted.txt"), "fu");
        Launch(app =>
        {
            app.Get("Open:Sample.png");
            app.Ready();
            app.Invoke("NoticeButton");
            app.Named(job.Target);
            app.InvokeNamed("Resume");
            app.Text("CompletionSummary", "3 extracted, 0 skipped");
            app.Invoke("BackFromResult");
            app.Gone("BackFromResult");
            if (File.Exists(checkpoint) || Directory.Exists(stage) ||
                File.ReadAllText(Path.Combine(job.Target, "interrupted.txt")) != "full file" ||
                File.ReadAllText(Path.Combine(job.Target, "finished.txt")) != "complete")
                throw new Exception("Saved job recovery left an incomplete result.");
            Console.WriteLine("PASS  Resume from Saved jobs and recover a partial file");

            app.Invoke("ExtractTab");
            app.Text("Heading", "Combine Drive ZIPs");
            app.Invoke("Job:saved.zip");
            app.Invoke("Open:Sample.png");
            app.Get("PreviewImage");
            app.Dialog("Sample.png");
            Console.WriteLine("PASS  Open an image from the ZIP in the native preview");
        }, source);

        // Simulate reopening an unrelated download while a job with edits is still in the queue.
        var tripPart1 = Path.Combine(inputs, "Trip-20261224T120000Z-001.zip");
        var tripPart2 = Path.Combine(inputs, "Trip-20261224T120000Z-002.zip");
        Launch(app =>
        {
            app.Get("Open:finished.txt");
            app.Ready();
            Records.Save(Path.Combine(profile, "Activity", $"recent-{Guid.NewGuid():N}.json"),
                new Recent(DateTime.Now, [tripPart1, tripPart2]));
            app.Toggle("Select:finished.txt");
            app.Text("SelectionLabel", "1 checked");
            app.Invoke("NewJobButton");
            app.Invoke("ActivityTab");
            app.InvokeNamed("Reopen");
            app.Text("SourceCount", "ZIP files (2)");
            app.Ready();
            app.Text("BatchButton", "(2)");
            app.Invoke(Path.GetFileName(tripPart2));
            app.Text("SourceCount", "ZIP files (1)");
            app.Ready();
            app.Gone(@"Open:Trip\Rome");
            app.Invoke("Job:saved.zip");
            app.Text("SelectionLabel", "1 checked");
            app.Invoke("BatchButton");
            app.Text("DialogBody", "saved · 1 checked");
            app.Text("DialogBody", "Trip-20261224");
            app.Text("DialogBody", "1. saved");
            app.Text("DialogBody", "2. Trip-");
            app.Dialog("Extract queue?");
            Console.WriteLine("PASS  Add a separate job and remove a ZIP without resetting the existing job");
        }, source);
    }

    private void Workspace()
    {
        var source = Path.Combine(inputs, "saved.zip");
        Zip("saved.zip", ("finished.txt", "complete"), ("interrupted.txt", "full file"));
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Update))
            zip.CreateEntryFromFile(Path.Combine(AppContext.BaseDirectory, "Sample.png"), "Sample.png");
        File.WriteAllText(Path.Combine(profile, "settings.json"), """{"RestoreJobs":true,"IntroSeen":true}""");
        Launch(app =>
        {
            app.Get("Open:finished.txt");
            app.Ready();
            app.Invoke("Edit:finished.txt");
            app.Enter("EditPath", "Saved name.txt");
            app.Dialog("Rename or move", "PrimaryButton");
            app.Toggle("Select:Saved name.txt");
            app.Text("SelectionLabel", "1 checked");
            app.InvokeNamed("Folder name and job options");
            app.Enter("FolderName", "My result");
            app.Dialog("Job options", "PrimaryButton");
            app.Text("Destination", "My result");
            app.Invoke("QueueTab");
            app.Named("Duplicate");
            app.InvokeNamed("Duplicate");
            app.Text("Heading", "saved (copy)");
            app.Toggle("Master");
            app.Text("SelectionLabel", "3 checked");
            app.Invoke("QueueTab");
            app.Text("QueueSummary", "2 pending");
            Console.WriteLine("PASS  Job options, queue overview and independent duplicate selections");
        }, source);
        Launch(app =>
        {
            app.Get("Job:saved.zip");
            app.Ready();
            app.Invoke("Job:saved.zip");
            app.Get("Open:Saved name.txt");
            app.Text("SelectionLabel", "1 checked");
            app.Text("Destination", "My result");
            app.Text("BatchButton", "(2)");
            app.Invoke("RemoveJob:saved.zip");
            app.Dialog("Remove job?", "PrimaryButton");
            app.InvokeNamed("Undo");
            app.Text("SelectionLabel", "1 checked");
            app.Text("BatchButton", "(2)");
            Console.WriteLine("PASS  Jobs, edits and destinations survive restart and removal can be undone");
            app.Invoke("SettingsTab");
            app.Gone("UpdateTab");
            app.Gone("WorkerChoice");
            app.Enter("SettingsSearch", "sleep");
            app.Text("AdvancedHint", "Prevent sleep during extraction");
            app.Gone("ShortcutsRow");
            app.Invoke("AdvancedRow");
            app.Get("WorkerChoice");
            app.Named("Prevent sleep during extraction");
            app.Gone("SettingsSearch");
            app.Text("SettingsTitle", "Advanced settings");
            app.Pinned("SettingsTitle", "AdvancedPage");
            Console.WriteLine("PASS  The title of a settings page stays in place while scrolling");
            app.Invoke("SettingsTab");
            app.Text("SettingsTitle", "Settings");
            app.Gone("SettingsBack");
            app.Gone("WorkerChoice");
            app.Enter("SettingsSearch", "");
            app.Get("Tool:Watch folders");
            app.Pinned("SettingsTitle", "SettingsPage");
            app.Invoke("Tool:Watch folders");
            app.Text("SettingsTitle", "Watch folders");
            app.Invoke("SettingsTab");
            app.Text("SettingsTitle", "Settings");
            app.Gone("SettingsBack");
            app.Named("Tools and maintenance");
            Console.WriteLine("PASS  Settings in the sidebar leaves the page that is open");
            app.Invoke("AdvancedRow");
            app.Get("WorkerChoice");
            app.Invoke("SettingsBack");
            app.Enter("SettingsSearch", "");
            app.Invoke("ShortcutsRow");
            app.Get("ShortcutSearch");
            app.Invoke("SettingsBack");
            app.Gone("ShortcutSearch");
            app.Choose("InterfacePicker", "Nederlands");
            app.Named("Instellingen");
            app.Invoke("QueueTab");
            app.Text("QueueSummary", "2 in wachtrij");
            app.Invoke("SettingsTab");
            app.Choose("InterfacePicker", "English");
            app.Named("App language");
            Console.WriteLine("PASS  Settings search and switching between English and Dutch");
        });
        Launch(app =>
        {
            app.Get("Job:saved.zip");
            app.Ready();
            app.Invoke("Job:saved.zip");
            app.InvokeNamed("Extraction summary");
            app.Named("Extraction summary");
            app.Invoke("CloseButton");
            app.Gone("CloseButton");
            app.Ready();
            app.InvokeNamed("Check download set");
            app.Dialog("Download set · checked parts");
            Console.WriteLine("PASS  Inspect extraction summary and download set");
            app.Invoke("SettingsTab");
            app.Enter("SettingsSearch", "compact");
            app.Gone("Tool:Watch folders");
            app.Invoke("Tool:Profile and layout");
            app.State("Option:Compact layout", ToggleState.Off);
            app.Toggle("Option:Compact layout");
            app.Wait("the saved layout", () => File.ReadAllText(Path.Combine(profile, "settings.json")).Contains("\"Compact\":true"));
            app.Toggle("Option:Compact layout");
            app.Invoke("SettingsBack");
            app.Enter("SettingsSearch", "");
            app.Invoke("Tool:Watch folders");
            app.Named("No folders are being watched.");
            app.Invoke("SettingsBack");
            app.Invoke("Tool:Back up or restore");
            app.Get("Option:Restore backup");
            app.Invoke("SettingsBack");
            app.Invoke("Tool:Diagnostics and storage");
            app.Get("Option:Export diagnostics");
            app.Invoke("SettingsBack");
            app.Invoke("Tool:Windows integration");
            app.Get("Option:Start minimized when I sign in");
            app.Invoke("SettingsBack");
            app.Invoke("ResetButton");
            app.Invoke("Option:Appearance");
            app.Dialog("Reset preferences");
            app.Invoke("SettingsBack");
            Console.WriteLine("PASS  Settings pages for layout, folders, backups, diagnostics, Windows and resets");
            foreach (var (language,label) in new[] { ("Deutsch","App-Sprache"),("Français","Langue de l’application"),("Español","Idioma de la aplicación"),
                ("العربية","لغة التطبيق"),("বাংলা","অ্যাপের ভাষা"),("中文 (简体)","应用语言"),("हिन्दी","ऐप की भाषा"),("Bahasa Indonesia","Bahasa aplikasi"),
                ("Português","Idioma do aplicativo"),("اردو","ایپ کی زبان"),("English","App language") })
            {
                app.Choose("InterfacePicker", language);
                app.Named(label);
                // Arabic and Urdu put the sidebar on the right.
                app.Wait($"sidebar side in {language}", () => app.Get("QueueTab").Current.BoundingRectangle.Left >
                    app.Get("InterfacePicker").Current.BoundingRectangle.Left == (language is "العربية" or "اردو"));
            }
            app.Choose("InterfacePicker", "Nederlands");
            app.Invoke("Job:saved.zip");
            app.Named("Geavanceerd");
            Console.WriteLine("PASS  Switch between all languages and mirror the layout for Arabic and Urdu");
        });
    }

    private void Parts()
    {
        Zip("Trip-20261224T120000Z-001.zip", ("Trip/Readme.txt", "Preview this sample"), ("Trip/Paris/Plan.txt", "France"));
        Zip("Trip-20261224T120000Z-002.zip", ("Trip/Rome/Plan.txt", "Italy"), ("Trip/Other.txt", "More"));
        var tripPart1 = Path.Combine(inputs, "Trip-20261224T120000Z-001.zip");
        Launch(app =>
        {
            app.Text("DialogBody", "002.zip");
            app.Dialog("Matching parts nearby","PrimaryButton");
            app.Text("SourceCount","ZIP files (2)");
            Console.WriteLine("PASS  Include neighboring parts from a single imported ZIP");
        },tripPart1);
    }

    private void Interface()
    {
        Zip("Trip-20261224T120000Z-001.zip", ("Trip/Readme.txt", "sample"), ("Trip/Paris/Plan.txt", "France"));
        var trip = Path.Combine(inputs, "Trip-20261224T120000Z-001.zip");
        File.Delete(Path.Combine(profile, "settings.json"));
        Launch(app =>
        {
            app.Get(@"Open:Trip\Readme.txt");
            app.Ready();
            app.Gone("PreviewTools");
            app.Gone("FilterButton");
            app.State("AdvancedButton", ToggleState.Off);
            app.Toggle("AdvancedButton");
            app.Get("PreviewTools");
            app.Get("FilterButton");
            Console.WriteLine("PASS  New profiles start simplified and Advanced tools reveals the rest");
            app.Get("SourceCount");
            app.InvokeNamed("Show or hide the ZIP list");
            app.Gone("SourceCount");
            app.InvokeNamed("Show or hide the ZIP list");
            app.Get("SourceCount");
            Console.WriteLine("PASS  Collapse and reopen the ZIP list");

            app.Toggle(@"Select:Trip\Readme.txt");
            app.Named("Exclude");
            app.InvokeNamed("Clear selection");
            app.Text("SelectionLabel", "0 checked");
            Console.WriteLine("PASS  The command bar follows the selection");

            app.Invoke("SettingsTab");
            app.Enter("SettingsSearch", "rename the focused");
            app.Text("ShortcutsHint", "Rename the focused item");
            app.Invoke("ShortcutsRow");
            app.Text("Shortcut:Rename the focused item", "F2");
            app.Gone("Shortcut:Search the preview");
            app.Invoke("ClearShortcut:Rename the focused item");
            app.Text("Shortcut:Rename the focused item", "Add shortcut");
            app.Invoke("ResetShortcut:Rename the focused item");
            app.Text("Shortcut:Rename the focused item", "F2");
            app.Invoke("SettingsBack");
            app.Enter("SettingsSearch", "");
            Console.WriteLine("PASS  Search, remove and restore keyboard shortcuts in Settings");

            app.Invoke("QueueTab");
            app.Named("Queued");
            app.Get("Job:Trip-20261224T120000Z-001.zip");
            app.InvokeNamed("Extract");
            app.Named("Extraction complete");
            app.Invoke("BackFromResult");
            app.Gone("BackFromResult");
            app.Invoke("QueueTab");
            app.Named("Completed");
            app.Named("Open folder");
            Console.WriteLine("PASS  Extract from a job card and show its completed state");
            app.Missing("Jobs");
            app.Invoke("RemoveJob:Trip-20261224T120000Z-001.zip");
            app.Dialog("Remove job?", "PrimaryButton");
            app.Gone("Job:Trip-20261224T120000Z-001.zip");
            app.Invoke("ExtractTab");
            app.Invoke("QueueTab");
            app.Named("Start a new extraction to add jobs here.");
            Console.WriteLine("PASS  One Queue item holds the jobs and still opens when it is empty");

            string Release(string tag, bool prerelease, string body, params string[] files) => $$"""
                {"tag_name":"{{tag}}","draft":false,"prerelease":{{(prerelease ? "true" : "false")}},"published_at":"2026-01-02T12:00:00Z","body":"{{body}}",
                 "assets":[{{string.Join(",", files.Select(f => $"{{\"name\":\"{f}\"}}"))}}]}
                """;
            File.WriteAllText(Path.Combine(profile, "releases.json"), "[" + string.Join(",",
                Release("99.0", false, "Newer notes"), Release("1.0.1", false, "Second notes", "DriveExtractor-1.0.1-full.nupkg", "releases.win.json"),
                Release("1.0.1-beta", true, "Beta notes"), Release("1.0", false, "First notes")) + "]");
            app.Invoke("SettingsTab");
            app.Invoke("ChooseVersion");
            app.Named("Second notes");
            app.Missing("Newer notes");
            app.Invoke("Version:1.0.1-beta");
            app.Named("Beta notes");
            app.Invoke("Version:1.0");
            app.Named("First notes");
            app.Invoke("SettingsBack");
            Console.WriteLine("PASS  Choose from every earlier version and read its notes");
        }, trip);
    }

    private void Recovery()
    {
        Zip("Notes-20261224T130000Z-001.zip", ("One.txt", "one"), ("Two.txt", "two"));
        var notes = Path.Combine(inputs, "Notes-20261224T130000Z-001.zip");
        File.WriteAllText(Path.Combine(profile, "settings.json"), """{"RestoreJobs":true,"IntroSeen":true,"Language":"de"}""");
        Launch(app =>
        {
            app.Get("Open:One.txt");
            app.Ready();
            app.Toggle("Select:One.txt");
            app.Named("Ausschließen");
            app.Invoke("RemoveJob:Notes-20261224T130000Z-001.zip");
            app.Named("Auftrag entfernen?");
            app.Invoke("CloseButton");
            app.Gone("CloseButton");
            app.Ready();
            app.Invoke("QueueTab");
            app.Named("Starten");
            app.Named("Aufträge exportieren…");
            app.Named("Eingereiht");
            app.Invoke("SettingsTab");
            app.Invoke("Tool:Watch folders");
            app.Named("Es werden keine Ordner überwacht.");
            app.Invoke("SettingsBack");
            app.Invoke("Job:Notes-20261224T130000Z-001.zip");
            Console.WriteLine("PASS  Dialogs, commands and pages use the chosen language when first opened");
            app.Invoke("Edit:Two.txt");
            app.Enter("EditPath", "Kept edit.txt");
            app.Invoke("PrimaryButton");
            app.Get("Open:Kept edit.txt");
            app.Ready();
            app.Wait("a saved workspace", () => File.Exists(Path.Combine(profile, "workspace.json")) &&
                File.ReadAllText(Path.Combine(profile, "workspace.json")).Contains("Kept edit.txt"));
            app.Kill();
        }, notes);
        File.WriteAllText(Path.Combine(profile, "settings.json"), """{"RestoreJobs":false,"IntroSeen":true,"KeyBindings":"Filter=F2"}""");
        Launch(app =>
        {
            app.Named("The app closed unexpectedly. Your open jobs and preview edits were restored.");
            app.Ready();
            // The notice has its own close button, which would look like an open dialog.
            app.Invoke("CloseButton");
            app.Gone("CloseButton");
            app.Invoke("Job:Notes-20261224T130000Z-001.zip");
            app.Get("Open:Kept edit.txt");
            Console.WriteLine("PASS  Restore open jobs and edits after a crash");
            app.Invoke("SettingsTab");
            app.Enter("SettingsSearch", "F2");
            app.Text("ShortcutsHint", "Filter (F2)");
            app.Invoke("ShortcutsRow");
            app.Gone("Shortcut:Search the preview");
            app.Text("Shortcut:Filter", "F2");
            app.Enter("ShortcutSearch", "");
            app.Invoke("ResetShortcut:Rename the focused item");
            app.Named("F2 is already used for “Filter”. If you continue, “Filter” will no longer have a shortcut.");
            app.Dialog("Replace shortcut?", "PrimaryButton");
            app.Text("Shortcut:Rename the focused item", "F2");
            app.Text("Shortcut:Filter", "Add shortcut");
            Console.WriteLine("PASS  Warn before a shortcut moves to another action");
            app.Invoke("ClearShortcut:Rename the focused item");
            app.Text("Shortcut:Rename the focused item", "Add shortcut");
            app.Invoke("SettingsBack");
            app.Invoke("ResetButton");
            app.Invoke("Option:Keyboard shortcuts");
            app.Dialog("Reset preferences");
            if (!File.ReadAllText(Path.Combine(profile, "settings.json")).Contains("Rename the focused item="))
                throw new Exception("Cancelling a reset changed the saved shortcuts.");
            app.Invoke("Option:Keyboard shortcuts");
            app.Dialog("Reset preferences", "PrimaryButton");
            app.Wait("the default shortcuts", () => File.ReadAllText(Path.Combine(profile, "settings.json")).Contains("\"KeyBindings\":\"\""));
            Console.WriteLine("PASS  Reset only after confirmation and save the default shortcuts");
        });
    }
}
