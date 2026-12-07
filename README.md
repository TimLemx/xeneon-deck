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

## Dokumentation

| Datei | Inhalt |
|---|---|
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Aufbau der App, Ordner und Dateien, Origins und Sicherheit, Nachrichten, Konfiguration |
| [docs/WIDGETS.md](docs/WIDGETS.md) | Widgets entwickeln: Manifest, Eigenschaften, Widget-API, Host-Funktionen |
| [docs/DESIGN.md](docs/DESIGN.md) | Gestaltung: Mindestgrößen auf dem Edge, Verhalten bei jeder Kachelgröße, Blättern, Einstellungsseite |

Jede Information steht an genau einer dieser Stellen, die anderen verweisen darauf.

## Starten

```
dotnet run --project src/XeneonDeck
```

Beim Start aus `bin\` heraus wird direkt der Quellordner `web\` benutzt. Jede gespeicherte Änderung an einer HTML-, CSS- oder JS-Datei lädt das Edge automatisch neu (Live-Neuladen).

Fertige Version bauen (braucht die .NET-10-Desktop-Runtime):

```
dotnet publish src/XeneonDeck -c Release -r win-x64 --self-contained false -o publish
```

Prüfen, in dieser Reihenfolge (1–3 laufen auch bei jedem Push auf GitHub):

```
node tools/check-web.js                                # 1. Skripte, JSON, widget.json gegen das Schema
dotnet build XeneonDeck.sln -warnaserror               # 2. Bauen wie die CI
dotnet test tests/XeneonDeck.Tests                     # 3. Unit-Tests
dotnet run --project tests/XeneonDeck.WebTests         # 4. Ende-zu-Ende in WebView2 (nur lokal), Rückgabe = Anzahl Fehler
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

Im Layout-Editor gibt es über der Vorschau die Tabs „Seite 1, Seite 2 …“ und „+ Seite“. Neue Widgets landen auf der gerade gewählten Seite. Per Rechtsklick lässt sich ein Element auf eine andere Seite verschieben. Auf dem Edge wechselst du die Seite mit einer Wischgeste nach links oder rechts, unten blenden dabei kurz Punkte ein. Liegt das Virtual Stream Deck auf einer anderen Seite, wird es weggeparkt.

## Twitch

