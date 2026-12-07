# Architektur

Xeneon Deck besteht aus drei Schichten, die nur über JSON-Nachrichten miteinander sprechen:

```
┌─────────────── C#-Host (WinForms, ein Prozess) ───────────────┐
│ TrayApp  ── steuert alles, verteilt Nachrichten               │
│   ├─ EdgeWindow      Vollbildfenster auf dem Edge (WebView2)  │
│   ├─ SettingsWindow  Einstellungen auf dem Hauptmonitor       │
│   ├─ Dienste: MouseGuard, RawTouch, StreamDeckDock, WindowDock│
│   └─ Integrationen (IHostIntegration): Twitch, Discord,       │
│      Spotify, Fenster andocken, System-Monitor, Kalender      │
└───────▲───────────────────────────────────────▲───────────────┘
        │ chrome.webview.postMessage            │
┌───────┴──────── web/shell ───────┐   ┌────────┴── web/settings ──┐
│ Seiten, Kacheln, Stapel, Gesten   │   │ Layout-Editor,             │
│ Hintergrund, Browser-Overlays     │   │ Widget-Eigenschaften       │
└───────▲──────────────────────────┘   └────────────────────────────┘
        │ window.postMessage (über Origin-Grenze, nur über deck.js)
┌───────┴──── web/widgets/<typ> oder %APPDATA%\XeneonDeck\widgets\<typ> ───┐
│ je ein iframe auf eigener Origin: index.html, widget.js, style.css  │
│ + /shared/deck.js                                                    │
└──────────────────────────────────────────────────────────────────────┘
```

Die Seiten sind unter virtuellen Adressen erreichbar (`WebHost`):

| Origin | Wer | Inhalt | Darf |
|---|---|---|---|
| `https://deck.xeneon.example` | Shell, Einstellungen | Ordner `web/` (Ordner-Zuordnung von WebView2) | Nachrichten an den Host (`chrome.webview`) |
| `https://<typ>.widgets.xeneon.example` | je Widget-Typ | nur `/shared/*` und `/widgets/<typ>/*`, ausgeliefert von `WidgetCatalog.ResolveFile` | nur `postMessage` an die Shell über `deck.js` |
| `https://widgets.xeneon.example` | alte gemeinsame Widget-Origin | nur `/shared/migrate.html` (Umzug) | – |
| `https://host.xeneon.example` | – | `/wallpaper`: Hintergrundbild | – |

Die Widget-Domain steht an drei Stellen, die gleich bleiben müssen (ein Unit-Test prüft das): `WidgetCatalog.Domain`, `WIDGET_DOMAIN` in `web/shell/index.html` und `iconUrl` in `web/settings/settings.js`. Die Widget-Origins werden bewusst nicht per `SetVirtualHostNameToFolderMapping` auf einen Ordner gelegt.

Jeder Widget-Typ hat damit eigenen `localStorage` und kommt weder an die Daten noch an die Dateien eines anderen Typs. Ein Widget kann unter seiner Origin keine Dateien eines anderen Widgets laden (sonst liefe fremder Code mit seinen Daten).

Wer mit wem spricht:
- Der Host nimmt Nachrichten nur von `deck.xeneon.example` an (`WebMessageReceived` prüft `Source`).
- Die Shell nimmt von einer Kachel nur Nachrichten an, wenn sie aus deren iframe und von der Origin ihres Typs kommen.
- `deck.js` und `migrate.html` sprechen nur mit dem obersten Fenster auf `deck.xeneon.example` (`window.parent === window.top`, `location.ancestorOrigins[0]`). Bettet ein Widget ein anderes Widget oder `migrate.html` selbst ein, antworten diese nicht.

Alle WebViews teilen sich ein Profil in `%LOCALAPPDATA%\XeneonDeck\WebView2`.

**Widgets finden** (`WidgetCatalog`): Unterordner von `web/widgets` (mitgeliefert) und `%APPDATA%\XeneonDeck\widgets` (eigene) mit `widget.json`. Bei gleichem Typ gewinnt das mitgelieferte Widget. Ordner mit `_`/`.` am Anfang, ungültigem Namen (kein DNS-Label), kaputtem Manifest oder `"api"` größer als `WidgetCatalog.ApiVersion` werden übersprungen und im Log vermerkt. Der Benutzerordner wird immer beobachtet (`FolderWatcher`), `web/` nur im Entwicklermodus.

