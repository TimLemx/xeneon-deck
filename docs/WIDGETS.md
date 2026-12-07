# Widgets entwickeln

*Deutsch · [English](WIDGETS.en.md)*

Ein Widget ist ein Ordner mit einer HTML-Seite. Xeneon Deck zeigt jedes Widget in einer eigenen Kachel (iframe) auf dem Edge. Die Einstellungen beschreibt `widget.json`, den Dialog dafür baut die App selbst. C# braucht man nur, wenn das Widget etwas vom Windows-Host braucht (siehe [Host-Funktionen](#host-funktionen)).

Diese Datei beschreibt die Technik. Wie ein Widget aussehen und sich bei verschiedenen Kachelgrößen verhalten soll (Mindestschrift, Anordnen, Blättern), steht in [DESIGN.md](DESIGN.md).

## Schnellstart

**Eigenes Widget** (ohne den Quellcode anzufassen, Xeneon Deck läuft einfach weiter):

```powershell
./tools/new-widget.ps1 -Type mein-widget -Name "Mein Widget" -User
```

Das legt `%APPDATA%\XeneonDeck\widgets\mein-widget\` aus der Vorlage `templates/widget/` an. Das Widget erscheint sofort unter **+ Widget**, jede gespeicherte Änderung im Ordner lädt Edge und Einstellungen neu. Ohne Skript geht es genauso: den Ordner `templates/widget` dorthin kopieren, umbenennen und `__NAME__` ersetzen.

**Weitergeben und installieren:** Den Widget-Ordner als ZIP packen (Rechtsklick → *Senden an* → *ZIP-komprimierter Ordner*). Wer es bekommt, installiert es in den Einstellungen unter **Allgemein → Eigene Widgets → Widget aus ZIP installieren…**. Liegt die `widget.json` in der ZIP direkt oben statt in einem Ordner, wird der Dateiname der ZIP zum Typ, z. B. `Mein Widget (1).zip` → `mein-widget`. Eine neuere ZIP desselben Widgets ersetzt die alte Version. Dort lassen sich eigene Widgets auch entfernen, und der Knopf **Widget-Ordner öffnen** zeigt den Ordner im Explorer.

**Mitgeliefertes Widget** (im Repository, wird mit Xeneon Deck ausgeliefert):

```powershell
./tools/new-widget.ps1 -Type mein-widget -Name "Mein Widget"
dotnet run --project src/XeneonDeck
```

Das legt `web/widgets/mein-widget/` an. Mit `dotnet run` läuft die App direkt auf dem Quellordner `web/` und lädt bei Änderungen neu.

Gibt es einen Typ in beiden Ordnern, gilt das mitgelieferte Widget (sonst könnte ein eigenes Widget zum Beispiel die Twitch-Anmeldung abgreifen). Ordner, deren Name mit `_` oder `.` beginnt, werden ignoriert. So lässt sich ein Widget zum Ausprobieren abschalten, ohne es zu löschen.

## Dateien

```
<typ>/
  widget.json   Manifest: Name, Größe, Einstellungen (Pflicht)
  index.html    Aufbau der Oberfläche (Pflicht)
  widget.js     Logik (empfohlen, ab ein paar Zeilen Code)
  style.css     Aussehen (empfohlen)
  icon.svg      Symbol für Menü und Layout-Editor (empfohlen)
  …             Beliebige weitere Dateien, relativ einbinden
