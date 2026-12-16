# Developing widgets

A widget is a folder with an HTML page. Xeneon Deck shows each widget in its own tile (iframe) on the Edge. `widget.json` describes the settings, and the app builds the settings dialog from it. You only need C# if the widget needs something from the Windows host (see [Host integrations](#host-integrations)).

This file covers the technical side. How a widget should look and behave at different tile sizes (minimum text size, arranging, paging) is in [DESIGN.md](DESIGN.md).

## Quick start

**Your own widget** (no need to touch the source code; Xeneon Deck keeps running):

```powershell
./tools/new-widget.ps1 -Type my-widget -Name "My Widget" -User
```

This creates `%APPDATA%\XeneonDeck\widgets\my-widget\` from the template `templates/widget/`. The widget shows up under **+ Widget** right away, and every saved change in the folder reloads the Edge and the settings. It works the same without the script: copy `templates/widget` there, rename it and replace `__NAME__`.

**Sharing and installing:** Zip the widget folder (right-click → *Send to* → *Compressed (zipped) folder*). The recipient installs it in the settings under **Allgemein → Eigene Widgets → Widget aus ZIP installieren…** (General → Own widgets → Install widget from ZIP). If `widget.json` sits at the top of the ZIP instead of in a folder, the ZIP's file name becomes the type, e.g. `My Widget (1).zip` → `my-widget`. A newer ZIP of the same widget replaces the old version. Own widgets can also be removed there, and **Widget-Ordner öffnen** (open widget folder) shows the folder in Explorer.

**Bundled widget** (in the repository, shipped with Xeneon Deck):

```powershell
./tools/new-widget.ps1 -Type my-widget -Name "My Widget"
dotnet run --project src/XeneonDeck
```

This creates `web/widgets/my-widget/`. `dotnet run` runs the app directly on the source folder `web/` and reloads on changes.

If a type exists in both folders, the bundled widget wins (otherwise your own widget could, for example, grab the Twitch sign-in). Folders whose name starts with `_` or `.` are ignored, so you can disable a widget without deleting it.

## Files

```
<type>/
  widget.json   Manifest: name, size, settings (required)
  index.html    Structure of the UI (required)
  widget.js     Logic (recommended once there is more than a few lines of code)
  style.css     Styles (recommended)
  icon.svg      Icon for menu and layout editor (recommended)
  …             Any other files, referenced relatively
