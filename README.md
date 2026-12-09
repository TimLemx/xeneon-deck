# Xeneon Deck

A custom widget dashboard for the Corsair Xeneon Edge that does not need iCUE. A small Windows app (C#/.NET 10, WinForms + WebView2) puts a borderless window on the Edge, and HTML widgets run inside it.

> The user interface and the code comments are German only for now.

- **Touch only:** The real mouse is kept off the Edge and slides along its border. Touch and pen work normally.
- **No focus stealing:** Tapping does not activate the window. Games and apps on the main monitor stay in the foreground.
- **Virtual Stream Deck as a widget:** The app finds the Virtual Stream Deck window (Elgato app), moves it into its tile and stops it from taking focus when tapped.
- **Windows wallpaper:** By default the Edge's desktop wallpaper is the background, with dimming and blur. Every widget has a "transparency" slider and a glass effect.
- **One accent colour:** "Allgemein → Kacheln" (General → Tiles) sets one accent colour for all widgets. Single widgets can still have their own colour in their properties ("Einheitlich" switches back to the shared one).
- **Full browser engine:** WebView2/Chromium with H.264, AAC, VP9 and AV1. None of the iCUE restrictions on `<head>`, ASCII or manifests.

## Installing

1. Download the latest `XeneonDeck-<version>-win-x64.zip` from **Releases**.
2. Unzip it, e.g. to `%LOCALAPPDATA%\Programs\XeneonDeck`, and start `XeneonDeck.exe`. .NET does not need to be installed; Windows 11 ships the WebView2 runtime.
3. To update, quit Xeneon Deck (tray icon → Beenden) and replace the folder with the new one. Settings, sign-ins and your own widgets live elsewhere (`%APPDATA%\XeneonDeck`) and are kept.

Installing more widgets: settings → **Allgemein → Eigene Widgets → Widget aus ZIP installieren…** (General → Own widgets → Install widget from ZIP).

## Documentation

| File | Contents |
|---|---|
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | How the app is built, folders and files, origins and security, messages, configuration |
| [docs/WIDGETS.md](docs/WIDGETS.md) | Writing widgets: manifest, properties, widget API, host functions |
| [docs/DESIGN.md](docs/DESIGN.md) | Design: minimum sizes on the Edge, behaviour at every tile size, paging, settings page |

Each piece of information lives in exactly one of these places; the others link to it.

## Running

```
dotnet run --project src/XeneonDeck
```

When started from `bin\`, the app uses the source folder `web\` directly. Every saved change to an HTML, CSS or JS file reloads the Edge automatically (live reload).

Release build (needs the .NET 10 Desktop Runtime):

```
dotnet publish src/XeneonDeck -c Release -r win-x64 --self-contained false -o publish
```

Checks, in this order (1–3 also run on every push to GitHub):

```
node tools/check-web.js                                # 1. scripts, JSON, widget.json against the schema, design rules
dotnet build XeneonDeck.sln -warnaserror               # 2. build like CI
dotnet test tests/XeneonDeck.Tests                     # 3. unit tests
dotnet run --project tests/XeneonDeck.WebTests         # 4. end-to-end in WebView2 (local only), exit code = number of failures
```

While the app is running, the debug EXE is locked: build and test with `-c Release` instead.

Publishing a new version: `git tag v0.2.0 && git push origin v0.2.0`. GitHub builds the ZIP (self-contained single-file EXE plus `web/`) and creates the release (`.github/workflows/release.yml`).

Data: configuration in `%APPDATA%\XeneonDeck\config.json`, WebView profile and `log.txt` in `%LOCALAPPDATA%\XeneonDeck\`. Tokens and secret settings are encrypted with Windows DPAPI and can only be read by the same Windows account.

## Moving from iCUE

1. Turn off the widget/dashboard display on the Edge in iCUE, or quit iCUE. Otherwise the iCUE window stays on top of the Edge.
2. Start Xeneon Deck. The Edge is detected automatically by its 2560×720 format; otherwise pick it in the settings.
3. Spotify: select the Spotify widget in the settings, enter the Client ID and Secret of your Spotify app and click **Mit Spotify verbinden** (connect). The redirect URI is `http://127.0.0.1:8888/callback`.
4. **Taskbar:** Turn off "Taskleiste auf allen Bildschirmen" (taskbar on all displays) in the settings to keep it on the main display only. This is the same switch as *Personalization → Taskbar → Taskbar behaviors* in Windows.
5. **Touch lands on the wrong display?** Windows search → "Tablet PC Settings" → *Setup* → assign touch to the Edge.

## Virtual Stream Deck

iCUE talks to the Stream Deck app over an internal, encrypted protocol that cannot reasonably be rebuilt. Xeneon Deck takes the real window instead:

1. Create and show a **Virtual Stream Deck** in the Elgato Stream Deck app (keep it pinned).
2. In Xeneon Deck, add **+ Widget → Virtual Stream Deck**.
3. The window is centred in the tile automatically. Touch goes straight to the Stream Deck.

The window is recognised by its title (default: contains "Virtual"). If it is not found, the settings list all visible Stream Deck windows to pick from, and the log contains their names. "Don't steal focus" sets `WS_EX_NOACTIVATE` on the window and removes it again on exit.

## Writing your own widget

```powershell
./tools/new-widget.ps1 -Type my-widget -Name "My Widget" -User
```

This creates `%APPDATA%\XeneonDeck\widgets\my-widget\` from the template (`widget.json`, `index.html`, `icon.svg`). The widget shows up under **+ Widget** right away, without a restart and without touching the source code, and changes are reloaded live. To share it, zip the folder; to install one, use "Allgemein → Eigene Widgets" (General → Own widgets) in the settings. Without `-User` the widget goes to `web/widgets/` and ships with Xeneon Deck.

A widget is an ordinary HTML page in an iframe; each widget type has its own address and is isolated from the others. The app builds the settings dialog from `widget.json`, and the values arrive through `Deck.onSettings`.

Everything else (manifest, property types, widget API, rules for touch and transparency, host integrations, checklist): **[docs/WIDGETS.md](docs/WIDGETS.md)**.

## Checking on the device

- [ ] The mouse cannot enter the Edge and slides along its border.
- [ ] Touch works for widgets and the Virtual Stream Deck.
- [ ] Tapping during a game: the game keeps focus.
- [ ] Win+D: the Edge window comes back within about 1.5 s.
- [ ] Spotify: connect, playlists, volume.

## Pages

Above the preview in the layout editor there are tabs "Seite 1, Seite 2 …" (page) and "+ Seite". New widgets go to the selected page. Right-click an item to move it to another page. On the Edge, swipe left or right to change pages; dots appear briefly at the bottom. If the Virtual Stream Deck is on another page, it is moved out of sight.

## Twitch

1. Register an application in the [Twitch Developer Console](https://dev.twitch.tv/console/apps): redirect `http://localhost`, client type **Public**.
2. In the settings, enter the Client ID for the Twitch widget and tap "Mit Twitch verbinden". twitch.tv/activate opens in your default browser; confirm the code shown there.
3. The token is stored encrypted in `%APPDATA%\XeneonDeck\twitch.json` and refreshed automatically. Widgets with `"auth": "twitch"` in their manifest receive it via `Deck.onHost(d => d.twitch)`.

## Weather

Data from [Open-Meteo](https://open-meteo.com), no account needed. Enter a city or postcode in the settings. The layout adapts to the tile: tall tiles stack everything, 16:9 tiles show now and 7 days on top with hours below, very wide tiles use three columns. What does not fit in a small tile moves to extra pages below (details, hourly forecast, 7 days), reachable by swiping up/down as described in [DESIGN.md](docs/DESIGN.md#paging).

## Calendar

Events as a list and, if there is room, with a month overview. Tap for details. New events arrive every 5 minutes; the ⟳ button at the top right fetches them right away. To connect: select the calendar widget in the settings → **Kalender verbinden** (connect calendar). The settings explain the steps for the chosen provider.

| Provider | How |
|---|---|
| **Apple iCloud** (iPhone calendar) | Apple ID and an **app-specific password** (account.apple.com → Sign-In and Security). Not your normal password. |
| **Apple iCloud without a password** | Public link of a single calendar (iPhone: Calendars → ⓘ → "Public Calendar") |
| **Google** | The calendar's "Secret address in iCal format" (Google Calendar → Settings → calendar → Integrate calendar) |
| **Microsoft / Outlook** (also the calendar in Windows) | Publish the calendar in Outlook on the web and enter the ICS link |
| **Other CalDAV servers** (Nextcloud, Posteo, mailbox.org, GMX, web.de, Fastmail …) | Server address, user, password |
| **ICS subscriptions** (holidays, bin collection, clubs …) | Address of the subscription |

Security: Xeneon Deck only reads; it changes nothing in your calendar, and the code cannot send write requests at all. At Apple, an app-specific password generally also allows mail and contacts (but not your Apple ID, photos or iCloud Drive), so Xeneon Deck only sends it to Apple's calendar servers (`caldav.icloud.com`). If you want to hand over no password at all, use the public link: it shows only that one calendar, but anyone who knows the link can read it. Passwords and calendar links are stored encrypted (Windows DPAPI) in `%APPDATA%\XeneonDeck\calendar.json` and only go to the provider over HTTPS, never to widgets. The app-specific password can be revoked at Apple at any time. The Windows calendar app itself cannot be read by other apps, but its accounts (Microsoft, Google, iCloud) can be connected here directly. Technical details: [WIDGETS.md](docs/WIDGETS.md#calendar-data-format).

## System monitor

CPU (total and per core, clock), graphics card (load, memory, on NVIDIA also temperature, power, clock and fan), RAM, network and drives, with a history of the last minute. Under "Bereiche" (sections) you choose what is shown and in which order. The sections fill the tile without gaps; if it is too small, they spread over pages. Above adjustable limits (load, GPU temperature) the display turns red.

There are no CPU temperatures: Windows only provides them through drivers with admin rights. How and how often readings are taken: [WIDGETS.md](docs/WIDGETS.md#system-monitor-data-format).

## YouTube and browser widgets

youtube.com cannot be embedded in an iframe. The YouTube widget therefore reports an area with `Deck.browser({ rect, url, mobile, zoom })`, and the host places its own WebView2 on top (`BrowserOverlay.cs`). It is controlled with `Deck.browserCmd('back' | 'forward' | 'reload' | 'home' | <https URL>)`. The overlay lives on the same page as the widget and is hidden while pages change.

Signing in: click "Anmelden" (sign in) for the widget in the settings. This opens a normal window with keyboard in the shared profile (property type `weblogin` with `url`). You cannot type on the Edge itself because its window never gets focus.

## Browser extensions (e.g. ad blockers)

Put each unpacked Chromium extension in its own subfolder of `%APPDATA%\XeneonDeck\extensions\` (a folder with `manifest.json`). They are loaded into the shared WebView2 profile at start and apply to all widgets, including YouTube. Delete the folder and Xeneon Deck removes the extension on the next start. Built-in Microsoft extensions are left alone.

## Discord

The host (`src/XeneonDeck/Integrations/Discord/`) talks to the running Discord client over the named pipe `discord-ipc-N` (RPC). This needs your own app in the [Developer Portal](https://discord.com/developers/applications) with redirect `http://localhost`, plus Client ID and Client Secret. Discord asks for permission once on the first connection. Tokens are stored encrypted in `%APPDATA%\XeneonDeck\discord.json`. The widget shows the current voice channel with its members and who is speaking. You can toggle mute, deafen and leave, and tapping a member sets their volume (0–200 %) or mutes them locally. The tabs are "Start", "Server" and "Sprache" (voice). The "Server" tab lists servers with their voice channels; tapping one switches channels in the running Discord client. Servers can be reordered (long press, then drag). The chat button shows the text chat of the current voice channel live. Reading works, writing does not, because the RPC interface does not allow it. Reading needs the extra `messages.read` permission once, which the widget requests via "Freigeben" (grant). Links in the chat can be tapped and open in the PC's default browser; links inside spoilers only after revealing them. Tapping an image in the chat shows it large; swipe or use the arrows for the next one. Messages are formatted the way Discord parses them (`content_parsed`: roles in their color, channel names, emojis, code); messages from blocked people are collapsed. Next to the server name the widget shows the ping to the voice server (red when it is bad). Joining through the widget also shows the channel in Discord, so a running stream is one click away there; RPC does not tell whether someone is streaming. Per-person volumes set in the widget are remembered and applied again if Discord reset them after a disconnect. Changing them in Discord itself overrides the remembered value.

The "Start" tab is the home page, shown first once Discord is connected. It lists every occupied voice channel across all your servers (server icon, channel, people in it; sorted like your server order, your own channel first), so you do not have to click through servers. Tapping a channel joins it. RPC only reports joins for channels it is subscribed to, so the widget searches all servers again every 30 s while the home page is visible (at most every 20 s, one `GET_CHANNEL` per voice channel; with many servers the first search takes a few seconds). A friends list with what friends are doing (like Discord's own home page) is not possible: it needs the `relationships.read` permission, which Discord refuses for self-made apps (`invalid_scope`).

Below the voice channels, the server's text channels are listed. A dot marks new messages, a red "@" a mention. Tapping one brings Discord to the front on the PC and opens the channel there. RPC does not expose Discord's read state: what counts as read is everything that was there on first load, what you tapped in the widget, everything up to your own last message in the channel, and whatever Discord shows in the foreground. Xeneon Deck reads the open chat from Discord's window title ("@Name - Discord" or "Channel | Server - Discord"). The markers need `messages.read` and update live for the server currently shown.

When someone messages you directly or mentions you, a red bell with a counter appears at the top. It opens the "An dich" (for you) list; tapping an entry opens the conversation in Discord. If you open the conversation directly in Discord, there is nothing to confirm in the widget: the entry disappears as soon as Discord shows it in the foreground. This uses Discord's notifications (`rpc.notifications.read`, requested when connecting). In "Do Not Disturb" status Discord sends none, so the bell stays off. If the bell is missing on an older connection, disconnect Discord in the settings and connect again.

## Docking windows

The widget `web/widgets/window/` (manifest `"native": "window"`) uses `WindowDock.cs` to pull any open window into its tile, for example Firefox. A 64 px bar above the window offers "Lösen" (release) and "Wechseln" (switch). The window is fitted exactly to the tile and kept above the Edge; attempts to move it are cancelled, and it is moved out of sight when its tile is on another page. To make fullscreen video fill only the tile, set it in the browser: in Firefox `about:config` → `full-screen-api.ignore-widgets` = `true`. Focus follows the mouse lock: with the mouse locked the window gets `WS_EX_NOACTIVATE`; with the mouse released it behaves normally and accepts keyboard input. `%LOCALAPPDATA%\XeneonDeck\docks.json` stores program and window class so the window docks again after a restart. On exit it returns to its old position.

## Widget stacks

Several widgets can share one tile. In the layout editor, right-click a widget and choose "Stapeln auf …" (stack onto). Stacked widgets take position, size and page from the front widget (`"stack": "<id>"` in the configuration). Moving the tile moves the whole stack.

On the Edge, swipe vertically (or use the mouse wheel) to change the widget; dots appear briefly on the right. If a widget has its own scrollable content, that content scrolls first and the stack only changes at its end. Widgets with `"native"` in their manifest cannot be stacked.
