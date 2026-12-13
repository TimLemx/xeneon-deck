/*
 * Xeneon Deck – Einstellungen: verbindet die Teile (model.js, preview.js, inspector.js, menu.js, undo.js, general.js,
 * integrations.js), Elementliste, Hinzufuegen/Entfernen/Verschieben, Reiter, Seiten, Statuszeile
 * und Nachrichten vom Host.
 */
(function () {
  'use strict';

  var api = window.DeckSettingsModel();
  var host = api.host;
  var S = api.S, $ = api.$, esc = api.esc, send = api.send, save = api.save, uid = api.uid,
    widgets = api.widgets, pageCount = api.pageCount, pageOf = api.pageOf, showPage = api.showPage,
    stackAnchor = api.stackAnchor, stackMembers = api.stackMembers, syncStacks = api.syncStacks,
    find = api.find, selected = api.selected, manifest = api.manifest, itemName = api.itemName, iconUrl = api.iconUrl,
    normalize = api.normalize, place = api.place, moveToPage = api.moveToPage, eachType = api.eachType;

  // Was die Teile von hier brauchen (Funktionsdeklarationen weiter unten)
  api.select = select;
  api.addWidget = addWidget;
  api.removeSelected = removeSelected;
  api.removeFrom = removeFrom;
  api.duplicateSelected = duplicateSelected;
  api.moveSelectedTo = moveSelectedTo;
  api.stackAct = stackAct;
  api.focusItem = focusItem;
  api.focusInspector = function () { inspector.focusFirst(); };
  api.dragging = function () { return preview.dragging(); };
  api.renderPreview = renderPreview;
  api.updateItemList = updateItemList;
  api.updateGeo = function (it) { inspector.updateGeo(it); };
  api.render = function () { inspector.render(); };   // Inspektor neu zeichnen (integrations.js)
  api.renderAll = renderAll;

  var preview = window.DeckSettingsPreview(api);
  var undo = window.DeckSettingsUndo(api);
  var inspector = window.DeckSettingsInspector(api);
  var general = window.DeckSettingsGeneral(api);
  window.DeckSettingsMenu(api);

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
    if (list.length) box.setAttribute('role', 'listbox'); else box.removeAttribute('role');
    if (!list.length) { box.innerHTML = '<div class="empty">Noch leer. Oben über „+ Widget“ hinzufügen.</div>'; return; }
    var stop = selected() || list.filter(function (w) { return pageOf(w) === 0 && !stackAnchor(w); })[0] || list[0];   // einziger Tab-Stopp der Liste
    function row(w, member) {
      var ico = iconUrl(w.type) ? '<img alt="" src="' + esc(iconUrl(w.type)) + '">' : '<div class="no-ico"></div>';
      return '<div class="item' + (S.sel === w.id ? ' selected' : '') + (member ? ' member' : '') + '" data-id="' + esc(w.id) + '" role="option" aria-selected="' + (S.sel === w.id) + '" tabindex="' + (w === stop ? 0 : -1) + '"' +
        (member ? ' title="Im Stapel von ' + esc(itemName(stackAnchor(w))) + '"' : '') + '>' + ico +
        '<div class="item-text"><span class="item-t">' + esc(itemName(w)) + '</span>' +
        (member ? '' : '<span class="item-s">' + w.w + '×' + w.h + '</span>') + '</div></div>';
    }
    // Nach Seiten gruppiert; gestapelte Widgets eingerueckt unter ihrem Stapel
    var h = '', pages = pageCount();
    for (var p = 0; p < pages; p++) {
      var onPage = list.filter(function (w) { return pageOf(w) === p && !stackAnchor(w); });
      if (pages > 1) h += '<div class="page-head" role="presentation">Seite ' + (p + 1) + '</div>';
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
  // Tastatur: ein Tab-Stopp, Pfeile waehlen (der Fokus waehlt aus), Eingabe springt in die Eigenschaften
  $('items').addEventListener('focusin', function (e) {
    var el = e.target.closest('.item');
    if (el && S.sel !== el.dataset.id) select(el.dataset.id);
  });

  function itemRows() { return Array.prototype.slice.call(document.querySelectorAll('#items .item')); }
  $('items').addEventListener('keydown', function (e) {
    var el = e.target.closest('.item');
    if (!el || e.ctrlKey || e.altKey || e.metaKey) return;
    var rows = itemRows(), i = rows.indexOf(el), to = null;
    if (e.key === 'ArrowDown') to = rows[i + 1];
    else if (e.key === 'ArrowUp') to = rows[i - 1];
    else if (e.key === 'Home') to = rows[0];
    else if (e.key === 'End') to = rows[rows.length - 1];
    else if (e.key === 'Enter') api.focusInspector();
    else if (e.key === 'Delete') removeFrom($('items'));
    else return;
    e.preventDefault();
    if (to) to.focus();
  });

  /** Tastaturfokus auf das gewaehlte Element in box (Vorschau oder Liste), sonst auf ihren Tab-Stopp. */
  function focusItem(box) {
    var el = S.sel && box.querySelector('[data-id="' + CSS.escape(S.sel) + '"]') || box.querySelector('[tabindex="0"]');
    if (el) el.focus({ preventScroll: true });
  }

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

  // ------------------------------------------------------------ Hinzufuegen / Entfernen / Verschieben

  /** Hinweis, wenn Widgets mangels Platz nicht auf der Seite from gelandet sind. */
  function noteMoved(list, from) {
    var moved = list.filter(function (w) { return pageOf(w) !== from; });
    if (!moved.length) return;
    undo.offer('Kein Platz auf Seite ' + (from + 1) + ': ' + (moved.length === 1 ? '„' + itemName(moved[0]) + '“ liegt jetzt auf Seite ' + (pageOf(moved[0]) + 1)
      : moved.length + ' Widgets liegen jetzt auf anderen Seiten'));
  }

  /** Neues Widget auf einen freien Platz legen, waehlen und speichern. */
  function insert(w) {
    var from = S.page;
    widgets().push(w);
    place(w, from);
    normalize(w);
    save(0);          // vor select: liegt es auf einer neuen Seite, muss der Edge sie vor dem Sprung kennen
    select(w.id);
    noteMoved([w], from);
  }

  function addWidget(type) {
    var m = manifest(type) || {};
    var size = m.defaultSize || { w: 760, h: 720 };
    insert({ id: uid(type), type: type, page: S.page, x: 0, y: 0, w: size.w, h: size.h, settings: {} });
  }

  function duplicateSelected() {
    var it = selected();
    if (!it) return;
    var copy = JSON.parse(JSON.stringify(it));
    copy.id = uid(it.type);
    delete copy.stack;
    insert(copy);
  }

  /** Gewaehltes Widget auf eine Seite verschieben (Kontextmenue). */
  function moveSelectedTo(page) {
    var it = selected();
    if (!it) return;
    var fits = moveToPage(it, page);
    save(0);
    select(it.id);
    if (!fits) undo.offer('Kein Platz auf Seite ' + (page + 1) + ': „' + itemName(it) + '“ überdeckt dort andere Widgets');
  }

  /** Stapel aendern (Kontextmenue, Inspektor): stack (auf target), unstack, stackfront, dissolve. */
  function stackAct(act, it, target) {
    var from = pageOf(stackAnchor(it) || it);
    var freed = act === 'dissolve' ? stackMembers(it) : act === 'unstack' ? [it] : [];
    if (act === 'dissolve') api.dissolveStack(it);
    else if (act === 'unstack') api.unstack(it);
    else if (act === 'stackfront') api.stackToFront(it);
    else if (target) api.stackOnto(it, target);
    save(0);
    select(it.id);
    noteMoved(freed, from);
  }

  /** Gewaehltes Widget entfernen. Ohne Rueckfrage, dafuer mit Rueckgaengig; quiet: ohne Leiste (z. B. Widget-Typ deinstalliert). */
  function removeSelected(quiet) {
    if (!S.sel) return;
    var list = widgets();
    var i = list.findIndex(function (x) { return x.id === S.sel; });
    if (i < 0) return;
    var name = itemName(list[i]);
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
    if (quiet !== true) undo.offer('„' + name + '“ entfernt');
  }

  /** Per Tastatur oder Menue entfernen: danach das naechste Widget derselben Seite waehlen, der Fokus bleibt in box. */
  function removeFrom(box) {
    var page = S.page;
    var ids = itemRows().map(function (el) { return el.dataset.id; }).filter(function (id) { return pageOf(find(id)) === page; });
    var i = ids.indexOf(S.sel), next = ids[i + 1] || ids[i - 1];
    removeSelected();
    if (next) { select(next); focusItem(box); } else $('btnAdd').focus();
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
      S.config.widgets = widgets().filter(function (w) { return pageOf(w) !== p; });
      widgets().forEach(function (w) { if (pageOf(w) > p) w.page = pageOf(w) - 1; });
      S.config.pages = pageCount() - 1;
      if (S.sel && !selected()) S.sel = null;
      save(0);
      showPage(Math.min(p, pageCount() - 1));
      renderAll();
      undo.offer('Seite ' + (p + 1) + (onPage.length ? ' mit ' + onPage.length + (onPage.length === 1 ? ' Widget' : ' Widgets') : '') + ' gelöscht');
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
        S.mouseHotkeyTaken = !!d.mouseHotkeyTaken;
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
        undo.sync();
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
        if (S.config && S.mouseHotkeyTaken !== !!d.mouseHotkeyTaken) {
          S.mouseHotkeyTaken = !!d.mouseHotkeyTaken;
          general.render();
        }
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
