# Developing widgets

*[Deutsch](WIDGETS.md) · English*

A widget is a folder with an HTML page under `web/widgets/<type>/`. Xeneon Deck shows each widget in its own tile (iframe) on the Edge. `widget.json` describes the settings, and the app builds the settings dialog from it. You only need C# if the widget needs something from the Windows host (see [Host integrations](#host-integrations)).

## Quick start

```powershell
./tools/new-widget.ps1 -Type pomodoro -Name "Pomodoro"
dotnet run --project src/XeneonDeck
```

The script copies `templates/widget/` to `web/widgets/pomodoro/`. `dotnet run` runs the app directly on the source folder `web/`. Every saved change reloads the Edge, and a change to `widget.json` also reloads the settings. The new widget then appears under **+ Widget** in the settings.

Folders whose name starts with `_` or `.` are ignored, so you can disable a widget without deleting it.

## Files

```
web/widgets/<type>/
  widget.json   Manifest: name, size, settings (required)
  index.html    The UI (required)
  icon.svg      Icon for menu and layout editor (recommended)
  *.css, *.js   Any other files, referenced relatively
```

The folder name is the **widget type**. It is stored in the configuration of every instance (`"type": "pomodoro"`) and must not change once published. Use lowercase letters, digits and `-`.

Shared files under `/shared/` (absolute paths):

| File | Purpose |
|---|---|
| `/shared/deck.js` | Bridge to the app: settings, host state, gestures. **Required.** |
| `/shared/widget.css` | Optional base styles: transparent page, `.deck-bg`, `.deck-btn`, theme variables |
| `/shared/widget.schema.json` | JSON schema for `widget.json`. With `"$schema": "../../shared/widget.schema.json"` your editor offers completion and validation. |

## widget.json

```json
{
  "$schema": "../../shared/widget.schema.json",
  "name": "Pomodoro",
  "description": "One sentence for the “+ Widget” menu.",
  "icon": "icon.svg",
  "defaultSize": { "w": 760, "h": 720 },
  "minSize": { "w": 240, "h": 160 },
  "properties": [
    { "group": "Timer", "key": "minutes", "label": "Minutes", "type": "slider", "default": 25, "min": 5, "max": 60, "unit": " min" },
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
| `auth` | `"twitch"` or `"discord"`: the host sends the sign-in via `Deck.onHost` |
| `native` | `"streamdeck"` or `"window"`: the host docks a native window into the tile. Such widgets cannot be stacked. |

### Properties

Each property has `key`, `type` and usually `label`, `group`, `default`, plus an optional `help` (small text below the label). Consecutive properties with the same `group` appear under one heading.

| `type` | Value in the widget | Extra fields |
|---|---|---|
| `text` | string | `secret`: password field, stored encrypted |
| `number` | number | – |
| `switch` | `true` / `false` | – |
| `select` | `value` of the chosen option | `options: [{ value, label }]` |
| `color` | `"#rrggbb"` | – |
| `slider` | number | `min` (0), `max` (100), `step` (1), `unit`, `invert` |
| `weblogin` | – (button only) | `url` (https), `title`, `button`: opens a normal window with keyboard in the shared browser profile, e.g. for a Google sign-in |
| `spotify`, `twitch`, `discord` | built in | Sign-in boxes of the bundled widgets |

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
| `Deck.id` | Id of this instance (e.g. `"pomodoro-x7k2ab"`), valid from the first `onSettings` |
| `Deck.load(key, fallback, legacyKey?)` / `Deck.save(key, value)` | Persistent storage per instance (JSON in `localStorage`). Use only after `onSettings`. `legacyKey`: old key that is read as long as there is no value of its own yet. |
| `Deck.onHost(fn)` | `fn(data)`: state from the host, only for widgets with `auth` or `native` |
| `Deck.standalone` | `true` if the page is opened without the app |

> **Note on `localStorage`:** All widgets run on the same origin (`https://widgets.xeneon.example`) and share `localStorage`, including two instances of the same widget. Use `Deck.load`/`Deck.save`. Data you deliberately share (e.g. a cache for all instances) gets a key prefixed with the widget type.

### Requests to shell and host

| Function | Description |
|---|---|
| `Deck.log(text)` | Line in `%LOCALAPPDATA%\XeneonDeck\log.txt` |
| `Deck.clear(on)` | Turn off the tile's glass effect (blur). Needed for some embedded video players. |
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

`/shared/widget.css` uses these variables for `body` and the background layer `.deck-bg`.

## Rules for the Edge