```

So sind auch die mitgelieferten Widgets aufgebaut (z. B. `web/widgets/twitch/`). Die Vorlage hält alles in `index.html`, weil sie kaum Code enthält.

Der Ordnername ist der **Widget-Typ**. Er steht in der Konfiguration jeder Instanz (`"type": "mein-widget"`) und in der Adresse des Widgets, darf sich nach der Veröffentlichung also nicht mehr ändern. Erlaubt sind Kleinbuchstaben, Ziffern und `-` (nicht am Anfang oder Ende), höchstens 63 Zeichen.

Gemeinsame Dateien unter `/shared/` (absolute Pfade):

| Datei | Zweck |
|---|---|
| `/shared/deck.js` | Brücke zur App: Einstellungen, Host-Zustand, Gesten. **Pflicht.** |
| `/shared/widget.css` | Optionales Grundgerüst: transparente Seite, `.deck-bg`, `.deck-btn`, Theme-Variablen, Mindestgrößen (`--deck-fs-min`, `--deck-fs-value`, `--deck-touch`, siehe [DESIGN.md](DESIGN.md#das-gerät)) |
| `/shared/widget.schema.json` | JSON-Schema für `widget.json`. Mit `"$schema": "../../shared/widget.schema.json"` gibt es Autovervollständigung im Editor (`new-widget.ps1 -User` trägt den Pfad zum Repository ein). |

## widget.json

```json
{
  "$schema": "../../shared/widget.schema.json",
  "name": "Mein Widget",
  "description": "Ein Satz für das „+ Widget“-Menü.",
  "icon": "icon.svg",
  "defaultSize": { "w": 760, "h": 720 },
  "minSize": { "w": 240, "h": 160 },
  "properties": [
    { "group": "Allgemein", "key": "title", "label": "Titel", "type": "text", "default": "Mein Widget" },
    { "group": "Aussehen", "key": "transparency", "label": "Transparenz", "type": "slider", "invert": true, "default": 50, "min": 0, "max": 100, "unit": "%" },
    { "group": "Aussehen", "key": "textColor", "label": "Textfarbe", "type": "color", "default": "#ffffff" },
    { "group": "Aussehen", "key": "accentColor", "label": "Akzentfarbe", "type": "color", "default": "#7c9cff" },
    { "group": "Aussehen", "key": "backgroundColor", "label": "Hintergrundfarbe", "type": "color", "default": "#000000" }
  ]
}
```

| Feld | Bedeutung |
|---|---|
| `name`, `description` | Anzeige im Menü und im Layout-Editor |
| `icon` | Pfad relativ zum Widget-Ordner |
| `defaultSize`, `minSize` | In Edge-Pixeln. Das Edge hat 2560×720, das Raster im Editor ist 80 px. |
| `properties` | Einstellungen, siehe unten |
| `api` | Mindestens nötige Version der Widget-API (`Deck.version`), Standard `1`. Kennt Xeneon Deck die Version noch nicht, wird das Widget nicht geladen und das Log nennt den Grund. Nur setzen, wenn das Widget eine neuere Funktion zwingend braucht. |
| `auth` | `"twitch"` oder `"discord"`: Der Host schickt die Anmeldung über `Deck.onHost` |
| `native` | `"streamdeck"` oder `"window"`: Der Host dockt ein natives Fenster in die Kachel. Solche Widgets lassen sich nicht stapeln. |
| `host` | `"sysmon"` oder `"calendar"`: Der Host schickt laufend Daten über `Deck.onHost` (siehe [System-Monitor](#system-monitor-datenformat), [Kalender](#kalender-datenformat)). Braucht `"api": 2`. |

### Eigenschaften (`properties`)

Jede Eigenschaft hat `key`, `type` und meist `label`, `group`, `default` und optional `help` (kleiner Text unter dem Label). Eigenschaften mit derselben `group` stehen direkt hintereinander unter einer Überschrift.

| `type` | Wert im Widget | Zusatzfelder |
|---|---|---|
| `text` | String | `secret`: Passwortfeld, verschlüsselt gespeichert |
| `number` | Zahl | – |
| `switch` | `true` / `false` | – |
| `select` | `value` der gewählten Option | `options: [{ value, label }]` |
| `list` | Array der eingeschalteten `value`s in der gewählten Reihenfolge, z. B. `["gpu", "cpu"]` | `options: [{ value, label }]`. Jede Zeile hat einen Schalter und Pfeile zum Sortieren. Für Bereiche, deren Auswahl und Reihenfolge der Nutzer bestimmt. Braucht `"api": 2`. |
| `color` | `"#rrggbb"` | – |
| `slider` | Zahl | `min` (0), `max` (100), `step` (1), `unit`, `invert` |
| `weblogin` | – (nur Knopf) | `url` (https), `title`, `button`: öffnet ein normales Fenster mit Tastatur im gemeinsamen Browser-Profil, z. B. für Google-Login |
| `spotify`, `twitch`, `discord` | fest eingebaut | Anmelde-Boxen der mitgelieferten Widgets |
| `calendar` | Ids der Kalender, die dieses Widget ausblendet | Kalenderkonten verbinden und je Widget Kalender wählen (mit `"host": "calendar"`) |

`invert` beim Slider: gespeichert wird `min + max - angezeigt`. So speichert `transparency` die **Deckkraft** (0–100), der Nutzer stellt aber „Transparenz“ ein.

Das Widget bekommt immer alle Schlüssel: eigene Werte, sonst `default`. Fehlt ein Schlüssel (z. B. nach einem Update neu dazugekommen), greift der Fallback in `Deck.get(key, fallback)`.

Werte stehen in `%APPDATA%\XeneonDeck\config.json`. Für API-Schlüssel und Tokens `"secret": true` setzen (nur bei `text`): Das Feld wird als Passwortfeld angezeigt, und der Wert steht verschlüsselt (Windows-DPAPI, nur für dieses Windows-Konto lesbar) in der Datei. Das Widget bekommt ihn im Klartext.

## Die Widget-API (`/shared/deck.js`)

```html
<script src="/shared/deck.js"></script>
<script>
  Deck.onSettings(function (s) {
    // Beim Start und nach jeder Änderung in den Einstellungen
    title.textContent = Deck.get('title', 'Hallo');
  });
