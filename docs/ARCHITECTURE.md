# Architecture

Xeneon Deck has three layers that only talk to each other through JSON messages:

```
┌─────────────── C# host (WinForms, one process) ───────────────┐
│ TrayApp  ── controls everything, routes messages              │
│   ├─ EdgeWindow      full-screen window on the Edge (WebView2)│
│   ├─ SettingsWindow  settings on the main monitor             │
│   ├─ Services: MouseGuard, RawTouch, StreamDeckDock, WindowDock│
│   └─ Integrations (IHostIntegration): Twitch, Discord,        │
│      Spotify, window docking, system monitor, calendar        │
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
| `https://widgets.xeneon.example` | Old shared widget origin | Only `/shared/migrate.html` (migration) | – |
| `https://host.xeneon.example` | – | `/wallpaper`: background image | – |

The widget domain appears in three places that must stay identical (a unit test checks this): `WidgetCatalog.Domain`, `WIDGET_DOMAIN` in `web/shell/index.html` and `iconUrl` in `web/settings/settings.js`. The widget origins are deliberately not mapped to a folder with `SetVirtualHostNameToFolderMapping`.

So each widget type has its own `localStorage` and can reach neither the data nor the files of another type. A widget cannot load another widget's files under its own origin (otherwise foreign code would run with its data).

Who talks to whom:
- The host only accepts messages from `deck.xeneon.example` (`WebMessageReceived` checks `Source`).
- The shell only accepts messages from a tile if they come from that tile's iframe and from the origin of its type.
- `deck.js` and `migrate.html` only talk to the top-level window on `deck.xeneon.example` (`window.parent === window.top`, `location.ancestorOrigins[0]`). If a widget embeds another widget or `migrate.html` itself, they do not answer.

All WebViews share one profile in `%LOCALAPPDATA%\XeneonDeck\WebView2`.

**Finding widgets** (`WidgetCatalog`): subfolders of `web/widgets` (bundled) and `%APPDATA%\XeneonDeck\widgets` (user widgets) that contain a `widget.json`. If the type is the same, the bundled widget wins. Folders starting with `_`/`.`, with an invalid name (not a DNS label), a broken manifest or an `"api"` greater than `WidgetCatalog.ApiVersion` are skipped and logged. The user folder is always watched (`FolderWatcher`), `web/` only in developer mode.

