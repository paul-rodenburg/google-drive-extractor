# Google Drive Extractor

Combine split Google Drive ZIP downloads in native Windows and macOS apps. Add ZIPs or a folder, check the merged preview, then extract into a new or existing directory.

The app is available in English, Dutch, German, French, Spanish, Portuguese, Indonesian, Simplified Chinese, Hindi, Bengali, Arabic and Urdu. Arabic and Urdu use a right-to-left layout. Choose a language in **Settings → Appearance → App language**. New profiles start in a simplified view. Select **Advanced tools** above the preview to show filters, the ZIP list and the **Tools** menu.

## Get every part

- Imports wait while a browser is still writing a ZIP. Adding one part of a Drive download offers the matching parts in the same folder.
- **Check download set** verifies the imported ZIPs and lists parts that are complete, damaged, downloading, not added or missing. Google does not say how many parts a download has, so check the last one yourself.
- For Google Takeout, enable photo dates under **Job options** to apply the capture dates from the JSON files. **Tools → Selection and folders → Use Takeout album titles** renames album folders to their titles.
- **Google Drive…** downloads selected files and folders directly. Create a Google Cloud project with the Drive API enabled and an OAuth client of type **Desktop app**, then select its JSON file. The app requests read-only access and keeps the token in memory for the session. Google Docs files are exported to Office formats and Drawings to PDF. Items without a download format are skipped and listed.

## Review a download

- Select **New extraction** or **New job** to return to the import screen. Each job appears under **Queue** in the sidebar. Switch jobs without losing selections, edits, expanded folders, filters or output choices. Select **×** beside a job to remove it and use **Undo** within ten seconds to restore it. The ZIPs, extracted files and saved checkpoints stay on disk.
- Add all the ZIP parts. The app groups names such as `Photos-20260321T105957Z-001.zip` by prefix and timestamp. Additional matching parts join their download. Other ZIPs imported together form a job named after the first ZIP. Turn grouping off before importing to combine everything in one job. Check for missing parts, especially the last one.
- **Extract queue** runs pending jobs in sidebar order using each job’s own selections, destination and conflict rule. Completed jobs remain available for review. Editing a completed job or changing its selection or output puts it back in the queue. Jobs saved for later resume from **Saved jobs**.
- Click a ZIP to filter the tree by source. Search matches partial paths and extensions. **Filter** also supports minimum and maximum sizes in bytes. Use **Reset all** in Filter to return to the whole tree. Search and filters affect visibility. **Tools → Select matching items** adds results to the current selection. With no checkmarks, extraction includes the entire group.
- Click a folder to expand it or a file to view details. Supported text formats up to 1 MB and common images and PDFs up to 32 MB open in the app. Use the pencil to rename, move or exclude an item by editing its relative path. **Tools** includes undo, flattening and bulk exclusion. Changing the imported ZIPs rebuilds the preview.
- Check files and folders to preserve their paths under **Extract selected**. Drag a checked item to Explorer to copy the selection directly. Dragging uses temporary storage. Completed drag files are retained for target apps and cleaned up on a subsequent drag after a day.
- **Verify** checks the original ZIPs, including excluded files. **Duplicates** compares file sizes and ZIP checksums, then compares SHA-256 digests of matching candidates. Review your choices before excluding duplicates.
- **Tools → Check paths and disk space** lists automatic filename corrections, long paths and available space. Paths that could escape the destination, links and encrypted entries are rejected. Extraction verifies sizes and checksums in a staging folder on the destination drive. Free space can be unknown for network paths.

## Output and activity

Select **Queue** in the sidebar to see the status, size and destination of every job. Expand it to open a job directly. Drag jobs in the sidebar or use the arrow buttons to reorder them. Set a priority under **Job options**. Schedules survive a restart. An overdue schedule starts when you reopen the app. Optional power actions require confirmation after a successful batch.

**Watch folders…** imports new ZIPs that match a pattern such as `Photos-*` and can extract them to a chosen folder. **Export jobs…** saves paths and selections for another PC. Copy the original ZIPs separately.

**Tools** can find additional matching parts in Downloads, compare selected output with an existing folder or export a single ZIP. Review the paths and folder sizes, browse thumbnails, compare two checked copies or restore exclusions. Use Ctrl+F to search, Ctrl+A to select matches, F2 to rename and Ctrl+Z to undo an edit. Press Ctrl+/ to see and change all shortcuts in Settings or Ctrl+Shift+P to search commands.

**Job options** lets you name the output folder, save presets and enable a second read of the written files. For new folders, you can also unpack embedded ZIPs one level while keeping the ZIPs. Allow additional space for their contents.

**Create a new folder** is the default. Choose a merge rule to keep both copies, skip existing items or replace files in an explicitly selected folder. Replacement can be limited to newer files or files with different contents. Replacement can overwrite files from earlier groups. The app attempts to roll back failed merges. Keep backups before replacing files.

