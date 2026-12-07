# Gestaltung

*Deutsch · [English](DESIGN.en.md)*

Gestaltungsentscheidungen für Widgets und die Einstellungen. Hier steht das **Warum** und die Regel. Wie man es technisch umsetzt (Manifest, `Deck.*`), steht in [WIDGETS.md](WIDGETS.md), der Aufbau der App in [ARCHITECTURE.md](ARCHITECTURE.md).

## Das Gerät

Das Xeneon Edge hat 14,5″ bei 2560×720 Pixeln, also etwa 183 ppi. Ein CSS-Pixel in einer Kachel ist ein Pixel auf dem Edge (kein Skalieren). Das Edge steht meist unter oder neben dem Hauptmonitor, etwa 60 cm entfernt, und wird mit dem Finger bedient. Daraus folgt: Was auf einem Laptop noch lesbar ist, ist auf dem Edge zu klein.

Die Mindestgrößen stehen als CSS-Variablen in `/shared/widget.css` und gelten für jedes Widget:

| Variable | Wert | Wofür |
|---|---|---|
| `--deck-fs-min` | 16 px | kleinste Schrift: Beschriftungen, Einheiten, Nebeninfos |
| `--deck-fs-value` | 22 px | Messwerte, Listeneinträge, alles, was man ablesen will |
| `--deck-touch` | 56 px | kleinste Touch-Fläche (Knöpfe, Listenzeilen zum Antippen) |

Schriften skalieren mit der Kachel (`cqmin`, `vmin`), aber nie unter diese Werte: `font-size: max(var(--deck-fs-min), 5cqmin)`.

## Jede Kachelgröße: anordnen, weglassen, blättern

Eine Kachel kann alles zwischen `minSize` und 2560×720 sein, hoch, quadratisch oder sehr breit. Ein Widget reagiert darauf in dieser Reihenfolge:

1. **Anordnen.** Die Bereiche so verteilen, dass sie möglichst groß werden: breite Kacheln nebeneinander, hohe untereinander, sonst gemischt.
2. **Weglassen.** Reicht der Platz nicht, verschwinden zuerst unwichtige Details. Dafür stehen Kennzahlen nach Wichtigkeit sortiert, und es wird von hinten ausgeblendet. Nie Text abschneiden (`…` nur bei Namen) und nie unter die Mindestschrift verkleinern.
3. **Blättern.** Würde ein ganzer Bereich unter seine Mindestgröße fallen, kommt er auf eine eigene Seite. Lieber zwei gut lesbare Seiten als eine gequetschte.

### Keine leeren Felder

Ein starres Raster (z. B. 2×2) lässt bei drei Bereichen ein Feld leer. Das sieht kaputt aus. Stattdessen bekommt jede Zeile so viele Bereiche, wie sie braucht, und füllt die ganze Breite: drei Bereiche werden zu 1 + 2, fünf zu 2 + 3. Vordere Zeilen bekommen weniger Bereiche, damit der wichtigste (erste) Bereich am größten ist.

### Reihenfolge wählt der Nutzer

Hat ein Widget mehrere gleichrangige Bereiche, legt der Nutzer fest, welche er sieht und in welcher Reihenfolge. Die Reihenfolge bestimmt die Anordnung (wer oben links steht) und, bei kleinen Kacheln, die Seiten. Umgesetzt mit der Eigenschaft `type: "list"` ([WIDGETS.md](WIDGETS.md#eigenschaften-properties)).

### Blättern

Seiten innerhalb eines Widgets liegen **untereinander**. Waagerechtes Wischen gehört der App (Seitenwechsel auf dem Edge). Umgesetzt mit `Deck.pager` ([WIDGETS.md](WIDGETS.md#seiten-im-widget)):

- Senkrecht wischen, mit Einrasten. Ist die letzte Seite erreicht, wechselt das nächste Wischen den Widget-Stapel.
- Punkte am rechten Rand zeigen die aktuelle Seite und lassen sich antippen. Bei nur einer Seite gibt es keine Punkte.
- Nach 45 s ohne Bedienung springt das Widget zur ersten Seite zurück. Ein Blick aufs Edge zeigt also immer das Wichtigste.
- Die erste Seite enthält das Wichtigste. Was auf die Folgeseiten kommt, ist Zusatz.

Beispiele: Das Wetter verschiebt Details, Stunden und 7 Tage auf eigene Seiten. Der System-Monitor verteilt seine Bereiche auf so wenige Seiten wie möglich, jeder Bereich mindestens 260×170 px.

## Farben und Hintergrund

- Jedes Widget hat die vier Standard-Eigenschaften `transparency`, `textColor`, `accentColor` und `backgroundColor`. So lassen sich alle Widgets gleich einfärben.
- Standardwerte sind bei allen Widgets gleich, wie bei der Uhr: `backgroundColor` `#000000` und `transparency` `45` (gespeichert wird die Deckkraft, angezeigt 55 % Transparenz). So sieht ein frisch hinzugefügtes Widget neben den anderen einheitlich aus. Ein Unit-Test prüft das für die mitgelieferten Widgets und die Vorlage.
- `html` und `body` bleiben transparent, der eigene Hintergrund ist die Ebene `<div class="deck-bg">`. So scheint der Windows-Hintergrund durch, und der Glas-Effekt der Shell wirkt.
- Eine Akzentfarbe für das Wichtige (Werte, aktive Elemente). Nebeninfos in gedämpfter Textfarbe (`color-mix` mit Transparenz), keine zusätzlichen Farben.
- Warnungen in einer eigenen, einstellbaren Warnfarbe (Standard Rot), nur wenn wirklich ein Grenzwert überschritten ist.

## Bedienung

- **Nur Touch.** Knöpfe mindestens `--deck-touch` groß. Hover darf nie die einzige Bedienung sein. `user-select: none`.
- **Keine Tastatur.** Das Edge-Fenster bekommt nie den Fokus. Texteingaben gehören in die Einstellungen (`widget.json`), Anmeldungen in ein eigenes Fenster (`weblogin`).
- **Gesten gehören der App.** Waagerecht = Seite, senkrecht = Stapel bzw. eigene Seiten. Wie ein Widget eigene Ziehbereiche davon ausnimmt: [WIDGETS.md](WIDGETS.md#regeln-für-das-edge).
- **Fokus nicht festhalten.** Nach dem Antippen den Fokus nicht auf Knöpfen lassen, sonst scrollt der Browser später versteckte Bereiche ins Bild.

## Einstellungsseite

Die Einstellungen laufen auf dem Hauptmonitor, mit Maus und Tastatur. Sie sollen ruhig wirken, auch wenn sie viel können.

- Zwei Ansichten über die Reiter oben: **Layout** (Vorschau, Elementliste, Inspektor) und **Allgemein** (Karten für Bildschirm, Hintergrund, eigene Widgets usw.).
- Eine Akzentfarbe. Hilfetexte kurz: eine Zeile als `sub`, Längeres als `title`-Tooltip.
- Im Inspektor bilden Eigenschaften Gruppen (`group` im Manifest, `grp()` in `settings.js`). Bei genug Breite stehen die Gruppen in zwei Spalten.
- Warnungen (z. B. „1 Widget nicht geladen“) stehen als anklickbare Pille in der Statuszeile und führen zur passenden Karte (`data-goto`).
- Vor und nach Änderungen die Oberfläche ansehen: `dotnet run --project tests/XeneonDeck.WebTests -c Release -- --screenshots <ordner>` legt Bilder in mehreren Fenstergrößen an, auch vom System-Monitor in verschiedenen Kachelgrößen.
