# Google Drive Extractor

## 1.1.1

### Windows

- Change, remove or add keyboard shortcuts in Settings. The app warns you before it moves a shortcut that another action already uses.
- **Advanced settings**, **Keyboard shortcuts** and everything under **Tools and maintenance** open on their own pages instead of in pop-up windows. So do **Reset settings**, **Release notes** and **Earlier versions**. The settings search also finds these options.
- The title of these pages shows where you are, like in Windows Settings. Select **Settings** in the title or in the sidebar to go back. The title stays visible while you scroll, and pages slide in when you open them.
- **Update ready** appears in the sidebar when an update has been downloaded. Select it to restart and install.

### macOS

- First release for Mac, on Apple silicon and Intel with macOS 14 or later. It has the same import, preview, queue and extraction tools as the Windows app.
- Drag the app from the disk image to **Applications**. Install updates or go back to an earlier version in **Settings > Updates**.

## 1.1

### Find and complete your downloads

- Start with **New extraction**, reopen a recent download or try the built-in example and guided tour.
- Imports wait for browser downloads to finish. Matching parts beside an imported ZIP are offered automatically.
- **Check download set** shows which parts are complete, damaged, still downloading, not added or missing.
- Import Google Takeout exports, restore photo dates from their JSON files and rebuild albums with their original titles.
- Connect Google Drive with your own OAuth client to download files and folders. Google Docs, Sheets, Slides and Drawings are exported to standard formats.

### Review and select

- **Search the merged tree** by path or extension, filter by size or file type, or select a source ZIP to see its contributions. Folders show file counts and total sizes.
- Check files and folders to extract just those items or drag the selection into Explorer.
- Preview images, PDF pages and text files inside the app. Browse image thumbnails and compare two copies side by side.
- Rename, move or exclude items, flatten folders, remove shared outer folders and undo preview edits.
- Find identical files by content. Keep all copies, choose a preferred copy or keep only the first of each group.

### Control the output

- Verify ZIP contents before extraction, see available space and review long paths and Windows filename corrections.
- Choose a folder name and save reusable job presets. Compare the preview with an existing folder or export the selection as a single ZIP.
- Merge into an existing folder and keep both copies, skip existing files, or replace all, newer or different files. Resolve conflicts side by side.
- Expand embedded ZIPs one level into separate folders while keeping the original ZIPs.
- Optionally read back extracted files to verify them, or move original ZIPs to the Recycle Bin after a complete verified extraction and confirmation.

### Queue and automation

- **Queue** holds your jobs and the queue overview in one sidebar item. Rename, duplicate, reorder and prioritize jobs, each with its own settings.
- Run several new-folder jobs at once and choose a quiet, balanced or maximum performance profile.
- Pause, resume or save a job for later. Find checkpoints under **Saved jobs** and reports under **History**.
- Schedules survive restarts. Watch folders for new ZIPs and send filename patterns such as `Photos-*` to their own destination.
- Pause large jobs on battery power and wait for disconnected drives before resuming.
- Optionally keep the PC awake during extraction or request sleep, hibernation or shutdown after a successful queue.
- Export and import job definitions, and verify or extract archives from the command line.

### A clearer interface

- New profiles start in a simplified view. **Advanced tools** shows filters, the ZIP list and more commands.
- Use the app in 12 languages, including dialogs and errors: English, Dutch, German, French, Spanish, Portuguese, Indonesian, Simplified Chinese, Hindi, Bengali, Arabic and Urdu. Arabic and Urdu use a right-to-left layout.
- Settings have a new design with search. Choose the theme and language together under **Appearance**.
- Resize the panels, collapse the ZIP list, open the preview full screen or choose a compact layout. Drop a folder on the destination to use it.
- Press Ctrl+Shift+P for commands and Ctrl+/ for a searchable list of shortcuts.

### Windows integration

- Add the app to **Open with** and the Explorer ZIP menu, start it at sign-in and share results.
- Control extraction from the taskbar, tray and notifications.
- Signed builds can add a command to the Windows 11 context menu.

### Reliability

- Open jobs and edits return after a restart or crash. An update that fails to start twice offers the previous version.
- Restore any earlier version from a list with dates and release notes. Choose whether to receive prereleases.
- Review diagnostics, storage and speed statistics, clean abandoned temporary files and export a diagnostic ZIP without file names.
- Back up settings and keep a portable profile beside the app.

## 1.0.1

- Drag individual files and merged folders from the Combined preview into File Explorer to extract only those items.
- Fixed a Windows drag initialization error that could stop a file or folder from being dragged out of the preview.

## 1.0

Combine split Google Drive downloads into one folder and check the result before extracting.

### Import and preview

- **Add all the ZIPs at once.** Drag them into the app, select multiple files, or choose a folder and optionally include its subfolders.
- **Check the merged tree.** Expand folders to see which ZIPs contributed each file. Remove unrelated archives before extracting.
- **Spot missing parts.** The app flags gaps in numbered Google Drive downloads.

### Extraction

- Restore the folder structure stored in the ZIPs. If names collide, the preview shows how both copies will be kept.
- Extract into a new folder without changing the original ZIPs. Track progress, cancel a job, and verify file integrity during extraction.
- Choose a default output location, keep original file dates, or open the finished folder automatically.

### Windows app

- Choose light, dark, or the Windows theme, and set how the preview opens.
- Check for updates and read release notes in **Settings**. Automatic updates can be turned off.
- Use the **Windows x64 installer** or extract the **portable ZIP** and run `Google Drive Extractor.exe`.
