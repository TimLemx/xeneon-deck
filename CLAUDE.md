# Xeneon Deck – Hinweise für Claude

Windows-App (C#/.NET 10, WinForms + WebView2), die HTML-Widgets auf dem Corsair Xeneon Edge (2560×720, Touch) zeigt. Architektur: `docs/ARCHITECTURE.md`. Widget-Entwicklung: `docs/WIDGETS.md`.

## Bauen und Starten

- `dotnet build src/XeneonDeck`: Läuft die App gerade, ist die EXE in `bin\` gesperrt. Dann mit `-o <scratch-ordner>` bauen, um nur das Kompilieren zu prüfen.
- `dotnet run --project src/XeneonDeck`: Entwicklermodus, benutzt direkt `web/`, Live-Neuladen.
- Es gibt keine automatischen Tests. Verhalten auf dem Gerät (Touch, Fokus, Maus-Sperre, angedockte Fenster) lässt sich hier nicht prüfen. Nach Änderungen daran sagen, was der Nutzer auf dem Edge testen soll.
- JS-Syntax prüfen: `node --check web/shared/deck.js`. Bei Inline-Skripten den `<script>`-Inhalt herausziehen und mit `new Function(...)` prüfen.

## Neues Widget erstellen

1. `./tools/new-widget.ps1 -Type <typ> -Name "<Name>"` (oder `templates/widget/` nach `web/widgets/<typ>/` kopieren und `__NAME__` ersetzen).
2. `widget.json`: Eigenschaften nach `docs/WIDGETS.md`. Immer `transparency` (slider, `invert: true`), `textColor`, `accentColor`, `backgroundColor`. Neue Felder oder Typen auch in `web/shared/widget.schema.json` eintragen.
3. `index.html`: `<html data-deck-theme>`, `/shared/widget.css`, `/shared/deck.js`, Hintergrund als `<div class="deck-bg">`. Einstellungen nur in `Deck.onSettings` lesen.
4. Pflichtregeln: jede Kachelgröße von `minSize` bis 2560×720 (vmin/clamp/ResizeObserver); nur Touch, keine Tastatureingaben im Widget; Knöpfe ≥ 56 px; eigene Ziehbereiche mit `data-noswipe`; Speicher über `Deck.load`/`Deck.save` (localStorage ist für alle Widgets gemeinsam).
5. API-Schlüssel des Nutzers: Eigenschaft `type: "text"` mit `"secret": true` (wird verschlüsselt gespeichert).
6. Braucht das Widget Windows-Funktionen, OAuth mit Secret o. Ä.: neue `IHostIntegration` in `src/XeneonDeck/Integrations/` und in `HostIntegrations.Create` registrieren, Anmelde-Oberfläche als Typ in `web/settings/integrations.js`. `TrayApp` dafür nicht anfassen. Details: `docs/WIDGETS.md#host-funktionen`.

## Konventionen

- Sprache: Oberfläche, Doku und Kommentare auf Deutsch. In Code-Kommentaren werden Umlaute als ae/oe/ue/ss geschrieben, in UI-Texten und Markdown echte Umlaute.
- JavaScript ohne Build-Schritt und ohne Abhängigkeiten: ES5-Stil (`var`, `function`), IIFE mit `'use strict'`, kein Framework.
- C#: `internal sealed`, Nullable an, `System.Text.Json.Nodes` für Konfiguration und Nachrichten. Konfiguration nur über `ConfigStore` lesen (`Widgets`, `Gap`, `Grid`, `Setting`, `TileOf`).
- `TrayApp.Manifests()` ist zwischengespeichert. Nur lesen; wer sie in eine Nachricht hängt, nimmt `.DeepClone()`.
- Widgets laufen auf der eigenen Origin `https://widgets.xeneon.example`, Shell und Einstellungen auf `https://deck.xeneon.example`. Widgets nie direkt auf `parent`, `chrome.webview` oder `location.origin` der Shell zugreifen lassen, alles läuft über `deck.js`.
- Tokens und Secrets nur über `SecureStore` (DPAPI) auf die Platte schreiben.
- Neue Nachrichtentypen in `docs/ARCHITECTURE.md` nachtragen. Deutsche Doku hat eine englische Fassung (`README.en.md`, `docs/WIDGETS.en.md`): beide aktualisieren.
- Testen ohne Gerät: Ein kleines WinForms-Programm mit WebView2 (Fenster außerhalb des Bildschirms), das beide virtuellen Hosts auf `web/` abbildet, die Host-Nachrichten nachspielt und per `ExecuteScriptAsync` / `CoreWebView2Frame` prüft, hat sich bewährt. Ein Headless-Browser ist auf dem Rechner nicht vorhanden.
- Fehler nie bis zum Nutzer durchreichen: abfangen und mit `Log.Write` protokollieren.
