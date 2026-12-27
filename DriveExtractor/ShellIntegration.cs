using DriveExtractor.Core;
using Microsoft.Win32;
using Microsoft.VisualBasic.FileIO;

namespace DriveExtractor;

internal static class ShellIntegration
{
    private const string Verb = @"Software\Classes\SystemFileAssociations\.zip\shell\GoogleDriveExtractor";
    private static string Command => $"\"{Environment.ProcessPath}\" --explorer \"%1\"";
    public static bool Enabled
    {
        get
        {
            using var command = Registry.CurrentUser.OpenSubKey(Verb + @"\command");
            return command?.GetValue("") as string == Command;
        }
        set
        {
            if (!value)
            {
                if (Enabled) Registry.CurrentUser.DeleteSubKeyTree(Verb, false);
                return;
            }
            using var key = Registry.CurrentUser.CreateSubKey(Verb);
            key.SetValue("", "Merge with Google Drive Extractor");
            key.SetValue("Icon", $"\"{Environment.ProcessPath}\",0");
            key.SetValue("MultiSelectModel", "Document");
            using var command = key.CreateSubKey("command");
            command.SetValue("", Command);
        }
    }

    // Explorer invokes a document verb once per selection. Collect concurrent launches
    // under one local session lock, then start a single preview.
    public static string[] Collect(string[] paths)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GoogleDriveExtractor", "Shell");
        try
        {
            Directory.CreateDirectory(folder);
            using var mutex = new Mutex(false, @"Local\DriveExtractor-Shell-Import");
            void Enter()
            {
                try { mutex.WaitOne(); }
                catch (AbandonedMutexException) { }
            }
            Enter();
            string request = Path.Combine(folder, $"{Guid.NewGuid():N}.json");
            try { Records.Save(request, paths); }
            finally { mutex.ReleaseMutex(); }
            Thread.Sleep(900);
            Enter();
            try
            {
                if (!File.Exists(request)) return [];
                var items = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string file in Directory.GetFiles(folder, "*.json"))
                {
                    if (File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddSeconds(-30))
                        foreach (var path in Records.Read<string[]>(file))
                            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) items.Add(path);
                    File.Delete(file);
                }
                return items.ToArray();
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); return paths; }
    }

    public static void Recycle(IEnumerable<Archive> archives)
    {
        foreach (var archive in archives)
        {
            var file = new FileInfo(archive.Path);
            if (file.Length != archive.Size || file.LastWriteTimeUtc != archive.Changed ||
                file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                new DriveInfo(file.Directory!.Root.FullName).DriveType != DriveType.Fixed)
                throw new IOException($"Only unchanged local ZIPs can be recycled. Kept {archive.Name}.");
            FileSystem.DeleteFile(file.FullName, UIOption.AllDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        }
    }
}

// Everything the app registers for the current user, so uninstalling can undo it.
internal static class WindowsRegistration
{
    private const string Application = @"Software\Classes\Applications\DriveExtractor.exe";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "GoogleDriveExtractor";
    private const string Package = "DriveExtractor.Explorer";

    public static bool Startup
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Run);
            return key?.GetValue(RunValue) as string == $"\"{Environment.ProcessPath}\" --startup";
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(Run);
            if (value) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --startup"); else key.DeleteValue(RunValue, false);
        }
    }

    public static bool OpenWith
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Application + @"\shell\open\command");
            return key?.GetValue("") as string == $"\"{Environment.ProcessPath}\" \"%1\"";
        }
        set
        {
            if (!value) { Registry.CurrentUser.DeleteSubKeyTree(Application, false); return; }
            using var key = Registry.CurrentUser.CreateSubKey(Application);
            key.SetValue("FriendlyAppName", "Google Drive Extractor");
            using var action = key.CreateSubKey(@"shell\open\command");
            action.SetValue("", $"\"{Environment.ProcessPath}\" \"%1\"");
            using var types = key.CreateSubKey("SupportedTypes");
            types.SetValue(".zip", "");
        }
    }

    public static Windows.ApplicationModel.Package? ModernMenu =>
        new Windows.Management.Deployment.PackageManager().FindPackagesForUser("").FirstOrDefault(p => p.Id.Name == Package);

    public static async Task AddModernMenu(string msix)
    {
        var result = await new Windows.Management.Deployment.PackageManager().AddPackageByUriAsync(new Uri(msix),
            new Windows.Management.Deployment.AddPackageOptions { ExternalLocationUri = new Uri(AppContext.BaseDirectory) });
        if (result.ExtendedErrorCode is { } error) throw new IOException(result.ErrorText, error);
    }

    public static async Task RemoveModernMenu()
    {
        if (ModernMenu is { } package)
            await new Windows.Management.Deployment.PackageManager().RemovePackageAsync(package.Id.FullName);
    }

    public static void RemoveAll()
    {
        // Each setter leaves entries of another installation alone.
        foreach (var action in new Action[]
        {
            () => { if (Startup) Startup = false; }, () => { if (OpenWith) OpenWith = false; },
            () => ShellIntegration.Enabled = false,
            () => { if (ModernMenu?.EffectiveExternalPath is string path && Path.TrimEndingDirectorySeparator(path)
                .Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase)) RemoveModernMenu().Wait(15000); }
        })
            try { action(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
}
