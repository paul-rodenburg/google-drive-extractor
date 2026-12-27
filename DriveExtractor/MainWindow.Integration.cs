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

    private Task DrawWindows(StackPanel page)
    {
        // A registration that fails turns its switch back.
        ToggleSwitch Setting(bool value, Action<bool> change)
        {
            var toggle = Switch(value);
            bool reverting = false;
            toggle.Toggled += (_, _) =>
            {
                if (reverting || Program.IsTest) return;
                ToolError.IsOpen = false;
                try { change(toggle.IsOn); }
                catch (Exception ex)
                {
                    reverting = true;
                    toggle.IsOn = !toggle.IsOn;
                    reverting = false;
                    ShowPreferenceError(ex.Message);
                }
            };
            return toggle;
        }

        var portable = Setting(Program.PortableSettings, value =>
        {
            if (value) File.WriteAllText(Program.PortableFlag,"1");
            else File.Delete(Program.PortableFlag);
        });
        portable.IsEnabled = updates.IsPortable;
        string msix = Path.Combine(AppContext.BaseDirectory, "ExplorerMenu.msix");
        bool installed = !Program.IsTest && WindowsRegistration.ModernMenu != null;
        var modern = Command(installed ? "Remove from the Windows 11 menu" : "Add to the Windows 11 menu", async () =>
        {
            if (installed) await WindowsRegistration.RemoveModernMenu(); else await WindowsRegistration.AddModernMenu(msix);
            await DrawTool();
        });
        modern.IsEnabled = installed || File.Exists(msix);
        page.Children.Add(Card(
            Option("\uE7E8", "Start minimized when I sign in", null, Setting(WindowsRegistration.Startup, value => WindowsRegistration.Startup = value)),
            Option("\uF012", "Offer this app in Open with for ZIP files", null, Setting(WindowsRegistration.OpenWith, value => WindowsRegistration.OpenWith = value)),
            Option("\uE88E", "Store preferences beside the portable app",
                "Portable profile changes take effect after restart. Each profile keeps separate settings, jobs and history.", portable),
            Option("\uEC50", "Windows 11 menu", "The Windows 11 command requires the signed Explorer package.", modern)));
        return Task.CompletedTask;
    }
}
