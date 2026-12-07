# Xeneon Deck – Hinweise für Claude

Windows-App (C#/.NET 10, WinForms + WebView2), die HTML-Widgets auf dem Corsair Xeneon Edge (2560×720, Touch) zeigt. GitHub-Repo ist öffentlich und hat bewusst (noch) keine Lizenz.

## Doku: jede Information an genau einer Stelle

| Thema | Einzige Quelle |
|---|---|
| Aufbau, Ordner und Dateien, Origins und Sicherheit, Nachrichten, Konfiguration | `docs/ARCHITECTURE.md` |
| Widgets entwickeln: Manifest, Eigenschaften, `Deck.*`, Host-Funktionen, Checkliste | `docs/WIDGETS.md` |
| Gestaltung: Mindestgrößen, jede Kachelgröße (anordnen → weglassen → blättern), Einstellungsseite | `docs/DESIGN.md` |
| Bedienung, Installieren, Bauen und Prüfen (Befehle) | `README.md` |

- Vor Arbeiten an einem Bereich die passende Datei lesen. Neue Fakten dort eintragen, anderswo (auch in Code-Kommentaren und in dieser Datei) nur verlinken, nicht wiederholen.
- Diese Datei enthält nur Arbeitsanweisungen für Claude.
- Deutsche Doku hat eine englische Fassung (`README.en.md`, `docs/WIDGETS.en.md`, `docs/DESIGN.en.md`): beide aktualisieren. `ARCHITECTURE.md` gibt es nur auf Deutsch.
- Neue Nachrichtentypen und neue Dateien in `docs/ARCHITECTURE.md` nachtragen.

## Bauen, Starten, Prüfen

- Läuft die App gerade (meist der Fall), ist die Debug-EXE in `bin\` gesperrt. Dann alles mit `-c Release` bauen und testen, nicht die App beenden.
- Nach jeder Änderung die vier Prüfschritte aus `README.md` (Abschnitt „Starten“) in dieser Reihenfolge, jeweils mit `-c Release`. Schritt 4 (WebView2-Test) bei Änderungen an Shell, `deck.js`, Widgets mit Layout-Logik, Origins, Umzug, Auslieferung oder Einstellungen; mit `timeout 300` starten.
- WebView2-Test (`tests/XeneonDeck.WebTests`):
  - Neue Abläufe dort als `Check(...)` ergänzen, auch für die Einstellungsseite (Abschnitt 7 spielt den Host-Zustand nach).
  - `confirm()`/`alert()` brauchen `AreDefaultScriptDialogsEnabled = false` plus `ScriptDialogOpening`, sonst hängt der Test; nach 3 Minuten bricht er ab.
  - Kacheln auf einer unsichtbaren Seite bekommen keine `ResizeObserver`-Aufrufe (Chromium drosselt). Nach Größenänderungen dort selbst ein Ereignis auslösen, z. B. neue Host-Daten.
  - Ein Headless-Browser ist auf dem Rechner nicht vorhanden.
- Aussehen prüfen: `dotnet run --project tests/XeneonDeck.WebTests -c Release -- --screenshots <ordner im Scratchpad>`. Legt PNGs der Einstellungen und des System-Monitors in mehreren Größen an (`Screenshots.cs`). Nach Änderungen an `web/settings/` oder an Widget-Layouts die Bilder ansehen, statt blind zu gestalten.
- Sicherheitsprüfungen (Origin-Checks, Pfade) einmal absichtlich kaputt machen und schauen, ob der Test anschlägt. Danach den Originalzustand wiederherstellen.
- Release-Tags (`vX.Y.Z`) nur setzen, wenn der Nutzer eine Version veröffentlichen will. Die Version kommt aus dem Tag, nicht aus der csproj.
- Verhalten auf dem Gerät (Touch, Fokus, Maus-Sperre, angedockte Fenster, Twitch-Einbettung, Discord, Blättern) lässt sich hier nicht prüfen. Nach Änderungen daran sagen, was der Nutzer auf dem Edge testen soll.

## Widgets

- Für den Nutzer selbst: `./tools/new-widget.ps1 -Type <typ> -Name "<Name>" -User` (Ziel `%APPDATA%\XeneonDeck\widgets\<typ>\`, Quellcode bleibt unberührt). Ohne `-User` wird es ein mitgeliefertes Widget in `web/widgets/<typ>/`.
- Regeln: `docs/WIDGETS.md` (inkl. Checkliste am Ende) und `docs/DESIGN.md`. Neue Manifest-Felder oder Eigenschafts-Typen auch in `web/shared/widget.schema.json`.
- Windows-Funktionen, OAuth mit Secret, laufende Host-Daten: neue `IHostIntegration` nach `docs/WIDGETS.md#host-funktionen`. Für Datenquellen das Manifest-Feld `host` nehmen, nicht `native` (das macht die Kachel zum angedockten Fenster). `TrayApp` dafür nicht anfassen.

## Sicherheit (nicht aufweichen)

Origins, Auslieferung der Widget-Dateien und wer mit wem spricht: `docs/ARCHITECTURE.md`. Diese Prüfungen nie lockern. Widgets greifen nie direkt auf `parent`, `chrome.webview` oder die Shell zu, alles läuft über `deck.js`. Die Widget-API-Version (`WidgetCatalog.ApiVersion` und `API_VERSION` in `deck.js`) gemeinsam erhöhen, wenn Widgets etwas Neues voraussetzen können. Eine Version, die noch nicht veröffentlicht ist, darf weiter wachsen.

## Konventionen

- Sprache: Oberfläche, Doku und Kommentare auf Deutsch. In Code-Kommentaren werden Umlaute als ae/oe/ue/ss geschrieben, in UI-Texten und Markdown echte Umlaute.
- JavaScript ohne Build-Schritt, ohne Abhängigkeiten, ohne Framework.
  - Modernes JavaScript ist erlaubt (`const`/`let`, Pfeilfunktionen, `async`/`await`, Optional Chaining, ES-Module). Neuer Code nutzt es.
  - Bestehenden ES5-Code nicht nur deshalb umschreiben; in einer Datei den vorhandenen Stil beibehalten.
  - Klassische Skripte ohne Module in eine IIFE mit `'use strict'` packen.
  - Gemeinsames Verhalten (z. B. Blättern: `Deck.pager`) gehört in `deck.js` oder `widget.css`, nicht kopiert in einzelne Widgets.
- C#: `internal sealed`, Nullable an, `System.Text.Json.Nodes` für Konfiguration und Nachrichten.
  - Konfiguration nur über `ConfigStore` lesen (`Widgets`, `Gap`, `Grid`, `Setting`, `TileOf`).
  - Manifeste kommen aus `WidgetCatalog.Manifests` (zwischengespeichert, `Invalidate()` liest neu). Nur lesen; wer sie in eine Nachricht hängt, nimmt `.DeepClone()`.
  - Tokens und Secrets nur über `SecureStore` (DPAPI) auf die Platte schreiben.
- Lädt `WidgetCatalog.Scan` ein Widget nicht, immer einen `Problem` mit verständlichem deutschem Grund und einem Lösungshinweis anlegen. Die Einstellungen zeigen ihn dem Nutzer, nicht nur das Log.
- Fehler nie bis zum Nutzer durchreichen: abfangen und mit `Log.Write` protokollieren. Unbeobachtete Task-Fehler landen über `TaskScheduler.UnobservedTaskException` im Log. `async void` nur in Event-Handlern mit eigenem `try/catch`.
- Testbarkeit: Pfade, die Tests ändern müssen, sind einstellbar (`new ConfigStore(file)`, `WidgetCatalog.UserDir`). Tests dürfen nie die echte Konfiguration, `%APPDATA%\XeneonDeck` oder das echte WebView2-Profil anfassen.
- Bei Text-Ersetzungen per Node-Skript gehen Backslashes leicht verloren (Windows-Pfade in Markdown, Regex). Solche Stellen lieber mit dem Edit-Werkzeug ändern und danach per grep prüfen.
