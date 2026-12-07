# Xeneon Deck – Hinweise für Claude

Windows-App (C#/.NET 10, WinForms + WebView2), die HTML-Widgets auf dem Corsair Xeneon Edge (2560×720, Touch) zeigt. Architektur: `docs/ARCHITECTURE.md`. Widget-Entwicklung: `docs/WIDGETS.md`. GitHub-Repo ist privat und hat bewusst keine Lizenz.

## Bauen, Starten, Prüfen

- `dotnet run --project src/XeneonDeck`: Entwicklermodus, benutzt direkt `web/`, Live-Neuladen.
- Läuft die App gerade (meist der Fall), ist die Debug-EXE in `bin\` gesperrt. Dann alles mit `-c Release` bauen und testen, nicht die App beenden.
- Nach jeder Änderung, in dieser Reihenfolge:
  1. `node tools/check-web.js`: Syntax aller Skripte (auch Inline-`<script>`), JSON, jede `widget.json` gegen das Schema.
  2. `dotnet build XeneonDeck.sln -c Release -warnaserror`: so baut auch die CI.
  3. `dotnet test tests/XeneonDeck.Tests -c Release`: Unit-Tests (WidgetCatalog, SecureStore, ConfigStore, Abgleich C# ↔ JS).
  4. Bei Änderungen an Shell, `deck.js`, Origins, Umzug oder Auslieferung: `dotnet run --project tests/XeneonDeck.WebTests -c Release`. Echtes WebView2 im Fenster außerhalb des Bildschirms, Rückgabewert = Anzahl Fehler. Neue Abläufe dort als `Check(...)` ergänzen, auch für die Einstellungsseite (Abschnitt 7 spielt den Host-Zustand nach). `confirm()`/`alert()` brauchen `AreDefaultScriptDialogsEnabled = false` plus `ScriptDialogOpening`, sonst hängt der Test; nach 3 Minuten bricht er ab. Ein Headless-Browser ist auf dem Rechner nicht vorhanden.
- Oberfläche der Einstellungen ansehen: `dotnet run --project tests/XeneonDeck.WebTests -c Release -- --screenshots <ordner>` (Ordner im Scratchpad) legt PNGs in mehreren Fenstergrößen und Zuständen an, mit erfundenen Daten (`Screenshots.cs`). Nach Änderungen an `web/settings/` die Bilder ansehen, statt blind zu gestalten.
- Gestaltung der Einstellungen: zwei Ansichten über die Reiter oben („Layout“ mit Vorschau, Elementliste und Inspektor; „Allgemein“ mit Karten). Eine Akzentfarbe, Hilfetexte kurz (eine Zeile `sub`, Längeres als `title`-Tooltip), Gruppen im Inspektor über `grp()`. Warnungen gehören als anklickbare Pille in die Statuszeile (`data-goto` = id der Karte).
- Sicherheitsprüfungen (Origin-Checks, Pfade) einmal absichtlich kaputt machen und schauen, ob der Test anschlägt. Danach den Originalzustand wiederherstellen.
- CI (`.github/workflows/ci.yml`) macht 1–3 bei jedem Push. Der WebView2-Test läuft nur lokal.
- Release (`.github/workflows/release.yml`): Ein Tag `vX.Y.Z` baut eine eigenständige `XeneonDeck.exe` (Einzeldatei, kein .NET nötig) plus `web/` als ZIP und legt ein GitHub-Release an. Tags nur setzen, wenn der Nutzer eine Version veröffentlichen will. „Run workflow“ baut nur eine Probe-ZIP als Artefakt. Die Version kommt aus dem Tag, nicht aus der csproj.
- Verhalten auf dem Gerät (Touch, Fokus, Maus-Sperre, angedockte Fenster, Twitch-Einbettung, Discord) lässt sich hier nicht prüfen. Nach Änderungen daran sagen, was der Nutzer auf dem Edge testen soll.

## Neues Widget erstellen

1. Für den Nutzer selbst: `./tools/new-widget.ps1 -Type <typ> -Name "<Name>" -User`. Das legt das Widget in `%APPDATA%\XeneonDeck\widgets\<typ>\` an, ohne den Quellcode anzufassen. Als mitgeliefertes Widget das Skript ohne `-User` aufrufen, Ziel ist dann `web/widgets/<typ>/`. Weitergegeben werden Widgets als ZIP des Ordners. Installieren geht in den Einstellungen unter „Allgemein → Eigene Widgets“ (`WidgetInstaller`).
2. Typ = Ordnername = DNS-Label: Kleinbuchstaben, Ziffern, `-` (nicht am Rand), höchstens 63 Zeichen. Er steckt in der Origin und darf sich nicht mehr ändern. Mitgelieferte Typen haben Vorrang vor eigenen.
3. `widget.json`: Eigenschaften nach `docs/WIDGETS.md`. Immer `transparency` (slider, `invert: true`), `textColor`, `accentColor`, `backgroundColor`. Neue Felder oder Typen auch in `web/shared/widget.schema.json` eintragen; `tools/check-web.js` prüft dagegen.
4. Dateien:
   - `index.html` mit `<html data-deck-theme>`, `/shared/widget.css`, `/shared/deck.js` und dem Hintergrund als `<div class="deck-bg">`.
   - Logik in `widget.js`, Aussehen in `style.css`, wie bei den mitgelieferten Widgets.
   - Einstellungen nur in `Deck.onSettings` lesen.
5. Pflichtregeln:
   - Jede Kachelgröße von `minSize` bis 2560×720 (vmin/clamp/ResizeObserver).
   - Nur Touch, keine Tastatureingaben im Widget. Knöpfe ≥ 56 px.
   - Eigene Ziehbereiche mit `data-noswipe`.
   - Daten je Instanz über `Deck.load`/`Deck.save`. `localStorage` gehört dem Widget-Typ und wird von allen seinen Instanzen geteilt.
6. API-Schlüssel des Nutzers: Eigenschaft `type: "text"` mit `"secret": true` (wird verschlüsselt gespeichert).
7. Braucht das Widget Windows-Funktionen, OAuth mit Secret o. Ä.:
   - Neue `IHostIntegration` in `src/XeneonDeck/Integrations/` anlegen und in `HostIntegrations.Create` registrieren.
   - Die Anmelde-Oberfläche als Typ in `web/settings/integrations.js` eintragen.
   - Laufende Daten ohne Anmeldung (wie der System-Monitor): Manifest-Feld `"host": "<name>"` (braucht `"api": 2`). Nicht `native` nehmen, das macht die Kachel zum angedockten Fenster (nicht stapelbar). `StateFor(..., forSettings: true)` liefert dann `null`, sonst baut sich der Inspektor bei jeder Messung neu auf. Messungen nur, solange `StateFor` abgefragt wird (Vorbild `SystemMonitor`).
   - `TrayApp` dafür nicht anfassen. Details: `docs/WIDGETS.md#host-funktionen`.

## Widget-Origins und Sicherheit (nicht aufweichen)

- Jeder Widget-Typ läuft auf `https://<typ>.widgets.xeneon.example`, Shell und Einstellungen auf `https://deck.xeneon.example`.
- Widget-Dateien liefert `WidgetCatalog.ResolveFile` über `WebResourceRequested` aus. Die Widget-Origins werden bewusst nicht per `SetVirtualHostNameToFolderMapping` auf einen Ordner gelegt. Unter einer Widget-Origin sind nur `/shared/*` und `/widgets/<eigener typ>/*` erreichbar. Sonst könnte ein Widget fremden Code unter fremder Origin laden und an dessen Daten kommen.
- Die alte gemeinsame Origin `widgets.xeneon.example` liefert nur noch `/shared/migrate.html`.
- Wer mit wem spricht:
  - `deck.js` und `migrate.html` sprechen nur mit dem obersten Fenster auf `https://deck.xeneon.example` (`window.parent === window.top`, `ancestorOrigins[0]`).
  - Die Shell nimmt Nachrichten einer Kachel nur aus deren iframe und von `originOf(typ)` an.
  - Der Host nimmt nur Nachrichten von `deck.xeneon.example` an.
- Widgets greifen nie direkt auf `parent`, `chrome.webview` oder die Shell zu, alles läuft über `deck.js`.
- Die Domain steht an drei Stellen und muss gleich bleiben: `WidgetCatalog.Domain`, `WIDGET_DOMAIN` in `web/shell/index.html` und `iconUrl` in `web/settings/settings.js`. Ein Unit-Test prüft das.
- Widget-API-Version: `WidgetCatalog.ApiVersion` und `API_VERSION` in `deck.js` gemeinsam erhöhen, wenn Widgets etwas Neues voraussetzen können (neue `Deck.*`-Funktion, neues Manifest-Feld mit Wirkung). Widgets verlangen sie mit `"api"` im Manifest.
- Neue Speicherorte, die beim Umzug zugeordnet werden müssen (alte gemeinsame Schlüssel), stehen in `LEGACY_KEYS`/`LEGACY_PREFIXES` in `web/shell/index.html`.

## Konventionen

- Sprache: Oberfläche, Doku und Kommentare auf Deutsch. In Code-Kommentaren werden Umlaute als ae/oe/ue/ss geschrieben, in UI-Texten und Markdown echte Umlaute.
- JavaScript ohne Build-Schritt, ohne Abhängigkeiten, ohne Framework. Modernes JavaScript ist erlaubt (`const`/`let`, Pfeilfunktionen, `async`/`await`, Optional Chaining, ES-Module), WebView2 ist immer ein aktuelles Chromium. Neuer Code nutzt es. Bestehenden ES5-Code (`deck.js`, Shell, Einstellungen, Widgets) nicht nur deshalb umschreiben; in einer Datei den vorhandenen Stil beibehalten. Klassische Skripte ohne Module in eine IIFE mit `'use strict'` packen.
- C#: `internal sealed`, Nullable an, `System.Text.Json.Nodes` für Konfiguration und Nachrichten. Konfiguration nur über `ConfigStore` lesen (`Widgets`, `Gap`, `Grid`, `Setting`, `TileOf`).
- Manifeste kommen aus `WidgetCatalog.Manifests` (zwischengespeichert, `Invalidate()` liest neu). Nur lesen; wer sie in eine Nachricht hängt, nimmt `.DeepClone()`.
- Tokens und Secrets nur über `SecureStore` (DPAPI) auf die Platte schreiben.
- Neue Nachrichtentypen in `docs/ARCHITECTURE.md` nachtragen. Neue Dateien in die Dateitabellen dort.
- Lädt `WidgetCatalog.Scan` ein Widget nicht, immer einen `Problem` mit verständlichem deutschem Grund und einem Lösungshinweis anlegen. Die Einstellungen zeigen ihn dem Nutzer, nicht nur das Log.
- Deutsche Doku hat eine englische Fassung (`README.en.md`, `docs/WIDGETS.en.md`): beide aktualisieren.
- Fehler nie bis zum Nutzer durchreichen: abfangen und mit `Log.Write` protokollieren. Unbeobachtete Task-Fehler landen über `TaskScheduler.UnobservedTaskException` im Log. `async void` nur in Event-Handlern mit eigenem `try/catch`.
- Testbarkeit: Pfade, die Tests ändern müssen, sind einstellbar (`new ConfigStore(file)`, `WidgetCatalog.UserDir`). Tests dürfen nie die echte Konfiguration, `%APPDATA%\XeneonDeck` oder das echte WebView2-Profil anfassen.
- Bei Text-Ersetzungen per Node-Skript gehen Backslashes leicht verloren (Windows-Pfade in Markdown). Solche Stellen lieber mit dem Edit-Werkzeug ändern und danach per grep prüfen.
