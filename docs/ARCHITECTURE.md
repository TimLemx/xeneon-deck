# Architecture

Xeneon Deck has three layers that only talk to each other through JSON messages:

```
┌─────────────── C# host (WinForms, one process) ───────────────┐
│ TrayApp  ── controls everything, routes messages              │
│   ├─ EdgeWindow      full-screen window on the Edge (WebView2)│
│   ├─ SettingsWindow  settings on the main monitor             │
│   ├─ Services: MouseGuard, RawTouch, ConfigStore, WebHost     │
│   └─ Integrations (IHostIntegration): Twitch, Discord,        │
│      Spotify, Stream Deck, window docking, system monitor,    │
│      calendar                                                 │
└───────▲───────────────────────────────────────▲───────────────┘
        │ chrome.webview.postMessage            │
┌───────┴──────── web/shell ───────┐   ┌────────┴── web/settings ──┐
│ Pages, tiles, stacks, gestures    │   │ Layout editor,             │
│ Background, browser overlays      │   │ widget properties          │
└───────▲──────────────────────────┘   └────────────────────────────┘
        │ window.postMessage (across the origin boundary, only via deck.js)
┌───────┴──── web/widgets/<type> or %APPDATA%\XeneonDeck\widgets\<type> ───┐
│ one iframe each on its own origin: index.html, widget.js, style.css │
│ + /shared/deck.js                                                    │
└──────────────────────────────────────────────────────────────────────┘
```

The pages are served under virtual addresses (`WebHost`):

| Origin | Who | Content | Allowed to |
|---|---|---|---|
| `https://deck.xeneon.example` | Shell, settings | Folder `web/` (WebView2 folder mapping) | Send messages to the host (`chrome.webview`) |
| `https://<type>.widgets.xeneon.example` | One per widget type | Only `/shared/*` and `/widgets/<type>/*`, served by `WidgetCatalog.ResolveFile` | Only `postMessage` to the shell via `deck.js` |
| `https://host.xeneon.example` | – | `/wallpaper`: background image | – |

The widget domain appears in three places that must stay identical (a unit test checks this): `WidgetCatalog.Domain`, `WIDGET_DOMAIN` in `web/shell/shell.js` and `iconUrl` in `web/settings/model.js`. The widget origins are deliberately not mapped to a folder with `SetVirtualHostNameToFolderMapping`.

So each widget type has its own `localStorage` and can reach neither the data nor the files of another type. A widget cannot load another widget's files under its own origin (otherwise foreign code would run with its data).

Who talks to whom:
- The host only accepts messages from `deck.xeneon.example` (`WebMessageReceived` checks `Source`).
- The shell only accepts messages from a tile if they come from that tile's iframe and from the origin of its type.
- `deck.js` only talks to the top-level window on `deck.xeneon.example` (`window.parent === window.top`, `location.ancestorOrigins[0]`). If a widget embeds another widget, the embedded one does not answer.

All WebViews share one profile in `%LOCALAPPDATA%\XeneonDeck\WebView2`.

**Finding widgets** (`WidgetCatalog`): subfolders of `web/widgets` (bundled) and `%APPDATA%\XeneonDeck\widgets` (user widgets) that contain a `widget.json`. If the type is the same, the bundled widget wins. Folders starting with `_`/`.`, with an invalid name (not a DNS label), a broken manifest or an `"api"` greater than `WidgetCatalog.ApiVersion` are skipped and logged. The user folder is always watched (`FolderWatcher`), `web/` only in developer mode.

