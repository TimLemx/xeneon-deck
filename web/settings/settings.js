(function () {
  'use strict';

  var host = window.chrome && chrome.webview;
  var $ = function (id) { return document.getElementById(id); };

  var S = {
    config: null, manifests: {}, canvas: { width: 2560, height: 720 }, screens: [], edgeScreen: null,
    autostart: false, taskbarAll: null, devMode: false, redirectUri: 'http://127.0.0.1:8888/callback',
    sel: null,            // { kind: 'widget' | 'area', id }
    saveTimer: null, savePending: false,
    page: 0,
    extensions: [],
    native: {},
    // Eigene Widgets: Ordner, Typen, nicht geladene (mit Grund), letzte Meldung, laufendes Entfernen
    widgetFolder: '', userWidgets: [], widgetProblems: [], widgetMsg: null, pendingRemove: null
  };

  var SNAP = 12;
  // Raster = sichtbare Felder in der Vorschau (Standard 80 px -> 32 x 9 Felder auf 2560 x 720)
  function gridSize() { var g = Number(S.config && S.config.grid); return g > 0 ? g : 80; }

  function send(msg) { if (host) host.postMessage(msg); }
  function esc(s) { return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }
  function uid(prefix) { return prefix + '-' + Math.random().toString(36).slice(2, 8); }
  function clamp(v, a, b) { return Math.max(a, Math.min(b, v)); }

  // ------------------------------------------------------------ Speichern

  function save(delay) {
    S.savePending = true;
    clearTimeout(S.saveTimer);
    S.saveTimer = setTimeout(function () {
      S.savePending = false;
      syncStacks();
      send({ type: 'saveConfig', config: S.config });
    }, delay == null ? 120 : delay);
  }

  // ------------------------------------------------------------ Hilfen fuer Elemente

  function widgets() { return S.config.widgets || (S.config.widgets = []); }
  function areas() { return S.config.reserved || (S.config.reserved = []); }
  function allItems() {
    return widgets().map(function (w) { return { kind: 'widget', item: w }; })
      .concat(areas().map(function (a) { return { kind: 'area', item: a }; }));
  }
  // ---- Seiten ----
  function pageCount() { return Math.max(1, Math.min(12, Number(S.config && S.config.pages) || 1)); }
  function pageOf(it) { return Math.max(0, Number(it.page) || 0); }
  // Gestapelte Widgets erscheinen nicht selbst in der Vorschau, sondern nur ihr Stapel (Anker)
  function pageItems() { return allItems().filter(function (e) { return pageOf(e.item) === S.page && !(e.kind === 'widget' && stackAnchor(e.item)); }); }

  // ---- Stapel: Widget mit "stack": "<id>" liegt im Stapel des Widgets <id> und wechselt dort per senkrechtem Wischen ----
  function isNativeType(type) { var m = manifest(type); return !!(m && m.native); }
  function canStack(w) { return !!w && !isNativeType(w.type); }
  /** Anker des Stapels, in dem w liegt (null = w liegt in keinem Stapel). */
  function stackAnchor(w) {
    if (!w || !w.stack) return null;
    var a = find('widget', w.stack);
    return a && a !== w && !a.stack && canStack(a) && canStack(w) ? a : null;
  }
  function stackMembers(a) { return widgets().filter(function (w) { return stackAnchor(w) === a; }); }
  /** Gestapelte Widgets uebernehmen Position, Groesse und Seite ihres Ankers; ungueltige Verweise fallen weg. */
  function syncStacks() {
    widgets().forEach(function (w) {
      if (!w.stack) return;
      var a = stackAnchor(w);
      if (!a) { delete w.stack; return; }
      w.x = a.x; w.y = a.y; w.w = a.w; w.h = a.h; w.page = pageOf(a);
    });
  }
  function stackOnto(w, target) {
    var a = stackAnchor(target) || target;
    if (!canStack(w) || !canStack(a) || a === w) return;
    // Hatte w selbst einen Stapel, zieht der komplett mit
    stackMembers(w).forEach(function (m) { m.stack = a.id; });
    w.stack = a.id;
    syncStacks();
  }
  function unstack(w) {
    var a = stackAnchor(w);
    if (!a) return;
    delete w.stack;
    var spot = freeSpot(w.w, w.h);
    w.x = spot.x; w.y = spot.y;
  }
  /** Loest alle Widgets aus dem Stapel von a; jedes bekommt einen freien Platz auf der Seite. */
  function dissolveStack(a) {
    syncStacks();
    stackMembers(a).forEach(unstack);
  }
  /** Macht w zum ersten (vorne liegenden) Widget seines Stapels. */
  function stackToFront(w) {
    var a = stackAnchor(w);
    if (!a) return;
    stackMembers(a).forEach(function (m) { if (m !== w) m.stack = w.id; });
    delete w.stack;
    a.stack = w.id;
    w.x = a.x; w.y = a.y; w.w = a.w; w.h = a.h; w.page = pageOf(a); w.z = a.z;
    // Vorne liegendes Widget zuerst in der Liste = oberstes im Stapel
    var list = widgets();
    list.splice(list.indexOf(w), 1);
    list.splice(list.indexOf(a), 0, w);
    syncStacks();
  }
  function showPage(i) {
    S.page = clamp(i, 0, pageCount() - 1);
    send({ type: 'showPage', index: S.page });
  }

  function find(kind, id) {
    var list = kind === 'widget' ? widgets() : areas();
    for (var i = 0; i < list.length; i++) if (list[i].id === id) return list[i];
    return null;
  }
  function selected() { return S.sel ? find(S.sel.kind, S.sel.id) : null; }
  function manifest(type) { return S.manifests[type] || null; }
  function itemName(kind, it) {
    if (kind === 'area') return it.name || 'Freier Bereich';
    var m = manifest(it.type);
    return m ? m.name : it.type;
  }
  function minSize(kind, it) {
    if (kind === 'area') return { w: 80, h: 80 };
    var m = manifest(it.type);
    return (m && m.minSize) || { w: 120, h: 120 };
  }
  function iconUrl(type) {
    var m = manifest(type);
    // Widget-Dateien liegen auf der Origin ihres Typs (auch eigene Widgets aus %APPDATA%, siehe WidgetCatalog.cs)
    return m && m.icon ? 'https://' + type + '.widgets.xeneon.example/widgets/' + type + '/' + m.icon : '';
  }

  function normalize(kind, it) {
    var W = S.canvas.width, H = S.canvas.height, min = minSize(kind, it);
    it.w = clamp(Math.round(it.w || 0), Math.min(min.w, W), W);
    it.h = clamp(Math.round(it.h || 0), Math.min(min.h, H), H);
    it.x = clamp(Math.round(it.x || 0), 0, W - it.w);
    it.y = clamp(Math.round(it.y || 0), 0, H - it.h);
  }

  // ------------------------------------------------------------ Eigene Eigenschafts-Typen (integrations.js)

  /** Schnittstelle fuer DeckSettingsTypes (siehe integrations.js). */
  var api = {
    S: S, $: $, esc: esc, send: send, save: save, find: find, manifest: manifest,
    selected: function () { return selected(); },
    nativeOf: function (widgetId) { return S.native[widgetId] || {}; },
    render: function () { renderInspector(); }
  };

  /** Ruft fn fuer jeden eigenen Typ auf, bis einer true liefert. */
  function eachType(fn) {
    var types = window.DeckSettingsTypes || {};
    for (var k in types) if (fn(types[k])) return true;
    return false;
  }

  // ------------------------------------------------------------ Vorschau

  var preview = $('preview');
  var pvEls = {};

  function renderPreview() {
    var W = S.canvas.width, H = S.canvas.height;
    preview.style.aspectRatio = W + ' / ' + H;
    var g = gridSize();
    preview.style.setProperty('--gx', (g / W * 100) + '%');
    preview.style.setProperty('--gy', (g / H * 100) + '%');
    var gs = $('gridSel');
    if (gs && document.activeElement !== gs) gs.value = String(g);
    renderPages();
    var seen = {};
    pageItems().forEach(function (e) {
      var key = e.kind + ':' + e.item.id;
      seen[key] = true;
      var el = pvEls[key];
      if (!el) {
        el = document.createElement('div');
        el.dataset.kind = e.kind;
        el.dataset.id = e.item.id;
        preview.appendChild(el);
        pvEls[key] = el;
      }
      var cls = 'pv-item' + (e.kind === 'area' ? ' area' : ' ' + e.item.type);
      var selIt = selected();
      if (S.sel && S.sel.kind === e.kind && (S.sel.id === e.item.id || e.kind === 'widget' && stackAnchor(selIt) === e.item)) cls += ' selected';
      if (el.classList.contains('dragging')) cls += ' dragging';
      el.className = cls;
      var label = itemName(e.kind, e.item);
      if (e.kind === 'widget') {
        var members = stackMembers(e.item);
        if (members.length) label += ' + ' + members.map(function (m) { return itemName('widget', m); }).join(' + ');
      }
      var sig = label + '|' + (e.kind === 'widget' ? e.item.type : '');
      if (el.dataset.sig !== sig) {
        el.dataset.sig = sig;
        var ico = e.kind === 'widget' && iconUrl(e.item.type) ? '<img alt="" src="' + esc(iconUrl(e.item.type)) + '">' : '';
        el.innerHTML = ico + '<div class="pv-name">' + esc(label) + '</div><div class="pv-size"></div><div class="pv-handle"></div>';
      }
      placePv(el, e.item);
    });
    Object.keys(pvEls).forEach(function (k) { if (!seen[k]) { pvEls[k].remove(); delete pvEls[k]; } });
  }

  function placePv(el, it) {
    var W = S.canvas.width, H = S.canvas.height;
    el.style.left = (it.x / W * 100) + '%';
    el.style.top = (it.y / H * 100) + '%';
    el.style.width = (it.w / W * 100) + '%';
    el.style.height = (it.h / H * 100) + '%';
    var size = el.querySelector('.pv-size');
    if (size) {
      var g = gridSize();
      var cells = it.w % g === 0 && it.h % g === 0 ? '  ·  ' + (it.w / g) + '×' + (it.h / g) + ' Felder' : '';
      size.textContent = it.w + ' × ' + it.h + cells;
    }
  }

  // Kandidaten fuer das Einrasten: Raender der Flaeche und aller anderen Elemente.
  function snapLines(except) {
    var xs = [0, S.canvas.width], ys = [0, S.canvas.height];
    pageItems().forEach(function (e) {
      if (e.item === except) return;
      xs.push(e.item.x, e.item.x + e.item.w);
      ys.push(e.item.y, e.item.y + e.item.h);
    });
    return { xs: xs, ys: ys };
  }
  function nearest(v, cands) {
    var best = null, d = SNAP + 1;
    cands.forEach(function (c) { var dd = Math.abs(c - v); if (dd < d) { d = dd; best = c; } });
    return d <= SNAP ? best : null;
  }
  function grid(v) { var g = gridSize(); return Math.round(v / g) * g; }
  // Rasterlinie, ausser eine Kante eines anderen Elements liegt naeher
  function pick(v, lines) {
    var g = grid(v), e = nearest(v, lines);
    return e !== null && Math.abs(e - v) < Math.abs(g - v) ? e : g;
  }

  var drag = null;

  preview.addEventListener('pointerdown', function (e) {
    var el = e.target.closest('.pv-item');
    if (e.button !== 0) return;                 // Rechtsklick: nur Menue, kein Ziehen
    if (!el) { select(null); return; }
    var kind = el.dataset.kind, it = find(kind, el.dataset.id);
    if (!it) return;
    select({ kind: kind, id: it.id });
    var r = preview.getBoundingClientRect();
    drag = {
      el: el, kind: kind, it: it, resize: e.target.classList.contains('pv-handle'),
      sx: e.clientX, sy: e.clientY, ox: it.x, oy: it.y, ow: it.w, oh: it.h,
      k: S.canvas.width / r.width, lines: snapLines(it)
    };
    el.classList.add('dragging');
    el.setPointerCapture(e.pointerId);
    e.preventDefault();
  });

  preview.addEventListener('pointermove', function (e) {
    if (!drag) return;
    var it = drag.it, W = S.canvas.width, H = S.canvas.height, min = minSize(drag.kind, it);
    var dx = (e.clientX - drag.sx) * drag.k, dy = (e.clientY - drag.sy) * drag.k;
    var free = e.altKey;

    if (drag.resize) {
      var right = drag.ox + drag.ow + dx, bottom = drag.oy + drag.oh + dy;
      if (!free) {
        right = pick(right, drag.lines.xs);
        bottom = pick(bottom, drag.lines.ys);
      }
      it.w = clamp(Math.round(right - it.x), Math.min(min.w, W), W - it.x);
      it.h = clamp(Math.round(bottom - it.y), Math.min(min.h, H), H - it.y);
    } else {
      var x = drag.ox + dx, y = drag.oy + dy;
      if (!free) {
        // linke oder rechte Kante einrasten – je nachdem, was weniger springt
        var xl = pick(x, drag.lines.xs), xr = pick(x + it.w, drag.lines.xs) - it.w;
        x = Math.abs(xl - x) <= Math.abs(xr - x) ? xl : xr;
        var yt = pick(y, drag.lines.ys), yb = pick(y + it.h, drag.lines.ys) - it.h;
        y = Math.abs(yt - y) <= Math.abs(yb - y) ? yt : yb;
      }
      it.x = clamp(Math.round(x), 0, W - it.w);
      it.y = clamp(Math.round(y), 0, H - it.h);
    }
    placePv(drag.el, it);
    updateGeoInputs(it);
    updateItemList();
    save(60);
  });

  function endDrag() {
    if (!drag) return;
    drag.el.classList.remove('dragging');
    drag = null;
    save(0);
  }
  preview.addEventListener('pointerup', endDrag);
  preview.addEventListener('pointercancel', endDrag);

  // Pfeiltasten verschieben das gewaehlte Element (Umschalt = 1 px).
  document.addEventListener('keydown', function (e) {
    var tag = (e.target.tagName || '').toLowerCase();
    if (tag === 'input' || tag === 'select' || tag === 'textarea') return;
    if ($('viewLayout').hidden) return;
    var it = selected();
    if (it && S.sel.kind === 'widget' && stackAnchor(it)) it = stackAnchor(it);   // gestapelt: den ganzen Stapel bewegen
    if (!it) return;
    var step = e.shiftKey ? 1 : gridSize(), dx = 0, dy = 0;
    if (e.key === 'ArrowLeft') dx = -step; else if (e.key === 'ArrowRight') dx = step;
    else if (e.key === 'ArrowUp') dy = -step; else if (e.key === 'ArrowDown') dy = step;
    else if (e.key === 'Delete') { removeSelected(false); return; }
    else return;
    e.preventDefault();
    it.x += dx; it.y += dy;
    normalize(S.sel.kind, it);
    renderPreview(); updateGeoInputs(it); updateItemList();
    save();
  });

  // ------------------------------------------------------------ Elementliste

  function updateItemList() {
    var box = $('items');
    var list = allItems();
    if (!list.length) { box.innerHTML = '<div class="empty">Noch leer. Oben über „+ Widget“ hinzufügen.</div>'; return; }
    function row(e, member) {
      var isSel = S.sel && S.sel.kind === e.kind && S.sel.id === e.item.id;
      var ico = e.kind === 'area' ? '<div class="area-ico"></div>'
        : (iconUrl(e.item.type) ? '<img alt="" src="' + esc(iconUrl(e.item.type)) + '">' : '<div class="area-ico"></div>');
      return '<div class="item' + (isSel ? ' selected' : '') + (member ? ' member' : '') + '" data-kind="' + e.kind + '" data-id="' + esc(e.item.id) + '"' +
        (member ? ' title="Im Stapel von ' + esc(itemName('widget', stackAnchor(e.item))) + '"' : '') + '>' + ico +
        '<div class="item-text"><span class="item-t">' + esc(itemName(e.kind, e.item)) + '</span>' +
        (member ? '' : '<span class="item-s">' + e.item.w + '×' + e.item.h + '</span>') + '</div></div>';
    }
    // Nach Seiten gruppiert; gestapelte Widgets eingerueckt unter ihrem Stapel
    var h = '', pages = pageCount();
    for (var p = 0; p < pages; p++) {
      var onPage = list.filter(function (e) { return pageOf(e.item) === p && !(e.kind === 'widget' && stackAnchor(e.item)); });
      if (pages > 1) h += '<div class="page-head">Seite ' + (p + 1) + '</div>';
      if (!onPage.length && pages > 1) h += '<div class="empty" style="padding:2px 8px 6px;font-size:12.5px">Leer</div>';
      onPage.forEach(function (e) {
        h += row(e, false);
        if (e.kind === 'widget') stackMembers(e.item).forEach(function (m) { h += row({ kind: 'widget', item: m }, true); });
      });
    }
    box.innerHTML = h;
  }
  $('items').addEventListener('click', function (e) {
    var el = e.target.closest('.item');
    if (el) select({ kind: el.dataset.kind, id: el.dataset.id });
  });

  function select(sel) {
    S.sel = sel;
    var it = sel && find(sel.kind, sel.id);
    if (it && pageOf(it) !== S.page) showPage(pageOf(it));
    renderPreview();
    updateItemList();
    renderInspector();
  }

  // ------------------------------------------------------------ Rechtsklickmenue

  var ctx = document.createElement('div');
  ctx.className = 'menu ctx';
  document.body.appendChild(ctx);

  function closeCtx() { ctx.style.display = 'none'; }

  document.addEventListener('contextmenu', function (e) {
    var tag = (e.target.tagName || '').toLowerCase();
    if (tag === 'input' || tag === 'textarea') return;          // Kopieren/Einfuegen in Feldern behalten
    e.preventDefault();
    var el = e.target.closest('.pv-item, .item');
    if (!el) { closeCtx(); return; }
    select({ kind: el.dataset.kind, id: el.dataset.id });
    var isWidget = el.dataset.kind === 'widget';
    ctx.innerHTML =
      (isWidget ? '<button data-act="dup">Duplizieren</button>' : '') +
      (function () {
        // Stapel: mehrere Widgets in einer Kachel, senkrecht wischen zum Wechseln
        if (!isWidget) return '';
        var it = find('widget', el.dataset.id), h = '';
        if (!it || !canStack(it)) return '';
        var anchor = stackAnchor(it);
        if (anchor) {
          h += '<button data-act="stackfront">Im Stapel nach vorne</button>';
          h += '<button data-act="unstack">Aus Stapel lösen</button>';
        } else {
          if (stackMembers(it).length) h += '<button data-act="dissolve">Stapel auflösen</button>';
          widgets().forEach(function (o) {
            if (o === it || stackAnchor(o) || !canStack(o) || pageOf(o) !== pageOf(it)) return;
            h += '<button data-act="stack" data-target="' + esc(o.id) + '">Stapeln auf „' + esc(itemName('widget', o)) + '“</button>';
          });
        }
        return h;
      })() +
      '<button data-act="front">Nach vorne</button>' +
      '<button data-act="back">Nach hinten</button>' +
      (function () {
        var it = find(el.dataset.kind, el.dataset.id), h = '';
        for (var i = 0; i < pageCount(); i++) if (it && i !== pageOf(it)) h += '<button data-act="page" data-page="' + i + '">Auf Seite ' + (i + 1) + ' verschieben</button>';
        if (pageCount() < 12) h += '<button data-act="page" data-page="' + pageCount() + '">Auf neue Seite verschieben</button>';
        return h;
      })() +
      '<button data-act="remove" class="danger-item">Entfernen</button>';
    ctx.style.display = 'block';
    var x = Math.min(e.clientX, window.innerWidth - 220), y = Math.min(e.clientY, window.innerHeight - 180);
    ctx.style.left = x + 'px';
    ctx.style.top = y + 'px';
  });
  document.addEventListener('click', function (e) { if (!ctx.contains(e.target)) closeCtx(); });
  window.addEventListener('blur', closeCtx);
  window.addEventListener('scroll', closeCtx, true);

  ctx.addEventListener('click', function (e) {
    var b = e.target.closest('button[data-act]');
    if (!b) return;
    closeCtx();
    var it = selected();
    if (!it) return;
    var act = b.dataset.act;
    if (act === 'remove') { removeSelected(true); return; }
    if (act === 'stack' || act === 'unstack' || act === 'stackfront' || act === 'dissolve') {
      if (act === 'dissolve') dissolveStack(it); else
      if (act === 'stack') { var target = find('widget', b.dataset.target); if (target) stackOnto(it, target); }
      else if (act === 'unstack') unstack(it);
      else stackToFront(it);
      renderPreview(); updateItemList(); renderInspector();
      save(0);
      return;
    }
    if (act === 'page') {
      var to = Number(b.dataset.page);
      if (to >= pageCount()) S.config.pages = to + 1;
      it.page = to;
      showPage(to);
      renderPreview(); updateItemList();
      save(0);
      return;
    }
    if (act === 'dup') {
      var copy = JSON.parse(JSON.stringify(it));
      copy.id = uid(it.type);
      var spot = freeSpot(it.w, it.h);
      copy.x = spot.x; copy.y = spot.y; copy.page = S.page;
      widgets().push(copy);
      normalize('widget', copy);
      select({ kind: 'widget', id: copy.id });
      save(0);
      return;
    }
    // Reihenfolge = Ueberlagerung, wenn sich Elemente ueberschneiden
    var list = S.sel.kind === 'widget' ? widgets() : areas();
    var i = list.indexOf(it);
    list.splice(i, 1);
    if (act === 'front') list.push(it); else list.unshift(it);
    list.forEach(function (x, n) { if (S.sel.kind === 'widget') x.z = n; });
    renderPreview(); updateItemList();
    save(0);
  });

  // ------------------------------------------------------------ Hinzufuegen / Entfernen

  function freeSpot(w, h) {
    var W = S.canvas.width, H = S.canvas.height;
    w = Math.min(w, W); h = Math.min(h, H);
    var items = pageItems().map(function (e) { return e.item; });
    for (var x = 0; x + w <= W; x += gridSize()) {
      var hit = items.some(function (o) { return x < o.x + o.w && x + w > o.x && 0 < o.y + o.h && h > o.y; });
      if (!hit) return { x: x, y: 0, w: w, h: h };
    }
    return { x: 0, y: 0, w: w, h: h };
  }

  function addWidget(type) {
    var m = manifest(type) || {};
    var size = m.defaultSize || { w: 760, h: 720 };
    var spot = freeSpot(size.w, size.h);
    var w = { id: uid(type), type: type, page: S.page, x: spot.x, y: spot.y, w: spot.w, h: spot.h, settings: {} };
    widgets().push(w);
    normalize('widget', w);
    select({ kind: 'widget', id: w.id });
    save(0);
  }

  function removeSelected(skipConfirm) {
    if (!S.sel) return;
    var list = S.sel.kind === 'widget' ? widgets() : areas();
    var i = list.findIndex(function (x) { return x.id === S.sel.id; });
    if (i < 0) return;
    if (skipConfirm !== true && !confirm('„' + itemName(S.sel.kind, list[i]) + '“ entfernen?')) return;
    // Wird der Anker eines Stapels entfernt, uebernimmt das naechste Widget im Stapel seinen Platz
    if (S.sel.kind === 'widget') {
      syncStacks();
      var members = stackMembers(list[i]);
      if (members.length) {
        var next = members[0];
        delete next.stack;
        members.slice(1).forEach(function (m) { m.stack = next.id; });
      }
    }
    list.splice(i, 1);
    select(null);
    save(0);
  }

  var addMenu = $('addMenu');
  $('btnAdd').addEventListener('click', function (e) {
    e.stopPropagation();
    var types = Object.keys(S.manifests);
    var problems = S.widgetProblems.length;
    $('addList').innerHTML = (types.length ? types.map(function (t) {
      var m = S.manifests[t];
      var own = S.userWidgets.indexOf(t) >= 0 ? ' <em class="tag">eigenes</em>' : '';
      return '<button data-type="' + esc(t) + '" title="' + esc(m.description || '') + '">' + (m.icon ? '<img alt="" src="' + esc(iconUrl(t)) + '">' : '') +
        '<span>' + esc(m.name || t) + own + '<small>' + esc(m.description || '') + '</small></span></button>';
    }).join('') : '<div class="empty">Keine Widgets gefunden.</div>') +
      (problems ? '<div class="menu-note">' + problems + (problems === 1 ? ' Widget' : ' Widgets') +
        ' nicht geladen – Details unter „Allgemein → Eigene Widgets“.</div>' : '');
    addMenu.classList.toggle('open');
  });
  $('addList').addEventListener('click', function (e) {
    var b = e.target.closest('button[data-type]');
    if (!b) return;
    addMenu.classList.remove('open');
    addWidget(b.dataset.type);
  });
  document.addEventListener('click', function (e) { if (!addMenu.contains(e.target)) addMenu.classList.remove('open'); });
  $('gridSel').addEventListener('change', function (e) {
    S.config.grid = Number(e.target.value);
    renderPreview();
    save(0);
  });
  $('btnReload').addEventListener('click', function () { send({ type: 'reloadEdge' }); });
  $('btnRemove').addEventListener('click', function () { removeSelected(false); });

  // ------------------------------------------------------------ Ansichten (Reiter oben)

  function showView(name) {
    $('viewLayout').hidden = name !== 'layout';
    $('viewGeneral').hidden = name !== 'general';
    // Anzahl der Widgets mit eigener Akzentfarbe kann sich im Layout geaendert haben
    if (name === 'general' && S.config) renderGeneral();
    var tabs = document.querySelectorAll('#tabs .tab');
    for (var i = 0; i < tabs.length; i++) tabs[i].classList.toggle('on', tabs[i].dataset.view === name);
    window.scrollTo(0, 0);
  }
  $('tabs').addEventListener('click', function (e) {
    var b = e.target.closest('[data-view]');
    if (b) showView(b.dataset.view);
  });
  // Warnungen in der Statuszeile fuehren zur passenden Stelle unter "Allgemein"
  $('status').addEventListener('click', function (e) {
    var b = e.target.closest('[data-goto]');
    if (!b) return;
    showView('general');
    var target = $(b.dataset.goto);
    if (target) target.scrollIntoView({ block: 'start' });
  });

  // ------------------------------------------------------------ Seiten

  function renderPages() {
    var n = pageCount(), h = '';
    if (S.page > n - 1) S.page = n - 1;
    for (var i = 0; i < n; i++) {
      h += '<button class="page-tab' + (i === S.page ? ' on' : '') + '" data-page="' + i + '">Seite ' + (i + 1) +
        (n > 1 && i === S.page ? '<span class="x" data-del="' + i + '" title="Seite löschen">×</span>' : '') + '</button>';
    }
    if (n < 12) h += '<button class="page-tab add" data-add="1" title="Neue Seite">+ Seite</button>';
    $('pages').innerHTML = h;
  }

  $('pages').addEventListener('click', function (e) {
    var del = e.target.closest('[data-del]');
    if (del) {
      var p = Number(del.dataset.del);
      var onPage = allItems().filter(function (x) { return pageOf(x.item) === p; });
      if (onPage.length && !confirm('Seite ' + (p + 1) + ' mit ' + onPage.length + ' Element(en) löschen?')) return;
      S.config.widgets = widgets().filter(function (w) { return pageOf(w) !== p; });
      S.config.reserved = areas().filter(function (a) { return pageOf(a) !== p; });
      allItems().forEach(function (x) { if (pageOf(x.item) > p) x.item.page = pageOf(x.item) - 1; });
      S.config.pages = pageCount() - 1;
      if (S.sel && !selected()) S.sel = null;
      showPage(Math.min(p, pageCount() - 1));
      renderAll(); save(0);
      return;
    }
    var b = e.target.closest('.page-tab');
    if (!b) return;
    if (b.dataset.add) { S.config.pages = pageCount() + 1; showPage(pageCount() - 1); S.sel = null; save(0); }
    else showPage(Number(b.dataset.page));
    if (S.sel && selected() && pageOf(selected()) !== S.page) S.sel = null;
    renderPreview(); updateItemList(); renderInspector();
  });

  // ------------------------------------------------------------ Eigenschaften

  function geoHtml(it) {
    // Kurze Beschriftung im Feld, die lange als Tooltip (Pixel auf dem Edge)
    return '<div class="geo">' + ['x', 'y', 'w', 'h'].map(function (k) {
      var l = { x: ['X', 'Abstand von links'], y: ['Y', 'Abstand von oben'], w: ['B', 'Breite'], h: ['H', 'Höhe'] }[k];
      return '<label title="' + l[1] + ' in Pixel"><span>' + l[0] + '</span><input type="number" data-geo="' + k + '" value="' + it[k] + '" step="1"></label>';
    }).join('') + '</div>';
  }

  function updateGeoInputs(it) {
    var ins = document.querySelectorAll('#inspector [data-geo]');
    for (var i = 0; i < ins.length; i++) {
      if (document.activeElement !== ins[i]) ins[i].value = it[ins[i].dataset.geo];
    }
  }

  function switchHtml(attr, checked) {
    return '<span class="switch"><input type="checkbox" ' + attr + (checked ? ' checked' : '') + '><span></span></span>';
  }

  /** Typ list: eingeschaltete Eintraege in ihrer Reihenfolge oben, danach die ausgeschalteten. */
  function listHtml(p, value) {
    var opts = p.options || [], on = Array.isArray(value) ? value.map(String) : [];
    var find = function (v) { return opts.find(function (o) { return String(o.value) === v; }); };
    var rows = on.map(find).filter(Boolean).concat(opts.filter(function (o) { return on.indexOf(String(o.value)) < 0; }));
    return '<div class="plist" data-list="' + esc(p.key) + '">' + rows.map(function (o) {
      return '<div class="pl-row" data-val="' + esc(o.value) + '">' + switchHtml('data-list-on', on.indexOf(String(o.value)) >= 0) +
        '<span class="pl-name">' + esc(o.label) + '</span>' +
        '<button class="btn icon" data-list-move="-1" title="Nach oben" aria-label="Nach oben">▲</button>' +
        '<button class="btn icon" data-list-move="1" title="Nach unten" aria-label="Nach unten">▼</button></div>';
    }).join('') + '</div>';
  }

  /** Wert einer list-Eigenschaft aus der Reihenfolge im Inspektor speichern. */
  function saveList(box) {
    var it = selected();
    if (!it) return;
    var rows = box.querySelectorAll('.pl-row'), val = [];
    for (var i = 0; i < rows.length; i++) if (rows[i].querySelector('[data-list-on]').checked) val.push(rows[i].dataset.val);
    it.settings = it.settings || {};
    it.settings[box.dataset.list] = val;
    save(80);
  }

  function propHtml(p, value) {
    var a = 'data-prop="' + esc(p.key) + '"';
    // Eigene Typen (Anmeldungen) aus integrations.js
    var custom = window.DeckSettingsTypes && DeckSettingsTypes[p.type];
    if (custom) return custom.html(p, value, api);
    var label = '<label>' + esc(p.label || p.key) + (p.help ? '<span class="sub">' + esc(p.help) + '</span>' : '') + '</label>';
    switch (p.type) {
      case 'switch':
        return '<div class="row">' + label + switchHtml(a, value === true || value === 'true') + '</div>';
      case 'select':
        return '<div class="row">' + label + '<select ' + a + '>' + (p.options || []).map(function (o) {
          return '<option value="' + esc(o.value) + '"' + (String(o.value) === String(value) ? ' selected' : '') + '>' + esc(o.label) + '</option>';
        }).join('') + '</select></div>';
      case 'list':
        return '<div class="row stack">' + label + listHtml(p, value) + '</div>';
      case 'color':
        return '<div class="row">' + label + '<input type="color" ' + a + ' value="' + esc(value || '#000000') + '"></div>';
      case 'slider':
        var lo = p.min || 0, hi = p.max == null ? 100 : p.max;
        var shown = p.invert ? lo + hi - Number(value) : value;
        return '<div class="row">' + label + '<span class="slider"><input type="range" ' + a + ' min="' + lo + '" max="' + hi +
          '" step="' + (p.step || 1) + '" value="' + esc(shown) + '"><output>' + esc(shown) + esc(p.unit || '') + '</output></span></div>';
      case 'number':
        return '<div class="row">' + label + '<input type="number" style="width:120px" ' + a + ' value="' + esc(value) + '"></div>';
      case 'weblogin':
        return '<div class="row">' + label + '<button class="btn" data-weblogin="' + esc(p.url) + '" data-title="' + esc(p.title || p.label) + '">' + esc(p.button || 'Anmelden') + '</button></div>';
      default:
        return '<div class="row stack">' + label + '<input type="' + (p.secret ? 'password' : 'text') + '" autocomplete="off" spellcheck="false" ' + a + ' value="' + esc(value) + '"></div>';
    }
  }

  /** Akzentfarbe eines Widgets, wenn unter "Allgemein" eine einheitliche Farbe gilt (own: eigener Wert oder undefined). */
  function accentPropHtml(p, own) {
    var mine = own !== undefined;
    return '<div class="row"><label>' + esc(p.label || p.key) + '<span class="sub">' +
      (mine ? 'Eigene Farbe' : 'Einheitlich (Allgemein)') + '</span></label>' +
      (mine ? '<button class="btn small ghost" data-accent-reset title="Einheitliche Akzentfarbe aus „Allgemein“ verwenden">Einheitlich</button>' : '') +
      '<input type="color" data-prop="' + esc(p.key) + '" value="' + esc(mine ? own : S.config.accentColor) + '"></div>';
  }

  // Zustand des Virtual Stream Deck (vom Host)
  function nativeHtml(it) {
    var st = S.native[it.id] || {};
    var html = '<div class="spotify-box">';
    if (st.found) {
      html += '<div class="sp-state on"><i></i>Angedockt: „' + esc(st.title) + '“' + (st.w ? '  ·  ' + st.w + '×' + st.h : '') + '</div>';
      if (st.w && (st.w > it.w || st.h > it.h)) html += '<div class="sp-msg err">Das Stream Deck ist größer als die Kachel – Kachel vergrößern oder in der Stream-Deck-App kleiner stellen.</div>';
    } else if (st.appRunning === false) {
      html += '<div class="sp-state"><i></i>Stream-Deck-App läuft nicht</div>';
    } else {
      html += '<div class="sp-state"><i></i>Virtual Stream Deck nicht gefunden</div>' +
        '<div class="sp-msg">In der Elgato Stream Deck App ein <b>Virtual Stream Deck</b> anlegen und anzeigen. Xeneon Deck holt es automatisch in diese Kachel.</div>';
      var wins = st.windows || [];
      if (wins.length) {
        html += '<div class="sp-msg">Sichtbare Fenster der Stream-Deck-App – zum Übernehmen antippen:</div><div class="sp-actions">' +
          wins.map(function (w) { return '<button class="btn small" data-pick-window="' + esc(w) + '">' + esc(w) + '</button>'; }).join('') + '</div>';
      }
    }
    return html + '</div>';
  }

  /** Eine Gruppe im Inspektor; Gruppen verteilen sich bei genug Breite auf zwei Spalten. */
  function grp(title, body, wide) {
    return '<div class="grp' + (wide ? ' wide' : '') + '">' + (title ? '<div class="group-title">' + esc(title) + '</div>' : '') + body + '</div>';
  }

  function renderInspector() {
    var box = $('inspector');
    var it = selected();
    $('btnRemove').hidden = !it;
    if (!it) {
      $('inspTitle').textContent = 'Eigenschaften';
      box.innerHTML = '<div class="empty">Wähle ein Element in der Vorschau oder in der Liste.</div>';
      return;
    }
    var kind = S.sel.kind;
    $('inspTitle').textContent = itemName(kind, it);
    var html, sa = kind === 'widget' ? stackAnchor(it) : null, sm = kind === 'widget' && !sa ? stackMembers(it) : [];
    if (sa) {
      html = grp('Stapel',
        '<div class="note">Liegt im Stapel von <b>' + esc(itemName('widget', sa)) + '</b> und übernimmt dessen Position und Größe. ' +
        'Auf dem Edge senkrecht wischen, um zu wechseln.</div>' +
        '<div class="actions"><button class="btn small" data-stack-act="stackfront">Nach vorne</button>' +
        '<button class="btn small" data-stack-act="unstack">Aus Stapel lösen</button></div>');
    } else {
      var geo = geoHtml(it);
      if (sm.length) geo += '<div class="note" style="margin-top:10px">Im Stapel darunter: ' + sm.map(function (m) { return '<b>' + esc(itemName('widget', m)) + '</b>'; }).join(', ') +
        '. Auf dem Edge senkrecht wischen, um zu wechseln.</div>' +
        '<div class="actions"><button class="btn small" data-stack-act="dissolve">Stapel auflösen</button></div>';
      else if (kind === 'widget' && canStack(it)) geo += '<p class="tip">Rechtsklick → „Stapeln auf …“ legt mehrere Widgets übereinander.</p>';
      html = grp('Position und Größe', geo);
    }

    if (kind === 'area') {
      html += grp('Freier Bereich',
        '<div class="row stack"><label>Name</label><input type="text" id="areaName" value="' + esc(it.name || '') + '"></div>' +
        '<p class="tip">Xeneon Deck lässt diese Fläche frei. Lege das <b>Virtual Stream Deck</b> der Stream-Deck-App genau darauf, ' +
        'dann bleibt es sichtbar und per Touch bedienbar.</p>');
    } else {
      var m = manifest(it.type);
      if (!m) {
        html += grp('', '<div class="note warn">Widget-Typ „' + esc(it.type) + '“ wurde nicht gefunden.</div>');
      } else {
        var settings = it.settings || (it.settings = {});
        if (m.native === 'streamdeck') html += grp('Status', nativeHtml(it));
        var groups = [], cur = null;
        (m.properties || []).forEach(function (p) {
          if (!cur || p.group !== cur.title) groups.push(cur = { title: p.group, body: '' });
          // Boxen mit eigener Oberflaeche (Anmeldungen) wachsen beim Bedienen: volle Breite, sonst springen die Spalten um
          if (window.DeckSettingsTypes && DeckSettingsTypes[p.type]) cur.wide = true;
          var v = settings[p.key];
          if (p.key === 'accentColor' && p.type === 'color' && S.config.accentColor) { cur.body += accentPropHtml(p, v); return; }
          if (v === undefined) v = p['default'];
          cur.body += propHtml(p, v);
        });
        groups.forEach(function (g) { html += grp(g.title || 'Einstellungen', g.body, g.wide); });
        var glass = it.glass === undefined ? 24 : it.glass;
        html += grp('Kachel',
          '<div class="row"><label>Glas-Unschärfe<span class="sub">Wirkt nur bei Transparenz</span></label>' +
          '<span class="slider"><input type="range" data-tile="glass" min="0" max="60" step="2" value="' + glass + '"><output>' + glass + ' px</output></span></div>');
      }
    }
    box.innerHTML = html;
  }

  var inspector = $('inspector');

  function onInspectorInput(e) {
    var it = selected();
    if (!it) return;
    if (eachType(function (x) { return x.input && x.input(e, api); })) return;
    var t = e.target;

    if (t.dataset.geo) {
      var v = parseInt(t.value, 10);
      if (!isFinite(v)) return;
      it[t.dataset.geo] = v;
      if (e.type === 'change') { normalize(S.sel.kind, it); updateGeoInputs(it); }
      renderPreview(); updateItemList(); save();
      return;
    }
    if (t.dataset.tile) {
      it[t.dataset.tile] = Number(t.value);
      var o = t.parentNode.querySelector('output');
      if (o) o.textContent = t.value + ' px';
      save(60);
      return;
    }
    if (t.id === 'areaName') {
      it.name = t.value;
      renderPreview(); updateItemList(); $('inspTitle').textContent = itemName('area', it); save(300);
      return;
    }
    if (t.hasAttribute('data-list-on')) { saveList(t.closest('[data-list]')); return; }
    if (t.dataset.prop) {
      var m = manifest(it.type), p = m && (m.properties || []).find(function (x) { return x.key === t.dataset.prop; });
      var val;
      if (t.type === 'checkbox') val = t.checked;
      else if (t.type === 'range' || t.type === 'number') {
        val = Number(t.value);
        if (p && p.invert) val = (p.min || 0) + (p.max == null ? 100 : p.max) - val;
        var out = t.parentNode.querySelector('output');
        if (out) out.textContent = t.value + ((p && p.unit) || '');
      } else val = t.value;
      it.settings = it.settings || {};
      it.settings[t.dataset.prop] = val;
      save(t.type === 'text' ? 300 : 80);
      // Aus "Einheitlich" wird "Eigene Farbe" (erst nach dem Auswaehlen, sonst schliesst der Farbwaehler)
      if (t.dataset.prop === 'accentColor' && S.config.accentColor && e.type === 'change') renderInspector();
    }
  }
  inspector.addEventListener('input', onInspectorInput);
  inspector.addEventListener('change', onInspectorInput);

  inspector.addEventListener('click', function (e) {
    var t = e.target;
    if (t.dataset.stackAct) {
      var sit = selected();
      if (sit) {
        if (t.dataset.stackAct === 'unstack') unstack(sit);
        else if (t.dataset.stackAct === 'dissolve') dissolveStack(sit);
        else stackToFront(sit);
        renderPreview(); updateItemList(); renderInspector();
        save(0);
      }
      return;
    }
    if (t.hasAttribute('data-accent-reset')) {
      var ait = selected();
      if (ait && ait.settings) { delete ait.settings.accentColor; save(0); renderInspector(); }
      return;
    }
    if (t.dataset.pickWindow) {
      var it = selected();
      if (it) { it.settings = it.settings || {}; it.settings.windowTitle = t.dataset.pickWindow; save(0); renderInspector(); }
      return;
    }
    var mv = t.closest('[data-list-move]');
    if (mv) {
      var row = mv.closest('.pl-row'), dir = Number(mv.dataset.listMove);
      var other = dir < 0 ? row.previousElementSibling : row.nextElementSibling;
      if (other) {
        row.parentNode.insertBefore(row, dir < 0 ? other : other.nextElementSibling);
        saveList(row.closest('[data-list]'));
      }
      return;
    }
    var wl = t.closest('[data-weblogin]');
    if (wl) { send({ type: 'webLogin', url: wl.dataset.weblogin, title: wl.dataset.title }); return; }
    // Knoepfe der Anmelde-Boxen (integrations.js)
    eachType(function (x) { return x.click && x.click(e, api); });
  });

  // ------------------------------------------------------------ Allgemein

  function renderGeneral() {
    var c = S.config;
    var screens = S.screens.map(function (s, i) {
      var name = s.id.replace(/^\\\\\.\\/, '') + '  ·  ' + s.w + '×' + s.h + (s.primary ? '  (Hauptbildschirm)' : '') + (s.looksLikeEdge ? '  – Edge?' : '');
      return '<option value="' + esc(s.id) + '"' + (c.display === s.id ? ' selected' : '') + '>' + esc(name) + '</option>';
    }).join('');
    var tb = S.taskbarAll;
    var bgColor = c.backgroundMode === 'color';
    function card(id, title, body) { return '<section class="card"' + (id ? ' id="' + id + '"' : '') + '><h2>' + title + '</h2>' + body + '</section>'; }
    function slider(id, min, max, step, value, unit) {
      return '<span class="slider"><input type="range" id="' + id + '" min="' + min + '" max="' + max + '" step="' + step + '" value="' + value + '"><output>' + value + ' ' + unit + '</output></span>';
    }
    $('general').innerHTML =
      card('cardScreen', 'Edge-Bildschirm',
        '<div class="row stack"><select id="gDisplay" aria-label="Edge-Bildschirm"><option value="auto"' + (c.display === 'auto' || !c.display ? ' selected' : '') +
          '>Automatisch (Bildschirm mit 2560×720)</option>' + screens + '</select></div>' +
        '<div class="row"><label>Immer im Vordergrund<span class="sub">Andere Fenster verdecken das Edge nicht</span></label>' + switchHtml('id="gTop"', !!c.alwaysOnTop) + '</div>') +

      card('', 'Maus und Touch',
        '<div class="row"><label>Maus auf dem Edge sperren<span class="sub">Nur Touch bedient das Edge</span></label>' + switchHtml('id="gMouse"', c.blockMouse !== false) + '</div>' +
        '<div class="row"><label>Maus-Knopf auf dem Edge<span class="sub">Hebt die Sperre per Touch auf</span></label>' + switchHtml('id="gMouseBtn"', c.mouseButton !== false) + '</div>' +
        (c.mouseButton !== false ? '<div class="row"><label>Ecke des Knopfs</label><select id="gMouseCorner">' +
          [['top-left', 'Oben links'], ['top-right', 'Oben rechts'], ['bottom-left', 'Unten links'], ['bottom-right', 'Unten rechts']].map(function (o) {
            return '<option value="' + o[0] + '"' + ((c.mouseButtonCorner || 'top-left') === o[0] ? ' selected' : '') + '>' + o[1] + '</option>';
          }).join('') + '</select></div>' : '')) +

      card('', 'Hintergrund',
        '<div class="row"><label>Quelle</label><select id="gBgMode">' +
          '<option value="wallpaper"' + (!bgColor ? ' selected' : '') + '>Windows-Hintergrund</option>' +
          '<option value="color"' + (bgColor ? ' selected' : '') + '>Farbe</option></select></div>' +
        '<div class="row"><label>' + (bgColor ? 'Farbe' : 'Ersatzfarbe<span class="sub">Falls kein Hintergrundbild da ist</span>') + '</label>' +
          '<input type="color" id="gBg" value="' + esc(c.background || '#000000') + '"></div>' +
        '<div class="row"><label>Abdunkeln</label>' + slider('gDim', 0, 90, 5, c.backgroundDim || 0, '%') + '</div>' +
        '<div class="row"><label>Unschärfe</label>' + slider('gBlur', 0, 40, 2, c.backgroundBlur || 0, 'px') + '</div>') +

      card('', 'Kacheln',
        '<div class="row"><label>Abstand</label>' + slider('gGap', 0, 48, 2, c.gap || 0, 'px') + '</div>' +
        '<div class="row"><label>Eckenradius</label>' + slider('gRadius', 0, 60, 2, c.radius || 0, 'px') + '</div>' +
        accentRows(c)) +

      card('cardOwn', 'Eigene Widgets', renderOwnWidgets()) +

      card('', 'Windows',
        '<div class="row"><label>Mit Windows starten</label>' + switchHtml('id="gAuto"', S.autostart) + '</div>' +
        '<div class="row"><label>Taskleiste auf allen Bildschirmen<span class="sub">Aus: nur auf dem Hauptbildschirm' +
          (tb === null ? ' (jetzt: Windows-Standard)' : '') + '</span></label>' + switchHtml('id="gTaskbar"', tb !== false) + '</div>') +

      (S.extensions.length ? card('', 'Browser-Erweiterungen',
        S.extensions.map(function (x) {
          return '<div class="row"><label>' + esc(x.name) + '</label>' +
            (x.hasOptions ? '<button class="btn small" data-ext="' + esc(x.id) + '">Einstellungen</button>' : '') + '</div>';
        }).join('')) : '') +

      (S.devMode ? card('', 'Entwicklung',
        '<p class="lead">Änderungen in web/ werden sofort geladen.</p>' +
        '<div class="actions"><button class="btn" id="gDevEdge">DevTools Edge</button><button class="btn" id="gDevSettings">DevTools Einstellungen</button></div>') : '');
  }

  /** Widgets mit eigener Akzentfarbe (weichen von der einheitlichen ab). */
  function ownAccentWidgets() {
    return widgets().filter(function (w) { return w.settings && w.settings.accentColor !== undefined && hasAccent(w.type); });
  }

  function hasAccent(type) {
    var m = manifest(type);
    return !!(m && (m.properties || []).some(function (p) { return p.key === 'accentColor'; }));
  }

  /** Einheitliche Akzentfarbe: gilt fuer jedes Widget mit accentColor, das keine eigene Farbe hat. */
  function accentRows(c) {
    var on = !!c.accentColor, own = ownAccentWidgets().length;
    var h = '<div class="row"><label>Einheitliche Akzentfarbe<span class="sub">' +
      (on ? 'Für alle Widgets ohne eigene Farbe' : 'Aus: jedes Widget nutzt seine Standardfarbe') + '</span></label>' +
      switchHtml('id="gAccentOn"', on) + '</div>';
    if (!on) return h;
    h += '<div class="row"><label>Akzentfarbe</label><input type="color" id="gAccent" value="' + esc(c.accentColor) + '"></div>';
    if (own) h += '<div class="row"><label>' + (own === 1 ? '1 Widget hat' : own + ' Widgets haben') + ' eine eigene Farbe' +
      '<span class="sub">Ändern lässt sie sich in den Eigenschaften des Widgets</span></label>' +
      '<button class="btn small" id="gAccentAll">Alle angleichen</button></div>';
    return h;
  }

  /** Eigene Widgets (%APPDATA%\XeneonDeck\widgets): Liste, nicht geladene mit Grund, Installieren aus ZIP. */
  function renderOwnWidgets() {
    var h = '';
    S.widgetProblems.forEach(function (p) {
      h += '<div class="row problem"><label>' + esc(p.name) + ' <em class="tag warn">nicht geladen</em>' +
        '<span class="sub">' + esc(p.reason) + '</span></label></div>';
    });
    S.userWidgets.forEach(function (t) {
      var m = manifest(t) || {};
      var used = widgets().filter(function (w) { return w.type === t; }).length;
      h += '<div class="row"><label>' + esc(m.name || t) +
        '<span class="sub">' + (used ? used + (used === 1 ? ' Kachel' : ' Kacheln') : 'Nicht im Layout') + '</span></label>' +
        '<button class="btn small danger" data-remove-widget="' + esc(t) + '">Entfernen</button></div>';
    });
    if (!S.userWidgets.length && !S.widgetProblems.length)
      h += '<p class="lead">Noch keine. Widgets werden meist als ZIP weitergegeben.</p>';
    if (S.widgetMsg) {
      h += '<div class="widget-msg ' + (S.widgetMsg.ok ? 'ok' : 'err') + '">' + esc(S.widgetMsg.text) +
        (S.widgetMsg.addType && manifest(S.widgetMsg.addType) ? ' <button class="btn small primary" data-add-widget="' + esc(S.widgetMsg.addType) + '">Zum Layout hinzufügen</button>' : '') +
        '</div>';
    }
    h += '<div class="actions"><button class="btn" id="gWidgetZip">Aus ZIP installieren…</button>' +
      '<button class="btn ghost" id="gWidgetDir" title="' + esc(S.widgetFolder) + '">Ordner öffnen</button></div>';
    return h;
  }

  /** Antwort des Hosts auf Installieren/Entfernen. */
  function onWidgetResult(d) {
    var removed = d.ok && S.pendingRemove && S.pendingRemove === d.widgetType;
    S.pendingRemove = null;
    S.widgetMsg = { ok: !!d.ok, text: d.text || '', addType: d.ok && !removed && !d.updated ? d.widgetType : null };
    if (removed) {
      // Kacheln des entfernten Widgets mit entfernen (Stapel ruecken nach wie beim normalen Entfernen)
      widgets().filter(function (w) { return w.type === d.widgetType; }).forEach(function (w) {
        select({ kind: 'widget', id: w.id });
        removeSelected(true);
      });
    }
    renderGeneral();
  }

  var general = $('general');
  general.addEventListener('input', function (e) {
    var t = e.target, c = S.config;
    if (t.id === 'gGap') { c.gap = Number(t.value); t.nextElementSibling.textContent = t.value + ' px'; save(60); }
    else if (t.id === 'gRadius') { c.radius = Number(t.value); t.nextElementSibling.textContent = t.value + ' px'; save(60); }
    else if (t.id === 'gBg') { c.background = t.value; save(80); }
    else if (t.id === 'gAccent') { c.accentColor = t.value; save(80); }
    else if (t.id === 'gDim') { c.backgroundDim = Number(t.value); t.nextElementSibling.textContent = t.value + ' %'; save(60); }
    else if (t.id === 'gBlur') { c.backgroundBlur = Number(t.value); t.nextElementSibling.textContent = t.value + ' px'; save(60); }
  });
  general.addEventListener('change', function (e) {
    var t = e.target, c = S.config;
    if (t.id === 'gDisplay') { c.display = t.value; save(0); }
    else if (t.id === 'gBgMode') { c.backgroundMode = t.value; save(0); renderGeneral(); }
    else if (t.id === 'gMouse') { c.blockMouse = t.checked; save(0); }
    else if (t.id === 'gMouseBtn') { c.mouseButton = t.checked; save(0); renderGeneral(); }
    else if (t.id === 'gMouseCorner') { c.mouseButtonCorner = t.value; save(0); }
    else if (t.id === 'gAccentOn') {
      if (t.checked) c.accentColor = '#7c9cff'; else delete c.accentColor;
      save(0); renderGeneral(); renderInspector();
    }
    else if (t.id === 'gTop') { c.alwaysOnTop = t.checked; save(0); }
    else if (t.id === 'gAuto') send({ type: 'setAutostart', on: t.checked });
    else if (t.id === 'gTaskbar') send({ type: 'setTaskbarAllDisplays', on: t.checked });
  });
  general.addEventListener('click', function (e) {
    var ext = e.target.closest('[data-ext]');
    if (ext) { send({ type: 'openExtension', id: ext.dataset.ext }); return; }
    var rm = e.target.closest('[data-remove-widget]');
    if (rm) {
      var t = rm.dataset.removeWidget, m = manifest(t) || {};
      var used = widgets().filter(function (w) { return w.type === t; }).length;
      if (!confirm('Eigenes Widget „' + (m.name || t) + '“ löschen?' +
        (used ? '\n\n' + (used === 1 ? 'Seine Kachel wird' : 'Seine ' + used + ' Kacheln werden') + ' dabei aus dem Layout entfernt.' : '') +
        '\n\nDer Ordner wird dauerhaft gelöscht.')) return;
      S.pendingRemove = t;
      send({ type: 'removeWidget', widgetType: t });
      return;
    }
    var add = e.target.closest('[data-add-widget]');
    if (add) { S.widgetMsg = null; addWidget(add.dataset.addWidget); renderGeneral(); return; }
    if (e.target.id === 'gAccentAll') {
      ownAccentWidgets().forEach(function (w) { delete w.settings.accentColor; });
      save(0); renderGeneral(); renderInspector();
      return;
    }
    if (e.target.id === 'gWidgetZip') { S.widgetMsg = null; send({ type: 'installWidget' }); return; }
    if (e.target.id === 'gWidgetDir') { send({ type: 'openWidgetFolder' }); return; }
    if (e.target.id === 'gReload') send({ type: 'reloadEdge' });
    else if (e.target.id === 'gDevEdge') send({ type: 'devtools', target: 'edge' });
    else if (e.target.id === 'gDevSettings') send({ type: 'devtools', target: 'settings' });
  });

  // ------------------------------------------------------------ Status

  function renderStatus() {
    var edge = S.screens.find(function (s) { return s.id === S.edgeScreen; });
    // Ruhig, solange alles passt; Warnungen sind Knoepfe und fuehren zur passenden Karte unter "Allgemein"
    var np = S.widgetProblems.length, html = '';
    if (np) html += '<button class="pill warn" data-goto="cardOwn" title="Details unter „Allgemein → Eigene Widgets“"><i></i>' + np + (np === 1 ? ' Widget' : ' Widgets') + ' nicht geladen</button>';
    if (S.devMode) html += '<span class="pill" title="Änderungen in web/ werden sofort geladen"><i></i>Entwicklermodus</span>';
    html += edge
      ? '<span class="pill ok" title="' + esc(edge.id.replace(/^\\\\\.\\/, '')) + ' · ' + edge.w + '×' + edge.h + '"><i></i>Edge verbunden · ' +
        (S.config.blockMouse !== false ? 'Maus gesperrt' : 'Maus frei') + '</span>'
      : '<button class="pill warn" data-goto="cardScreen"><i></i>Edge nicht gefunden – Bildschirm wählen</button>';
    $('status').innerHTML = html;
  }

  // ------------------------------------------------------------ Nachrichten vom Host

  if (host) {
    host.addEventListener('message', function (e) {
      var d = e.data;
      if (!d) return;
      if (d.type === 'state') {
        // Lokale, noch nicht gesendete Aenderungen nicht ueberschreiben.
        if (!S.savePending || !S.config) S.config = d.config;
        S.manifests = d.manifests || {};
        S.canvas = d.canvas || S.canvas;
        S.screens = d.screens || [];
        S.edgeScreen = d.edgeScreen;
        S.autostart = !!d.autostart;
        S.taskbarAll = d.taskbarAllDisplays;
        S.devMode = !!d.devMode;
        S.extensions = d.extensions || [];
        S.redirectUri = d.redirectUri || S.redirectUri;
        S.native = d.native || {};
        S.widgetFolder = d.widgetFolder || '';
        S.userWidgets = d.userWidgets || [];
        S.widgetProblems = d.widgetProblems || [];
        $('version').textContent = 'Version ' + (d.version || '');
        if (S.sel && !selected()) S.sel = null;
        if (!S.sel) {
          var first = allItems()[0];
          if (first) S.sel = { kind: first.kind, id: first.item.id };
        }
        renderAll();
      } else if (d.type === 'native') {
        var before = JSON.stringify(S.native[S.sel && S.sel.id]);
        S.native = d.native || {};
        var focused = document.activeElement && inspector.contains(document.activeElement);
        if (!drag && !focused && JSON.stringify(S.native[S.sel && S.sel.id]) !== before) renderInspector();
      } else if (d.type === 'status') {
        if (d.native) S.native = d.native;
        S.screens = d.screens || S.screens;
        S.edgeScreen = d.edgeScreen;
        var cv = d.canvas || S.canvas;
        var canvasChanged = cv.width !== S.canvas.width || cv.height !== S.canvas.height;
        S.canvas = cv;
        if (canvasChanged && !drag) renderPreview();
        renderStatus();
      } else if (d.type === 'widgetResult') {
        onWidgetResult(d);
      } else {
        // Ergebnisse von Anmeldungen (spotifyResult, twitchResult, discordResult ...)
        eachType(function (t) { return t.message && t.message(d, api); });
      }
    });
    send({ type: 'ready' });
  }

  function renderAll() {
    renderStatus();
    renderPreview();
    updateItemList();
    renderInspector();
    renderGeneral();
  }
})();
