using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Velopack;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShareWindow
    {
        IntPtr GetForWindow(IntPtr hwnd, ref Guid iid);
        void ShowShareUIForWindow(IntPtr hwnd);
    }
    private DataTransferManager? share;
    private List<IStorageItem> shared = [];
    private async void ShareClicked(object sender, RoutedEventArgs e)
    {
        if (lastResults.Count == 0) return;
        try
        {
            var result = lastResults[^1];
            var pick = new ListView { Height = 315, SelectionMode = ListViewSelectionMode.Multiple,
                ItemsSource = result.Rows.Where(r => r.Result is "Renamed" or "Extracted").Select(r => r.Output).ToArray() };
            if (await Ask("Share extracted files",pick,"Share…") != ContentDialogResult.Primary || pick.SelectedItems.Count == 0) return;
            shared = [];
            foreach (string path in pick.SelectedItems) shared.Add(await StorageFile.GetFileFromPathAsync(Path.Combine(result.Target,path)));
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var api = DataTransferManager.As<IShareWindow>();
            if (share == null)
            {
                var id = new Guid("a5caee9b-8708-49d1-8d36-67d25a8da00c");
                var ptr = api.GetForWindow(handle, ref id);
                try { share = WinRT.MarshalInterface<DataTransferManager>.FromAbi(ptr); }
                finally { Marshal.Release(ptr); }
                share.DataRequested += (_,args) =>
                {
                    args.Request.Data.Properties.Title = "Google Drive Extractor";
                    args.Request.Data.SetStorageItems(shared);
                };
            }
            api.ShowShareUIForWindow(handle);
        }
        catch (Exception ex) { await Dialog("Share",ex.Message); }
    }

    private async void WindowsClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            bool runner = WindowsRegistration.Startup, handler = WindowsRegistration.OpenWith;
            var startup = Choice("Start minimized when I sign in", runner);
            var zip = Choice("Offer this app in Open with for ZIP files", handler);
            var portable = Choice("Store preferences beside the portable app",Program.PortableSettings);
            portable.IsEnabled = updates.IsPortable;
            string msix = Path.Combine(AppContext.BaseDirectory, "ExplorerMenu.msix");
            bool installed = !Program.IsTest && WindowsRegistration.ModernMenu != null;
            var modern = new Button { Content = installed ? "Remove from the Windows 11 menu" : "Add to the Windows 11 menu",
                IsEnabled = installed || File.Exists(msix) };
            modern.Click += async (_,_) =>
            {
                modern.IsEnabled = false;
                try
                {
                    if (installed) await WindowsRegistration.RemoveModernMenu(); else await WindowsRegistration.AddModernMenu(msix);
                    modern.Content = L(installed ? "Removed" : "Registered");
                }
                catch (Exception ex) { modern.Content = L("Registration failed"); ToolTipService.SetToolTip(modern, ex.Message); ShowPreferenceError(ex.Message); }
            };
            var panel = new StackPanel { Spacing = 6, Children = { startup,zip,portable,modern,
                new TextBlock { Text = "The Windows 11 command requires the signed Explorer package. Portable profile changes take effect after restart. Each profile keeps separate settings, jobs and history.",TextWrapping = TextWrapping.Wrap } } };
            if (await Ask("Windows integration", panel,"Apply") != ContentDialogResult.Primary || Program.IsTest) return;
            if (runner != startup.IsChecked) WindowsRegistration.Startup = !runner;
            if (handler != zip.IsChecked) WindowsRegistration.OpenWith = !handler;
            if (portable.IsEnabled && Program.PortableSettings != portable.IsChecked)
            {
                if (portable.IsChecked == true) File.WriteAllText(Program.PortableFlag,"1");
                else File.Delete(Program.PortableFlag);
            }
        }
        catch (Exception ex) { await Dialog("Windows integration",ex.Message); }
    }
}
