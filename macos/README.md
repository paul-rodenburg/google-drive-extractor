# Google Drive Extractor for macOS

The native macOS app runs on Apple silicon and Intel Macs with macOS 14 Sonoma or later. Drag ZIPs or a folder into the window, use the file picker, or open ZIPs with Google Drive Extractor from Finder. Review the merged tree, choose a destination, and click **Extract All**. The app extracts locally into a new folder. It verifies file sizes and CRCs before publishing the finished tree.

Click **Cancel Merge** on **Review Files** to clear the current batch and return to the start screen.

To extract part of a batch, drag a file or folder from **Combined Preview** into a Finder window or tab. Use Command-click to select several preview rows before dragging. Folders include their entire merged contents, even when collapsed. You can also drop into apps that accept macOS file promises.

Open **Google Drive Extractor → Settings** (⌘,) to change folder scanning, preview expansion, output location, modification dates, Finder behavior, and appearance. **Updates** contains the update controls, GitHub links, and the bundled release history.

## Build and run locally

Install Xcode and run these commands from the repository root.

```sh
./macos/build.sh
open "macos/.build/Google Drive Extractor.app"
./macos/Tests/run.sh
```

The first build downloads the pinned Sparkle framework. The build uses the first version heading in [versions.md](../versions.md). Pass `--version 1.0` to build a specific section. The local app is ad hoc signed. It can check which macOS release is available on GitHub. Installing in-app updates requires the Developer ID–signed distribution.

## Build a GitHub release

1. Build once locally to download Sparkle. Run `./macos/.build/sparkle/bin/generate_keys` to create the Sparkle signing key in your Keychain. Keep the same key for future updates and use the printed **public** key for builds.
2. Set up a Developer ID Application certificate and a [notarytool Keychain profile](https://developer.apple.com/documentation/security/customizing-the-notarization-workflow). Run the release build with their names and the Sparkle public key.

   ```sh
   export MACOS_SIGN_IDENTITY='Developer ID Application: NAME (TEAMID)'
   export MACOS_NOTARY_PROFILE='NAME_OF_KEYCHAIN_PROFILE'
   export SPARKLE_PUBLIC_KEY="$(./macos/.build/sparkle/bin/generate_keys -p)"
   ./macos/build.sh --release
   ```

3. Attach `DriveExtractor-1.0.0-macOS.zip` from `macos/.build/releases/1.0.0/` to the public stable GitHub release tagged `v1.0`. Use the version and tag matching your build.
4. Create a public prerelease tagged `macos-updates` and attach the generated `appcast.xml` as its sole update feed asset. Replace this asset after uploading each new stable macOS version ZIP. Keep the feed release editable if the repository uses immutable releases. The fixed feed URL lets Windows-only releases ship independently.
5. For a live update check, move an earlier signed build to **Applications**, open **Settings → Updates**, and check for the new version. Exercise **Download Update** and **Restart and Update**, and verify the version after relaunch. Check automatic staging on a separate launch with automatic updates enabled.

The release script signs and notarizes the app, staples the notarization ticket, then produces the ZIP and signed Sparkle appcast. Publish those files as generated so their signatures stay valid. A signed installation checks GitHub on launch by default, downloads in the background, and installs when the app quits. **Restart and Update** applies a staged update immediately.

Sparkle configuration and release documentation are available in the [Sparkle publishing guide](https://sparkle-project.org/documentation/publishing/).
