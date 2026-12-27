using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;
using DriveExtractor.Core;
using System.Runtime.InteropServices;

namespace DriveExtractor;

internal static class Program
{
    public static string[] Inputs { get; private set; } = [];
    public static bool IsTest => Guid.TryParseExact(Environment.GetEnvironmentVariable("DRIVEEXTRACTOR_UI_TEST_ID"), "N", out _);

    // Let UI tests use a fresh profile across launches without reading or updating the user's data.
    public static string PortableFlag => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","portable-settings.flag"));
    public static bool PortableSettings => !IsTest && File.Exists(PortableFlag) &&
        File.Exists(Path.Combine(Path.GetDirectoryName(PortableFlag)!,".portable"));
    public static string DataDirectory { get; } =
        Guid.TryParseExact(Environment.GetEnvironmentVariable("DRIVEEXTRACTOR_UI_TEST_ID"), "N", out var id)
            ? Path.Combine(Path.GetTempPath(), $"DriveExtractor-UI-{id:N}", "Profile")
            : PortableSettings ? Path.Combine(Path.GetDirectoryName(PortableFlag)!, "Profile")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GoogleDriveExtractor");

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint processId);

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.FirstOrDefault() is "--extract" or "--verify" or "--help")
        {
            AttachConsole(uint.MaxValue);
            Environment.ExitCode = CommandLine.Run(args, Console.Out);
            return;
        }
        if (args is ["--startup"]) StartMinimized = true;
        Inputs = args;
        if (args.FirstOrDefault() == "--explorer")
        {
            Inputs = ShellIntegration.Collect(args.Skip(1).ToArray());
            if (Inputs.Length == 0) return;
        }
        if (args.FirstOrDefault()?.StartsWith("-") == true && args[0] is not ("--explorer" or "--queue" or "--recent" or "--new")) Inputs = [];
        // Installer and update hooks must run before WinUI creates a window.
        if (!IsTest && Inputs.FirstOrDefault()?.StartsWith("--") != true && args.FirstOrDefault()?.StartsWith("-") != true)
            Inputs = Inputs.Select(Path.GetFullPath).ToArray();
        using var instance = new SingleInstance();
        if (!IsTest && args.FirstOrDefault()?.StartsWith("--velo") != true && instance.Forward(Inputs)) return;
        VelopackApp.Build().SetAutoApplyOnStartup(UpdatePreferences.Automatic)
            .OnBeforeUninstallFastCallback(_ => WindowsRegistration.RemoveAll()).Run();
        try { Localizer.Language = Math.Max(0, Array.IndexOf(Localizer.Codes, Preferences.Load(Path.Combine(DataDirectory, "settings.json")).Language)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        Rollback.CheckLaunch();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            new App();
        });
    }
    public static bool StartMinimized { get; private set; }
}