```

The bundled widgets use this layout too (e.g. `web/widgets/twitch/`). The template keeps everything in `index.html` because it has almost no code.

The folder name is the **widget type**. It is stored in the configuration of every instance (`"type": "my-widget"`) and is part of the widget's address, so it must not change once published. Use lowercase letters, digits and `-` (not at the start or end), at most 63 characters.

Shared files under `/shared/` (absolute paths):

| File | Purpose |
|---|---|
| `/shared/deck.js` | Bridge to the app: settings, host state, gestures. **Required.** |
| `/shared/widget.css` | Base styles: transparent page, font, `.deck-bg`, `.deck-btn`, theme variables, minimum sizes and design tokens (see [DESIGN.md](DESIGN.md#tokens)). **Required for bundled widgets** (checked by `check-web.js`), recommended for your own. Link it before your own `style.css`. |
| `/shared/widget.schema.json` | JSON schema for `widget.json`. With `"$schema": "../../shared/widget.schema.json"` your editor offers completion and validation (`new-widget.ps1 -User` points it to the repository). |

## widget.json

```json
{
  "$schema": "../../shared/widget.schema.json",
  "name": "My Widget",
  "description": "One sentence for the “+ Widget” menu.",
  "icon": "icon.svg",
  "defaultSize": { "w": 760, "h": 720 },
  "minSize": { "w": 240, "h": 160 },
  "properties": [
    { "group": "General", "key": "title", "label": "Title", "type": "text", "default": "My Widget" },
    { "group": "Look", "key": "transparency", "label": "Transparency", "type": "slider", "invert": true, "default": 50, "min": 0, "max": 100, "unit": "%" },
    { "group": "Look", "key": "textColor", "label": "Text colour", "type": "color", "default": "#ffffff" },
    { "group": "Look", "key": "accentColor", "label": "Accent colour", "type": "color", "default": "#7c9cff" },
    { "group": "Look", "key": "backgroundColor", "label": "Background colour", "type": "color", "default": "#000000" }
  ]
}
```

| Field | Meaning |
|---|---|
| `name`, `description` | Shown in the menu and the layout editor |
| `icon` | Path relative to the widget folder |
| `defaultSize`, `minSize` | In Edge pixels. The Edge is 2560×720; the editor grid is 80 px. |
| `properties` | Settings, see below |
| `api` | Minimum widget API version (`Deck.version`), default `1`. If Xeneon Deck does not know that version yet, the widget is not loaded and the log says why. Only set it if the widget really needs a newer feature. |
| `auth` | `"twitch"` or `"discord"`: the host sends the sign-in via `Deck.onHost` |
| `native` | `"streamdeck"` or `"window"`: the host docks a native window into the tile. Such widgets cannot be stacked. |
| `host` | `"sysmon"` or `"calendar"`: the host keeps sending data via `Deck.onHost` (see [System monitor](#system-monitor-data-format), [Calendar](#calendar-data-format)). Needs `"api": 2`. |

### Properties

Each property has `key`, `type` and usually `label`, `group`, `default`, plus an optional `help` (small text below the label). Consecutive properties with the same `group` appear under one heading.

| `type` | Value in the widget | Extra fields |
|---|---|---|
| `text` | string | `secret`: password field, stored encrypted |
| `number` | number | – |
| `switch` | `true` / `false` | – |
| `select` | `value` of the chosen option | `options: [{ value, label }]` |
| `list` | Array of the enabled `value`s in the chosen order, e.g. `["gpu", "cpu"]` | `options: [{ value, label }]`. Each row has a switch and arrows for sorting. For sections whose selection and order the user decides. Needs `"api": 2`. |
| `color` | `"#rrggbb"` | – |
| `slider` | number | `min` (0), `max` (100), `step` (1), `unit`, `invert` |
| `hotkey` | System-wide shortcut such as `"Ctrl+Alt+B"`, `""` = none | Recorded by pressing the keys (rules of `GlobalHotkey.TryParse`). The widget only gets the text: a host integration has to register the hotkey and report one Windows refuses in its state as `hotkeysTaken: ["<key>"]` |
| `weblogin` | – (button only) | `url` (https), `title`, `button`: opens a normal window with keyboard in the shared browser profile, e.g. for a Google sign-in |
| `spotify`, `twitch`, `discord` | built in | Sign-in boxes of the bundled widgets |
| `calendar` | Ids of the calendars this widget hides | Connect calendar accounts and pick calendars per widget (with `"host": "calendar"`) |

`invert` on a slider: the stored value is `min + max - shown`. That way `transparency` stores the **opacity** (0–100) while the user adjusts "transparency".

The widget always receives every key: its own value, otherwise `default`. If a key is missing (e.g. added in an update), the fallback in `Deck.get(key, fallback)` applies.

Values are stored in `%APPDATA%\XeneonDeck\config.json`. Set `"secret": true` for API keys and tokens (only for `text`): the field is shown as a password field and the value is stored encrypted (Windows DPAPI, readable only by this Windows account). The widget receives it in plain text.

## The widget API (`/shared/deck.js`)

```html
<script src="/shared/deck.js"></script>
<script>
  Deck.onSettings(function (s) {
    // At start and after every change in the settings
    title.textContent = Deck.get('title', 'Hello');
  });