**Widget API version:** `WidgetCatalog.ApiVersion` (C#) and `Deck.version` (`deck.js`) are equal and are raised when widgets may rely on something new. A unit test checks that both match.

**Migrating old data** (`web/shell/index.html`, `startMigration`): widget data used to live in the `localStorage` of the shell or of the shared origin `widgets.xeneon.example`. On the first start the shell collects it (`deck:migrate-export` to `migrate.html` on the old origin), assigns each key to a type (`deck:<id>:…` via the configuration, old keys such as `ytVolume` or `spw.*` via the tables `LEGACY_KEYS`/`LEGACY_PREFIXES`; add new old storage locations there), writes them to the type's origin with `deck:migrate-import` and then deletes the old data (`deck:migrate-clear`). Only then do the widgets start. Marker: `deck:storage-moved-v2` in the shell's `localStorage`. If the migration does not finish within 8 s, the widgets start anyway and it is retried on the next start.

## Files

```
src/XeneonDeck/      C# host: tray, Edge window, mouse lock, touch, window docking, integrations
web/shell/           UI on the Edge
web/settings/        Settings
web/shared/          deck.js (widget API), widget.css, widget.schema.json, migrate.html
web/widgets/         Bundled widgets: clock, spotify, weather, calendar, twitch, youtube, discord, streamdeck, window, sysmon
templates/widget/    Template for new widgets
tools/               new-widget.ps1, check-web.js
tests/               Unit tests, WebView2 test
docs/                ARCHITECTURE.md (this file), WIDGETS.md, DESIGN.md
```

User widgets live outside the source code in `%APPDATA%\XeneonDeck\widgets\`.

### Host (`src/XeneonDeck/`)

| File | Purpose |
|---|---|
| `Program.cs` | Single instance. A second start opens the settings of the running instance. |
| `TrayApp.cs` | Central hub: tray menu, screen detection, messages web ↔ host, placement of the Stream Deck and docked windows. Implements `IHostContext` for the integrations. |
| `WidgetCatalog.cs` | Find widgets (bundled and user), manifests, serve files per widget origin, `ApiVersion` |
| `WidgetInstaller.cs` | Install a user widget from a ZIP (checks, protection against path escapes, replacing) and remove it |
| `FolderWatcher.cs` | Watch folders, report changes in batches (live reload, user widgets) |
| `AppIcon.cs` | Tray and window icon |
| `Integrations/IHostIntegration.cs` | Interfaces `IHostIntegration` (one host function for widgets) and `IHostContext` |
| `Integrations/HostIntegrations.cs` | Registration and the integrations Twitch, Discord, Spotify (sign-in; widget request `spotifyOpen` with `kind` `artist` or `show` and a 22-character ID opens `spotify:<kind>:<id>`, without the app open.spotify.com in the browser), window docking |
| `SecureStore.cs` | DPAPI encryption for tokens and secret settings |
| `EdgeWindow.cs` | Borderless window on the Edge: never activates, cuts out holes, watchdog against Win+D |
| `SettingsWindow.cs` | Settings window |
| `WebHost.cs` | Shared WebView2 environment, virtual hosts (including serving the widget origins), extensions, navigation lock |
| `ConfigStore.cs` | Load/save/migrate `config.json`, helpers for reading widget settings |
| `AppPaths.cs` | Paths and `Log` |
| `MouseGuard.cs` | Low-level mouse hook: keeps the mouse off the Edge, touch passes through |
| `MouseButton.cs` | Round button in a corner: allow/lock the mouse |
| `RawTouch.cs` | Reads touch system-wide to detect gestures over foreign windows |
| `StreamDeckDock.cs` | Find the Virtual Stream Deck and put it into its tile |
| `WindowDock.cs` | Dock any window into a tile |
| `SystemMonitor.cs` | Readings for the system monitor: PDH (CPU, GPU load) and NVML (NVIDIA), only measures while a widget asks |
| `CalendarService.cs` | Calendar accounts (encrypted in `calendar.json`), sync on request of the widgets, state for widgets (events only) and settings (without secrets) |
| `CalDav.cs` | CalDAV client (find calendars, events in a time range) and ICS download; https only, credentials only to the same domain |
| `ICalendar.cs` | Parse iCalendar, time zones, expand recurrences (RRULE, EXDATE, RECURRENCE-ID) |
| `BrowserOverlay.cs` | Separate WebView2 on top of a tile (for YouTube) |
| `WebLoginWindow.cs` | Normal window with keyboard for signing in within the shared profile |
| `TwitchService.cs`, `DiscordService.cs`, `SpotifyConnect.cs` | Sign-in and data for the respective widgets |
| `DiscordIpc.cs` | Transport to the Discord client: named pipe, framing, request/response by nonce |
| `WallpaperService.cs` | Read the Windows wallpaper of the Edge monitor |
| `SystemTweaks.cs` | Autostart, "taskbar on all displays" |
| `Native.cs` | P/Invoke |

### Web (`web/`)

| Path | Purpose |
|---|---|
| `shell/index.html` | UI on the Edge: creates the widgets as iframes, pages, stacks, gestures |
| `settings/settings.js` | Settings: tab „Layout“ (preview, items, inspector with properties from `widget.json`) and „Allgemein“ (General, cards) |
| `settings/integrations.js` | Custom property types with their own UI (sign-in boxes for Spotify, Twitch, Discord), registered in `DeckSettingsTypes` |
| `shared/deck.js` | Bridge for widgets (see [WIDGETS.md](WIDGETS.md)) |
| `shared/migrate.html` | Moves `localStorage` data between origins (`deck:migrate-export`, `-import`, `-clear`), for the shell only |
| `shared/widget.css` | Base styles for widgets: transparent page, `.deck-bg`, `.deck-btn`, minimum sizes from [DESIGN.md](DESIGN.md) |
| `shared/widget.schema.json` | Schema for `widget.json` |
| `widgets/<type>/` | The bundled widgets (`index.html`, `widget.js`, `style.css`, `widget.json`, `icon.svg`) |

### Tests and tools

| Path | Purpose |
|---|---|
| `tests/XeneonDeck.Tests` | Unit tests (xUnit): `WidgetCatalog` (loading, serving, path escapes), `SecureStore`, `ConfigStore`, Discord (notifications, IDs, mentions), Spotify links (only real IDs), matching versions and domains between C# and JS |
| `tests/XeneonDeck.WebTests` | End-to-end in a real WebView2 (window off screen): shell, widgets, user widget, migration, attacks from a widget, settings page. With `-- --screenshots <folder>` it instead saves images of the settings and of the system monitor at several tile sizes (`Screenshots.cs`). Needs a desktop, runs locally only. |
| `tools/check-web.js` | Syntax of all scripts, JSON, `widget.json` against the schema (no dependencies) |
| `tools/new-widget.ps1` | Create a new widget from `templates/widget` (`-User`: in the user widget folder) |
| `.github/workflows/ci.yml` | On every push: `check-web.js`, build with warnings as errors, unit tests |
| `.github/workflows/release.yml` | On tag `vX.Y.Z`: self-contained single-file EXE plus `web/` as a ZIP, GitHub release |

In a debug build `AppPaths.ResolveWebRoot` finds the `.sln` and uses the source folder `web/` directly (developer mode with live reload). In a published build `web/` sits next to the EXE.

## Configuration

`%APPDATA%\XeneonDeck\config.json`. The settings page edits the whole object and sends it back with `saveConfig`. The host only reads what it needs itself.

```jsonc
{
  "version": 2,                 // migrations in ConfigStore.Migrate
  "display": "auto",            // or a device name, e.g. "\\\\.\\DISPLAY2"
  "blockMouse": true, "alwaysOnTop": false,
  "mouseButton": true, "mouseButtonCorner": "top-left",
  "backgroundMode": "wallpaper", "background": "#000000", "backgroundDim": 15, "backgroundBlur": 0,
  "gap": 12, "radius": 20, "grid": 80, "pages": 1,
  "accentColor": "#7c9cff",     // optional: shared accent colour, the shell uses it instead of the manifest default (settingsFor)
  "widgets": [
    {
      "id": "clock-1", "type": "clock",       // type = folder name of the widget
      "page": 0, "x": 0, "y": 0, "w": 760, "h": 720, "z": 0,  // Edge pixels
      "glass": 24,                            // blur behind the tile
      "stack": "spotify-1",                   // optional: lies in this widget's stack
      "settings": { "use24h": true }          // only values changed by the user
    }
  ],
  "reserved": []                // old "free areas": still cut out, but no longer created
}
```

Secret widget settings (properties with `"secret": true` and of type `spotify`) are stored encrypted in the file as `"dpapi:…"`. `ConfigStore` decrypts them on load. In memory and in the messages to the shell and the settings they are plain text.

Other files: `twitch.json`, `discord.json` and `calendar.json` (all fully DPAPI-encrypted) as well as `widgets\` (user widgets) and `extensions\` in `%APPDATA%\XeneonDeck\`; also `log.txt`, `docks.json`, `extensions.json` and the WebView2 profile in `%LOCALAPPDATA%\XeneonDeck\`.

## Messages

### Widget ↔ shell (`window.postMessage` between widget and shell origin)

During migration, the shell and `migrate.html` also exchange: `deck:migrate-ready`, `deck:migrate-export` → `deck:migrate-items`, `deck:migrate-import`/`deck:migrate-clear` → `deck:migrate-done`.

| Direction | `type` | Content |
|---|---|---|
| Widget → shell | `deck:ready` | Widget is loaded and wants its settings |
| | `deck:swipe` | `dir`: ±1, change page |
| | `deck:vswipe` | `dir`: ±1, change stack |
| | `deck:clear` | `on`: glass effect off |
| | `deck:request` | `request`: the shell handles `browser`, `swipeZone`, `tapZones`; everything else goes to the host as `widgetRequest` |
| Shell → widget | `deck:settings` | `settings` (including defaults), `id` |
| | `deck:host` | `data`: host state for this widget |
| | `deck:tap` | `id`: tap on a reported tap zone |

### Shell ↔ host (`chrome.webview.postMessage`)

| Direction | `type` | Content |
|---|---|---|
| Shell → host | `ready` | Shell loaded |
| | `page` | `index`: current page (parks the Stream Deck and windows) |
| | `widgetRequest` | `widgetId`, `request` → `TrayApp.HandleWidgetRequest` → integrations |
| | `browser` | Position and visibility of a browser overlay |
| | `swipeZones`, `tapZones` | Screen areas for `RawTouch` |
| Host → shell | `config` | `config`, `manifests`, `canvas`, `wallpaper`, `native` |
| | `native` | State per widget id: `{ <integration>: … }` from `IHostIntegration.StateFor`, directly for the Stream Deck |
| | `swipe`, `vswipe`, `tap` | Gestures detected by `RawTouch` |
| | `showPage` | Show a page (chosen in the settings) |

### Settings ↔ host

Settings → host: `ready`, `saveConfig`, `setAutostart`, `setTaskbarAllDisplays`, `reloadEdge`, `devtools`, `openUrl`, `showPage`, `webLogin`, `openExtension`, `openWidgetFolder`, `installWidget` (file picker in the host), `removeWidget` (`widgetType`), `spotifyConnect`/`spotifyCancel`, `twitchConnect`/`twitchWebLogin`/`twitchCancel`/`twitchDisconnect`, `discordConnect`/`discordDisconnect`, `calendarAdd` (`kind`, `name`, `url`, `user`, `password`)/`calendarRemove` (`account`)/`calendarRefresh`, `log`.

Host → settings: `state` (everything, plus `widgetFolder`, `userWidgets` and `widgetProblems` with a reason per widget that did not load), `widgetResult` (`ok`, `text`, `widgetType`, `updated`), `status` (only screen and state, without configuration), `native`, `spotifyResult`, `twitchProgress`, `twitchResult`, `discordResult`, `calendarResult` (`ok`, `text` or `error`).

Settings messages that `TrayApp` does not know itself go to `IHostIntegration.HandleSettingsMessage` in turn. Replies such as `twitchResult` end up in `integrations.js` (`message`).

## Key flows

- **Focus:** `EdgeWindow` has `WS_EX_NOACTIVATE`. Tapping does not activate it, games keep the focus. When the mouse is unlocked, the window may become active (keyboard).
- **Gestures:** `deck.js` detects swipes inside the widget and reports them to the shell. Over areas that handle touch themselves (foreign windows, video players, browser overlays), `RawTouch` detects the gesture. For that, the shell reports those areas (`swipeZones`, `tapZones`).
- **Native tiles:** for widgets with `"native"` the host computes the tile itself (`ConfigStore.TileOf`, gap as in the shell) and puts the foreign window on top of it. On other pages it is parked out of the way.
- **Manifests** are read once by `WidgetCatalog` and cached. They are read again on every `ready` (reload of the shell or the settings), on changes in the user widget folder and, in developer mode, on changes in `web/`.