1. In der [Twitch Developer Console](https://dev.twitch.tv/console/apps) eine Anwendung registrieren: Redirect `http://localhost`, Client-Typ **Öffentlich**.
2. In den Einstellungen beim Twitch-Widget die Client ID eintragen und auf „Mit Twitch verbinden“ tippen. Im Standardbrowser öffnet sich twitch.tv/activate, dort den angezeigten Code bestätigen.
3. Der Token liegt verschlüsselt (Windows-DPAPI) in `%APPDATA%\XeneonDeck\twitch.json` und wird automatisch erneuert. Widgets mit `"auth": "twitch"` im Manifest bekommen ihn über `Deck.onHost(d => d.twitch)`.

## Wetter

Daten von [Open-Meteo](https://open-meteo.com), ohne Anmeldung. In den Einstellungen den Ort eintragen, also Stadt oder PLZ. Das Layout passt sich der Kachel an: Bei hohen Kacheln steht alles untereinander, bei 16:9 gibt es Jetzt und 7 Tage oben und die Stunden unten, bei sehr breiten Kacheln drei Spalten. Was in einer kleinen Kachel keinen Platz hat, landet auf eigenen Seiten darunter: Details (gefühlt, Luftfeuchte, Wind, Sonne) mit der Stundenvorhersage darunter, dann die 7 Tage. Dorthin kommt man per Wischen nach oben oder unten, wie in [DESIGN.md](docs/DESIGN.md#blättern) beschrieben.

## Kalender

Termine als Liste und, wenn Platz ist, mit Monatsübersicht. Antippen zeigt Details. Verbinden: in den Einstellungen das Kalender-Widget wählen → **Kalender verbinden**. Die Einstellungen erklären die Schritte für den gewählten Anbieter.

| Anbieter | Weg |
|---|---|
| **Apple iCloud** (iPhone-Kalender) | Apple-ID und ein **app-spezifisches Passwort** (account.apple.com → Anmelden und Sicherheit). Nicht das normale Passwort. |
| **Apple iCloud ohne Passwort** | Öffentlicher Link eines einzelnen Kalenders (iPhone: Kalender → ⓘ → „Öffentlicher Kalender“) |
| **Google** | „Privatadresse im iCal-Format“ des Kalenders (Google Kalender → Einstellungen → Kalender → Kalender integrieren) |
| **Microsoft / Outlook** (auch der Kalender in Windows) | Kalender in Outlook im Web veröffentlichen und den ICS-Link eintragen |
| **Andere CalDAV-Server** (Nextcloud, Posteo, mailbox.org, GMX, web.de, Fastmail …) | Server-Adresse, Benutzer, Passwort |
| **ICS-Abos** (Feiertage, Müllabfuhr, Vereine …) | Adresse des Abos |

Sicherheit: Xeneon Deck liest nur, es ändert nichts im Kalender. Der Code kann gar keine schreibenden Anfragen schicken. Ein app-spezifisches Apple-Passwort erlaubt bei Apple grundsätzlich auch Mail und Kontakte (nicht aber Apple-ID, Fotos oder iCloud Drive). Xeneon Deck schickt es deshalb nur an Apples Kalender-Server (`caldav.icloud.com`). Wer gar kein Passwort hergeben will, nimmt den öffentlichen Link: Der zeigt nur diesen einen Kalender, ist aber für jeden lesbar, der ihn kennt. Passwörter und Kalender-Links liegen verschlüsselt (Windows-DPAPI) in `%APPDATA%\XeneonDeck\calendar.json` und gehen nur per HTTPS an den Anbieter, nie an Widgets. Das app-spezifische Passwort lässt sich bei Apple jederzeit widerrufen. Die Windows-Kalender-App selbst kann eine fremde App nicht auslesen. Ihre Konten (Microsoft, Google, iCloud) lassen sich hier aber direkt verbinden. Technik: [WIDGETS.md](docs/WIDGETS.md#kalender-datenformat).

## System-Monitor

CPU (gesamt und je Kern, Takt), Grafikkarte (Last, Speicher, bei NVIDIA auch Temperatur, Leistung, Takt und Lüfter), Arbeitsspeicher, Netzwerk und Laufwerke, mit Verlauf der letzten Minute. Unter „Bereiche“ wählst du, was angezeigt wird und in welcher Reihenfolge. Die Bereiche füllen die Kachel ohne Lücken. Ist sie zu klein, verteilen sie sich auf Seiten. Ab einstellbaren Grenzwerten (Last, GPU-Temperatur) wird die Anzeige rot.

CPU-Temperaturen gibt es nicht: Windows liefert sie nur über Treiber mit Adminrechten. Wie und wie oft gemessen wird: [WIDGETS.md](docs/WIDGETS.md#system-monitor-datenformat).

## YouTube und Browser-Widgets

youtube.com lässt sich nicht in einem iframe einbetten. Das YouTube-Widget meldet deshalb per `Deck.browser({ rect, url, mobile, zoom })` eine Fläche, und der Host legt dort ein eigenes WebView2 darüber (`BrowserOverlay.cs`). Steuern lässt es sich mit `Deck.browserCmd('back' | 'forward' | 'reload' | 'home' | <https-URL>)`. Das Fenster liegt auf derselben Seite wie das Widget und wird beim Seitenwechsel ausgeblendet.

Anmelden: In den Einstellungen beim Widget auf „Anmelden“ klicken. Das öffnet ein normales Fenster mit Tastatur im gemeinsamen Profil, Property-Typ `weblogin` mit `url`. Auf dem Edge selbst kann man nicht tippen, weil das Fenster nie den Fokus bekommt.

## Browser-Erweiterungen (z. B. Werbeblocker)

Entpackte Chromium-Erweiterungen kommen je in einen eigenen Unterordner von `%APPDATA%\XeneonDeck\extensions\`, also einen Ordner mit `manifest.json`. Sie werden beim Start ins gemeinsame WebView2-Profil geladen und gelten für alle Widgets, auch für YouTube. Wird ein Ordner gelöscht, entfernt Xeneon Deck die Erweiterung beim nächsten Start wieder. Die eingebauten Microsoft-Erweiterungen bleiben unangetastet.

## Discord

`DiscordService.cs` spricht über die Named Pipe `discord-ipc-N` mit dem laufenden Discord-Client (RPC). Dafür braucht es eine eigene App im [Developer Portal](https://discord.com/developers/applications) mit Redirect `http://localhost`, außerdem Client ID und Client Secret. Bei der ersten Verbindung fragt Discord einmal nach Erlaubnis. Die Tokens liegen verschlüsselt (Windows-DPAPI) in `%APPDATA%\XeneonDeck\discord.json`. Das Widget zeigt den aktuellen Sprachkanal mit Teilnehmern und wer gerade spricht. Bedienen lassen sich Mikro, Taub und Auflegen, und wer einen Teilnehmer antippt, stellt dessen Lautstärke ein (0–200 %) oder schaltet ihn lokal stumm. Im Tab „Kanäle“ stehen die Server mit ihren Sprachkanälen (inkl. wer gerade drin ist); Antippen wechselt den Kanal im laufenden Discord-Client, ohne zweite Anmeldung. „Kanäle“ ist der Standard-Tab; Server lassen sich sortieren (lange drücken → Sortiermodus, dann ziehen). Der Chat-Knopf zeigt den Text-Chat des aktuellen Sprachkanals live an, mit Zähler für neue Nachrichten. Lesen ist möglich, schreiben nicht, denn das kann die RPC-Schnittstelle nicht. Dafür ist einmalig die zusätzliche Berechtigung `messages.read` nötig, die das Widget über „Freigeben“ in Discord anfragt. Die gewährten Berechtigungen merkt sich Xeneon Deck zusammen mit den Tokens. Links im Chat lassen sich antippen und öffnen sich im Standardbrowser am PC; Links in Spoilern erst nach dem Aufdecken. Bilder im Chat zeigt Antippen groß; wischen oder die Pfeile blättern zum nächsten. Nachrichten erscheinen so formatiert, wie Discord sie zerlegt (`content_parsed`: Rollen in ihrer Farbe, Kanalnamen, Emojis, Code), Nachrichten blockierter Personen sind zugeklappt. Neben dem Servernamen steht der Ping zum Sprachserver (grün, gelb, rot). Beim Beitreten über das Widget zeigt auch Discord den Kanal an, ein laufender Stream ist dort einen Klick entfernt; ob jemand streamt, liefert RPC nicht. Im Widget eingestellte Lautstärken pro Person merkt sich Xeneon Deck und setzt sie erneut, falls Discord sie nach einer Trennung zurückgesetzt hat. Wer sie in Discord selbst ändert, überschreibt den gemerkten Wert.

Unter den Sprachkanälen stehen die Textkanäle des Servers. Ein Punkt markiert neue Nachrichten, ein rotes „@“ eine Erwähnung. Antippen holt Discord am PC nach vorn und öffnet dort den Kanal. Den Lesestand aus Discord liefert RPC nicht: Als gelesen gilt, was beim ersten Laden schon da war, was im Widget angetippt wurde, alles bis zur eigenen letzten Nachricht im Kanal und was Discord im Vordergrund zeigt. Den offenen Chat liest Xeneon Deck aus dem Fenstertitel von Discord („@Name - Discord“ bzw. „Kanal | Server - Discord“). Die Markierungen brauchen `messages.read` und laufen live für den gerade angezeigten Server.

Schreibt dir jemand direkt oder erwähnt dich, erscheint oben eine rote Glocke mit Zähler. Sie zeigt die Liste „An dich“; Antippen öffnet die Unterhaltung in Discord. Wer die Unterhaltung direkt in Discord öffnet, muss im Widget nichts bestätigen: Der Hinweis verschwindet, sobald Discord sie im Vordergrund zeigt. Dafür nutzt das Widget Discords Benachrichtigungen (`rpc.notifications.read`, wird bei der Verbindung mit angefragt). Im Status „Bitte nicht stören“ schickt Discord keine, dann bleibt die Glocke aus. Fehlt die Glocke bei einer älteren Verbindung, in den Einstellungen Discord trennen und neu verbinden.

## Fenster andocken

Das Widget `web/widgets/window/` (Manifest `"native": "window"`) holt mit `WindowDock.cs` ein beliebiges offenes Fenster in die Kachel, zum Beispiel Firefox. Über dem Fenster bleiben 64 px Leiste frei, mit „Lösen“ und „Wechseln“. Das Fenster wird genau auf die Kachel gebracht und über dem Edge gehalten. Versuche, es zu verschieben, werden abgebrochen, und liegt die Kachel auf einer anderen Seite, wird es weggeparkt. Soll ein Video im Vollbild nur die Kachel füllen, setzt man das im Browser selbst, in Firefox über `about:config` → `full-screen-api.ignore-widgets` = `true`. Ohne diese Einstellung lässt Xeneon Deck das Vollbild über das ganze Edge zu. Den Fokus regelt die Maus-Sperre: Bei gesperrter Maus bekommt das Fenster `WS_EX_NOACTIVATE`, ist sie freigegeben, verhält es sich normal und nimmt Tastatureingaben an. In `%LOCALAPPDATA%\XeneonDeck\docks.json` stehen Programm und Fensterklasse, damit das Fenster nach einem Neustart automatisch wieder andockt. Beim Beenden kommt es an seine alte Stelle zurück.

## Widget-Stapel

Mehrere Widgets können sich eine Kachel teilen. Dazu im Layout-Editor per Rechtsklick auf ein Widget „Stapeln auf …“ wählen. Gestapelte Widgets übernehmen Position, Größe und Seite des vorderen Widgets (`"stack": "<id>"` in der Konfiguration). Wer die Kachel verschiebt, verschiebt den ganzen Stapel. Über das Menü oder die Eigenschaften gibt es „Im Stapel nach vorne“ und „Aus Stapel lösen“, am vorderen Widget außerdem „Stapel auflösen“. Wird das vordere Widget entfernt, rückt das nächste nach.

Auf dem Edge wechselt senkrechtes Wischen das Widget, mit der Maus geht es auch per Mausrad. Rechts blenden dabei kurz Punkte ein. Hat ein Widget eigenen scrollbaren Inhalt (Twitch-Liste, Wetter-Seiten), scrollt zuerst dieser Inhalt, erst an seinem Ende wechselt der Stapel. Widgets mit `"native"` im Manifest (Virtual Stream Deck, Fenster andocken) lassen sich nicht stapeln.
