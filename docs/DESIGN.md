# Design

Design decisions for widgets and the settings page. This file holds the **why** and the rule. How to implement it (manifest, `Deck.*`) is in [WIDGETS.md](WIDGETS.md); how the app is built is in [ARCHITECTURE.md](ARCHITECTURE.md).

## The device

The Xeneon Edge is 14.5″ at 2560×720 pixels, about 183 ppi. One CSS pixel in a tile is one pixel on the Edge (no scaling). The Edge usually sits below or next to the main monitor, about 60 cm away, and is used with a finger. So what is still readable on a laptop is too small on the Edge.

The minimum sizes are CSS variables in `/shared/widget.css` and apply to every widget:

| Variable | Value | Used for |
|---|---|---|
| `--deck-fs-min` | 16 px | text you read on purpose: labels, units, secondary info, chat, details |
| `--deck-fs-value` | 24 px | anything you only glance at: readings, event titles and times, list entries |
| `--deck-touch` | 56 px | smallest touch target (buttons, tappable rows) |

Why two floors: the Edge is mostly seen from the corner of the eye while a game runs. 16 px is 2.2 mm, about 13 arcminutes at 60 cm, which is fine when you turn to read, but too small for a glance; guidance for glance displays (e.g. in cars) asks for about 20 arcminutes. 24 px gets there.

Text scales with the tile (`cqmin`, `vmin`) but never below these values: `font-size: max(var(--deck-fs-min), 5cqmin)`. Values set from JavaScript (e.g. a computed font size) follow the same floor.

## Tokens

Every bundled widget links `/shared/widget.css` and builds on its variables instead of its own values. A widget's `style.css` holds layout, not a second theme.

| Variable | Used for |
|---|---|
| `--text-color`, `--accent-color`, `--bg-color`, `--bg-opacity` | Theme, set from the standard properties by `data-deck-theme` |
| `--deck-muted` | Secondary text (instead of `opacity` on text) |
| `--deck-line` | Dividers, outlines |
| `--deck-surface`, `--deck-surface-strong`, `--deck-pressed` | Rows and cards; buttons and selected items; `:active` |
| `--deck-danger` | Warnings and errors |
| `--deck-attention` | Notices that are not a problem: unread, mention, LIVE (the accent colour) |
| `--deck-on-accent` | Text and icons on an accent fill; dark on a light accent, light on a dark one (computed) |
| `--deck-danger-fill` | Background of red buttons (hang up, muted), icon in `--text-color` on top |
| `--deck-shadow` | Shadow of raised elements (knobs, popups) |
| `--deck-gap`, `--deck-pad`, `--deck-radius` | Spacing and corners that grow with the tile |
| `.deck-bg`, `.deck-btn` | Background layer; round button with the minimum touch size |

The font comes from `widget.css` (`--font`); widgets don't set their own, except `monospace` for code.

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

- Swipe vertically, with snapping. Once the last page is reached, the next swipe changes the widget stack. A vertical swipe with two fingers changes the stack from any page.
- Dots on the right edge show the current page. Tapping one jumps there (a shortcut with a hit area of about 30×22 px; the swipe is the main way). With a single page there are no dots. A stack shows its own dots on the left edge of the tile, so pages and stack never look alike. Both flash briefly at start-up and after a change. At rest the stack dots stay as a small, faint marker inside the tile's padding, so you can see which tiles are stacks (not over videos that use `Deck.clear`).
- After 45 s without input the widget returns to the first page, so a glance at the Edge always shows the most important part.
- The first page holds what matters most. The following pages are extras.
- No widget builds its own paging (`scroll-snap-type: y` in widget CSS); `tools/check-web.js` reports it. A widget may only change when it returns to the first page (`idleMs`), e.g. the clock stays on a running timer.

Widgets that already have their own navigation do not add `Deck.pager` on top; their vertical swipes belong to lists (scrolling) and to the stack: Discord switches views with tabs (home, voice, servers), Spotify moves the playlists into a drawer in small tiles and into a column in wide ones, Twitch and YouTube show a single video that scales.

Examples: the weather widget moves details, hours and 7 days to pages of their own. The system monitor spreads its sections over as few pages as possible, each section at least 260×170 px. A toolbar never runs past the tile edge: the YouTube bar drops its extras step by step (labels, volume figure and slider, logo, forward, reload) until it fits, keeping back, sound and the three destinations.

## Colours and background