**Widget-API-Version:** `WidgetCatalog.ApiVersion` (C#) und `Deck.version` (`deck.js`) sind gleich und werden erhöht, wenn Widgets etwas Neues voraussetzen können. Ein Unit-Test prüft, dass beide übereinstimmen.

**Umzug alter Daten** (`web/shell/index.html`, `startMigration`): Früher lagen Widget-Daten im `localStorage` der Shell bzw. der gemeinsamen Origin `widgets.xeneon.example`. Beim ersten Start sammelt die Shell sie ein (`deck:migrate-export` an `migrate.html` auf der alten Origin), ordnet jeden Schlüssel einem Typ zu (`deck:<id>:…` über die Konfiguration, alte Schlüssel wie `ytVolume` oder `spw.*` über die Tabellen `LEGACY_KEYS`/`LEGACY_PREFIXES`; neue alte Speicherorte dort nachtragen), schreibt sie per `deck:migrate-import` auf die Origin des Typs und löscht danach die alten Daten (`deck:migrate-clear`). Erst dann starten die Widgets. Merker: `deck:storage-moved-v2` im `localStorage` der Shell. Gelingt der Umzug nicht in 8 s, starten die Widgets trotzdem, und beim nächsten Start wird es erneut versucht.

## Dateien

```
src/XeneonDeck/      C#-Host: Tray, Edge-Fenster, Maus-Sperre, Touch, Fenster andocken, Integrationen
web/shell/           Oberfläche auf dem Edge
web/settings/        Einstellungen
web/shared/          deck.js (Widget-API), widget.css, widget.schema.json, migrate.html
web/widgets/         Mitgelieferte Widgets: clock, spotify, weather, calendar, twitch, youtube, discord, streamdeck, window, sysmon
templates/widget/    Vorlage für neue Widgets
tools/               new-widget.ps1, check-web.js
tests/               Unit-Tests, WebView2-Test
docs/                ARCHITECTURE.md (diese Datei), WIDGETS.md, DESIGN.md, je mit englischer Fassung (außer dieser)
```

Eigene Widgets liegen außerhalb des Quellcodes in `%APPDATA%\XeneonDeck\widgets\`.

### Host (`src/XeneonDeck/`)

| Datei | Aufgabe |
|---|---|
| `Program.cs` | Einzelinstanz. Ein zweiter Start öffnet die Einstellungen der laufenden Instanz. |
| `TrayApp.cs` | Zentrale: Tray-Menü, Bildschirmerkennung, Nachrichten Web ↔ Host, Platzierung von Stream Deck und angedockten Fenstern. Setzt `IHostContext` für die Integrationen um. |
| `WidgetCatalog.cs` | Widgets finden (mitgeliefert und eigene), Manifeste, Dateien je Widget-Origin ausliefern, `ApiVersion` |
| `WidgetInstaller.cs` | Eigenes Widget aus ZIP installieren (Prüfungen, Schutz vor Pfad-Ausbruch, Ersetzen) und entfernen |
| `FolderWatcher.cs` | Ordner beobachten, Änderungen gebündelt melden (Live-Neuladen, eigene Widgets) |
| `AppIcon.cs` | Tray- und Fenstersymbol |
| `Integrations/IHostIntegration.cs` | Schnittstellen `IHostIntegration` (eine Host-Funktion für Widgets) und `IHostContext` |
| `Integrations/HostIntegrations.cs` | Registrierung und die Integrationen Twitch, Discord, Spotify, Fenster andocken |
| `SecureStore.cs` | Verschlüsselung mit DPAPI für Tokens und geheime Einstellungen |
| `EdgeWindow.cs` | Randloses Fenster auf dem Edge: nie aktivieren, Löcher ausschneiden, Watchdog gegen Win+D |
| `SettingsWindow.cs` | Einstellungsfenster |
| `WebHost.cs` | Gemeinsame WebView2-Umgebung, virtuelle Hosts (inkl. Auslieferung der Widget-Origins), Erweiterungen, Navigation sperren |
| `ConfigStore.cs` | `config.json` laden/speichern/migrieren, Helfer zum Lesen von Widget-Einstellungen |
| `AppPaths.cs` | Pfade und `Log` |
| `MouseGuard.cs` | Low-Level-Maus-Hook: Maus bleibt vom Edge fern, Touch geht durch |
| `MouseButton.cs` | Runder Knopf in einer Ecke: Maus erlauben/sperren |
| `RawTouch.cs` | Liest Touch systemweit mit, um Gesten über fremden Fenstern zu erkennen |
| `StreamDeckDock.cs` | Virtual Stream Deck finden und in seine Kachel setzen |
| `WindowDock.cs` | Beliebige Fenster in eine Kachel andocken |
| `SystemMonitor.cs` | Systemwerte für den System-Monitor: PDH (CPU, GPU-Last) und NVML (NVIDIA), misst nur, solange ein Widget fragt |
| `CalendarService.cs` | Kalenderkonten (verschlüsselt in `calendar.json`), Abgleich auf Anfrage der Widgets, Zustand für Widgets (nur Termine) und Einstellungen (ohne Geheimnisse) |
| `CalDav.cs` | CalDAV-Client (Kalender finden, Termine im Zeitraum) und ICS-Abruf; nur https, Zugangsdaten nur an dieselbe Domain |
| `ICalendar.cs` | iCalendar lesen, Zeitzonen, Wiederholungen (RRULE, EXDATE, RECURRENCE-ID) ausrechnen |
| `BrowserOverlay.cs` | Eigenes WebView2 über einer Kachel (für YouTube) |
| `WebLoginWindow.cs` | Normales Fenster mit Tastatur zum Anmelden im gemeinsamen Profil |
| `TwitchService.cs`, `DiscordService.cs`, `SpotifyConnect.cs` | Anmeldung und Daten für die jeweiligen Widgets |
| `DiscordIpc.cs` | Transport zum Discord-Client: Named Pipe, Rahmen, Anfrage/Antwort per Nonce |
| `WallpaperService.cs` | Windows-Hintergrund des Edge-Monitors auslesen |
| `SystemTweaks.cs` | Autostart, „Taskleiste auf allen Bildschirmen“ |
| `Native.cs` | P/Invoke |

### Web (`web/`)

| Pfad | Aufgabe |
|---|---|
| `shell/index.html` | Oberfläche auf dem Edge: legt die Widgets als iframes an, Seiten, Stapel, Gesten |
| `settings/settings.js` | Einstellungen: Reiter „Layout“ (Vorschau, Elemente, Inspektor mit Eigenschaften aus `widget.json`) und „Allgemein“ (Karten) |
| `settings/integrations.js` | Eigene Eigenschafts-Typen mit Oberfläche (Anmelde-Boxen Spotify, Twitch, Discord), registriert in `DeckSettingsTypes` |
| `shared/deck.js` | Brücke für Widgets (siehe [WIDGETS.md](WIDGETS.md)) |
| `shared/migrate.html` | Umzug von `localStorage`-Daten zwischen Origins (`deck:migrate-export`, `-import`, `-clear`), nur für die Shell |
| `shared/widget.css` | Grundgerüst für Widgets: transparente Seite, `.deck-bg`, `.deck-btn`, Mindestgrößen aus [DESIGN.md](DESIGN.md) |
| `shared/widget.schema.json` | Schema für `widget.json` |
| `widgets/<typ>/` | Die mitgelieferten Widgets (`index.html`, `widget.js`, `style.css`, `widget.json`, `icon.svg`) |

### Tests und Werkzeuge

| Pfad | Aufgabe |
|---|---|
| `tests/XeneonDeck.Tests` | Unit-Tests (xUnit): `WidgetCatalog` (Laden, Auslieferung, Pfad-Ausbrüche), `SecureStore`, `ConfigStore`, Discord (Benachrichtigungen, IDs, Erwähnungen), Abgleich der Versionen und Domains zwischen C# und JS |
| `tests/XeneonDeck.WebTests` | Ende-zu-Ende in echtem WebView2 (Fenster außerhalb des Bildschirms): Shell, Widgets, eigenes Widget, Umzug, Angriffe aus einem Widget, Einstellungsseite. Mit `-- --screenshots <ordner>` stattdessen Bilder der Einstellungen und des System-Monitors in mehreren Kachelgrößen (`Screenshots.cs`). Braucht einen Desktop, läuft nur lokal. |
| `tools/check-web.js` | Syntax aller Skripte, JSON, `widget.json` gegen das Schema (ohne Abhängigkeiten) |
| `tools/new-widget.ps1` | Neues Widget aus `templates/widget` anlegen (`-User`: im Ordner für eigene Widgets) |
| `.github/workflows/ci.yml` | Bei jedem Push: `check-web.js`, Build mit Warnungen als Fehler, Unit-Tests |
| `.github/workflows/release.yml` | Bei Tag `vX.Y.Z`: eigenständige Einzeldatei-EXE plus `web/` als ZIP, GitHub-Release |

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
      "id": "clock-1", "type": "clock",       // type = Ordnername des Widgets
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

Weitere Dateien: `twitch.json`, `discord.json` und `calendar.json` (alle komplett DPAPI-verschlüsselt) sowie `widgets\` (eigene Widgets) und `extensions\` in `%APPDATA%\XeneonDeck\`, außerdem `log.txt`, `docks.json`, `extensions.json` und das WebView2-Profil in `%LOCALAPPDATA%\XeneonDeck\`.

## Nachrichten

### Widget ↔ Shell (`window.postMessage` zwischen Widget- und Shell-Origin)

Dazu kommen beim Umzug zwischen Shell und `migrate.html`: `deck:migrate-ready`, `deck:migrate-export` → `deck:migrate-items`, `deck:migrate-import`/`deck:migrate-clear` → `deck:migrate-done`.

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

Einstellungen → Host: `ready`, `saveConfig`, `setAutostart`, `setTaskbarAllDisplays`, `reloadEdge`, `devtools`, `openUrl`, `showPage`, `webLogin`, `openExtension`, `openWidgetFolder`, `installWidget` (Dateiauswahl im Host), `removeWidget` (`widgetType`), `spotifyConnect`/`spotifyCancel`, `twitchConnect`/`twitchWebLogin`/`twitchCancel`/`twitchDisconnect`, `discordConnect`/`discordDisconnect`, `calendarAdd` (`kind`, `name`, `url`, `user`, `password`)/`calendarRemove` (`account`)/`calendarRefresh`, `log`.

Host → Einstellungen: `state` (alles, dazu `widgetFolder`, `userWidgets` und `widgetProblems` mit Grund je nicht geladenem Widget), `widgetResult` (`ok`, `text`, `widgetType`, `updated`), `status` (nur Bildschirm und Zustand, ohne Konfiguration), `native`, `spotifyResult`, `twitchProgress`, `twitchResult`, `discordResult`, `calendarResult` (`ok`, `text` bzw. `error`).

Nachrichten der Einstellungen, die `TrayApp` nicht selbst kennt, gehen der Reihe nach an `IHostIntegration.HandleSettingsMessage`. Antworten wie `twitchResult` landen in `integrations.js` (`message`).

## Wichtige Abläufe

- **Fokus:** `EdgeWindow` hat `WS_EX_NOACTIVATE`. Antippen aktiviert es nicht, Spiele behalten den Fokus. Ist die Maus freigegeben, darf das Fenster aktiv werden (Tastatur).
- **Gesten:** `deck.js` erkennt Wischen im Widget und meldet es der Shell. Über Flächen, die Touch selbst verarbeiten (fremde Fenster, Videoplayer, Browser-Overlays), erkennt `RawTouch` die Geste. Die Shell meldet dafür die Flächen (`swipeZones`, `tapZones`).
- **Native Kacheln:** Für Widgets mit `"native"` berechnet der Host die Kachel selbst (`ConfigStore.TileOf`, Abstand wie in der Shell) und setzt das fremde Fenster darüber. Auf anderen Seiten wird es weggeparkt.
- **Manifeste** liest `WidgetCatalog` einmal und speichert sie zwischen. Neu gelesen wird bei jedem `ready` (Neuladen von Shell oder Einstellungen), bei Änderungen im Ordner für eigene Widgets und im Entwicklermodus bei Änderungen in `web/`.
