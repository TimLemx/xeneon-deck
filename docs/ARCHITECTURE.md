# Architektur

Xeneon Deck besteht aus drei Schichten, die nur über JSON-Nachrichten miteinander sprechen:

```
┌─────────────── C#-Host (WinForms, ein Prozess) ───────────────┐
│ TrayApp  ── steuert alles, verteilt Nachrichten               │
│   ├─ EdgeWindow      Vollbildfenster auf dem Edge (WebView2)  │
│   ├─ SettingsWindow  Einstellungen auf dem Hauptmonitor       │
│   ├─ Dienste: MouseGuard, RawTouch, StreamDeckDock, WindowDock│
│   └─ Integrationen (IHostIntegration): Twitch, Discord,       │
│      Spotify, Fenster andocken                                │
└───────▲───────────────────────────────────────▲───────────────┘
        │ chrome.webview.postMessage            │
┌───────┴──────── web/shell ───────┐   ┌────────┴── web/settings ──┐
│ Seiten, Kacheln, Stapel, Gesten   │   │ Layout-Editor,             │
│ Hintergrund, Browser-Overlays     │   │ Widget-Eigenschaften       │
└───────▲──────────────────────────┘   └────────────────────────────┘
        │ window.postMessage (über Origin-Grenze, nur über deck.js)
┌───────┴──────── web/widgets/<typ> (je ein iframe) ───────────────┐
│ index.html + /shared/deck.js                                     │
└──────────────────────────────────────────────────────────────────┘
```

Der Ordner `web/` ist unter zwei virtuellen Adressen erreichbar (`WebHost`):

| Origin | Wer | Darf |
|---|---|---|
| `https://deck.xeneon.example` | Shell, Einstellungen | Nachrichten an den Host (`chrome.webview`) |
| `https://widgets.xeneon.example` | alle Widget-iframes | nur `postMessage` an die Shell über `deck.js` |

Der Host nimmt Nachrichten nur von der Shell-Origin an (`WebMessageReceived` prüft `Source`). Shell und `deck.js` schicken und akzeptieren `postMessage` nur von der jeweils anderen Origin. Das Hintergrundbild liefert der Host unter `https://host.xeneon.example/wallpaper`. Alle WebViews teilen sich ein Profil in `%LOCALAPPDATA%\XeneonDeck\WebView2`.

Beim ersten Start mit getrennten Origins kopiert die Shell den alten `localStorage` (von früher, als Widgets auf der Shell-Origin liefen) über `/shared/migrate.html` auf die Widget-Origin, bevor die Widgets starten. Danach löscht sie ihn auf der Shell-Origin (Merker `deck:storage-moved-v1`).

## Dateien

### Host (`src/XeneonDeck/`)

| Datei | Aufgabe |
|---|---|
| `Program.cs` | Einzelinstanz. Ein zweiter Start öffnet die Einstellungen der laufenden Instanz. |
| `TrayApp.cs` | Zentrale: Tray-Symbol, Bildschirmerkennung, Nachrichten Web ↔ Host, Manifeste, Platzierung von Stream Deck und angedockten Fenstern. Setzt `IHostContext` für die Integrationen um. |
| `Integrations/IHostIntegration.cs` | Schnittstellen `IHostIntegration` (eine Host-Funktion für Widgets) und `IHostContext` |
| `Integrations/HostIntegrations.cs` | Registrierung und die Integrationen Twitch, Discord, Spotify, Fenster andocken |
| `SecureStore.cs` | Verschlüsselung mit DPAPI für Tokens und geheime Einstellungen |
| `EdgeWindow.cs` | Randloses Fenster auf dem Edge: nie aktivieren, Löcher ausschneiden, Watchdog gegen Win+D |
| `SettingsWindow.cs` | Einstellungsfenster |
| `WebHost.cs` | Gemeinsame WebView2-Umgebung, virtueller Host, Erweiterungen, Navigation sperren |
| `ConfigStore.cs` | `config.json` laden/speichern/migrieren, Helfer zum Lesen von Widget-Einstellungen |
| `AppPaths.cs` | Pfade und `Log` |
| `MouseGuard.cs` | Low-Level-Maus-Hook: Maus bleibt vom Edge fern, Touch geht durch |
| `MouseButton.cs` | Runder Knopf in einer Ecke: Maus erlauben/sperren |
| `RawTouch.cs` | Liest Touch systemweit mit, um Gesten über fremden Fenstern zu erkennen |
| `StreamDeckDock.cs` | Virtual Stream Deck finden und in seine Kachel setzen |
| `WindowDock.cs` | Beliebige Fenster in eine Kachel andocken |
| `BrowserOverlay.cs` | Eigenes WebView2 über einer Kachel (für YouTube) |
| `WebLoginWindow.cs` | Normales Fenster mit Tastatur zum Anmelden im gemeinsamen Profil |
| `TwitchService.cs`, `DiscordService.cs`, `SpotifyConnect.cs` | Anmeldung und Daten für die jeweiligen Widgets |
| `WallpaperService.cs` | Windows-Hintergrund des Edge-Monitors auslesen |
| `SystemTweaks.cs` | Autostart, „Taskleiste auf allen Bildschirmen“ |
| `Native.cs` | P/Invoke |