- **Transparent background.** Keep `html` and `body` transparent. Put your background on its own layer (`<div class="deck-bg">`) with `opacity: var(--bg-opacity)`. That lets the Windows wallpaper show through and the shell's glass effect work. Give every widget the four standard properties `transparency`, `textColor`, `accentColor` and `backgroundColor` so everything looks consistent.
- **Any tile size.** Tiles can be anything from `minSize` to 2560×720, tall or wide. Use `vmin`, `%` and `clamp()`, and switch layouts with a `ResizeObserver` where needed. Tile size in CSS pixels equals Edge pixels.
- **Touch first.** Buttons at least about 56 px. No hover-only controls. `user-select: none`.
- **No keyboard.** The Edge window never gets focus while the mouse is locked (default). Text input belongs in `widget.json`, not in the widget. Use `weblogin` for sign-ins.
- **Gestures belong to the app.** Horizontal swipes change the page, vertical swipes change the widget stack. Scrollable areas (`overflow: auto`) scroll first; the stack only changes at their end. Elements that handle dragging themselves need `data-noswipe` or call `setPointerCapture`. `input`, `select` and `textarea` (including `<input type="range">`) are excluded automatically.
- **Don't keep focus.** Don't leave focus on buttons after a tap, otherwise a later focus change can make the browser scroll hidden areas into view. The clock widget shows how.
- **Network.** `fetch` works as in Chrome; normal CORS rules apply. APIs without CORS need a host integration.
- **Hidden does not mean paused.** Widgets on other pages or at the back of a stack keep running. Throttle expensive animations with `document.visibilityState` or an `IntersectionObserver`.
- **Separate origin.** Widgets run on `https://widgets.xeneon.example`, the shell on `https://deck.xeneon.example`. A widget can reach neither the shell nor the host interface (`chrome.webview`); it only talks through `deck.js`. Paths like `/shared/deck.js` work as usual.
- **Trust.** Widgets are not isolated from each other: they share `localStorage` and can reach one another. A widget with `auth` also receives real tokens. Only install widgets from sources you trust.

## Testing

- **In the app:** `dotnet run --project src/XeneonDeck`, live reload is on. DevTools for the Edge via the tray menu **Entwicklertools (Edge)** (developer tools), or in developer mode under "Allgemein" (general) in the settings. Each widget is its own frame there.
- **In a browser:** serve `web/` with a local server, e.g. `python -m http.server -d web 8080`, then open `http://localhost:8080/widgets/<type>/index.html`. `deck.js` then reads the `default` values from `widget.json`. Host integrations are not available there.
- **Log:** `%LOCALAPPDATA%\XeneonDeck\log.txt`, tray menu **Log-Datei öffnen** (open log). Invalid `widget.json` files are reported there.

## Host integrations

If a widget needs something a web page cannot do (Windows APIs, named pipes, OAuth with a secret, foreign windows), add an **integration** to the C# host. `TrayApp` does not need to change. Examples in `src/XeneonDeck/Integrations/HostIntegrations.cs`: `TwitchIntegration` (sign-in and token), `DiscordIntegration` (commands), `SpotifyIntegration` (settings only), `WindowIntegration` (foreign windows).

1. **Write the integration:** a class implementing `IHostIntegration` (`Integrations/IHostIntegration.cs`):
   - `Name`: the value widgets put in `"auth"` or `"native"` in their manifest.
   - `StateFor(widgetId, forSettings)`: state for the widget, arrives as `Deck.onHost(d => d[Name])`. Never return tokens when `forSettings` is set.
   - `Changed`: raise it when the state changes. The host batches and distributes it.
   - `HandleWidgetRequest`: the widget's `Deck.request({ type: '...' })`; return `true` if handled.
   - `HandleSettingsMessage`: messages from the settings page (e.g. `"myConnect"`).
   - Through `IHostContext`: send messages to the settings, open a sign-in window, bring the settings to the front.
2. **Register it:** one line in `HostIntegrations.Create`.
3. **Manifest value:** add it under `auth` or `native` in `web/shared/widget.schema.json`.
4. **Setup in the settings** (sign-in, client ID): register a property type in `web/settings/integrations.js` (`DeckSettingsTypes.<type> = { html, click, input, message }`) and add it under `type` in the schema.
5. **Secrets:** store them in their own files with `SecureStore.WriteFile`/`ReadFile` (DPAPI), never in plain text.

[ARCHITECTURE.md](ARCHITECTURE.md) (German) describes the message flow.

## Checklist before publishing

- [ ] Folder name = type, final
- [ ] `widget.json` with `$schema`, `name`, `description`, `icon`, sensible `defaultSize`/`minSize`
- [ ] Standard properties `transparency`, `textColor`, `accentColor`, `backgroundColor`
- [ ] Looks good at `minSize`, at 760×720 and at 2560×720
- [ ] Usable with touch only, without keyboard
- [ ] Swiping over the widget changes page and stack; own drag areas use `data-noswipe`
- [ ] Stored data via `Deck.load`/`Deck.save`
- [ ] API keys as `text` with `"secret": true`
- [ ] No errors in the DevTools console and no messages in the log
