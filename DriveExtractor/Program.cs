using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;

namespace DriveExtractor;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Installer and update hooks must run before WinUI creates a window.
        VelopackApp.Build().SetAutoApplyOnStartup(UpdatePreferences.Automatic).Run();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            new App();
        });
    }
}
