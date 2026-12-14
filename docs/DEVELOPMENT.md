# Development

Running from source, checking changes and publishing a release. Using the app: [README.md](../README.md).

## Running from source

```
dotnet run --project src/XeneonDeck
```

Only one copy runs at a time: if the installed release is running, starting from source just opens its settings. Quit the release first (tray icon → quit). Both use the same configuration and sign-ins in `%APPDATA%\XeneonDeck`. A build from source leaves the autostart entry alone unless you switch "start with Windows" on there, and it never updates itself.

When started from `bin\`, the app uses the source folder `web\` directly. Every saved change to an HTML, CSS or JS file reloads the Edge automatically (live reload).

Local release build (needs the .NET 10 Desktop Runtime):

```
dotnet publish src/XeneonDeck -c Release -r win-x64 --self-contained false -o publish
```

While the app is running, the debug EXE is locked: build and test with `-c Release` instead.

## Checks

In this order (1–3 also run on every push to GitHub):

```
node tools/check-web.js                                # 1. scripts, JSON, widget.json against the schema, design rules
dotnet build XeneonDeck.sln -warnaserror               # 2. build like CI
dotnet test tests/XeneonDeck.Tests                     # 3. unit tests
dotnet run --project tests/XeneonDeck.WebTests         # 4. end-to-end in WebView2 (local only), exit code = number of failures
```

## Testing on the device

Things the automated checks cannot cover:

- [ ] The mouse cannot enter the Edge and slides along its border.
- [ ] Touch works for widgets and the Virtual Stream Deck.
- [ ] Tapping during a game: the game keeps focus.
- [ ] Win+D: the Edge window comes back within about 1.5 s.
- [ ] With "taskbar on all displays" on: right after the start (also via autostart) the taskbar on the Edge disappears within about 1.5 s.
- [ ] Spotify: connect, playlists, volume.
- [ ] Pinch with two fingers (on one widget, across two widgets, over a docked window): the page overview opens without changing the page first; tapping a page goes there, spreading two fingers closes it. Docked windows and YouTube are hidden meanwhile and come back. One-finger swipes and taps still work.
- [ ] Two fingers up/down on a stack whose front widget has several pages (clock, weather): the next/previous widget appears at once, and the widget you left is still on its old page. Also over a running video.
- [ ] Clock timer running out while another page is shown, and while the clock lies at the back of a stack: the clock comes to the front and rings, "Stopp" goes back. Also with a docked window or YouTube on the page you left.
- [ ] Bright wallpaper: secondary text stays readable on tiles whose transparency was never changed. Stacks show a faint marker on the left edge, but not over a running Twitch video.

## Publishing a release

```
git tag vX.Y.Z && git push origin vX.Y.Z
```

`.github/workflows/release.yml` runs the checks, builds the ZIP and creates the GitHub release. The version comes from the tag. The ZIP holds only what users need: the self-contained single-file `XeneonDeck.exe` (no .NET needed), the `web/` folder and `README.md`.

Afterwards the workflow deletes all but the 3 newest releases including their ZIP. The tags stay, so every old version can still be built from source.

Installed copies pick up the release on their own ([Updates](ARCHITECTURE.md#updates)). They rely on the asset name `XeneonDeck-X.Y.Z-win-x64.zip`, the `XeneonDeck` folder inside it and a plain tag `vX.Y.Z`; change these only together with `GitHubRelease` and `UpdatePackage`. Local builds are version `0.0.0` and never update themselves.

To try an update before announcing it: start the previous release from an unpacked folder, publish the new tag, then click **Allgemein → Updates → Jetzt suchen**. The log (`%LOCALAPPDATA%\XeneonDeck\log.txt`) shows every step.

GitHub adds "Source code (zip)" and "Source code (tar.gz)" to every release on its own. This cannot be turned off; the program download is the `XeneonDeck-<version>-win-x64.zip` asset.