Use **Pause** for a short break, or **Save for later** to stop the queue and save the active job. Closing during extraction also saves that job. **Saved jobs → Resume** checks the original ZIPs and staged files and rewrites incomplete files. Keep the ZIPs and the `.drive-…` staging directory in place. Resume the active job separately and start any remaining groups again. **Forget** removes the resume entry and can also delete the staged files. If a drive disconnects, the app keeps the staged files so the job can continue when the drive returns.

History keeps 12 recent ZIP collections and 25 extraction reports under `%LOCALAPPDATA%\GoogleDriveExtractor\Activity`. Reopening a collection reimports its ZIP paths. **Export CSV** saves the source ZIP, original member, destination, output path and result. **Clear history** leaves saved jobs and output files intact.

## macOS

The [native Mac app](macos/README.md) runs on Apple silicon and Intel Macs with macOS 14 or later. On macOS 26 and 27 it uses Liquid Glass controls. Use Finder for drag-out extraction and Services, the Dock or menu bar for queue controls, and ⌘⇧P for commands. The [Mac guide](macos/README.md) covers shortcuts, automation, the command line, and publishing signed Sparkle updates alongside Windows releases.

## Windows settings

Changes save automatically for your Windows account. The installed and portable editions share preferences in `%LOCALAPPDATA%\GoogleDriveExtractor\settings.json`. **Windows integration** can store a portable edition’s profile beside the app instead.

- **Import and preview** controls whether folder imports search subfolders. The preview can start collapsed, fully expanded, or with the first three top-level folders open. Changing the preview mode also updates the current tree.
- **Extraction** lets you choose a default output location. **Browse** overrides it for the current job. **Reset** returns to saving beside the first ZIP. You can also keep the modification dates stored in each ZIP or use the extraction time, and open the completed folder automatically.
- **Downloads and automation** includes opt-in monitoring of new timestamped Drive ZIPs while the app runs, Windows notifications and a per-user Explorer ZIP menu. On Windows 11 check **Show more options**. Disable the menu before moving or deleting a portable installation. Optional cleanup asks for confirmation after complete, verified new-folder extractions on local fixed drives. Review any Windows prompts before continuing.
- **Files and performance** lets you process 1, 2, 4 or 8 ZIPs at once. Exclusion patterns match individual file and folder names during import. For example, `desktop.ini; .DS_Store; *.tmp` skips those names at any depth.
- **Advanced settings** and **Keyboard shortcuts** open on their own pages. Select **Settings** in the page title or in the sidebar to go back. The settings search shows matches on both. Advanced settings includes workspace restoration, queue behavior, read-back verification, sleep prevention, closing to the tray during extraction, Jump List shortcuts and automatic removal of completed jobs from the sidebar. Restoring previews requires the original ZIPs.
- **Tools and maintenance** has a page each for profiles and layout, watched folders, settings backups, diagnostics and Windows integration. Changes on these pages apply immediately. Performance profiles control the ZIP workers and disk use. Jobs of 1 GB or more can pause on battery power. The diagnostic ZIP leaves out paths, file names and error text.
- **Appearance** lets you follow the Windows theme or choose light or dark mode, and sets the app language.
- **Updates** contains manual checks, automatic updates, and **View release notes**, prereleases and earlier versions. **Update ready** appears in the sidebar once an update has been downloaded. **Getting started** opens a short tour. **GitHub** opens the project page.

## Command line

Use `DriveExtractor.exe` in the build output or the installation's `current` directory. Run it through a pipeline in PowerShell to wait for the Windows executable. Check `$LASTEXITCODE` for success (0) or failure (1).

```powershell
.\DriveExtractor.exe --help | Out-Host
.\DriveExtractor.exe --verify "D:\Downloads\Trip" | Out-Host
.\DriveExtractor.exe --extract "D:\Restored\Trip" --workers 2 --report "D:\Trip.csv" "D:\Downloads\Trip" | Out-Host
.\DriveExtractor.exe --extract "D:\Existing" --merge keep --exclude "*.tmp;desktop.ini" part1.zip part2.zip | Out-Host
```

Each invocation processes one collection of ZIPs or folders, independently of GUI settings. Choose a new output directory with an existing parent, or use `--merge keep`, `--merge skip`, `--merge newer`, `--merge different` or `--merge replace` for an existing directory. **Replacement rules can overwrite existing files without prompting.** Use `--read-back` for additional verification and `--nested` to expand embedded ZIPs in a new directory. Other switches include `--repair` for Windows names, `--flatten`, `--deduplicate` to keep the first identical file, and `--no-dates`. Reports require an unused filename.

## Windows updates