</script>
```

### Settings and state

| Function | Description |
|---|---|
| `Deck.onSettings(fn)` | `fn(settings)` at start and on every change. Can be registered more than once. |
| `Deck.get(key, fallback)` | Value, or `fallback` if empty (`undefined`, `null`, `''`) |
| `Deck.bool(key, fallback)` | As boolean |
| `Deck.num(key, fallback, min?, max?)` | As number, clamped |
| `Deck.settings` | All values as an object |
| `Deck.id` | Id of this instance (e.g. `"my-widget-x7k2ab"`), valid from the first `onSettings` |
| `Deck.load(key, fallback)` / `Deck.save(key, value)` | Persistent storage per instance (JSON in `localStorage`). Use only after `onSettings`. |
| `Deck.onHost(fn)` | `fn(data)`: state from the host, only for widgets with `auth`, `native` or `host` |
| `Deck.standalone` | `true` if the page is not running in Xeneon Deck (opened directly in a browser). The `default` values apply and no host requests are made. |
| `Deck.version` | Widget API version (currently `4`). For widgets that use newer features only when available. Version 2 added the manifest field `host`, the property type `list` and `Deck.pager`; version 3 the tokens `--deck-on-accent` and `--deck-attention` and `--deck-fs-value` at 24 px; version 4 `Deck.attention`. |

> **`localStorage`:** Each widget type has its own `localStorage` (its own origin), shared by all instances of that type. Use `Deck.load`/`Deck.save` for per-instance data. Data for all instances (e.g. a cache) may go straight into `localStorage`.

### Pages inside a widget

`Deck.pager(el, opts?)` turns `el` into a vertical stack of pages following the rules in [DESIGN.md](DESIGN.md#paging): snapping, dots on the right edge that can be tapped, back to the first page after 45 s, and at the end a swipe changes the widget stack. `el` needs `class="deck-pager"` and a fixed height (e.g. `position: absolute; inset: 0`); each child is one page with `height: 100%`.

| Option | Meaning |
|---|---|
| `pages()` | Which children are currently pages. Default: all visible ones. |
| `dots` | Your own element for the dots. Default: created next to `el`. |
| `idleMs` | Idle time before jumping back, default `45000`, `0` = never |

A scrollable list inside a page scrolls first and hands the swipe to the pager at its end. Do not give it `overscroll-behavior: contain` (or `none`): the pager then only reacts beside the list.

Returns `{ update(), show(i) }`. Call `update()` after every change to the pages. Examples: `web/widgets/sysmon/widget.js`, `web/widgets/weather/widget.js`. Needs `"api": 2`.

### Requests to shell and host

| Function | Description |
|---|---|
| `Deck.log(text)` | Line in `%LOCALAPPDATA%\XeneonDeck\log.txt` |
| `Deck.clear(on)` | Turn off the tile's glass effect (blur). Needed for some embedded video players. |
| `Deck.attention(on)` | `true`: something needs a tap now (a finished timer), the shell brings the tile to the front, across pages and stacks. `false` once it is handled: the shell goes back to where the user was, unless they have moved on. Only for alarms the user set themselves, never for news or messages. Needs `"api": 4`. |
| `Deck.browser({ rect, url, mobile, zoom })` | The host places a real WebView2 window over `rect`. For sites that cannot be embedded in an iframe (YouTube). |
| `Deck.browserCmd(action)` | `back`, `forward`, `reload`, `home`, `volume:0.5` or an https URL |
| `Deck.swipeZone(rect \| null)` | Over this area the host detects swipes itself (for areas that swallow touch, e.g. video players or the browser overlay) |
| `Deck.tapZones([{ id, x, y, w, h }])` + `Deck.onTap(fn)` | The host detects taps on these buttons itself and calls `fn(id)`. For buttons right next to docked foreign windows. |
| `Deck.rect(element)` | `{ x, y, w, h }` of an element, ready for the functions above |
| `Deck.embedHosts()` | Host names of the widget and all embedding pages, e.g. for the `parent` parameter of the Twitch player |
| `Deck.request({ type, ... })` | Generic form that all of the above build on. Other types go to the host (`TrayApp.HandleWidgetRequest` → integrations). |

All rectangles are in pixels relative to the widget's top-left corner. Report them again after a `resize`.

### Theme

With `<html data-deck-theme>`, `deck.js` sets these CSS variables before every `onSettings`:

| Property | CSS variable |
|---|---|
| `textColor` | `--text-color` |
| `accentColor` | `--accent-color` |
| `backgroundColor` | `--bg-color` |
| `transparency` (0–100) | `--bg-opacity` (0–1) |

`/shared/widget.css` uses these variables for `body` and the background layer `.deck-bg`, and derives the design tokens (`--deck-muted`, `--deck-surface` …) from them. Don't set the theme variables yourself, neither in CSS nor from JavaScript.

If a shared accent colour is set in the settings under "Allgemein" (General), every widget with an `accentColor` property gets it instead of its `default`. A colour set on the tile itself wins. The widget needs to do nothing for this. The same goes for `transparency`: on a bright wallpaper a widget may get a higher opacity than its `default` ([DESIGN.md](DESIGN.md#colours-and-background)).

## Rules for the Edge

Design and interaction (minimum text size, any tile size, transparency, touch, no keyboard, paging) are covered by [DESIGN.md](DESIGN.md). On the technical side:

- **JavaScript without a build step.** Modern JavaScript works (`const`, arrow functions, `async`/`await`, ES modules via `<script type="module">`), since WebView2 is always a current Chromium. There is no bundler and no npm: put libraries as files into the widget folder. A classic script (`widget.js` without `import`/`export`) is wrapped in `(function () { 'use strict'; … })();`, so nothing leaks into `window` (checked by `check-web.js`). Once a widget grows past roughly 500 lines, split it into ES modules next to `widget.js` (`import { … } from './player.js'`), one task per file, like the Spotify and Discord widgets. Modules load from the widget's own origin like every other file.
- **Gestures belong to the app.** Horizontal swipes change the page, vertical swipes change the widget stack. Scrollable areas (`overflow: auto`) scroll first; the stack only changes at their end, or at once when swiping with two fingers. Elements that handle dragging themselves need `data-noswipe` or call `setPointerCapture`. `input`, `select` and `textarea` (including `<input type="range">`) are excluded automatically. A long press never opens the browser context menu (`deck.js` suppresses it outside text fields), so long press is free for your own gestures.
- **Network.** `fetch` works as in Chrome; normal CORS rules apply. APIs without CORS need a host integration.
- **External links.** The host opens `<a href="https://…" target="_blank" rel="noopener noreferrer">` in the PC's default browser (`http` and `https` only). Without `target="_blank"` the link loads the page into the tile itself.
- **Hidden does not mean paused.** Widgets on other pages or at the back of a stack keep running. `requestAnimationFrame` does pause there, so use `setInterval` for anything that must keep going (timers). Throttle expensive animations with `document.visibilityState` or an `IntersectionObserver`.
- **Separate origin.** Each widget type runs on `https://<type>.widgets.xeneon.example`, the shell on `https://deck.xeneon.example`. A widget can reach neither the shell, nor the host interface (`chrome.webview`), nor other widgets' data or files; it only talks through `deck.js`. Only its own files and `/shared/*` are reachable; paths like `/shared/deck.js` work as usual.
- **Trust.** A widget is still a web page with network access and runs with your browser cookies (shared profile). A widget with `auth` receives real tokens, which is why your own widget cannot replace a bundled type. Only install widgets from sources you trust.

