# Google Drive Extractor for macOS

The native SwiftUI and AppKit app runs on Apple silicon and Intel Macs with macOS 14 or later. On macOS 26 and 27, the app uses the system split view and toolbar, Liquid Glass for the destination and progress controls, and standard glass buttons. Earlier versions use system materials. The file tree uses an AppKit outline view and the PDF viewer uses PDFKit.

## Import and review

Drop ZIPs or a folder into **New extraction**, use **Open With** or **Services → Review in Google Drive Extractor** in Finder, or choose **Try an example**. Matching Drive timestamps form jobs. The app waits for incomplete browser downloads, offers nearby matching parts, and checks for gaps. **New extraction** and the back arrow above a job keep existing jobs. Select **×** beside a job in the sidebar to remove it. You have ten seconds to undo.

- Use **Advanced tools** for source ZIPs, search filters, sorting, verification, duplicate detection, thumbnails and comparisons. Double-click a file to preview it. Select a row to see its path, size, ZIP, date and CRC, or right-click it to rename, move or exclude it. Check two files to compare their contents. **Sort and select by type** checks all images, videos or other kinds at once. Renaming and exclusions affect the output only.
- Checking files and folders limits extraction. Without checks the whole job is included. Filtering alone changes what you see. Drag a row or Command-click several rows and drag to Finder or an app that accepts file promises. Dragging a checked row with multiple checks exports the tree of checked items in a new folder.
- The destination bar shows the required and free space, and warns when a drive is too small or a path is too long. New folders take the name of the job.
- **Job options** controls output naming, conflict rules, verification, photo dates, embedded ZIPs, priority and presets. Drop a folder on the destination control or use **Browse**. The default creates a new folder. Before a merge, **Extraction summary** shows whether each file will be created, renamed, skipped or overwritten. Merging can overwrite files. Review conflicts and keep a backup before using replacement rules.
- For Takeout, enable photo dates in job options and choose **Tools → Selection and folders → Use Takeout album titles**. **Create a single ZIP** packages the current selection.
- **Google Drive…** uses your own [desktop OAuth client](https://developers.google.com/identity/protocols/oauth2/native-app) JSON from a Google Cloud project with the Drive API enabled. It opens your browser and asks for read-only access. Tokens stay in memory while the sheet is open. Browse folders or paste a Drive link or ID. [Workspace exports](https://developers.google.com/workspace/drive/api/guides/manage-downloads) use DOCX, XLSX, PPTX and PDF. Unsupported files are listed separately.

Use ⌘N for a new job, ⌘O for ZIPs, ⇧⌘O for a folder, ⌘F for search, ⌘A to check matches, ⌘E to extract, F2 to rename, ⌘Z to undo, ⌃⌘F for full screen, ⇧⌘P for commands and ⌘, for Settings. ⌘1, ⌘2 and ⌘3 open **Queue**, **Saved jobs** and **History**. Press ⌘/ or open **Settings → Keyboard shortcuts** to change a shortcut or add one to any command. If another command already uses it, the app asks before moving it. Shortcuts need ⌘, ⌃ or a function key. Settings backups include them.

## Queue and automation

Reorder jobs in **Queue** and choose a priority in **Job options**. New-folder jobs can run in parallel. Merges run sequentially. You can add ZIPs and review other jobs during an extraction. Jobs that are being extracted are locked until they finish. The results page opens the output, shows the report and retries failed jobs. **Save for later** keeps staged files on the destination drive. **Saved jobs** rechecks the ZIPs and staged files before resuming. Keep the originals and hidden `.drive-…` folders in place. **History** holds reports for the last 25 extractions and 12 recent ZIP collections. You can export CSV reports and share results.

Schedules and folder monitoring run while the app is open. Overdue schedules run on relaunch. Only new-folder jobs can be scheduled. Watch rules match top-level names such as `Photos-*`. Set a destination to extract matching imports automatically. Import job definitions by selecting the folder containing the matching ZIPs. Imported jobs start with new-folder output and no schedule.

Search Settings for language, removal of completed jobs, theme, compact layout, worker limits, battery pause, sleep prevention, notifications, menu bar controls, login and window-close behavior. The Dock menu also controls the queue. Sleep or shutdown after a successful queue requires confirmation. macOS manages hibernation automatically. Settings backups include presets. The workspace normally lives in `~/Library/Application Support/com.paul-rodenburg.google-drive-extractor`. A portable profile uses a writable `Drive Extractor Profile` folder next to the app. Enable that option on each Mac. Diagnostics exports totals without paths or file names.

## Command line

```sh
app="macos/.build/Google Drive Extractor.app/Contents/MacOS/DriveExtractor"
"$app" --help
"$app" --verify "$HOME/Downloads/Trip"
"$app" --extract "$HOME/Downloads/Restored" --read-back --workers 2 --report "$HOME/Downloads/Trip.csv" "$HOME/Downloads/Trip"
```

A command processes one collection independently of GUI settings. Choose a new output directory with an existing parent. For an existing folder use `--merge keep`, `skip`, `newer`, `different` or `replace`. Replacement can overwrite files without prompting. Exit status is zero on success and one on failure.

## Build and run locally

Install Xcode with the macOS 26 SDK or newer for Liquid Glass and run these commands from the repository root.

```sh
./macos/build.sh
open "macos/.build/Google Drive Extractor.app"
./macos/Tests/run.sh
bash macos/Tests/workspace.sh
bash macos/Tests/updates.sh
```

The first build downloads the pinned Sparkle framework. The build uses the first version heading in [versions.md](../versions.md). Pass `--version 1.0` to build a specific section. The local app is ad hoc signed. It can check which macOS release is available on GitHub. Installing in-app updates requires a release build.

## Install

Open the `.dmg` from [GitHub Releases](https://github.com/paul-rodenburg/google-drive-extractor/releases) and drag the app to **Applications**. The app has no paid Apple Developer signature, so macOS blocks the first launch. Open it once, close the message, then choose **System Settings → Privacy & Security → Open Anyway**. Updates installed from the app do not need this step. macOS can ask again for access to folders after an update.

## Build a GitHub release

1. Build once locally to download Sparkle. Then create the update key. This is needed only once.

   ```sh
   ./macos/build.sh
   ./macos/.build/sparkle/bin/generate_keys
   ```

   The private key stays in your Keychain. Back it up with `generate_keys -x FILE` and store that file safely outside the repository. Installed apps only accept updates signed with this key.
2. Add the version to [versions.md](../versions.md) and build the release. Pass `--tag` if the GitHub tag differs from the full version, such as `1.1` for 1.1.0. Finder opens briefly to arrange the disk image.

   ```sh
   ./macos/build.sh --release
   ```

3. Attach both files from `macos/.build/releases/VERSION/` to the GitHub release with that tag, next to the Windows files. Keep their names.
   - `DriveExtractor-VERSION-macOS.dmg` installs the app. The in-app updater uses the same file.
   - `appcast.xml` describes and signs the update.

The app looks for the newest GitHub release that has both files, so Windows-only releases are skipped. It includes GitHub prereleases when **Prereleases** is on. A signed installation checks on launch, downloads in the background and installs when the app quits. **Restart and Update** installs right away.

**Settings → Updates → Choose version…** replaces the app with an earlier Mac release and restarts it. It checks the disk image against the update key, then the app signature, bundle identifier and version. Automatic updates are turned off so the version stays installed. After two failed launches of an update, the next successful startup offers this list.

With a paid Apple Developer account, set `MACOS_SIGN_IDENTITY` to the Developer ID Application identity and `MACOS_NOTARY_PROFILE` to a [notarytool Keychain profile](https://developer.apple.com/documentation/security/customizing-the-notarization-workflow). The release build then signs and notarizes the app and disk image, and macOS no longer blocks the first launch. Keep using the same update key.

Sparkle configuration and release documentation are available in the [Sparkle publishing guide](https://sparkle-project.org/documentation/publishing/).
