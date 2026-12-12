/*
 * Xeneon Deck – Einstellungen: Verlauf des Layouts (Widgets, ihre Eigenschaften, Seiten) mit Strg+Z und Strg+Y,
 * dazu die Leiste unten mit „Rückgängig“ nach Aenderungen, die man leicht uebersieht oder bereut (DeckSettingsUndo(api)).
 * Haengt an api.onSave: Wer etwas aendert, muss hier nichts anmelden.
 */
(function () {
  'use strict';

  var MAX_STEPS = 50;
  var MERGE_MS = 1000;   // so dicht aufeinander zaehlen gleiche Aenderungen (Pfeiltasten, Tippen) als ein Schritt

  /** Was sich zwischen zwei Staenden geaendert hat: { kind, ids } oder null. kind "layout" wird nie zusammengefasst. */
  function diff(a, b) {
    a = JSON.parse(a); b = JSON.parse(b);
    function byId(s) { var o = {}; s.widgets.forEach(function (w) { o[w.id] = w; }); return o; }
    function order(s) { return s.widgets.map(function (w) { return w.id; }).join('|'); }
    function keys(x, y) {
      return Object.keys(Object.assign({}, x, y)).filter(function (k) { return JSON.stringify(x[k]) !== JSON.stringify(y[k]); });
    }
    var A = byId(a), B = byId(b), parts = {}, ids = [];
    var layout = a.pages !== b.pages || order(a) !== order(b);
    Object.keys(Object.assign({}, A, B)).forEach(function (id) {
      var x = A[id], y = B[id];
      if (!x || !y) { ids.unshift(id); return; }   // dazugekommen oder weg: zuerst
      var changed = keys(x, y).filter(function (k) { return k !== 'settings'; }).map(function (k) {
        if (k === 'stack' || k === 'page' || k === 'z') layout = true;
        return /^[xywh]$/.test(k) ? 'geo' : k;
      }).concat(keys(x.settings || {}, y.settings || {}).map(function (k) { return 'settings.' + k; }));
      if (!changed.length) return;
      ids.push(id);
      changed.forEach(function (k) { parts[id + ':' + k] = true; });
    });
    if (!layout && !ids.length) return null;
    return { kind: layout ? 'layout' : Object.keys(parts).sort().join(','), ids: ids };
  }

  window.DeckSettingsUndo = function (api) {
    var S = api.S;
    var bar = document.createElement('div');
    bar.className = 'undo';
    bar.hidden = true;
    bar.setAttribute('role', 'status');
    bar.innerHTML = '<span></span><button class="btn small" type="button">Rückgängig</button>';
    document.body.appendChild(bar);
    var barTimer = null;
    var last = null, past = [], future = [];   // last: zuletzt gemerkter Stand als JSON

    function take() {
      api.syncStacks();
      return JSON.stringify({ widgets: api.widgets(), pages: api.pageCount() });
    }

    function hide() { bar.hidden = true; clearTimeout(barTimer); }

    /** Leiste mit Text zeigen (8 s). Ihr Knopf nimmt die letzte Aenderung zurueck, darum nach save() aufrufen. */
    function offer(text) {
      bar.firstChild.textContent = text;
      bar.hidden = false;
      clearTimeout(barTimer);
      barTimer = setTimeout(hide, 8000);
    }

    /** Nach jeder Aenderung (api.save): neuer Schritt oder Fortsetzung des letzten. */
    api.onSave = function () {
      if (last === null) return;
      var now = take(), c = diff(last, now), top = past[past.length - 1], t = Date.now();
      if (!c) {
        // Loslassen nach dem Ziehen, "change" nach "input": der Schritt ist fertig
        if (top && !api.dragging()) top.open = false;
        last = now;
        return;
      }
      if (top && top.open && c.kind !== 'layout' && c.kind === top.kind && (api.dragging() || t - top.t < MERGE_MS)) top.t = t;
      else past.push({ state: last, kind: c.kind, t: t, open: true });
      if (past.length > MAX_STEPS) past.shift();
      future = [];
      last = now;
      hide();   // der Knopf der Leiste wuerde sonst diese Aenderung zuruecknehmen statt der beschriebenen
    };

    /** Neuer Stand vom Host: Hat er selbst etwas geaendert (z. B. eine Anmeldung), gilt der Verlauf nicht mehr. */
    function sync() {
      var now = take();
      if (last === null || diff(last, now)) { past = []; future = []; hide(); }
      last = now;
    }

    /** Einen Schritt zurueck (past -> future) oder vor (future -> past). */
    function step(from, to) {
      var e = from.pop();
      if (!e) return;
      var now = take(), ids = (diff(now, e.state) || { ids: [] }).ids, before = {};
      api.widgets().forEach(function (w) { before[w.id] = true; });
      to.push({ state: now, open: false });
      var s = JSON.parse(e.state);
      S.config.widgets = s.widgets;
      S.config.pages = s.pages;
      last = e.state;
      hide();
      api.save(0);
      // Zeigen, was sich geaendert hat: zurueckgekehrtes Widget, sonst das gewaehlte, sonst das erste geaenderte
      var there = ids.filter(function (id) { return api.find(id); });
      var id = there.filter(function (x) { return !before[x]; })[0] || (there.indexOf(S.sel) >= 0 ? S.sel : there[0]);
      var active = document.activeElement, field = active && active.id, box = active && active.closest('#preview, #items');
      if (id) S.sel = id; else if (!api.selected()) S.sel = null;
      var page = id ? api.pageOf(api.find(id)) : Math.min(S.page, api.pageCount() - 1);
      if (page !== S.page) api.showPage(page);
      api.renderAll();
      // Alles ist neu gezeichnet: Tastaturfokus in der Liste, der Vorschau oder im selben Feld behalten
      if (box) { api.focusItem(box); return; }
      var again = field && document.getElementById(field);
      if (again && again !== document.activeElement) again.focus({ preventScroll: true });
    }
    function undo() { step(past, future); }
    function redo() { step(future, past); }

    bar.querySelector('button').addEventListener('click', undo);
    document.addEventListener('keydown', function (e) {
      if (!(e.ctrlKey || e.metaKey) || e.altKey || api.$('viewLayout').hidden || api.dragging()) return;
      var t = e.target, tag = (t.tagName || '').toLowerCase();
      // Textfelder haben ihr eigenes Rueckgaengig
      if (tag === 'textarea' || tag === 'input' && ['checkbox', 'range', 'color'].indexOf(t.type) < 0) return;
      var k = e.key.toLowerCase();
      if (k === 'z' && !e.shiftKey) { e.preventDefault(); undo(); }
      else if (k === 'y' || k === 'z') { e.preventDefault(); redo(); }
    });

    return { offer: offer, sync: sync };
  };
})();