### Web (`web/`)

| Pfad | Aufgabe |
|---|---|
| `shell/index.html` | Oberfläche auf dem Edge: legt die Widgets als iframes an, Seiten, Stapel, Gesten |
| `settings/settings.js` | Einstellungen: Layout-Editor, Eigenschaften aus `widget.json` |
| `settings/integrations.js` | Eigene Eigenschafts-Typen mit Oberfläche (Anmelde-Boxen Spotify, Twitch, Discord), registriert in `DeckSettingsTypes` |
| `shared/deck.js` | Brücke für Widgets (siehe [WIDGETS.md](WIDGETS.md)) |
| `shared/migrate.html` | Einmaliger Umzug des alten `localStorage` auf die Widget-Origin |
| `shared/widget.css`, `shared/widget.schema.json` | Grundgerüst und Schema für Widgets |
| `widgets/<typ>/` | Die Widgets |

Im Debug-Build findet `AppPaths.ResolveWebRoot` die `.sln` und benutzt direkt den Quellordner `web/` (Entwicklermodus mit Live-Neuladen). Im veröffentlichten Build liegt `web/` neben der EXE.

## Konfiguration

`%APPDATA%\XeneonDeck\config.json`. Die Einstellungsseite bearbeitet das ganze Objekt und schickt es mit `saveConfig` zurück. Der Host liest nur, was er selbst braucht.

```jsonc
{
  "version": 2,                 // Migrationen in ConfigStore.Migrate
  "display": "auto",            // oder Gerätename, z. B. "\\\\.\\DISPLAY2"
  "blockMouse": true, "alwaysOnTop": false,
  "mouseButton": true, "mouseButtonCorner": "top-left",
  "backgroundMode": "wallpaper", "background": "#000000", "backgroundDim": 15, "backgroundBlur": 0,
  "gap": 12, "radius": 20, "grid": 80, "pages": 1,
  "widgets": [
    {
      "id": "clock-1", "type": "clock",       // type = Ordnername unter web/widgets
      "page": 0, "x": 0, "y": 0, "w": 760, "h": 720, "z": 0,  // Edge-Pixel
      "glass": 24,                            // Unschärfe hinter der Kachel
      "stack": "spotify-1",                   // optional: liegt im Stapel dieses Widgets
      "settings": { "use24h": true }          // nur vom Nutzer geänderte Werte
    }
  ],
  "reserved": []                // alt: „freie Bereiche“, werden weiter ausgeschnitten, aber nicht mehr neu angelegt
}
```

Geheime Widget-Einstellungen (Eigenschaften mit `"secret": true` und vom Typ `spotify`) stehen in der Datei verschlüsselt als `"dpapi:…"`. `ConfigStore` entschlüsselt sie beim Laden. Im Speicher und in den Nachrichten an Shell und Einstellungen sind sie Klartext.