## Testing

- **In the app:** `dotnet run --project src/XeneonDeck`, live reload is on. DevTools for the Edge via the tray menu **Entwicklertools (Edge)** (developer tools), or in developer mode under "Allgemein" (general) in the settings. Each widget is its own frame there.
- **In a browser:** serve `web/` with a local server, e.g. `python -m http.server -d web 8080`, then open `http://localhost:8080/widgets/<type>/index.html`. `deck.js` then reads the `default` values from `widget.json`. Host integrations are not available there.
- **Check:** `node tools/check-web.js` checks syntax, JSON, every `widget.json` against the schema and the design rules ([DESIGN.md](DESIGN.md#checked-automatically)). For your own widgets: `node tools/check-web.js "%APPDATA%\XeneonDeck\widgets"`.
- **Log:** `%LOCALAPPDATA%\XeneonDeck\log.txt`, tray menu **Log-Datei öffnen** (open log). The settings also show under **Allgemein → Eigene Widgets** why a widget was not loaded (broken `widget.json`, invalid folder name, missing `index.html`, folder one level too deep, `api` too new).

## Host integrations

If a widget needs something a web page cannot do (Windows APIs, named pipes, OAuth with a secret, foreign windows), add an **integration** to the C# host: a folder `src/XeneonDeck/Integrations/<Name>/` (namespace `XeneonDeck.Integrations.<Name>`) with `<Name>Integration.cs` and, if needed, more classes for the actual work. `TrayApp` never changes for this. Examples: `TwitchIntegration` (sign-in and token), `DiscordIntegration` (commands), `SpotifyIntegration` (sign-in in the settings, plus `spotifyOpen` to open a page in the Spotify app), `StreamDeckIntegration` and `WindowIntegration` (foreign windows on a tile), `SysmonIntegration` (live readings that only flow while a widget asks for them), `CalendarIntegration` (accounts with passwords, sync on request from the widget).

1. **Write the integration:** a class implementing `IHostIntegration` (`Integrations/IHostIntegration.cs`):
   - `Name`: the value widgets put in `"auth"`, `"native"` or `"host"` in their manifest. `auth` for accounts, `native` for docked windows, `host` for everything else (data from the host).
   - `StateFor(widgetId, forSettings)`: state for the widget, arrives as `Deck.onHost(d => d[Name])`. Never return tokens when `forSettings` is set. Do not return live readings at all for `forSettings` (`null`), otherwise the inspector rebuilds on every reading. Take expensive readings only while `StateFor` is being called (see `SystemMonitor`).
   - `Changed`: raise it when the state changes. The host batches and distributes it.
   - `HandleWidgetRequest`: the widget's `Deck.request({ type: '...' })`; return `true` if handled.
   - `HandleSettingsMessage`: messages from the settings page (e.g. `"myConnect"`).
   - `AddSettingsInfo(info)`: optional fixed info for the settings page, independent of a widget (e.g. `info["spotify"] = { redirectUri }`). Arrives in `integrations.js` as `api.S.integrations.<key>`. No tokens.
   - `Place(layout)`: only for `native`. Called with all tiles in screen coordinates whenever the layout or the page changes (`null` without an Edge). Put the window on `layout.Native(Name)` tiles, park it on other pages, report its area in `SwipeZones`. If the tile should follow the window's size, call `IHostContext.MoveTile`.
   - Through `IHostContext`: send messages to the settings, open a sign-in window, bring the settings to the front, move a tile, change a property of a widget (`SetWidgetSetting`, e.g. from a hotkey).
   - Read JSON with the helpers in `Json.cs` (`Str`, `Bool`, `Int` …); widget settings with `EdgeTile.Setting` or `ConfigStore.Setting`.
2. **Register it:** one line in `HostIntegrations.Create`.
3. **Manifest value:** add it under `auth`, `native` or `host` in `web/shared/widget.schema.json`.
4. **Setup in the settings** (sign-in, client ID): register a property type in `web/settings/integrations.js` (`DeckSettingsTypes.<type> = { html, click, input, message }`) and add it under `type` in the schema.
5. **Secrets:** store them in their own files with `SecureStore.WriteFile`/`ReadFile` (DPAPI), never in plain text.

[ARCHITECTURE.md](ARCHITECTURE.md) describes the message flow.

### System monitor: data format

A widget with `"host": "sysmon"` and `"api": 2` receives `Deck.onHost(d => d.sysmon)` every second. Readings are only taken while such a widget is in the layout. Fields are missing when the machine does not provide the value. Bytes are integers, percentages go from 0 to 100.

```js
{
  cpu:   { name, threads, load, cores: [load, ...], mhz },
  gpu:   { name, load, memUsed, memTotal, temp, power, mhz, fan },   // missing without a GPU; temp/power/mhz/fan only on NVIDIA
  ram:   { used, total },
  net:   { down, up },                                                // bytes per second, empty the first time
  disks: [{ name: "C:", label, used, total }],
  uptime                                                              // seconds since Windows started
}
```

Right after starting, `{ starting: true }` arrives. There are no CPU temperatures: Windows only provides them through drivers that need admin rights.

Readings need no admin rights and no extra drivers (`Integrations/Sysmon/`): CPU and GPU load come from the Windows performance counters like in Task Manager, NVIDIA values from NVML in the graphics driver. With several GPUs, name and readings belong to the one with the most dedicated memory, so the graphics card and not the graphics unit of the CPU. One reading costs about 8 ms. If no widget asks for values for 5 s, readings stop.

### Calendar: data format

A widget with `"host": "calendar"` and `"api": 2` receives all events of all connected accounts via `Deck.onHost(d => d.calendar)`. Accounts are managed by the property of type `calendar`; its value is the list of calendar ids the widget should hide (the widget filters itself). A widget never receives credentials or addresses.

```js
{
  accounts: 2,                                             // 0 = nothing connected yet
  calendars: [{ id, name, account, color }],
  events: [{ cal, title, start, end, allDay, location, description }],
  errors: ["iCloud: …"],                                   // per account with an error; old events stay
  syncing, updated                                         // sync running; last sync (local time)
}
```

`start`/`end` are local time without a zone (`"2026-12-07T15:00:00"`), all-day events use dates (`"2026-12-24"`, `end` exclusive). Recurrences are already expanded. The range runs from the start of the week before the current month's first day to four months later. Syncing happens when a widget sends `Deck.request({ type: 'calendarRefresh' })`, at most once a minute. With `force: true` (refresh button) the host only waits 10 seconds since the last sync. The bundled widget asks at start and every 5 minutes.

How the connection works (`CalendarService.cs`, `CalDavClient.cs`): CalDAV (iCloud, Nextcloud …) with user and password, or an ICS link (Google, Outlook, subscriptions). `https` only, certificates are checked normally, and on redirects credentials only go to hosts of the same domain, for iCloud only to `caldav.icloud.com` or `pNN-caldav.icloud.com`. The client only ever sends `GET`, `PROPFIND` and `REPORT`. Accounts are stored DPAPI-encrypted in `%APPDATA%\XeneonDeck\calendar.json`. ICS links count as secrets themselves: they appear neither in the settings nor in the log. Read-only.

## Checklist before publishing

- [ ] Folder name = type, final (lowercase letters, digits, `-`)
- [ ] `widget.json` with `$schema`, `name`, `description`, `icon`, sensible `defaultSize`/`minSize`
- [ ] Standard properties `transparency`, `textColor`, `accentColor`, `backgroundColor`
- [ ] Looks good at `minSize`, at 760×720 and at 2560×720, following [DESIGN.md](DESIGN.md): no text below `--deck-fs-min`, no empty cells, page rather than squeeze
- [ ] Usable with touch only, without keyboard
- [ ] Swiping over the widget changes page and stack; own drag areas use `data-noswipe`
- [ ] Stored data via `Deck.load`/`Deck.save`
- [ ] API keys as `text` with `"secret": true`
- [ ] Builds on `/shared/widget.css`: colours, spacing and sizes from its tokens, no own font, brand colour only as `accentColor` default
- [ ] Buttons and tappable rows at least `--deck-touch`
- [ ] `node tools/check-web.js` reports no errors (no `design-ausnahme` without a real reason)
- [ ] No errors in the DevTools console and no messages in the log
