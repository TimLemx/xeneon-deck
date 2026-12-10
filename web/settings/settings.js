/*
 * Xeneon Deck – Einstellungen: verbindet die Teile (model.js, preview.js, inspector.js, general.js,
 * integrations.js), Elementliste, Rechtsklickmenue, Hinzufuegen/Entfernen, Reiter, Seiten, Statuszeile
 * und Nachrichten vom Host.
 */
(function () {
  'use strict';

  var api = window.DeckSettingsModel();
  var host = api.host;
  var S = api.S, $ = api.$, esc = api.esc, send = api.send, save = api.save, uid = api.uid,
    widgets = api.widgets, pageCount = api.pageCount, pageOf = api.pageOf, showPage = api.showPage,
    canStack = api.canStack, stackAnchor = api.stackAnchor, stackMembers = api.stackMembers, syncStacks = api.syncStacks,
    stackOnto = api.stackOnto, unstack = api.unstack, dissolveStack = api.dissolveStack, stackToFront = api.stackToFront,
    find = api.find, selected = api.selected, manifest = api.manifest, itemName = api.itemName, iconUrl = api.iconUrl,
    normalize = api.normalize, freeSpot = api.freeSpot, eachType = api.eachType;

  // Was die Teile von hier brauchen (Funktionsdeklarationen weiter unten)
  api.select = select;
  api.addWidget = addWidget;
  api.removeSelected = removeSelected;
  api.renderPreview = renderPreview;
  api.updateItemList = updateItemList;
  api.updateGeo = function (it) { inspector.updateGeo(it); };
  api.render = function () { inspector.render(); };   // Inspektor neu zeichnen (integrations.js)
  api.renderAll = renderAll;

  var preview = window.DeckSettingsPreview(api);
  var undo = window.DeckSettingsUndo(api);
  var inspector = window.DeckSettingsInspector(api);
  var general = window.DeckSettingsGeneral(api);

  /** Vorschau samt Seiten-Reitern neu zeichnen. */
  function renderPreview() {
    renderPages();
    preview.render();
  }
  function renderInspector() { inspector.render(); }

  // ------------------------------------------------------------ Elementliste

  function updateItemList() {
    var box = $('items');
    var list = widgets();
    if (!list.length) { box.innerHTML = '<div class="empty">Noch leer. Oben über „+ Widget“ hinzufügen.</div>'; return; }
    function row(w, member) {
      var ico = iconUrl(w.type) ? '<img alt="" src="' + esc(iconUrl(w.type)) + '">' : '<div class="no-ico"></div>';
      return '<div class="item' + (S.sel === w.id ? ' selected' : '') + (member ? ' member' : '') + '" data-id="' + esc(w.id) + '" tabindex="0"' +
        (member ? ' title="Im Stapel von ' + esc(itemName(stackAnchor(w))) + '"' : '') + '>' + ico +
        '<div class="item-text"><span class="item-t">' + esc(itemName(w)) + '</span>' +
        (member ? '' : '<span class="item-s">' + w.w + '×' + w.h + '</span>') + '</div></div>';
    }
    // Nach Seiten gruppiert; gestapelte Widgets eingerueckt unter ihrem Stapel
    var h = '', pages = pageCount();
    for (var p = 0; p < pages; p++) {
      var onPage = list.filter(function (w) { return pageOf(w) === p && !stackAnchor(w); });
      if (pages > 1) h += '<div class="page-head">Seite ' + (p + 1) + '</div>';
      if (!onPage.length && pages > 1) h += '<div class="empty compact">Leer</div>';
      onPage.forEach(function (w) {
        h += row(w, false);
        stackMembers(w).forEach(function (m) { h += row(m, true); });
      });
    }
    // Tastaturfokus ueber das Neuzeichnen retten, aber nur auf dem gewaehlten Element:
    // der Fokus waehlt aus (focusin) und wuerde sonst eine neue Auswahl in der Vorschau zuruecknehmen
    var focused = document.activeElement && document.activeElement.closest && document.activeElement.closest('#items .item');
    var focusId = focused && focused.dataset.id;
    box.innerHTML = h;
    if (focusId && focusId === S.sel) {
      var again = box.querySelector('.item[data-id="' + CSS.escape(focusId) + '"]');
      if (again) again.focus({ preventScroll: true });
    }
  }
  $('items').addEventListener('click', function (e) {
    var el = e.target.closest('.item');
    if (el) select(el.dataset.id);
  });
  // Tastatur: Fokus waehlt aus (Tab/Umschalt+Tab), Pfeile bewegen danach das Element (preview.js)
  $('items').addEventListener('focusin', function (e) {
    var el = e.target.closest('.item');
    if (el && S.sel !== el.dataset.id) select(el.dataset.id);
  });

  /** Widget waehlen (Id oder null) und seine Seite zeigen. */
  function select(id) {
    var changed = S.sel !== id;
    S.sel = id;
    var it = id && find(id);
    if (it && pageOf(it) !== S.page) showPage(pageOf(it));
    if (it && changed) send({ type: 'highlight', widgetId: id });   // auf dem Edge kurz markieren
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
    // Kontextmenue-Taste / Umschalt+F10: ohne Mausposition am Element oeffnen
    var px = e.clientX, py = e.clientY;
    if (!px && !py) { var r = el.getBoundingClientRect(); px = r.left + 12; py = r.top + Math.min(r.height, 28); }
    select(el.dataset.id);
    var it = selected();
    if (!it) { closeCtx(); return; }
    // Kompakt: lange Listen (Stapelziele, Seiten) stehen in Untermenues
    function sub(label, items) {
      return '<div class="sub"><button class="sub-open">' + label + '<span class="chev"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 6l6 6-6 6" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg></span></button><div class="menu sub-menu">' + items + '</div></div>';
    }
    var stackHtml = '';
    if (canStack(it)) {
      // Stapel: mehrere Widgets in einer Kachel, senkrecht wischen zum Wechseln
      if (stackAnchor(it)) {
        stackHtml += '<button data-act="stackfront">Im Stapel nach vorne</button><button data-act="unstack">Aus Stapel lösen</button>';
      } else {
        var targets = widgets().filter(function (o) { return o !== it && !stackAnchor(o) && canStack(o) && pageOf(o) === pageOf(it); });
        if (targets.length) stackHtml += sub('Stapeln auf', targets.map(function (o) {
          return '<button data-act="stack" data-target="' + esc(o.id) + '">' + esc(itemName(o)) + '</button>';
        }).join(''));
        if (stackMembers(it).length) stackHtml += '<button data-act="dissolve">Stapel auflösen</button>';
      }
    }
    var pages = '';
    for (var i = 0; i < pageCount(); i++) if (i !== pageOf(it)) pages += '<button data-act="page" data-page="' + i + '">Seite ' + (i + 1) + '</button>';
    if (pageCount() < 12) pages += '<button data-act="page" data-page="' + pageCount() + '">Neue Seite</button>';
    ctx.innerHTML =
      '<button data-act="dup">Duplizieren</button>' +
      (stackHtml ? '<hr>' + stackHtml : '') +
      '<hr><button data-act="front">Nach vorne</button><button data-act="back">Nach hinten</button>' +
      (pages ? sub('Auf Seite verschieben', pages) : '') +
      '<hr><button data-act="remove" class="danger-item">Entfernen</button>';
    ctx.style.display = 'block';
    // Am Rand: Menue nach innen schieben, Untermenues nach links aufklappen
    var x = Math.max(4, Math.min(px, window.innerWidth - ctx.offsetWidth - 4));
    var y = Math.max(4, Math.min(py, window.innerHeight - ctx.offsetHeight - 4));
    ctx.classList.toggle('flip', x + ctx.offsetWidth + 220 > window.innerWidth);
    ctx.style.left = x + 'px';
    ctx.style.top = y + 'px';
  });
  document.addEventListener('click', function (e) { if (!ctx.contains(e.target)) closeCtx(); });
  window.addEventListener('blur', closeCtx);
  window.addEventListener('scroll', closeCtx, true);

  ctx.addEventListener('click', function (e) {
    var so = e.target.closest('.sub-open');
    if (so) { so.parentNode.classList.toggle('open'); return; }   // Untermenue auch per Klick
    var b = e.target.closest('button[data-act]');
    if (!b) return;
    closeCtx();
    var it = selected();
    if (!it) return;
    var act = b.dataset.act;
    if (act === 'remove') { removeSelected(); return; }
    if (act === 'stack' || act === 'unstack' || act === 'stackfront' || act === 'dissolve') {
      if (act === 'dissolve') dissolveStack(it); else
      if (act === 'stack') { var target = find(b.dataset.target); if (target) stackOnto(it, target); }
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
      save(0);
      showPage(to);
      renderPreview(); updateItemList();
      return;
    }
    if (act === 'dup') { duplicateSelected(); return; }
    // Reihenfolge = Ueberlagerung, wenn sich Elemente ueberschneiden
    var list = widgets();
    list.splice(list.indexOf(it), 1);
    if (act === 'front') list.push(it); else list.unshift(it);
    list.forEach(function (x, n) { x.z = n; });
    renderPreview(); updateItemList();
    save(0);
  });

  // ------------------------------------------------------------ Hinzufuegen / Entfernen

  function addWidget(type) {
    var m = manifest(type) || {};
    var size = m.defaultSize || { w: 760, h: 720 };
    var spot = freeSpot(size.w, size.h);
    var w = { id: uid(type), type: type, page: S.page, x: spot.x, y: spot.y, w: spot.w, h: spot.h, settings: {} };
    widgets().push(w);
    normalize(w);
    select(w.id);
    save(0);
  }

  function duplicateSelected() {
    var it = selected();
    if (!it) return;
    var copy = JSON.parse(JSON.stringify(it));
    copy.id = uid(it.type);
    var spot = freeSpot(it.w, it.h);
    copy.x = spot.x; copy.y = spot.y; copy.page = S.page;
    widgets().push(copy);
    normalize(copy);
    select(copy.id);
    save(0);
  }

  /** Gewaehltes Widget entfernen. Ohne Rueckfrage, dafuer mit Rueckgaengig; quiet: ohne (z. B. Widget-Typ deinstalliert). */
  function removeSelected(quiet) {
    if (!S.sel) return;
    var list = widgets();
    var i = list.findIndex(function (x) { return x.id === S.sel; });
    if (i < 0) return;
    var before = undo.snapshot(), name = itemName(list[i]);
    // Wird der Anker eines Stapels entfernt, uebernimmt das naechste Widget im Stapel seinen Platz
    syncStacks();
    var members = stackMembers(list[i]);
    if (members.length) {
      var next = members[0];
      delete next.stack;
      members.slice(1).forEach(function (m) { m.stack = next.id; });
    }
    list.splice(i, 1);
    select(null);
    save(0);
    if (quiet !== true) undo.offer('„' + name + '“ entfernt', before);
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
  $('btnRemove').addEventListener('click', function () { removeSelected(); });
  $('btnDup').addEventListener('click', duplicateSelected);

  // ------------------------------------------------------------ Ansichten (Reiter oben)

  function showView(name) {
    $('viewLayout').hidden = name !== 'layout';
    $('viewGeneral').hidden = name !== 'general';
    // Anzahl der Widgets mit eigener Akzentfarbe kann sich im Layout geaendert haben
    if (name === 'general' && S.config) general.render();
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
        (n > 1 && i === S.page ? '<span class="x" data-del="' + i + '" title="Seite löschen" aria-label="Seite löschen"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg></span>' : '') + '</button>';
    }
    if (n < 12) h += '<button class="page-tab add" data-add="1" title="Neue Seite">+ Seite</button>';
    $('pages').innerHTML = h;
  }

  $('pages').addEventListener('click', function (e) {
    var del = e.target.closest('[data-del]');
    if (del) {
      var p = Number(del.dataset.del);
      var onPage = widgets().filter(function (w) { return pageOf(w) === p; });
      var before = undo.snapshot();
      S.config.widgets = widgets().filter(function (w) { return pageOf(w) !== p; });
      widgets().forEach(function (w) { if (pageOf(w) > p) w.page = pageOf(w) - 1; });
      S.config.pages = pageCount() - 1;
      if (S.sel && !selected()) S.sel = null;
      save(0);
      showPage(Math.min(p, pageCount() - 1));
      renderAll();
      undo.offer('Seite ' + (p + 1) + (onPage.length ? ' mit ' + onPage.length + (onPage.length === 1 ? ' Widget' : ' Widgets') : '') + ' gelöscht', before);
      return;
    }
    var b = e.target.closest('.page-tab');
    if (!b) return;
    if (b.dataset.add) { S.config.pages = pageCount() + 1; save(0); showPage(pageCount() - 1); S.sel = null; }
    else showPage(Number(b.dataset.page));
    if (S.sel && selected() && pageOf(selected()) !== S.page) S.sel = null;
    renderPreview(); updateItemList(); renderInspector();
  });

  // ------------------------------------------------------------ Status

  function renderStatus() {
    var edge = S.screens.find(function (s) { return s.id === S.edgeScreen; });
    // Ruhig, solange alles passt; Warnungen sind Knoepfe und fuehren zur passenden Karte unter "Allgemein"
    var np = S.widgetProblems.length, html = '';
    if (np) html += '<button class="pill warn" data-goto="cardOwn" title="Details unter „Allgemein → Eigene Widgets“"><i></i>' + np + (np === 1 ? ' Widget' : ' Widgets') + ' nicht geladen</button>';
    if (S.update && S.update.latest && !S.update.busy) html += '<button class="pill new" data-goto="cardUpdate"><i></i>Version ' + esc(S.update.latest) + ' verfügbar</button>';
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
        S.integrations = d.integrations || {};
        S.native = d.native || {};
        S.widgetFolder = d.widgetFolder || '';
        S.userWidgets = d.userWidgets || [];
        S.widgetProblems = d.widgetProblems || [];
        S.version = d.version || '';
        S.update = d.update || null;
        $('version').textContent = 'Version ' + S.version;
        if (S.sel && !selected()) S.sel = null;
        if (!S.sel) {
          var first = widgets()[0];
          if (first) S.sel = first.id;
        }
        renderAll();
      } else if (d.type === 'native') {
        var before = JSON.stringify(S.native[S.sel]);
        S.native = d.native || {};
        if (!preview.dragging() && !inspector.hasFocus() && JSON.stringify(S.native[S.sel]) !== before) renderInspector();
      } else if (d.type === 'status') {
        if (d.native) S.native = d.native;
        S.screens = d.screens || S.screens;
        S.edgeScreen = d.edgeScreen;
        var cv = d.canvas || S.canvas;
        var canvasChanged = cv.width !== S.canvas.width || cv.height !== S.canvas.height;
        S.canvas = cv;
        if (canvasChanged && !preview.dragging()) renderPreview();
        renderStatus();
      } else if (d.type === 'update') {
        S.update = d.update || null;
        renderStatus();
        if (S.config) general.render();
      } else if (d.type === 'widgetResult') {
        general.onWidgetResult(d);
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
    general.render();
  }
})();