Open **Settings** from the sidebar to check for updates, turn automatic updates on or off, or visit [GitHub Releases](https://github.com/paul-rodenburg/google-drive-extractor/releases). The extractor processes ZIPs locally. Update checks contact GitHub and never send the contents of your archives.

Automatic updates are on by default for Velopack installations and portable builds. The app checks for stable releases on launch, downloads an available update in the background, then shows its release notes and asks to restart. Choose **Later** to install it on the next launch. It does not interrupt a running extraction or an open dialog. **Check for updates** shows the release notes before you select **Download update**, then offers **Restart now**. The preference is stored in `%LOCALAPPDATA%\GoogleDriveExtractor\automatic-updates.txt`.

**Include prereleases** also offers versions marked as a prerelease on GitHub.

**Earlier versions → Choose version…** lists every earlier version on GitHub with its date and release notes. **Restore** downloads and verifies the package, then asks to restart. Select **Cancel** on the update card to stop a download. Automatic updates are turned off so the restored version stays installed. Use **Check for updates** to return to the latest version. Versions without an update package open on GitHub instead. Restoring requires the installed or portable app. Versions 1.2 and older don't have this list.

If an update fails to start twice, the next launch offers the previous stable version.

To use the portable edition, extract the complete ZIP to a fresh writable folder and launch `Google Drive Extractor.exe`. Keep the `current` directory, `.portable` marker, and `Update.exe` together.

## Windows release notes

**Settings → Updates → View release notes** opens the notes of the installed version from the bundled [versions.md](versions.md), also offline. **Earlier versions → Choose version…** shows the notes of older versions, and an available update shows its own notes before downloading.

For a new release, add a section at the top of `versions.md` under the title. Start with a heading such as `## 1.2` or `## 1.2.1`. Use `###` for feature groups. Headings, lists, emphasis, quotes, and code are formatted in the app. Link text stays in the dialog and remote images are never fetched.

## Automated tests

Run these commands from the repository root with the .NET 10 SDK on Windows x64.

```powershell
dotnet run --project DriveExtractor.Tests -c Release
dotnet run --project DriveExtractor.Tests -c Release -- --performance
dotnet run --project DriveExtractor.UiTests -c Release
dotnet run --project DriveExtractor.UiTests -c Release -- --suite queue
dotnet run --project DriveExtractor.UiTests -c Release -- --app .\artifacts\DriveExtractor\DriveExtractor.exe
```

The performance command previews 200,000 simulated files, imports a ZIP with 100,000 entries and verifies a file over 4 GiB. It needs about 100 MB of temporary space.

The UI command builds the WinUI app and launches it several times in a signed-in Windows desktop session. It runs up to three independent suites at once. Use `--suite` with `basics`, `queue`, `saved`, `workspace`, `parts`, `interface` or `recovery` to run one. The last command targets the self-contained output after running the build script. Windows UI Automation invokes the controls directly, so the tests need no Computer Use session, pointer movement, typing, screenshots or separate automation driver. Test windows may briefly take focus.

Each suite creates sample ZIPs, a temporary profile with automatic updates disabled, and temporary output folders. It targets only windows belonging to its own app processes. It closes them and removes its test directory on exit. A failure returns a nonzero exit code and prints the app's automation tree and the failed check.

The suite checks the merged tree, text and image previews, verification, renaming, filtering, partial selections, extracted contents, history, settings persistence, release notes, invalid imports, duplicates, undo, queued downloads, recovery from a saved checkpoint or crash, languages, shortcuts and the simplified view. It imports fixtures through the app's startup paths. Explorer drag-and-drop, system file pickers and Windows settings changes remain outside the suite.

## Build and publish a Windows x64 release

Install the .NET 10 SDK. Run these commands from PowerShell in the repository root. The build restores the pinned Velopack CLI from the local .NET tool manifest.

```powershell
.\build.ps1
dotnet run --project DriveExtractor.Tests
dotnet run --project DriveExtractor.Tests -- --verify-release releases/1.1.1
```

The first version heading sets the release version. You can also select an existing section with `-Version 1.1.1`. A version such as 1.2 is packaged as 1.2.0, but the app displays **1.2**. Each successful build replaces that version's folder under `releases\`. For example, version 1.1.1 builds to `releases\1.1.1\`. Keep the application ID `DriveExtractor` and channel `win` unchanged. Use `-SkipInstaller` to replace the selected version's folder with only the portable ZIP.

Create a **public, stable GitHub release** tagged with the matching version, for example `1.1.1`. Open [versions.md](versions.md) in your editor. Copy the text below the newest `##` version heading up to the next version heading and paste it into the GitHub release description. Attach these four files from the same version folder in `releases\`.

- `DriveExtractor-1.1.1-Setup-x64.exe` installs the app.
- `DriveExtractor-1.1.1-Portable-x64.zip` provides the portable app.
- `DriveExtractor-1.1.1-full.nupkg` contains the update payload.
- `releases.win.json` identifies the package, version, checksum, and Markdown notes.

Keep the generated feed and package names intact. The build does not publish to GitHub or sign the executables. The release test uses a local simulation of the GitHub API and the actual generated package. It does not install anything.

### GitHub workflow

[windows-release.yml](.github/workflows/windows-release.yml) builds, tests and packages the app when you push a `v*` tag or start it manually. It uploads the packages as a workflow artifact and does not publish a release. To sign the build, add the secrets `WINDOWS_SIGNING_PFX_BASE64` and `WINDOWS_SIGNING_PASSWORD` to the `release` environment. The Windows 11 context menu requires a signed build. For local signing, set `DRIVE_SIGN_SHA1` to the thumbprint of an installed certificate and run `.\build.ps1 -ExplorerMenu`.