**Widget API version:** `WidgetCatalog.ApiVersion` (C#) and `Deck.version` (`deck.js`) are equal and are raised when widgets may rely on something new. A unit test checks that both match.

## Rules for the code structure

These keep the host and the web side small and predictable. `tools/check-web.js` enforces the web rules marked *(checked)*; everything else is checked in review.

- **One feature, one place.** Everything a widget needs from Windows (sign-in, data, docked windows) lives in its own `IHostIntegration` under `Integrations/`. `TrayApp` knows no individual integration: it hands every integration the requests and settings messages, `EdgeDisplay` hands them the layout (`Place`) and collects swipe areas (`SwipeZones`), `HostState` collects their state (`StateFor`) and settings info (`AddSettingsInfo`). Every file sits in the folder of its area and the namespace follows the folder (see [Host](#host-srcxeneondeck)); a new file goes straight into the right folder. Larger services get their own subfolder (`Integrations/Discord/` → `XeneonDeck.Integrations.Discord`), split into separate classes with one task each. One class per file; only small records and exceptions that belong to one class may stay in its file (`CalEvent` in `ICalendar.cs`, `CalendarException` in `CalDavClient.cs`; a unit test checks the rules for C#, `check-web.js` the length of scripts). No `partial` classes to split a file (`partial` only where `[GeneratedRegex]` needs it); if a class grows past roughly 500 lines, its responsibilities are too many. The same applies to JavaScript: a widget or page that grows past roughly 500 lines is split into ES modules (widgets) or factory files with a shared `api` object (settings).
- **Configuration only through `ConfigStore`.** It normalizes on load (`Normalize`: drops broken entries, clamps numbers), and it is the only writer of `config.json`. Host changes go through `Update`, which raises `rev`. A `saveConfig` from the settings carries the `rev` it is based on; `Replace` rejects it if the host changed the file in between (then the host sends the current state again).
- **Safe JSON reads** only through the helpers in `Json.cs` (`Str`, `Bool`, `Num`, `Int`, `Rect`), not through hand-written `TryGetValue`/`GetValue` chains.
- **No dead code, no migrations for versions nobody runs.** When a data format changes, migrate in `ConfigStore.Normalize` and remove the migration once all released versions are past it.
- **Web:** classic scripts are wrapped in `(function () { 'use strict'; … })();` *(checked)*. Shared behaviour belongs in `deck.js` or `widget.css`, not copied into widgets. Every bundled widget builds on `widget.css` and follows [DESIGN.md](DESIGN.md) *(checked)*.

## Files

```
src/XeneonDeck/      C# host: tray, Edge window, mouse lock, touch, window docking, integrations
web/shell/           UI on the Edge
web/settings/        Settings
web/shared/          deck.js (widget API), widget.css, widget.schema.json
web/widgets/         Bundled widgets: clock, spotify, weather, calendar, twitch, youtube, discord, streamdeck, window, sysmon
templates/widget/    Template for new widgets
tools/               new-widget.ps1, check-web.js, make-icon.ps1
tests/               Unit tests, WebView2 test
docs/                ARCHITECTURE.md (this file), WIDGETS.md, DESIGN.md, DEVELOPMENT.md
```

User widgets live outside the source code in `%APPDATA%\XeneonDeck\widgets\`.

### Host (`src/XeneonDeck/`)

One folder per area, the namespace follows the folder (`Edge/` → `XeneonDeck.Edge`, `Integrations/Discord/` → `XeneonDeck.Integrations.Discord`). `XeneonDeck.Core` is a global using (csproj), every other namespace is imported explicitly. Dependencies point inwards: `App/` uses all other areas, no other area uses `App/` (checked by a unit test).

| File | Purpose |
|---|---|
| **`App/`** | Start and coordination |
| `Program.cs` | Single instance. A second start opens the settings of the running instance. With `--apply-update` it only runs the update helper ([Updates](#updates)). |
| `TrayApp.cs` | Central hub: tray menu, settings window, routes messages of the shell and the settings, user widgets. Implements `IHostContext`. Knows no individual integration. |
| `HostState.cs` | Builds the state messages: `config` for the shell, `state`/`status` for the settings, `native` (per widget, from `IHostIntegration.StateFor`) for both |
| `SystemTweaks.cs` | Autostart (one entry per user; a released build moves an existing entry to its own EXE at start, a build from source does not), "taskbar on all displays" |
| `AppIcon.cs` | Tray and window icon, loaded from the embedded `XeneonDeck.ico` (small size for the tray) |
| `XeneonDeck.ico` | App icon (EXE, tray, windows), all sizes 16–256 px; generated by `tools/make-icon.ps1`, do not edit by hand |
| **`Core/`** | Building blocks without app logic |
| `AppPaths.cs` | Paths (configuration, log, web folder) |
| `Log.cs` | Log file in `%LOCALAPPDATA%\XeneonDeck` |
| `AppStatus.cs` | `DevMode` and `Exiting`, set by `TrayApp`, read by windows and WebView2 setup |
| `Json.cs` | Safe reads from `JsonNode` (`Str`, `Bool`, `Num`, `Int`, `Rect`) |
| `FolderWatcher.cs` | Watch folders, report changes in batches (live reload, user widgets) |
| `GlobalHotkey.cs` | One system-wide keyboard shortcut (`RegisterHotKey`) and the format it is stored in |
| `Native.cs` | P/Invoke shared by several classes |
| **`Config/`** | |
| `ConfigStore.cs` | Load, normalize and save `config.json` (`Replace` with `rev` check, `Update` for host changes), helpers for reading widget settings (`Setting`, `TileOf`) |
| `SecureStore.cs` | DPAPI encryption for tokens and secret settings |
| **`Edge/`** | Everything on the Edge screen |
| `EdgeDisplay.cs` | Finds the Edge screen and aligns everything on it: Edge window, mouse lock, mouse button and its hotkey, `RawTouch` gestures and their zones, wallpaper, current page, `EdgeLayout` for the integrations |
| `EdgeWindow.cs` | Borderless window on the Edge: never activates, watchdog against Win+D and against a taskbar on top |
| `Taskbars.cs` | Moves a taskbar on the Edge below the Edge window, judged by the actual window order |
| `BrowserOverlay.cs` | Separate WebView2 on top of a tile (for YouTube) |
| `MouseGuard.cs` | Low-level mouse hook: keeps the mouse off the Edge, touch passes through |
| `MouseButton.cs` | Round button in a corner: allow/lock the mouse |
| `RawTouch.cs` | Reads touch system-wide (every finger of a report) to detect gestures over foreign windows and across tiles |
| `TouchGestures.cs` | Turns those touches into gestures: swipe, tap, pinch (two fingers together or apart), vertical swipe with two fingers; no Win32, unit-tested |
| `WallpaperService.cs` | Read the Windows wallpaper of the Edge monitor |
| **`Web/`** | WebView2 |
| `WebHost.cs` | Shared WebView2 environment, virtual hosts (including serving the widget origins), extensions, navigation lock |
| `SettingsWindow.cs` | Settings window |
| `WebLoginWindow.cs` | Normal window with keyboard for signing in within the shared profile |
| **`Widgets/`** | |
| `WidgetCatalog.cs` | Find widgets (bundled and user), manifests, secret properties, serve files per widget origin, `ApiVersion` |
| `WidgetInstaller.cs` | Install a user widget from a ZIP (checks, protection against path escapes, replacing) and remove it |
| **`Update/`** | Updating from GitHub releases ([Updates](#updates)) |
| `UpdateService.cs` | Checks for a newer release (2 min after start, then every 6 h), downloads and installs it if `autoUpdate` is on or the user asks, status for the settings |
| `GitHubRelease.cs` | Reads `/releases/latest`: version from the tag, the ZIP asset of this repository and its SHA-256 |
| `UpdatePackage.cs` | Download, check size and SHA-256, unpack into the staging folder, check the content |
| `UpdateApplier.cs` | The update helper: waits for the old process, swaps the files with a rollback, starts the new version |
| **`Integrations/`** | Host functions for widgets, one folder each |
| `IHostIntegration.cs` | One host function for widgets: state, requests, settings messages, settings info (`AddSettingsInfo`), placement (`Place`, `SwipeZones`) |
| `IHostContext.cs` | What integrations may use from the host (UI thread, settings, `MoveTile`, `SetWidgetSetting`) |
| `EdgeLayout.cs` | Records `EdgeLayout`/`EdgeTile`: tiles in screen coordinates for `Place` |
| `HostIntegrations.cs` | The list of all integrations (the only place that names them) |
| `<Name>/<Name>Integration.cs` | One integration per folder: `Twitch`, `Discord`, `Spotify` (sign-in; widget request `spotifyOpen` with `kind` `artist` or `show` and a 22-character ID opens `spotify:<kind>:<id>`, without the app open.spotify.com in the browser; settings info: the redirect URI), `StreamDeck` (places the Virtual Stream Deck, fits its tile via `MoveTile`), `Window` (docked windows with a 64 px bar; registers each tile's `barHotkey`, which toggles `showBar` via `SetWidgetSetting`; a hotkey Windows refuses appears as `hotkeysTaken` in the settings state), `Sysmon`, `Calendar` |
| `Twitch/TwitchService.cs`, `Spotify/SpotifyConnect.cs` | Sign-in and data for the respective widgets |
| `StreamDeck/StreamDeckDock.cs` | Find the Virtual Stream Deck and put it into its tile |
| `Window/WindowDock.cs` | Dock any window into a tile |
| `Sysmon/SystemMonitor.cs` | Readings for the system monitor, only measures while a widget asks |
| `Sysmon/SystemSampler.cs`, `Pdh.cs`, `Nvml.cs`, `GpuAdapters.cs` | One reading (CPU, RAM, GPU, network); Windows performance counters (PDH); NVIDIA (NVML); list of GPUs (DXGI) and which one is shown |
| `Calendar/CalendarService.cs` | Calendar accounts (encrypted in `calendar.json`), sync on request of the widgets, state for widgets (events only) and settings (without secrets) |
| `Calendar/CalDavClient.cs` | CalDAV client (find calendars, events in a time range) and ICS download; https only, credentials only to the same domain |
| `Calendar/ICalendar.cs` | Parse iCalendar, time zones, expand recurrences (RRULE, EXDATE, RECURRENCE-ID) |
| `Discord/` | Discord client over RPC: |
| `Discord/DiscordService.cs` | Entry point for `DiscordIntegration`: connect, sign in, connection loop, routes commands and events to the parts below, assembles their state |
| `Discord/DiscordSession.cs` | What the parts share: pipe, account, signed-in user, lock, change notification |
| `Discord/DiscordAccount.cs` | App credentials, OAuth tokens, remembered volumes; encrypted `discord.json` |
| `Discord/DiscordIpc.cs` | Transport to the Discord client: named pipe, framing, request/response by nonce |
| `Discord/VoiceChannel.cs` | Own voice channel: members, speaking, mute/deafen, volume per person, ping |
| `Discord/ChannelBrowser.cs` | Server list, channel picker with live occupancy, home page |
| `Discord/TextChannels.cs` | Text channels of a server: "new" and "@" |
| `Discord/Notifications.cs` | Direct messages and mentions; "read in Discord" via the window title |
| `Discord/VoiceChat.cs` | Text chat of the own voice channel |
| `Discord/DiscordFormat.cs`, `DiscordWindow.cs` | Helpers: IDs, avatars, names; the Discord window (bring to front, open link, parse title) |

### Web (`web/`)

| Path | Purpose |
|---|---|
| `shell/index.html`, `shell.css`, `shell.js` | UI on the Edge: creates the widgets as iframes, pages, stacks, gestures; creates the `api` object the other shell parts share |
| `shell/background.js` | Wallpaper or colour behind the tiles, dim and blur, opacity a tile needs to stay readable (`DeckShellBackground(api)`) |
| `shell/overview.js` | Page overview: all pages scaled down side by side, tap one to go there (`DeckShellOverview(api)`) |
| `shell/attention.js` | Alarms of widgets (`Deck.attention`): bring the tile to the front, go back afterwards (`DeckShellAttention(api)`) |
| `settings/hotkey.js` | Shows a hotkey and reads one from a key press, same rules as `GlobalHotkey.TryParse` (`DeckHotkey`); used for the mouse lock and the property type `hotkey` |
| `settings/model.js` | Settings state (`S`), connection to the host, helpers for widgets, pages, stacks and free space; creates the `api` object all other parts share (`DeckSettingsModel()`) |
| `settings/settings.js` | Connects the parts; tab „Layout“: item list with keyboard selection, add/duplicate/remove/move, pages, status line, messages from the host |
| `settings/preview.js` | Preview of the Edge in the tiles' own colours: drag, resize, snap, keyboard focus, arrow keys (`DeckSettingsPreview(api)`) |
| `settings/menu.js` | Context menu of a widget, by mouse or keyboard (`DeckSettingsMenu(api)`) |
| `settings/undo.js` | History of the layout (Ctrl+Z, Ctrl+Y) and the bar with „Rückgängig“. Hooks into every `save()` by comparing states; cleared when the host changes the widgets itself (`DeckSettingsUndo(api)`) |
| `settings/inspector.js` | Properties of the selected widget: position, stack, properties from `widget.json`, tile (`DeckSettingsInspector(api)`) |
| `settings/general.js` | Tab „Allgemein“ (General): cards for screen, mouse, background, tiles, widgets (`DeckSettingsGeneral(api)`) |
| `settings/integrations.js` | Custom property types with their own UI (sign-in boxes for Spotify, Twitch, Discord), registered in `DeckSettingsTypes` |
| `shared/deck.js` | Bridge for widgets (see [WIDGETS.md](WIDGETS.md)) |
| `shared/widget.css` | Base for every widget: transparent page, font, `.deck-bg`, `.deck-btn`, minimum sizes and design tokens from [DESIGN.md](DESIGN.md) |
| `shared/widget.schema.json` | Schema for `widget.json` |
| `widgets/<type>/` | The bundled widgets (`index.html`, `widget.js`, `style.css`, `widget.json`, `icon.svg`) |
| `widgets/clock/*.js` | ES modules: `widget.js` (clock, timer, alarm), `keypad.js` (type in the timer duration, key layout per tile size) |
| `widgets/spotify/*.js` | ES modules: `widget.js` (settings, connection, start), `state.js`, `ui.js`, `api.js` (tokens, Web API), `player.js` (playback, progress, buttons, like), `cover.js`, `volume.js`, `library.js` (playlists and songs) |
| `widgets/discord/*.js` | ES modules: `widget.js` (host state, header, buttons), `shared.js`, `format.js` (Discord markdown), `view.js` (tabs), `channels.js`, `home.js`, `chat.js`, `notes.js`, `members.js` |

### Tests and tools

| Path | Purpose |
|---|---|
| `tests/XeneonDeck.Tests` | Unit tests (xUnit): `WidgetCatalog` (loading, serving, path escapes), `SecureStore`, `ConfigStore`, Discord (notifications, IDs, mentions), Spotify links (only real IDs), no tokens in the settings messages (`HostState`), wallpaper brightness, touch gestures (`TouchGestures`: swipe, tap, pinch, two-finger swipe), updates (release check, SHA-256, ZIP path escapes, file swap with rollback), matching versions and domains between C# and JS, code structure (`CodeStructureTests`: namespace = folder, one class per file, at most 500 lines, nothing outside `App/` uses `App/`) |
| `tests/XeneonDeck.WebTests` | End-to-end in a real WebView2 (window off screen) against a simulated host (`TestHost.cs`): `ShellTests` (shell, widget origins, theme), `HostDataTests` (system monitor, calendar), `DiscordTests`, `OverviewTests` (page overview, second finger in a widget), `IsolationTests` (storage per origin, attacks from a widget), `StackTests` (two-finger swipe, stack marker, timer alarm), `PagerTests` (one-finger paging over a scrollable list), `ClockTests` (timer keypad at several tile sizes), `SettingsTests` (including the „Updates“ card), `LayoutTests` (free space, history, keyboard, context menu, labels). With `-- --screenshots <folder>` it instead saves images of the settings and of the system monitor at several tile sizes (`Screenshots.cs`). Needs a desktop, runs locally only. |
| `tools/check-web.js` | Syntax of all scripts, IIFE with `'use strict'`, at most 500 lines per script, JSON, `widget.json` against the schema, design rules of every widget (see [DESIGN.md](DESIGN.md#checked-automatically)); no dependencies |
| `tools/new-widget.ps1` | Create a new widget from `templates/widget` (`-User`: in the user widget folder) |
| `tools/make-icon.ps1` | Draws `src/XeneonDeck/App/XeneonDeck.ico`: the Edge as a wide bar with accent frame, on a dark plate from 32 px, filling the width below |
| `.github/workflows/ci.yml` | On every push: `check-web.js`, build with warnings as errors, unit tests |
| `.github/workflows/release.yml` | On tag `vX.Y.Z`: self-contained single-file EXE plus `web/` as a ZIP, GitHub release (the ZIP is what [Updates](#updates) installs) |

In a debug build `AppPaths.ResolveWebRoot` finds the `.sln` and uses the source folder `web/` directly (developer mode with live reload). In a published build `web/` sits next to the EXE.

## Configuration

`%APPDATA%\XeneonDeck\config.json`. The settings page edits the whole object and sends it back with `saveConfig`. The host only reads what it needs itself.

```jsonc
{
  "version": 2,
  "rev": 14,                    // raised by every host change; a saveConfig with an older rev is rejected
  "display": "auto",            // or a device name, e.g. "\\\\.\\DISPLAY2"
  "blockMouse": true, "alwaysOnTop": false,
  "mouseButton": true, "mouseButtonCorner": "top-left",
  "mouseHotkey": "Ctrl+Alt+D",  // toggles blockMouse system-wide; missing = this default, "" = off; format: GlobalHotkey.TryParse
  "backgroundMode": "wallpaper", "background": "#000000", "backgroundDim": 15, "backgroundBlur": 0,
  "gap": 12, "radius": 20, "grid": 80, "pages": 1,
  "autoUpdate": true,           // install new releases from GitHub on its own and restart (default on)
  "accentColor": "#7c9cff",     // optional: shared accent colour, the shell uses it instead of the manifest default (settingsFor)
  "widgets": [
    {
      "id": "clock-1", "type": "clock",       // type = folder name of the widget
      "page": 0, "x": 0, "y": 0, "w": 760, "h": 720, "z": 0,  // Edge pixels
      "glass": 24,                            // blur behind the tile
      "radius": 8,                            // optional: own corner radius instead of the shared "radius"; a stack follows its anchor
      "stack": "spotify-1",                   // optional: lies in this widget's stack
      "settings": { "use24h": true }          // only values changed by the user
    }
  ]
}
```

`ConfigStore.Normalize` runs on every load: it drops widgets without `id`/`type` or with a duplicate `id`, keeps geometry as whole numbers (`page` 0–11, `w`/`h` at least 1) and clamps `pages` (1–12), `gap` (0–200) and `grid` (10–720). An invalid `mouseHotkey` is removed, so the default applies.

Secret widget settings (properties with `"secret": true` and of type `spotify`) are stored encrypted in the file as `"dpapi:…"`. `ConfigStore` decrypts them on load. In memory and in the messages to the shell and the settings they are plain text.

Other files: `twitch.json`, `discord.json` and `calendar.json` (all fully DPAPI-encrypted) as well as `widgets\` (user widgets) and `extensions\` in `%APPDATA%\XeneonDeck\`; also `log.txt`, `docks.json`, `extensions.json`, the WebView2 profile and `update\` (staging folder of an update, removed at the next check) in `%LOCALAPPDATA%\XeneonDeck\`.

## Messages

### Widget ↔ shell (`window.postMessage` between widget and shell origin)

| Direction | `type` | Content |
|---|---|---|
| Widget → shell | `deck:ready` | Widget is loaded and wants its settings |
| | `deck:swipe` | `dir`: ±1, change page |
| | `deck:vswipe` | `dir`: ±1, change stack |
| | `deck:clear` | `on`: glass effect off |
| | `deck:attention` | `on`: alarm, bring this tile to the front; `false`: handled |
| | `deck:request` | `request`: the shell handles `browser`, `swipeZone`, `tapZones`; everything else goes to the host as `widgetRequest` |
| Shell → widget | `deck:settings` | `settings` (including defaults), `id` |
| | `deck:host` | `data`: host state for this widget |
| | `deck:tap` | `id`: tap on a reported tap zone |
| | `deck:undoScroll` | Two-finger swipe in a stack: scroll back to where the widget was when the touch began |

### Shell ↔ host (`chrome.webview.postMessage`)

| Direction | `type` | Content |
|---|---|---|
| Shell → host | `ready` | Shell loaded |
| | `page` | `index`: current page (every integration gets a new `Place`, docked windows on other pages are parked); `overview`: `true` while the page overview is open (then every docked window is parked) |
| | `widgetRequest` | `widgetId`, `request` → `TrayApp.HandleWidgetRequest` → integrations |
| | `browser` | Position and visibility of a browser overlay |
| | `swipeZones`, `tapZones` | Screen areas for `RawTouch` |
| Host → shell | `config` | `config`, `manifests`, `canvas`, `wallpaper` (`url`, `position`, `color`, sizes and `luma`: brightness grid `w`×`h`, one byte per cell as Base64), `native` |
| | `native` | State per widget id: `{ <integration name>: … }` from `IHostIntegration.StateFor`, for the settings without tokens (e.g. `streamdeck`, `window`, `discord`) |
| | `swipe`, `tap` | Gestures detected by `RawTouch` |
| | `vswipe` | `dir`: ±1, `x`, `y`: change the stack at this point; `skipPages`: `true` for two fingers (anywhere on the Edge) |
| | `pinch` | `dir`: -1 two fingers pulled together (open the page overview), +1 apart (close it); anywhere on the Edge |
| | `showPage` | Show a page (chosen in the settings) |
| | `highlight` | `widgetId`: outline that tile briefly (selected in the settings) |

### Settings ↔ host

Settings → host: `ready`, `saveConfig`, `setAutostart`, `setTaskbarAllDisplays`, `updateCheck`, `updateInstall`, `reloadEdge`, `devtools`, `showPage`, `highlight` (`widgetId`), `webLogin`, `openExtension`, `openWidgetFolder`, `installWidget` (file picker in the host), `removeWidget` (`widgetType`), `spotifyConnect`/`spotifyCancel`, `twitchConnect`/`twitchWebLogin`/`twitchCancel`/`twitchDisconnect`, `discordConnect`/`discordDisconnect`, `calendarAdd` (`kind`, `name`, `url`, `user`, `password`)/`calendarRemove` (`account`)/`calendarRefresh`.

`saveConfig` carries `config` with the `rev` the page last received; if the host changed the configuration in between, the host discards it and sends `state` again.

Host → settings: `state` (everything, plus `version`, `update`, `widgetFolder`, `userWidgets`, `widgetProblems` with a reason per widget that did not load, `mouseHotkeyTaken` if Windows refused the hotkey, usually because another program uses it, and `integrations` with fixed info per integration from `IHostIntegration.AddSettingsInfo`, e.g. `spotify.redirectUri`), `update` (`update`: `active`, `busy`, `text`, `latest`; the same object as in `state`), `widgetResult` (`ok`, `text`, `widgetType`, `updated`), `status` (only screen and state including `mouseHotkeyTaken`, without configuration), `native`, `spotifyResult`, `twitchProgress`, `twitchResult`, `discordResult`, `calendarResult` (`ok`, `text` or `error`).

Settings messages that `TrayApp` does not know itself go to `IHostIntegration.HandleSettingsMessage` in turn. Replies such as `twitchResult` end up in `integrations.js` (`message`).

## Key flows

- **Focus:** `EdgeWindow` has `WS_EX_NOACTIVATE`. Tapping does not activate it, games keep the focus. When the mouse is unlocked, the window may become active (keyboard).
- **Gestures:** `deck.js` detects swipes inside the widget and reports them to the shell; a second finger cancels the swipe. Over areas that handle touch themselves (foreign windows, video players, browser overlays), `RawTouch` detects the gesture. For that, the shell reports those areas (`swipeZones`, `tapZones`). A pinch is detected only by `RawTouch`, because its two fingers often land in different iframes or windows; it fires while the fingers are still down, once per touch. The same goes for a vertical swipe with two fingers, which changes the stack without going through the widget's own pages. The browser may already have scrolled the widget with the first finger, so the shell sends `deck:undoScroll` to the widget under the fingers.
- **Page overview:** on `pinch` with `dir` -1 (and more than one page) the shell moves and scales every tile into a card of its page instead of shifting the stage, so widgets keep running and do not see a resize. While it is open, swipes and stack changes are ignored, browser overlays are hidden, swipe and tap zones are reported empty and the host parks all docked windows (`page` with `overview`). Tapping a card, tapping beside the cards, `pinch` +1 or `showPage` closes it.
- **Native tiles:** for widgets with `"native"` the host computes the tiles itself (`ConfigStore.TileOf`, gap as in the shell) and passes them to every integration as `EdgeLayout` (`IHostIntegration.Place`, also on page changes; `null` when the Edge is missing). The integration for that `native` name puts its foreign window on top of the tile and parks it on other pages. The areas of these windows (`SwipeZones`) go to `RawTouch`, so swipes over them still change the page.
- **Manifests** are read once by `WidgetCatalog` and cached. They are read again on every `ready` (reload of the shell or the settings), on changes in the user widget folder and, in developer mode, on changes in `web/`.

## Updates

`UpdateService` keeps a released build up to date with the GitHub releases of `TimLemx/xeneon-deck`. It is off while developing (`AppStatus.DevMode`) and in local builds, whose version is `0.0.0` (the csproj default; `release.yml` sets the version from the tag).

1. **Check:** 2 minutes after the start, then every 6 hours, and on `updateCheck` from the settings: `GET https://api.github.com/repos/TimLemx/xeneon-deck/releases/latest` (no account, User-Agent `XeneonDeck/<version>`). `GitHubRelease.Parse` only accepts a non-prerelease tag `vX.Y.Z`, the asset `XeneonDeck-X.Y.Z-win-x64.zip` under `https://github.com/TimLemx/xeneon-deck/releases/download/vX.Y.Z/` and the SHA-256 GitHub reports for it (`digest`). A newer version is installed right away if `autoUpdate` is on (default), otherwise the settings offer it (`updateInstall`).
2. **Download:** The program folder must be writable (not under "Program Files" without admin rights). `UpdatePackage` downloads the ZIP to `%LOCALAPPDATA%\XeneonDeck\update\`, checks size and SHA-256, unpacks it (entries outside the target folder abort) and checks that `XeneonDeck.exe` and `web/shell/index.html` are there.
3. **Swap:** The running EXE is locked, so the new EXE does it: the old process starts it from the staging folder with `--apply-update <program folder> <pid> <version>` and quits normally (docked windows go back, mouse hook ends). The helper waits for the old process, renames every entry the new version brings (`XeneonDeck.exe`, `web`, `README.md`) to `*.old`, copies the new ones in and starts `XeneonDeck.exe --updated <version>`, which shows a tray message. Anything else in the program folder stays. If a step fails, the helper restores the old files and starts the old version.
4. **Clean-up:** At the next check the new version deletes the staging folder and the `*.old` entries.

Settings and data in `%APPDATA%\XeneonDeck` and `%LOCALAPPDATA%\XeneonDeck` are not touched. Errors only end up in the log and in the status text of the „Updates“ card; the next check tries again.