</script>
```

### Einstellungen und Zustand

| Funktion | Beschreibung |
|---|---|
| `Deck.onSettings(fn)` | `fn(settings)` beim Start und bei jeder Änderung. Kann mehrfach registriert werden. |
| `Deck.get(key, fallback)` | Wert oder `fallback`, wenn leer (`undefined`, `null`, `''`) |
| `Deck.bool(key, fallback)` | als Boolean |
| `Deck.num(key, fallback, min?, max?)` | als Zahl, begrenzt |
| `Deck.settings` | alle Werte als Objekt |
| `Deck.id` | Id dieser Instanz (z. B. `"mein-widget-x7k2ab"`), gültig ab dem ersten `onSettings` |
| `Deck.load(key, fallback, legacyKey?)` / `Deck.save(key, value)` | Dauerhafter Speicher je Instanz (JSON in `localStorage`). Erst ab `onSettings` verwenden. `legacyKey`: alter Schlüssel, der gelesen wird, solange es noch keinen eigenen Wert gibt. |
| `Deck.onHost(fn)` | `fn(data)`: Zustand vom Host, nur bei Widgets mit `auth`, `native` oder `host` |
| `Deck.standalone` | `true`, wenn die Seite nicht in Xeneon Deck läuft (direkt im Browser geöffnet). Dann gelten die `default`-Werte, Anfragen an den Host passieren nicht. |
| `Deck.version` | Version der Widget-API (zurzeit `2`). Für Widgets, die neuere Funktionen nur nutzen, wenn es sie gibt. Version 2 brachte das Manifest-Feld `host`, den Eigenschaftstyp `list` und `Deck.pager`. |

> **`localStorage`:** Jeder Widget-Typ hat seinen eigenen `localStorage` (eigene Origin), den sich aber alle Instanzen dieses Typs teilen. Für Daten je Instanz `Deck.load`/`Deck.save` nehmen. Daten für alle Instanzen (z. B. ein Cache) dürfen direkt in `localStorage`.

### Seiten im Widget

`Deck.pager(el, opts?)` macht aus `el` einen senkrechten Seitenstapel nach den Regeln in [DESIGN.md](DESIGN.md#blättern): Einrasten, Punkte am rechten Rand zum Antippen, nach 45 s zurück zur ersten Seite, am Ende wechselt Wischen den Widget-Stapel. `el` braucht `class="deck-pager"`, eine feste Höhe (z. B. `position: absolute; inset: 0`), und jedes Kind ist eine Seite mit `height: 100%`.

| Option | Bedeutung |
|---|---|
| `pages()` | Welche Kinder gerade Seiten sind. Standard: alle sichtbaren. |
| `dots` | Eigenes Element für die Punkte. Standard: wird neben `el` angelegt. |
| `idleMs` | Ruhezeit bis zum Rücksprung, Standard `45000`, `0` = nie |

Rückgabe: `{ update(), show(i) }`. `update()` nach jeder Änderung an den Seiten aufrufen. Beispiele: `web/widgets/sysmon/widget.js`, `web/widgets/weather/widget.js`. Braucht `"api": 2`.

### Bitten an Shell und Host

| Funktion | Beschreibung |
|---|---|
| `Deck.log(text)` | Zeile in `%LOCALAPPDATA%\XeneonDeck\log.txt` |
| `Deck.clear(on)` | Glas-Effekt (Unschärfe) der Kachel aus. Nötig für manche eingebettete Videoplayer. |
| `Deck.browser({ rect, url, mobile, zoom })` | Der Host legt ein echtes WebView2-Fenster über `rect`. Für Seiten, die sich nicht im iframe einbetten lassen (YouTube). |
| `Deck.browserCmd(action)` | `back`, `forward`, `reload`, `home`, `volume:0.5` oder eine https-URL |
| `Deck.swipeZone(rect \| null)` | Über dieser Fläche erkennt der Host Wischgesten selbst (für Flächen, die Touch schlucken, z. B. Videoplayer oder das Browserfenster) |
| `Deck.tapZones([{ id, x, y, w, h }])` + `Deck.onTap(fn)` | Der Host erkennt Antippen auf diesen Knöpfen selbst und ruft `fn(id)`. Für Knöpfe direkt neben angedockten fremden Fenstern. |
| `Deck.rect(element)` | `{ x, y, w, h }` eines Elements, passend für die Funktionen oben |
| `Deck.embedHosts()` | Hostnamen des Widgets und aller einbettenden Seiten, z. B. für den `parent`-Parameter des Twitch-Players |
| `Deck.request({ type, ... })` | Allgemeine Form, alle obigen bauen darauf auf. Andere Typen gehen an den Host (`TrayApp.HandleWidgetRequest` → Integrationen). |

Alle Rechtecke sind in Pixeln relativ zur linken oberen Ecke des Widgets. Nach einer Größenänderung (`resize`) neu melden.

### Theme

Mit `<html data-deck-theme>` setzt `deck.js` vor jedem `onSettings` die CSS-Variablen:

| Eigenschaft | CSS-Variable |
|---|---|
| `textColor` | `--text-color` |
| `accentColor` | `--accent-color` |
| `backgroundColor` | `--bg-color` |
| `transparency` (0–100) | `--bg-opacity` (0–1) |

`/shared/widget.css` benutzt diese Variablen für `body` und die Hintergrundebene `.deck-bg`.

## Regeln für das Edge

Gestaltung und Bedienung (Mindestschrift, jede Kachelgröße, Transparenz, Touch, keine Tastatur, Blättern) regelt [DESIGN.md](DESIGN.md). Technisch gilt außerdem:

- **JavaScript ohne Build-Schritt.** Modernes JavaScript geht (`const`, Pfeilfunktionen, `async`/`await`, ES-Module mit `<script type="module">`), denn WebView2 ist immer ein aktuelles Chromium. Einen Bundler oder npm-Pakete gibt es nicht: Bibliotheken als Datei in den Widget-Ordner legen.
- **Gesten gehören der App.** Waagerecht wischen wechselt die Seite, senkrecht den Widget-Stapel. Scrollbare Bereiche (`overflow: auto`) scrollen zuerst, erst am Ende wechselt der Stapel. Elemente, die selbst ziehen, brauchen `data-noswipe` oder rufen `setPointerCapture` auf. `input`, `select` und `textarea` (also auch `<input type="range">`) sind automatisch ausgenommen.
- **Netzwerk.** `fetch` funktioniert wie in Chrome. Es gelten die normalen CORS-Regeln. APIs ohne CORS-Freigabe brauchen eine Host-Funktion.
- **Links nach außen.** `<a href="https://…" target="_blank" rel="noopener noreferrer">` öffnet der Host im Standardbrowser des PCs (nur `http` und `https`). Ohne `target="_blank"` lädt der Link die Seite in die Kachel selbst.
- **Unsichtbar heißt nicht pausiert.** Widgets auf anderen Seiten oder hinten im Stapel laufen weiter. Teure Animationen bei `document.visibilityState` bzw. per `IntersectionObserver` drosseln.
- **Eigene Origin.** Jeder Widget-Typ läuft unter `https://<typ>.widgets.xeneon.example`, die Shell unter `https://deck.xeneon.example`. Ein Widget kommt weder an die Shell noch an die Host-Schnittstelle (`chrome.webview`) noch an Daten oder Dateien anderer Widgets. Es spricht nur über `deck.js`. Erreichbar sind nur die eigenen Dateien und `/shared/*`, Pfade wie `/shared/deck.js` funktionieren wie gewohnt.
- **Vertrauen.** Ein Widget ist trotzdem eine Webseite mit Netzwerkzugriff und läuft mit deinen Browser-Cookies (gemeinsames Profil). Ein Widget mit `auth` bekommt echte Tokens, deshalb kann ein eigenes Widget keinen mitgelieferten Typ ersetzen. Nur Widgets aus vertrauenswürdigen Quellen installieren.

