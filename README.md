# Xeneon Deck

*Deutsch · [English](README.en.md)*

Eigene Widget-Oberfläche für den Corsair Xeneon Edge, ohne iCUE. Eine kleine Windows-App (C#/.NET 10, WinForms + WebView2) legt ein randloses Fenster auf das Edge. Darin laufen HTML-Widgets.

- **Nur Touch:** Die echte Maus wird vom Edge ferngehalten und gleitet an der Kante entlang. Touch und Stift funktionieren normal.
- **Kein Fokus-Klau:** Antippen aktiviert das Fenster nicht. Spiele und Programme auf dem Hauptmonitor bleiben im Vordergrund.
- **Virtual Stream Deck als Widget:** Die App findet das Fenster des Virtual Stream Deck (Elgato-App), setzt es automatisch in seine Kachel und verhindert, dass es beim Antippen den Fokus nimmt.
- **Windows-Hintergrund:** Standardmäßig ist der Desktophintergrund des Edge der Hintergrund, mit Abdunkeln und Unschärfe. Jedes Widget hat einen Regler „Transparenz“ und einen Glas-Effekt.
- **Volle Browser-Engine:** WebView2/Chromium mit H.264, AAC, VP9 und AV1. Keine iCUE-Regeln für `<head>`, ASCII oder Manifest.

## Installieren

1. Unter **Releases** die neueste `XeneonDeck-<version>-win-x64.zip` herunterladen.
2. Entpacken, z. B. nach `%LOCALAPPDATA%\Programs\XeneonDeck`, und `XeneonDeck.exe` starten. .NET muss nicht installiert sein. Die WebView2-Runtime bringt Windows 11 mit.
3. Für ein Update Xeneon Deck beenden (Tray-Symbol → Beenden) und den Ordner durch den neuen ersetzen. Einstellungen, Anmeldungen und eigene Widgets liegen woanders (`%APPDATA%\XeneonDeck`) und bleiben erhalten.

Weitere Widgets installieren: Einstellungen → **Allgemein → Eigene Widgets → Widget aus ZIP installieren…**

## Aufbau

```
src/XeneonDeck/      C#-Host: Tray, Edge-Fenster, Maus-Sperre, Touch, Fenster andocken, Dienste
web/shell/           Oberfläche auf dem Edge (Widgets als iframes, Seiten, Stapel, Gesten)
web/settings/        Einstellungen (Layout-Editor, Widget-Eigenschaften, Anmeldungen)
web/shared/          deck.js (Widget-API), widget.css, widget.schema.json
web/widgets/         Mitgelieferte Widgets: clock, spotify, weather, twitch, youtube, discord, streamdeck, window, sysmon
templates/widget/    Vorlage für neue Widgets
tools/               new-widget.ps1, check-web.js
tests/               Unit-Tests (XeneonDeck.Tests), WebView2-Test (XeneonDeck.WebTests)
docs/                ARCHITECTURE.md, WIDGETS.md (WIDGETS.en.md)
```

Eigene Widgets liegen außerhalb des Quellcodes in `%APPDATA%\XeneonDeck\widgets\`.

Details zu Aufbau, Konfiguration und Nachrichten: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Starten

```
dotnet run --project src/XeneonDeck
```

Beim Start aus `bin\` heraus wird direkt der Quellordner `web\` benutzt. Jede gespeicherte Änderung an einer HTML-, CSS- oder JS-Datei lädt das Edge automatisch neu (Live-Neuladen).

Fertige Version bauen (braucht die .NET-10-Desktop-Runtime):

```
dotnet publish src/XeneonDeck -c Release -r win-x64 --self-contained false -o publish
```

Prüfen (läuft auch bei jedem Push auf GitHub):

```
node tools/check-web.js                                # Skripte, JSON, widget.json gegen das Schema
dotnet test tests/XeneonDeck.Tests                     # Unit-Tests
dotnet run --project tests/XeneonDeck.WebTests         # Ende-zu-Ende in WebView2 (nur lokal)
```

Läuft die App gerade, ist die Debug-EXE gesperrt: dann mit `-c Release` bauen und testen.

Neue Version veröffentlichen: `git tag v0.2.0 && git push origin v0.2.0`. GitHub baut die ZIP (eigenständige Einzeldatei-EXE plus `web/`) und legt das Release an (`.github/workflows/release.yml`).

Daten: Konfiguration in `%APPDATA%\XeneonDeck\config.json`, WebView-Profil und `log.txt` in `%LOCALAPPDATA%\XeneonDeck\`. Tokens und geheime Einstellungen sind mit Windows-DPAPI verschlüsselt und nur für dasselbe Windows-Konto lesbar.

## Umstieg von iCUE

1. In iCUE die Widget-/Dashboard-Anzeige auf dem Edge abschalten oder iCUE beenden. Sonst liegt das iCUE-Fenster weiter auf dem Edge.
2. Xeneon Deck starten. Das Edge wird automatisch am Format 2560×720 erkannt, sonst in den Einstellungen wählen.
3. Spotify: In den Einstellungen das Spotify-Widget wählen, Client ID und Secret der vorhandenen Spotify-App eintragen und auf **Mit Spotify verbinden** klicken. Die Redirect URI `http://127.0.0.1:8888/callback` ist dieselbe wie beim alten Setup. Alternativ den bisherigen `SPW1.…`-Code unter „Hilfe“ einfügen.
4. **Taskleiste:** In den Einstellungen „Taskleiste auf allen Bildschirmen“ ausschalten. Dann bleibt sie nur auf dem Hauptbildschirm. Das ist dieselbe Einstellung wie in Windows unter *Personalisierung → Taskleiste → Verhalten*.
5. **Touch landet auf dem falschen Bildschirm?** Windows-Suche → „Tablet-PC-Einstellungen“ → *Setup* → Touch dem Edge zuordnen.

## Virtual Stream Deck

iCUE spricht über ein internes, verschlüsseltes Protokoll mit der Stream-Deck-App. Das lässt sich nicht sinnvoll nachbauen. Xeneon Deck holt stattdessen das echte Fenster:

1. In der Elgato Stream Deck App ein **Virtual Stream Deck** anlegen und anzeigen (angeheftet lassen).
2. In Xeneon Deck **+ Widget → Virtual Stream Deck** hinzufügen.
3. Das Fenster wird automatisch mittig in die Kachel gesetzt und dort aus dem Edge-Fenster ausgeschnitten. Touch geht direkt an das Stream Deck.

Erkannt wird das Fenster am Titel (Standard: enthält „Virtual“). Wird es nicht gefunden, listen die Einstellungen alle sichtbaren Fenster der Stream-Deck-App zum Antippen auf, und die Log-Datei enthält die Namen. „Fokus nicht stehlen“ setzt WS_EX_NOACTIVATE auf das Fenster und nimmt das beim Beenden wieder zurück.

Früher gab es dafür „+ Freier Bereich“. Den Button gibt es nicht mehr, weil das Stream-Deck-Widget und „Fenster andocken“ das übernehmen. Vorhandene freie Bereiche in alten Konfigurationen funktionieren weiter und lassen sich entfernen.

## Eigenes Widget

```powershell
./tools/new-widget.ps1 -Type mein-widget -Name "Mein Widget" -User
```

Das legt `%APPDATA%\XeneonDeck\widgets\mein-widget\` aus der Vorlage an (`widget.json`, `index.html`, `icon.svg`). Das Widget erscheint sofort unter **+ Widget**, ohne Neustart und ohne den Quellcode anzufassen, Änderungen werden live neu geladen. Weitergeben: den Ordner als ZIP packen. Installieren: in den Einstellungen unter „Allgemein → Eigene Widgets“. Ohne `-User` landet das Widget in `web/widgets/` und wird mit Xeneon Deck ausgeliefert.

Ein Widget ist eine normale HTML-Seite in einem iframe, jeder Widget-Typ auf seiner eigenen Adresse und damit von den anderen getrennt. Den Einstellungsdialog baut die App aus `widget.json`, die Werte kommen über `Deck.onSettings` an.

Alles Weitere (Manifest, Property-Typen, Widget-API, Regeln für Touch und Transparenz, Host-Funktionen, Checkliste): **[docs/WIDGETS.md](docs/WIDGETS.md)**.

## Auf dem Gerät prüfen

- [ ] Die Maus kommt nicht auf das Edge und gleitet an der Kante entlang.
- [ ] Touch bedient Widgets und das Virtual Stream Deck.
- [ ] Antippen während eines Spiels: Das Spiel behält den Fokus.
- [ ] Win+D: Das Edge-Fenster kommt nach spätestens ~1,5 s zurück.
- [ ] Spotify: Verbinden, Playlists, Lautstärke.

## Seiten

Im Layout-Editor gibt es über der Vorschau die Tabs „Seite 1, Seite 2 …“ und „+ Seite“. Neue Widgets landen auf der gerade gewählten Seite. Per Rechtsklick lässt sich ein Element auf eine andere Seite verschieben. Auf dem Edge wechselst du die Seite mit einer Wischgeste nach links oder rechts, unten blenden dabei kurz Punkte ein. Schieberegler (`setPointerCapture`) und Elemente mit `data-noswipe` lösen kein Wischen aus. Liegt das Virtual Stream Deck auf einer anderen Seite, wird es weggeparkt.

## Twitch

1. In der [Twitch Developer Console](https://dev.twitch.tv/console/apps) eine Anwendung registrieren: Redirect `http://localhost`, Client-Typ **Öffentlich**.
2. In den Einstellungen beim Twitch-Widget die Client ID eintragen und auf „Mit Twitch verbinden“ tippen. Im Standardbrowser öffnet sich twitch.tv/activate, dort den angezeigten Code bestätigen.
3. Der Token liegt verschlüsselt (Windows-DPAPI) in `%APPDATA%\XeneonDeck\twitch.json` und wird automatisch erneuert. Widgets mit `"auth": "twitch"` im Manifest bekommen ihn über `Deck.onHost(d => d.twitch)`.

## Wetter

Daten von [Open-Meteo](https://open-meteo.com), ohne Anmeldung. In den Einstellungen den Ort eintragen, also Stadt oder PLZ. Das Layout passt sich der Kachel an: Bei hohen Kacheln steht alles untereinander, bei 16:9 gibt es Jetzt und 7 Tage oben und die Stunden unten, bei sehr breiten Kacheln drei Spalten. Was in einer kleinen Kachel keinen Platz hat, landet auf eigenen Seiten darunter: Details (gefühlt, Luftfeuchte, Wind, Sonne) mit der Stundenvorhersage darunter, dann die 7 Tage. Dorthin kommt man per Wischen nach oben oder unten oder mit dem Mausrad. Punkte am rechten Rand zeigen, welche Seite gerade zu sehen ist, und lassen sich antippen. Nach 45 s ohne Bedienung springt das Widget zurück zur ersten Seite.

## System-Monitor

CPU (gesamt und je Kern, Takt), Grafikkarte (Last, Speicher, bei NVIDIA auch Temperatur, Leistung, Takt und Lüfter), Arbeitsspeicher, Netzwerk und Laufwerke, mit Verlauf der letzten Minute. Die Bereiche lassen sich einzeln abschalten und verteilen sich automatisch auf die Kachel. Ab einstellbaren Grenzwerten (Last, GPU-Temperatur) wird die Anzeige rot.

Gemessen wird ohne Adminrechte und ohne zusätzliche Treiber: CPU und GPU-Last über die Windows-Leistungsindikatoren wie im Task-Manager, NVIDIA-Werte über NVML aus dem Grafiktreiber (`SystemMonitor.cs`). CPU-Temperaturen gibt es deshalb nicht. Die Messung läuft nur, solange ein System-Monitor im Layout ist, und kostet etwa 8 ms pro Sekunde.

## YouTube und Browser-Widgets

youtube.com lässt sich nicht in einem iframe einbetten. Das YouTube-Widget meldet deshalb per `Deck.browser({ rect, url, mobile, zoom })` eine Fläche, und der Host legt dort ein eigenes WebView2 darüber (`BrowserOverlay.cs`). Steuern lässt es sich mit `Deck.browserCmd('back' | 'forward' | 'reload' | 'home' | <https-URL>)`. Das Fenster liegt auf derselben Seite wie das Widget und wird beim Seitenwechsel ausgeblendet.

Anmelden: In den Einstellungen beim Widget auf „Anmelden“ klicken. Das öffnet ein normales Fenster mit Tastatur im gemeinsamen Profil, Property-Typ `weblogin` mit `url`. Auf dem Edge selbst kann man nicht tippen, weil das Fenster nie den Fokus bekommt.

## Browser-Erweiterungen (z. B. Werbeblocker)

Entpackte Chromium-Erweiterungen kommen je in einen eigenen Unterordner von `%APPDATA%\XeneonDeck\extensions\`, also einen Ordner mit `manifest.json`. Sie werden beim Start ins gemeinsame WebView2-Profil geladen und gelten für alle Widgets, auch für YouTube. Wird ein Ordner gelöscht, entfernt Xeneon Deck die Erweiterung beim nächsten Start wieder. Die eingebauten Microsoft-Erweiterungen bleiben unangetastet.

## Discord

`DiscordService.cs` spricht über die Named Pipe `discord-ipc-N` mit dem laufenden Discord-Client (RPC). Dafür braucht es eine eigene App im [Developer Portal](https://discord.com/developers/applications) mit Redirect `http://localhost`, außerdem Client ID und Client Secret. Bei der ersten Verbindung fragt Discord einmal nach Erlaubnis. Die Tokens liegen verschlüsselt (Windows-DPAPI) in `%APPDATA%\XeneonDeck\discord.json`. Das Widget zeigt den aktuellen Sprachkanal mit Teilnehmern und wer gerade spricht. Bedienen lassen sich Mikro, Taub und Auflegen, und wer einen Teilnehmer antippt, stellt dessen Lautstärke ein (0–200 %) oder schaltet ihn lokal stumm. Im Tab „Kanäle“ stehen die Server mit ihren Sprachkanälen (inkl. wer gerade drin ist); Antippen wechselt den Kanal im laufenden Discord-Client, ohne zweite Anmeldung. „Kanäle“ ist der Standard-Tab; Server lassen sich sortieren (lange drücken → Sortiermodus, dann ziehen). Der Chat-Knopf zeigt den Text-Chat des aktuellen Sprachkanals live an, mit Zähler für neue Nachrichten. Lesen ist möglich, schreiben nicht, denn das kann die RPC-Schnittstelle nicht. Dafür ist einmalig die zusätzliche Berechtigung `messages.read` nötig, die das Widget über „Freigeben“ in Discord anfragt. Die gewährten Berechtigungen merkt sich Xeneon Deck zusammen mit den Tokens.

## Fenster andocken

Das Widget `web/widgets/window/` (Manifest `"native": "window"`) holt mit `WindowDock.cs` ein beliebiges offenes Fenster in die Kachel, zum Beispiel Firefox. Über dem Fenster bleiben 64 px Leiste frei, mit „Lösen“ und „Wechseln“. Das Fenster wird genau auf die Kachel gebracht und über dem Edge gehalten. Versuche, es zu verschieben, werden abgebrochen, und liegt die Kachel auf einer anderen Seite, wird es weggeparkt. Soll ein Video im Vollbild nur die Kachel füllen, setzt man das im Browser selbst, in Firefox über `about:config` → `full-screen-api.ignore-widgets` = `true`. Ohne diese Einstellung lässt Xeneon Deck das Vollbild über das ganze Edge zu. Den Fokus regelt die Maus-Sperre: Bei gesperrter Maus bekommt das Fenster `WS_EX_NOACTIVATE`, ist sie freigegeben, verhält es sich normal und nimmt Tastatureingaben an. In `%LOCALAPPDATA%\XeneonDeck\docks.json` stehen Programm und Fensterklasse, damit das Fenster nach einem Neustart automatisch wieder andockt. Beim Beenden kommt es an seine alte Stelle zurück.

## Widget-Stapel

Mehrere Widgets können sich eine Kachel teilen. Dazu im Layout-Editor per Rechtsklick auf ein Widget „Stapeln auf …“ wählen. Gestapelte Widgets übernehmen Position, Größe und Seite des vorderen Widgets (`"stack": "<id>"` in der Konfiguration). Wer die Kachel verschiebt, verschiebt den ganzen Stapel. Über das Menü oder die Eigenschaften gibt es „Im Stapel nach vorne“ und „Aus Stapel lösen“, am vorderen Widget außerdem „Stapel auflösen“. Wird das vordere Widget entfernt, rückt das nächste nach.

Auf dem Edge wechselt senkrechtes Wischen das Widget, mit der Maus geht es auch per Mausrad. Rechts blenden dabei kurz Punkte ein. Hat ein Widget eigenen scrollbaren Inhalt (Twitch-Liste, Wetter-Seiten), scrollt zuerst dieser Inhalt. Erst am oberen oder unteren Ende wechselt der Stapel, die Prüfung macht `shared/deck.js`. Über Bereichen, die die Berührung selbst schlucken (Twitch-Video, gemeldet per `swipeZone`), erkennt der Host die Geste über Raw Input (`RawTouch.VSwipe`). Widgets mit `"native"` im Manifest (Virtual Stream Deck, Fenster andocken) lassen sich nicht stapeln.
