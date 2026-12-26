using DriveExtractor.Core;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace DriveExtractor;

public sealed partial class MainWindow
{
    private const string PreviewDragHint = "Drag a file or folder to File Explorer to extract it there.";
    private const string DragFolderPrefix = "GoogleDriveExtractor-drop-";
    private DirectoryInfo? previewDrag;

    private async void PreviewDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (!Available || sender is not FrameworkElement { Tag: Node item })
        {
            args.Cancel = true;
            return;
        }

        var deferral = args.GetDeferral();
        DirectoryInfo? temporary = null;
        string stage = "starting the Windows drag";
        try
        {
            args.AllowedOperations = DataPackageOperation.Copy;
            var data = args.Data;
            data.RequestedOperation = DataPackageOperation.Copy;

            stage = "extracting the preview item";
            temporary = Directory.CreateTempSubdirectory(DragFolderPrefix);
            previewDrag = temporary;
            PreviewDragStatus.Text = $"Preparing {item.Name} for drag and drop…";
            var snapshot = plan;
            bool preserveDates = preferences.PreserveDates;
            string staging = Path.Combine(temporary.FullName, "files");
            await Task.Run(() =>
            {
                CleanOldDrops();
                Extractor.Extract(snapshot, staging, preserveDates: preserveDates, selection: item);
                temporary.LastWriteTimeUtc = DateTime.UtcNow;
            });

            stage = "sharing the extracted item with Windows";
            string path = Path.Combine(staging, item.Name);
            IStorageItem storageItem = item.IsFolder
                ? await StorageFolder.GetFolderFromPathAsync(path)
                : await StorageFile.GetFileFromPathAsync(path);
            data.SetStorageItems([storageItem], readOnly: true);
            PreviewDragStatus.Text = PreviewDragHint;
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            previewDrag = null;
            if (temporary != null) _ = Task.Run(() => TryDeleteDrop(temporary));
            System.Diagnostics.Debug.WriteLine(ex);
            string detail = string.IsNullOrWhiteSpace(ex.Message) ? $"Error 0x{ex.HResult:X8}." : ex.Message.Trim();
            PreviewDragStatus.Text = $"Could not prepare {item.Name} while {stage}. {detail}";
        }
        finally { deferral.Complete(); }
    }

    private void PreviewDropCompleted(UIElement sender, DropCompletedEventArgs args)
    {
        var temporary = previewDrag;
        previewDrag = null;
        if (temporary == null) return;

        // A drop target may read the files after this event. Keep successful exports
        // available for a day and remove them on a later drag.
        if (args.DropResult == DataPackageOperation.None)
            _ = Task.Run(() => TryDeleteDrop(temporary));
    }

    private static void CleanOldDrops()
    {
        try
        {
            var options = new EnumerationOptions { AttributesToSkip = System.IO.FileAttributes.ReparsePoint };
            foreach (var folder in new DirectoryInfo(Path.GetTempPath()).EnumerateDirectories(DragFolderPrefix + "*", options))
                if (folder.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) TryDeleteDrop(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private static void TryDeleteDrop(DirectoryInfo folder)
    {
        try { folder.Delete(recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}