## Testen

- **In der App:** `dotnet run --project src/XeneonDeck`, Live-Neuladen ist aktiv. DevTools für das Edge über das Tray-Menü **Entwicklertools (Edge)** oder im Entwicklermodus in den Einstellungen unter „Allgemein“. Jedes Widget ist dort ein eigener Frame.
- **Im Browser:** `web/` über einen lokalen Server ausliefern, z. B. `python -m http.server -d web 8080`, dann `http://localhost:8080/widgets/<typ>/index.html` öffnen. `deck.js` liest dann die `default`-Werte aus `widget.json`. Host-Funktionen gibt es dort nicht.
- **Prüfen:** `node tools/check-web.js` prüft Syntax, JSON und jede `widget.json` gegen das Schema. Für eigene Widgets: `node tools/check-web.js "%APPDATA%\XeneonDeck\widgets"`.
- **Log:** `%LOCALAPPDATA%\XeneonDeck\log.txt`, im Tray-Menü **Log-Datei öffnen**. Warum ein Widget nicht geladen wurde (kaputte `widget.json`, ungültiger Ordnername, fehlende `index.html`, Ordner eine Ebene zu tief, zu neue `api`), zeigen auch die Einstellungen unter **Allgemein → Eigene Widgets**.

## Host-Funktionen

