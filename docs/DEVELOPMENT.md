# Development

Running from source, checking changes and publishing a release. Using the app: [README.md](../README.md).

## Running from source

```
dotnet run --project src/XeneonDeck
```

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
- [ ] Spotify: connect, playlists, volume.

## Publishing a release

```
git tag vX.Y.Z && git push origin vX.Y.Z
```

`.github/workflows/release.yml` runs the checks, builds the ZIP and creates the GitHub release. The version comes from the tag. The ZIP holds only what users need: the self-contained single-file `XeneonDeck.exe` (no .NET needed), the `web/` folder and `README.md`.

GitHub adds "Source code (zip)" and "Source code (tar.gz)" to every release on its own. This cannot be turned off; the program download is the `XeneonDeck-<version>-win-x64.zip` asset.
