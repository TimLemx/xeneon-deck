# Xeneon Deck – Hinweise für Claude

Windows-App (C#/.NET 10, WinForms + WebView2), die HTML-Widgets auf dem Corsair Xeneon Edge (2560×720, Touch) zeigt. GitHub-Repo ist öffentlich und hat bewusst (noch) keine Lizenz.

## Doku: jede Information an genau einer Stelle

| Thema | Einzige Quelle |
|---|---|
| Aufbau, Ordner und Dateien, Origins und Sicherheit, Nachrichten, Konfiguration | `docs/ARCHITECTURE.md` |
| Widgets entwickeln: Manifest, Eigenschaften, `Deck.*`, Host-Funktionen, Checkliste | `docs/WIDGETS.md` |
| Gestaltung: Mindestgrößen, jede Kachelgröße (anordnen → weglassen → blättern), Einstellungsseite | `docs/DESIGN.md` |
| Bedienung, Installieren | `README.md` |
| Aus dem Quellcode starten, Prüfen (Befehle), Test auf dem Gerät, Release veröffentlichen | `docs/DEVELOPMENT.md` |

- Vor Arbeiten an einem Bereich die passende Datei lesen. Neue Fakten dort eintragen, anderswo (auch in Code-Kommentaren und in dieser Datei) nur verlinken, nicht wiederholen.
- Diese Datei enthält nur Arbeitsanweisungen für Claude.
- Die gesamte Doku (`README.md`, `docs/*.md`) ist auf Englisch, ohne deutsche Fassung.
- Neue Nachrichtentypen und neue Dateien in `docs/ARCHITECTURE.md` nachtragen.

## Bauen, Starten, Prüfen

- Läuft die App gerade (meist der Fall), ist die Debug-EXE in `bin\` gesperrt. Dann alles mit `-c Release` bauen und testen, nicht die App beenden.
- Nach jeder Änderung die vier Prüfschritte aus `docs/DEVELOPMENT.md` (Abschnitt „Checks“) in dieser Reihenfolge, jeweils mit `-c Release`. Schritt 4 (WebView2-Test) bei Änderungen an Shell, `deck.js`, Widgets mit Layout-Logik, Origins, Auslieferung oder Einstellungen; mit `timeout 300` starten.
- WebView2-Test (`tests/XeneonDeck.WebTests`):
  - Neue Abläufe dort als `Check(...)` ergänzen, auch für die Einstellungsseite (Abschnitt 4 spielt den Host-Zustand nach).
  - Den Test nur über Wege steuern, die es auch im Betrieb gibt (Host-Nachrichten, Konfiguration, DOM, Ersatz-`fetch`), nie über globale Funktionen eines Widgets: Widget-Code liegt in einer IIFE.
  - `confirm()`/`alert()` brauchen `AreDefaultScriptDialogsEnabled = false` plus `ScriptDialogOpening`, sonst hängt der Test; nach 3 Minuten bricht er ab.
  - Kacheln auf einer unsichtbaren Seite bekommen keine `ResizeObserver`-Aufrufe (Chromium drosselt). Nach Größenänderungen dort selbst ein Ereignis auslösen, z. B. neue Host-Daten.
  - Ein Headless-Browser ist auf dem Rechner nicht vorhanden.
- Keine Screenshots zum Prüfen des Aussehens anlegen oder ansehen, der Nutzer prüft das Aussehen selbst.
- Sicherheitsprüfungen (Origin-Checks, Pfade) einmal absichtlich kaputt machen und schauen, ob der Test anschlägt. Danach den Originalzustand wiederherstellen.
- Release-Tags (`vX.Y.Z`) nur setzen, wenn der Nutzer eine Version veröffentlichen will. Die Version kommt aus dem Tag, nicht aus der csproj.
- Verhalten auf dem Gerät (Touch, Fokus, Maus-Sperre, angedockte Fenster, Twitch-Einbettung, Discord, Blättern) lässt sich hier nicht prüfen. Nach Änderungen daran sagen, was der Nutzer auf dem Edge testen soll.

## Widgets

- Für den Nutzer selbst: `./tools/new-widget.ps1 -Type <typ> -Name "<Name>" -User` (Ziel `%APPDATA%\XeneonDeck\widgets\<typ>\`, Quellcode bleibt unberührt). Ohne `-User` wird es ein mitgeliefertes Widget in `web/widgets/<typ>/`.
- Regeln: `docs/WIDGETS.md` (inkl. Checkliste am Ende) und `docs/DESIGN.md`. Neue Manifest-Felder oder Eigenschafts-Typen auch in `web/shared/widget.schema.json`.
- Gestaltung nur mit den Tokens aus `widget.css` (`docs/DESIGN.md#tokens`). Meldet `tools/check-web.js` einen Verstoß, den Code anpassen, nicht die Prüfung lockern. `/* design-ausnahme: … */` nur für Abbilder echter Dinge (Wettersymbole, Temperaturskala, Schallplatte, Spotify-Cover), nie für Markenfarben oder zu kleine Schrift. Fehlt ein Token, ihn in `widget.css` ergänzen.
- Neue Regel (Gestaltung, Code-Aufbau)? Wenn sie sich maschinell prüfen lässt, als Prüfung in `tools/check-web.js` oder als Unit-Test ergänzen, nicht nur in die Doku schreiben.
- Windows-Funktionen, OAuth mit Secret, laufende Host-Daten: neue `IHostIntegration` nach `docs/WIDGETS.md#host-integrations`. Für Datenquellen das Manifest-Feld `host` nehmen, nicht `native` (das macht die Kachel zum angedockten Fenster). `TrayApp` kennt keine einzelne Integration, auch nicht für `native` (Stream Deck, Fenster): Platzierung über `Place`/`SwipeZones`/`MoveTile`, siehe `docs/ARCHITECTURE.md#rules-for-the-code-structure`.

## Sicherheit (nicht aufweichen)

Origins, Auslieferung der Widget-Dateien und wer mit wem spricht: `docs/ARCHITECTURE.md`. Diese Prüfungen nie lockern. Widgets greifen nie direkt auf `parent`, `chrome.webview` oder die Shell zu, alles läuft über `deck.js`. Die Widget-API-Version (`WidgetCatalog.ApiVersion` und `API_VERSION` in `deck.js`) gemeinsam erhöhen, wenn Widgets etwas Neues voraussetzen können. Eine Version, die noch nicht veröffentlicht ist, darf weiter wachsen.

## Konventionen

- Sprache: Oberfläche und Code-Kommentare auf Deutsch, Doku auf Englisch. In Code-Kommentaren werden Umlaute als ae/oe/ue/ss geschrieben, in UI-Texten und Markdown echte Umlaute.
- JavaScript ohne Build-Schritt, ohne Abhängigkeiten, ohne Framework.
  - Modernes JavaScript ist erlaubt (`const`/`let`, Pfeilfunktionen, `async`/`await`, Optional Chaining, ES-Module). Neuer Code nutzt es.
  - Bestehenden ES5-Code nicht nur deshalb umschreiben; in einer Datei den vorhandenen Stil beibehalten.
  - Klassische Skripte ohne Module in eine IIFE mit `'use strict'` packen.
  - Gemeinsames Verhalten (z. B. Blättern: `Deck.pager`) gehört in `deck.js` oder `widget.css`, nicht kopiert in einzelne Widgets.
- C#: `internal sealed`, Nullable an, `System.Text.Json.Nodes` für Konfiguration und Nachrichten.
  - Konfiguration nur über `ConfigStore` lesen (`Widgets`, `Gap`, `Grid`, `Setting`, `TileOf`) und ändern (`Update` im Host, `Replace` für `saveConfig`). Altlasten im Format in `ConfigStore.Normalize` bereinigen, keine weiteren Migrationspfade anlegen.
  - JSON lesen nur mit den Helfern aus `Json.cs` (`Str`, `Bool`, `Num`, `Int`, `Rect`), keine eigenen Kopien davon.
  - Eine Klasse pro Aufgabe, eine Datei pro Klasse. Wächst eine Klasse über etwa 500 Zeilen, hat sie zu viele Aufgaben: in eigene Klassen aufteilen, nicht per `partial` auf Dateien verteilen. Jede Datei liegt im Ordner ihres Bereichs, der Namespace folgt dem Ordner (`Edge/` → `XeneonDeck.Edge`, `Integrations/Discord/` → `XeneonDeck.Integrations.Discord`, Übersicht in `docs/ARCHITECTURE.md#host-srcxeneondeck`). Neue Dateien gleich am richtigen Ort anlegen, nie direkt unter `src/XeneonDeck/`. Kleine Records oder Ausnahmen, die nur zu einer Klasse gehören, dürfen in deren Datei bleiben.
  - JavaScript ebenso: Wächst ein Widget oder die Einstellungsseite über etwa 500 Zeilen, aufteilen (Widgets in ES-Module, Einstellungen in Fabrik-Dateien mit gemeinsamem `api`, siehe `docs/ARCHITECTURE.md#web-web`).
  - Manifeste kommen aus `WidgetCatalog.Manifests` (zwischengespeichert, `Invalidate()` liest neu). Nur lesen; wer sie in eine Nachricht hängt, nimmt `.DeepClone()`.
  - Tokens und Secrets nur über `SecureStore` (DPAPI) auf die Platte schreiben.
- Lädt `WidgetCatalog.Scan` ein Widget nicht, immer einen `Problem` mit verständlichem deutschem Grund und einem Lösungshinweis anlegen. Die Einstellungen zeigen ihn dem Nutzer, nicht nur das Log.
- Fehler nie bis zum Nutzer durchreichen: abfangen und mit `Log.Write` protokollieren. Unbeobachtete Task-Fehler landen über `TaskScheduler.UnobservedTaskException` im Log. `async void` nur in Event-Handlern mit eigenem `try/catch`.
- Testbarkeit: Pfade, die Tests ändern müssen, sind einstellbar (`new ConfigStore(file)`, `WidgetCatalog.UserDir`). Tests dürfen nie die echte Konfiguration, `%APPDATA%\XeneonDeck` oder das echte WebView2-Profil anfassen.
- Aufräumen gehört zur Änderung: ungenutzten Code, alte Migrationen und überholte Doku-Stellen im selben Zug entfernen (`git grep` nach dem alten Namen).
- Bei Text-Ersetzungen per Node-Skript gehen Backslashes leicht verloren (Windows-Pfade in Markdown, Regex). Solche Stellen lieber mit dem Edit-Werkzeug ändern und danach per grep prüfen.