Braucht ein Widget etwas, das eine Webseite nicht kann (Windows-APIs, Named Pipes, OAuth mit Secret, fremde Fenster), kommt das als **Integration** in den C#-Host. `TrayApp` muss dafür nicht geändert werden. Vorbilder in `src/XeneonDeck/Integrations/HostIntegrations.cs`: `TwitchIntegration` (Anmeldung und Token), `DiscordIntegration` (Befehle), `SpotifyIntegration` (nur Einstellungen), `WindowIntegration` (fremde Fenster), `SysmonIntegration` (laufende Messwerte, die nur fließen, solange ein Widget sie abfragt), `CalendarIntegration` (Konten mit Passwort, Abgleich auf Anfrage des Widgets).

1. **Integration schreiben:** eine Klasse, die `IHostIntegration` umsetzt (`Integrations/IHostIntegration.cs`):
   - `Name`: Wert, den Widgets als `"auth"`, `"native"` oder `"host"` im Manifest angeben. `auth` für Konten, `native` für angedockte Fenster, `host` für alles andere (Daten vom Host).
   - `StateFor(widgetId, forSettings)`: Zustand für das Widget, kommt dort als `Deck.onHost(d => d[Name])` an. Bei `forSettings` keine Tokens liefern. Laufende Messwerte bei `forSettings` gar nicht liefern (`null`), sonst baut sich der Inspektor bei jeder Messung neu auf. Teure Messungen nur, solange `StateFor` abgefragt wird (Vorbild `SystemMonitor`).
   - `Changed`: auslösen, wenn sich der Zustand ändert. Der Host bündelt und verteilt ihn.
   - `HandleWidgetRequest`: `Deck.request({ type: '...' })` des Widgets, `true` = erledigt.
   - `HandleSettingsMessage`: Nachrichten der Einstellungsseite (z. B. `"meinConnect"`).
   - Über `IHostContext`: Nachrichten an die Einstellungen schicken, Anmeldefenster öffnen, Einstellungen nach vorne holen.
2. **Registrieren:** eine Zeile in `HostIntegrations.Create`.
3. **Manifest-Wert** in `web/shared/widget.schema.json` bei `auth`, `native` bzw. `host` ergänzen.
4. **Einrichtung in den Einstellungen** (Anmelden, Client-ID): eigenen Eigenschafts-Typ in `web/settings/integrations.js` registrieren (`DeckSettingsTypes.<typ> = { html, click, input, message }`) und im Schema bei `type` ergänzen.
5. **Geheimnisse** in eigenen Dateien mit `SecureStore.WriteFile`/`ReadFile` speichern (DPAPI), nie im Klartext.

Den Nachrichtenfluss beschreibt [ARCHITECTURE.md](ARCHITECTURE.md).

### System-Monitor: Datenformat

Ein Widget mit `"host": "sysmon"` und `"api": 2` bekommt jede Sekunde `Deck.onHost(d => d.sysmon)`. Gemessen wird nur, solange so ein Widget im Layout ist. Felder fehlen, wenn es den Wert auf dem Rechner nicht gibt. Bytes sind ganze Zahlen, Prozent gehen von 0 bis 100.

