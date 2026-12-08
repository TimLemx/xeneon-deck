# Design

Design decisions for widgets and the settings page. This file holds the **why** and the rule. How to implement it (manifest, `Deck.*`) is in [WIDGETS.md](WIDGETS.md); how the app is built is in [ARCHITECTURE.md](ARCHITECTURE.md).

## The device

The Xeneon Edge is 14.5″ at 2560×720 pixels, about 183 ppi. One CSS pixel in a tile is one pixel on the Edge (no scaling). The Edge usually sits below or next to the main monitor, about 60 cm away, and is used with a finger. So what is still readable on a laptop is too small on the Edge.

The minimum sizes are CSS variables in `/shared/widget.css` and apply to every widget:

| Variable | Value | Used for |
|---|---|---|
| `--deck-fs-min` | 16 px | smallest text: labels, units, secondary info |
| `--deck-fs-value` | 22 px | readings, list entries, anything you want to read at a glance |
| `--deck-touch` | 56 px | smallest touch target (buttons, tappable rows) |

Text scales with the tile (`cqmin`, `vmin`) but never below these values: `font-size: max(var(--deck-fs-min), 5cqmin)`.

## Any tile size: arrange, drop, page

A tile can be anything from `minSize` to 2560×720: tall, square or very wide. A widget responds in this order:

1. **Arrange.** Lay out the sections so they get as large as possible: side by side in wide tiles, stacked in tall ones, mixed otherwise.
2. **Drop.** If space runs out, less important details disappear first. Readings are sorted by importance and hidden from the end. Never cut text off (`…` only for names) and never shrink below the minimum text size.
3. **Page.** If a whole section would fall below its minimum size, it moves to a page of its own. Two readable pages beat one squeezed one.

### No empty cells

A fixed grid (e.g. 2×2) leaves a cell empty with three sections, which looks broken. Instead each row gets as many sections as it needs and fills the full width: three sections become 1 + 2, five become 2 + 3. Earlier rows get fewer sections, so the most important (first) section is the largest.

### The user picks the order

If a widget has several equal sections, the user decides which ones are shown and in which order. The order determines the arrangement (who sits top left) and, in small tiles, the pages. Implemented with the property `type: "list"` ([WIDGETS.md](WIDGETS.md#properties)).

### Paging

Pages inside a widget are stacked **vertically**. Horizontal swipes belong to the app (page change on the Edge). Implemented with `Deck.pager` ([WIDGETS.md](WIDGETS.md#pages-inside-a-widget)):

- Swipe vertically, with snapping. Once the last page is reached, the next swipe changes the widget stack.
- Dots on the right edge show the current page and can be tapped. With a single page there are no dots.
- After 45 s without input the widget returns to the first page, so a glance at the Edge always shows the most important part.
- The first page holds what matters most. The following pages are extras.

Examples: the weather widget moves details, hours and 7 days to pages of their own. The system monitor spreads its sections over as few pages as possible, each section at least 260×170 px.

## Colours and background

- Every widget has the four standard properties `transparency`, `textColor`, `accentColor` and `backgroundColor`, so all widgets can be coloured the same way.
- The default background colour is the same for every widget, the one of the clock: `backgroundColor` `#0b1526` (RGB 11, 21, 38). A newly added widget then looks consistent next to the others. Transparency may differ per widget. A unit test checks the colour for the bundled widgets and the template.
- `html` and `body` stay transparent; the widget's own background is the `<div class="deck-bg">` layer. That lets the Windows wallpaper show through and the shell's glass effect work.
- One accent colour for what matters (readings, active elements). It is always called `accentColor`, so the shared accent colour from "Allgemein" applies ([WIDGETS.md](WIDGETS.md#theme)). Secondary info in a muted text colour (`color-mix` with transparency), no extra colours.
- Warnings use their own adjustable warning colour (default red), only when a limit is actually exceeded.

## Interaction

- **Touch only.** Buttons at least `--deck-touch`. Hover must never be the only way to use something. `user-select: none`.
- **No keyboard.** The Edge window never gets focus. Text input belongs in the settings (`widget.json`), sign-ins in a separate window (`weblogin`).
- **Gestures belong to the app.** Horizontal = page, vertical = stack or the widget's own pages. How a widget excludes its own drag areas: [WIDGETS.md](WIDGETS.md#rules-for-the-edge).
- **Don't keep focus.** Don't leave focus on buttons after a tap, otherwise the browser may later scroll hidden areas into view.

## Settings page

The settings run on the main monitor with mouse and keyboard. They should feel calm even though they can do a lot.

- Two views via the tabs at the top: **Layout** (preview, item list, inspector) and **Allgemein**/General (cards for screen, background, own widgets etc.).
- One accent colour. Short help texts: one line as `sub`, anything longer as a `title` tooltip.
- In the inspector, properties form groups (`group` in the manifest, `grp()` in `settings.js`). With enough width the groups sit in two columns.
- Warnings (e.g. "1 widget not loaded") appear as a clickable pill in the status bar and lead to the matching card (`data-goto`).
- Look at the UI before and after changes: `dotnet run --project tests/XeneonDeck.WebTests -c Release -- --screenshots <folder>` creates images at several window sizes, including the system monitor at several tile sizes.
