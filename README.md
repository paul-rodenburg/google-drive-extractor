# Google Drive Extractor

Combine split Google Drive ZIP downloads in native Windows and macOS apps. Add ZIPs or a folder, check the merged preview, then extract into a new directory.

## macOS

The native macOS app supports Apple silicon and Intel Macs on macOS 14 or later. See the [macOS build and release guide](macos/README.md) for running a local build and publishing signed Sparkle updates through GitHub Releases.

## Windows settings

Changes save automatically for your Windows account. The installed and portable editions share preferences in `%LOCALAPPDATA%\GoogleDriveExtractor\settings.json`.

- **Import and preview** controls whether folder imports search subfolders. The preview can start collapsed, fully expanded, or with the first three top-level folders open. Changing the preview mode also updates the current tree.
- **Extraction** lets you choose a default output location. **Browse** overrides it for the current batch. **Reset** returns to saving beside the first ZIP. Every extraction creates a new folder. You can also keep the modification dates stored in each ZIP or use the extraction time, and open the completed folder automatically.
- **Appearance** lets you follow the Windows theme or choose light or dark mode.
- **Updates** contains manual checks, automatic updates, and **View release notes**. **Project** links to GitHub and downloads.

## Windows updates

Open **Settings** from the sidebar to check for updates, turn automatic updates on or off, or visit [GitHub Releases](https://github.com/paul-rodenburg/google-drive-extractor/releases). The extractor processes ZIPs locally. Update checks contact GitHub and never send the contents of your archives.

Automatic updates are on by default for Velopack installations and portable builds. The app checks for stable releases on launch, downloads an available update in the background, and applies it on the next launch. **Restart and update** applies it sooner. With automatic updates off, use **Check for updates**, **Download update**, then **Restart and update**. The preference is stored in `%LOCALAPPDATA%\GoogleDriveExtractor\automatic-updates.txt`.

To use the portable edition, extract the complete ZIP to a fresh writable folder and launch `Google Drive Extractor.exe`. Keep the `current` directory, `.portable` marker, and `Update.exe` together.

## Windows release notes

**Settings → Updates → View release notes** opens a native dialog. It shows the available update first, if any, and includes the current and earlier versions from the bundled [versions.md](versions.md). The installed history works offline.

For a new release, add a section at the top of `versions.md` under the title. Start with a heading such as `## 1.1` or `## 1.0.1`. Use `###` for feature groups. Headings, lists, emphasis, quotes, and code are formatted in the app. Link text stays in the dialog and remote images are never fetched.

## Build and publish a Windows x64 release

Install the .NET 10 SDK. Run these commands from PowerShell in the repository root. The build restores the pinned Velopack CLI from the local .NET tool manifest.

```powershell
.\build.ps1
dotnet run --project DriveExtractor.Tests
dotnet run --project DriveExtractor.Tests -- --verify-release releases/1.0.0
```

The first version heading sets the release version. You can also select an existing section with `-Version 1.0`. The app displays **1.0** and Velopack uses **1.0.0**. Each successful build replaces that version's folder under `releases\`. For example, version 1.0 builds to `releases\1.0.0\`. Keep the application ID `DriveExtractor` and channel `win` unchanged. Use `-SkipInstaller` to replace the selected version's folder with only the portable ZIP.

Create a **public, stable GitHub release** tagged with the matching version, for example `v1.0`. Open [versions.md](versions.md) in your editor. Copy the text below the newest `##` version heading up to the next version heading and paste it into the GitHub release description. Attach these four files from the same version folder in `releases\`.

- `DriveExtractor-1.0.0-Setup-x64.exe` installs the app.
- `DriveExtractor-1.0.0-Portable-x64.zip` provides the portable app.
- `DriveExtractor-1.0.0-full.nupkg` contains the update payload.
- `releases.win.json` identifies the package, version, checksum, and Markdown notes.

Keep the generated feed and package names intact. The build does not publish to GitHub or sign the executables. The release test uses a local simulation of the GitHub API and the actual generated package. It does not install anything.