```js
{
  cpu:   { name, threads, load, cores: [load, ...], mhz },
  gpu:   { name, load, memUsed, memTotal, temp, power, mhz, fan },   // fehlt ohne Grafikkarte; temp/power/mhz/fan nur bei NVIDIA
  ram:   { used, total },
  net:   { down, up },                                                // Bytes pro Sekunde, beim ersten Mal leer
  disks: [{ name: "C:", label, used, total }],
  uptime                                                              // Sekunden seit dem Windows-Start
}
```

Direkt nach dem Start kommt `{ starting: true }`. CPU-Temperaturen gibt es nicht: Windows liefert sie nur über Treiber mit Adminrechten.

Gemessen wird ohne Adminrechte und ohne zusätzliche Treiber (`SystemMonitor.cs`): CPU- und GPU-Last über die Windows-Leistungsindikatoren wie im Task-Manager, NVIDIA-Werte über NVML aus dem Grafiktreiber. Eine Messung kostet etwa 8 ms. Fragt 5 s lang kein Widget nach Werten, hält die Messung an.

### Kalender: Datenformat

Ein Widget mit `"host": "calendar"` und `"api": 2` bekommt über `Deck.onHost(d => d.calendar)` alle Termine aller verbundenen Konten. Konten verwaltet die Eigenschaft vom Typ `calendar`; ihr Wert sind die Kalender-Ids, die das Widget ausblenden soll (das Filtern macht das Widget selbst). Zugangsdaten und Adressen bekommt ein Widget nie.

```js
{
  accounts: 2,                                             // 0 = noch nichts verbunden
  calendars: [{ id, name, account, color }],
  events: [{ cal, title, start, end, allDay, location, description }],
  errors: ["iCloud: Benutzername oder Passwort falsch …"], // je Konto mit Fehler, alte Termine bleiben
  syncing, updated                                         // Abgleich läuft; letzter Abgleich (Ortszeit)
}
```

`start`/`end` sind Ortszeit ohne Zone (`"2026-12-07T15:00:00"`), bei ganztägigen Terminen Datumswerte (`"2026-12-24"`, `end` exklusiv). Wiederholungen sind schon ausgerechnet. Der Zeitraum reicht vom Wochenbeginn vor dem aktuellen Monatsersten bis vier Monate danach. Abgeglichen wird, wenn ein Widget `Deck.request({ type: 'calendarRefresh' })` schickt, höchstens einmal pro Minute; das mitgelieferte Widget fragt beim Start und alle 5 Minuten.

So funktioniert die Verbindung (`CalendarService.cs`, `CalDav.cs`): CalDAV (iCloud, Nextcloud …) mit Benutzer und Passwort, oder ein ICS-Link (Google, Outlook, Abos). Nur `https`, Zertifikate werden normal geprüft, Zugangsdaten gehen bei Weiterleitungen nur an Rechner derselben Domain, bei iCloud nur an `caldav.icloud.com` bzw. `pNN-caldav.icloud.com`. Der Client schickt ausschließlich `GET`, `PROPFIND` und `REPORT`. Konten liegen DPAPI-verschlüsselt in `%APPDATA%\XeneonDeck\calendar.json`. ICS-Links gelten selbst als Geheimnis: Sie stehen weder in den Einstellungen noch im Log. Nur lesend.

## Checkliste vor dem Veröffentlichen

- [ ] Ordnername = Typ, endgültig gewählt (Kleinbuchstaben, Ziffern, `-`)
- [ ] `widget.json` mit `$schema`, `name`, `description`, `icon`, sinnvollem `defaultSize`/`minSize`
- [ ] Standard-Eigenschaften `transparency`, `textColor`, `accentColor`, `backgroundColor`
- [ ] Sieht bei `minSize`, bei 760×720 und bei 2560×720 gut aus, nach [DESIGN.md](DESIGN.md): keine Schrift unter `--deck-fs-min`, keine leeren Felder, lieber blättern als quetschen
- [ ] Bedienbar nur mit Touch, ohne Tastatur
- [ ] Wischen über das Widget wechselt Seite und Stapel; eigene Ziehbereiche mit `data-noswipe`
- [ ] Gespeicherte Daten über `Deck.load`/`Deck.save`
- [ ] API-Schlüssel als `text` mit `"secret": true`
- [ ] `node tools/check-web.js` meldet keine Fehler
- [ ] Keine Fehler in der DevTools-Konsole und keine Meldungen im Log