- Every widget has the four standard properties `transparency`, `textColor`, `accentColor` and `backgroundColor`, so all widgets can be coloured the same way.
- The default background colour is the same for every widget, the one of the clock: `backgroundColor` `#0b1526` (RGB 11, 21, 38). A newly added widget then looks consistent next to the others. Transparency may differ per widget: its `default` is the starting point on a dark wallpaper. If the wallpaper is so bright under the tile that secondary text falls below a contrast of 4.5:1, the shell raises the opacity step by step until it is readable (`readableOpacity` in `background.js`). An opacity the user set is never changed. A unit test checks the colour for the bundled widgets and the template.
- `html` and `body` stay transparent; the widget's own background is the `<div class="deck-bg">` layer. That lets the Windows wallpaper show through and the shell's glass effect work.
- One accent colour for what matters (readings, active elements). It is always called `accentColor`, so the shared accent colour from "Allgemein" applies ([WIDGETS.md](WIDGETS.md#theme)). Secondary info in `--deck-muted`, no extra colours. Brand colours of a service (Twitch purple, Discord blurple, Spotify green) are only the **default** of `accentColor`, never fixed in CSS.
- Warnings use `--deck-danger` (or an adjustable warning colour property that defaults to it), only when something is actually wrong. A status that is fine is not green, it is simply muted. Something that wants attention but is not wrong (unread, mention, LIVE) uses `--deck-attention`, so red keeps meaning "problem". Defaults follow the same rule: full GPU load while gaming is normal and not a warning.
- Fixed colours are allowed only for pictures of real things, e.g. the weather icons or the grooves of a record, and only with an exception comment (below).

## Motion and decoration

The Edge sits in the corner of the eye, and peripheral vision reacts to movement far more than to colour. So:

- **Still by default.** Nothing moves forever just to look alive: weather icons stand still, placeholders pulse a few times at most.
- **Motion means a state change**: a page sliding in, a pressed button, a value that changed. Continuous motion only while something is actually running and the motion shows it (a spinner while loading, the record turning while music plays, the speaking ring in Discord) or as an alarm that needs a tap (the finished timer, which also brings its tile to the front with `Deck.attention`).
- **No glow or gradient text.** Coloured halos (`box-shadow` without offset), glowing `drop-shadow`s and text with `background-clip: text` add accent area without information. Emphasis comes from size, weight and the accent colour itself. The real effect of the Edge is the glass over the wallpaper.
- Windows "animation effects" off (`prefers-reduced-motion`) stops all animations; `widget.css` handles that for every widget.

## Interaction

- **Touch only.** Buttons at least `--deck-touch`. Hover must never be the only way to use something. `user-select: none`.
- **No keyboard.** The Edge window never gets focus. Text input belongs in the settings (`widget.json`), sign-ins in a separate window (`weblogin`).
- **Gestures belong to the app.** Horizontal = page, vertical = stack or the widget's own pages, vertical with two fingers = stack, two fingers together = page overview. How a widget excludes its own drag areas: [WIDGETS.md](WIDGETS.md#rules-for-the-edge).
- **Don't keep focus.** Don't leave focus on buttons after a tap, otherwise the browser may later scroll hidden areas into view.

## Checked automatically

`node tools/check-web.js` checks every widget folder (bundled, template, or a folder passed as an argument) and fails on:

- `index.html` without `/shared/widget.css`, without `data-deck-theme` on `<html>` or without a `deck-bg` element;
- `widget.json` without the four standard properties;
- in `.css` files and `<style>` blocks: a `font-size` below 16 px or without a floor (`vmin`, `cq*`, `calc()` and `min()` need `max(var(--deck-fs-min), …)` or `clamp(var(--deck-fs-min), …)`), a relative size below the parent's (`.8em`, `75%`) without such a floor, a `font` shorthand with a size, a `font-family` other than `inherit` or `monospace`, and any fixed colour (hex, named, `rgb()`/`hsl()`; only black `rgba(0, 0, 0, …)` for shadows and scrims is allowed).
- in `.css` files and `<style>` blocks: a `font-size` taken from an own variable (`var(--x)`) without the floor around it, a coloured glow (shadow without offset, black is allowed) and text with `background-clip: text`.
- in `.css` files: own vertical paging (`scroll-snap-type: y`), use `Deck.pager` instead.

A justified exception carries the comment `/* design-ausnahme: <reason> */` on the same line. Use it rarely; a missing token is better added to `widget.css`. Touch sizes, paging and layout are not checked automatically; the checklist in [WIDGETS.md](WIDGETS.md#checklist-before-publishing) covers them.

## Settings page

The settings run on the main monitor with mouse and keyboard. They should feel calm even though they can do a lot.

- Two views via the tabs at the top: **Layout** (preview, item list, inspector) and **Allgemein**/General (cards for screen, background, own widgets etc.).
- Same family as the Edge: surfaces derived from the widgets' navy (`#0b1526`), one accent colour, also for sign-in buttons (no Spotify green, Twitch purple or Discord blurple). A status that is fine is calm, not green. Body text 14 px, nothing below 12 px (`--fs`, `--fs-small`, `--fs-tiny`).
- The preview shows each tile in its own background colour and the configured corner radius, so it looks like the Edge.
- Nothing destructive asks first. Every change to the layout (widgets, their properties, pages) can be taken back with Ctrl+Z and repeated with Ctrl+Y; removing something, or a widget that did not fit on its page, also shows a bar with **Rückgängig** for 8 s. The cards under "Allgemein" are not part of the history. Only things that cannot be undone (deleting an own widget's files, disconnecting an account) still confirm.
- Everything works with the keyboard. The item list and the preview are one Tab stop each, on the selected widget. In the list the arrows select; on a tile they move it. Enter goes to the properties, Delete removes, the Menu key opens the context menu (arrows, Escape). These keys only act while a list item or tile has the focus. Duplicate and remove are also buttons in the inspector header.
- Every field has a `<label for>` (or `aria-label`), so clicking the text works too. Rows without a single field use `<span class="lbl">`.
- New widgets never cover others: they go to a free area of the page, shrink down to `minSize` if needed, otherwise to another or a new page, and the bar says so.
- Short help texts: one line as `sub`, anything longer as a `title` tooltip.
- In the inspector, properties form groups (`group` in the manifest, `grp()` in `inspector.js`). With enough width the groups sit in two columns.
- Warnings (e.g. "1 widget not loaded") appear as a clickable pill in the status bar and lead to the matching card (`data-goto`).
- Look at the UI before and after changes: `dotnet run --project tests/XeneonDeck.WebTests -c Release -- --screenshots <folder>` creates images at several window sizes, including the system monitor at several tile sizes.