Weitere Dateien: `twitch.json` und `discord.json` (beide komplett DPAPI-verschlüsselt) sowie `extensions\` in `%APPDATA%\XeneonDeck\`, außerdem `log.txt`, `docks.json`, `extensions.json` und das WebView2-Profil in `%LOCALAPPDATA%\XeneonDeck\`.

## Nachrichten

### Widget ↔ Shell (`window.postMessage` zwischen Widget- und Shell-Origin)

| Richtung | `type` | Inhalt |
|---|---|---|
| Widget → Shell | `deck:ready` | Widget ist geladen und will Einstellungen |
| | `deck:swipe` | `dir`: ±1, Seite wechseln |
| | `deck:vswipe` | `dir`: ±1, Stapel wechseln |
| | `deck:clear` | `on`: Glas-Effekt aus |
| | `deck:request` | `request`: `browser`, `swipeZone`, `tapZones` erledigt die Shell, alles andere geht als `widgetRequest` an den Host |
| Shell → Widget | `deck:settings` | `settings` (mit Standardwerten), `id` |
| | `deck:host` | `data`: Zustand vom Host für dieses Widget |
| | `deck:tap` | `id`: Antippen einer gemeldeten Tap-Zone |

### Shell ↔ Host (`chrome.webview.postMessage`)

| Richtung | `type` | Inhalt |
|---|---|---|
| Shell → Host | `ready` | Shell geladen |
| | `page` | `index`: aktuelle Seite (Stream Deck und Fenster parken) |
| | `widgetRequest` | `widgetId`, `request` → `TrayApp.HandleWidgetRequest` → Integrationen |
| | `browser` | Position und Sichtbarkeit eines Browser-Overlays |
| | `swipeZones`, `tapZones` | Bildschirmflächen für `RawTouch` |
| Host → Shell | `config` | `config`, `manifests`, `canvas`, `wallpaper`, `native` |
| | `native` | Zustand je Widget-Id: `{ <integration>: … }` aus `IHostIntegration.StateFor`, beim Stream Deck direkt |
| | `swipe`, `vswipe`, `tap` | Von `RawTouch` erkannte Gesten |
| | `showPage` | Seite zeigen (aus den Einstellungen gewählt) |

### Einstellungen ↔ Host

Einstellungen → Host: `ready`, `saveConfig`, `setAutostart`, `setTaskbarAllDisplays`, `reloadEdge`, `devtools`, `openUrl`, `showPage`, `webLogin`, `openExtension`, `spotifyConnect`/`spotifyCancel`, `twitchConnect`/`twitchWebLogin`/`twitchCancel`/`twitchDisconnect`, `discordConnect`/`discordDisconnect`, `log`.

Host → Einstellungen: `state` (alles), `status` (nur Bildschirm und Zustand, ohne Konfiguration), `native`, `spotifyResult`, `twitchProgress`, `twitchResult`, `discordResult`.

Nachrichten der Einstellungen, die `TrayApp` nicht selbst kennt, gehen der Reihe nach an `IHostIntegration.HandleSettingsMessage`. Antworten wie `twitchResult` landen in `integrations.js` (`message`).

## Wichtige Abläufe

- **Fokus:** `EdgeWindow` hat `WS_EX_NOACTIVATE`. Antippen aktiviert es nicht, Spiele behalten den Fokus. Ist die Maus freigegeben, darf das Fenster aktiv werden (Tastatur).
- **Gesten:** `deck.js` erkennt Wischen im Widget und meldet es der Shell. Über Flächen, die Touch selbst verarbeiten (fremde Fenster, Videoplayer, Browser-Overlays), erkennt `RawTouch` die Geste. Die Shell meldet dafür die Flächen (`swipeZones`, `tapZones`).
- **Native Kacheln:** Für Widgets mit `"native"` berechnet der Host die Kachel selbst (`ConfigStore.TileOf`, Abstand wie in der Shell) und setzt das fremde Fenster darüber. Auf anderen Seiten wird es weggeparkt.
- **Manifeste** liest `TrayApp.Manifests()` einmal und speichert sie zwischen. Neu gelesen wird bei jedem `ready` (Neuladen von Shell oder Einstellungen) und bei Dateiänderungen im Entwicklermodus.
