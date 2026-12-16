/*
 * Xeneon Deck – Oberflaeche auf dem Edge: Seiten, Kacheln (ein iframe je Widget), Stapel, Gesten,
 * Browser-Overlays. Hintergrund in background.js, Seitenuebersicht in overview.js, Alarme in attention.js.
 * Aufbau und Nachrichten: docs/ARCHITECTURE.md
 */
(function () {
  'use strict';
  // Jeder Widget-Typ laeuft auf eigener Origin https://<typ>.widgets.xeneon.example (WidgetCatalog.cs):
  // kein Zugriff auf Shell, Host oder die Daten anderer Widgets.
  var WIDGET_DOMAIN = 'widgets.xeneon.example';
  function originOf(type) { return 'https://' + type + '.' + WIDGET_DOMAIN; }
  function hostPost(m) { if (window.chrome && chrome.webview) chrome.webview.postMessage(m); }
  var stage = document.getElementById('stage');
  // Sicherheitsnetz: bekommt ein Widget auf einer anderen Seite den Fokus, scrollt der Browser es
  // ins Bild – die Seiten stuenden dann versetzt. Jedes Scrollen sofort zuruecksetzen.
  document.addEventListener('scroll', function (e) {
    var el = e.target === document ? document.scrollingElement : e.target;
    if (el && (el.scrollLeft || el.scrollTop)) { el.scrollLeft = 0; el.scrollTop = 0; }
  }, true);
  var tiles = {};
  var slots = {};   // Rahmen je Kachel bzw. Stapel, nach Id des Ankers (siehe Stapel)
  var dotsEl = document.getElementById('dots');
  var page = 0, dotsTimer = null, dotsShown = false;
  var state = { config: null, manifests: {}, canvas: { width: 2560, height: 720 }, wallpaper: null, native: {} };

  function pageCount() { return Math.max(1, Math.min(12, Number(state.config && state.config.pages) || 1)); }
  function scale() { return window.innerWidth / (state.canvas.width || window.innerWidth); }

  // Gemeinsam mit background.js, overview.js und attention.js
  var api = {
    state: state, stage: stage, slots: slots, tiles: tiles, scale: scale, pageCount: pageCount, hostPost: hostPost,
    page: function () { return page; }, goTo: goTo, syncBrowsers: syncBrowsers, showInStack: showInStack
  };
  var background = window.DeckShellBackground(api);
  var overview = api.overview = window.DeckShellOverview(api);
  var attention = window.DeckShellAttention(api);

  // ---------------------------------------------------------------- Seiten

  function goTo(i, animate) {
    // In der Uebersicht wechselt nur das Antippen einer Seite (overview.js schliesst vorher)
    if (overview.isOpen()) return;
    var n = pageCount();
    var target = Math.max(0, Math.min(n - 1, i));
    var changed = target !== page;
    page = target;
    stage.classList.toggle('no-anim', animate === false);
    if (!changed && i !== target && animate !== false) {
      // Am Rand: kurz nachfedern
      var nudge = (i > target ? -1 : 1) * 40;
      stage.style.transform = 'translateX(' + (-page * window.innerWidth + nudge) + 'px)';
      setTimeout(function () { stage.style.transform = 'translateX(' + (-page * window.innerWidth) + 'px)'; }, 160);
    } else {
      stage.style.transform = 'translateX(' + (-page * window.innerWidth) + 'px)';
    }
    if (changed) hostPost({ type: 'page', index: page });
    // Browserfenster (natives WebView2) waehrend der Animation ausblenden, danach neu platzieren
    syncBrowsers(true);
    clearTimeout(browserTimer);
    browserTimer = setTimeout(function () { syncBrowsers(); }, animate === false ? 0 : 460);
    renderDots(changed);
  }

  function renderDots(flash) {
    var n = pageCount();
    var html = '';
    for (var i = 0; i < n; i++) html += '<i' + (i === page ? ' class="on"' : '') + '></i>';
    dotsEl.innerHTML = html;
    if (n > 1 && flash) {
      dotsEl.classList.remove('gone');
      void dotsEl.offsetWidth;
      dotsEl.classList.add('show');
      clearTimeout(dotsTimer);
      dotsTimer = setTimeout(function () {
        dotsEl.classList.remove('show');
        // Ganz entfernen, damit nichts ueber Videos liegt
        dotsTimer = setTimeout(function () { dotsEl.classList.add('gone'); }, 400);
      }, 2200);
    }
  }

  // Wischen auf freien Flaechen der Shell (Abstaende, Hintergrund)
  var sw = null;
  document.addEventListener('pointerdown', function (e) {
    // Ein zweiter Finger (Zusammenziehen) macht daraus keine Wischgeste mehr
    sw = e.isPrimary ? { x: e.clientX, y: e.clientY, t: Date.now() } : null;
  });
  document.addEventListener('pointerup', function (e) {
    if (!sw) return;
    var dx = e.clientX - sw.x, dy = e.clientY - sw.y, dt = Date.now() - sw.t;
    sw = null;
    if (dt < 900 && Math.abs(dx) > 70 && Math.abs(dx) > 2 * Math.abs(dy)) goTo(page + (dx < 0 ? 1 : -1));
  });
  document.addEventListener('pointercancel', function () { sw = null; });

  // ---------------------------------------------------------------- Kacheln

  function settingsFor(w) {
    var s = {};
    var m = state.manifests[w.type];
    if (m && m.properties) m.properties.forEach(function (p) { if (p.key) s[p.key] = p['default']; });
    // Einheitliche Akzentfarbe (Allgemein) ersetzt den Standard, eine eigene Farbe des Widgets gewinnt
    if (state.config.accentColor && 'accentColor' in s) s.accentColor = state.config.accentColor;
    var own = w.settings || {};
    for (var k in own) s[k] = own[k];
    // Wer die Transparenz nicht selbst eingestellt hat, bekommt auf hellem Hintergrund eine dichtere Kachel
    if ('transparency' in s && (own.transparency === undefined || own.transparency === null || own.transparency === ''))
      s.transparency = background.readableOpacity(w, s);
    return s;
  }

  function post(t, msg) {
    if (t.frame && t.frame.contentWindow) t.frame.contentWindow.postMessage(msg, originOf(t.type));
  }

  function sendSettings(t) {
    post(t, { type: 'deck:settings', settings: t.settings, id: t.id });
    t.sent = t.settingsJson;
    if (t.host) post(t, { type: 'deck:host', data: t.host });
  }

  function createTile(w) {
    var wrap = document.createElement('div');
    wrap.className = 'tile';
    var t = { id: w.id, wrap: wrap, frame: null, type: w.type, settings: {}, settingsJson: '', sent: null, host: null };
    if (!state.manifests[w.type]) {
      wrap.classList.add('missing');
      var b = document.createElement('b'), sub = document.createElement('span');
      b.textContent = 'Widget „' + w.type + '“ fehlt';
      sub.textContent = 'Entfernt oder umbenannt? In den Einstellungen ersetzen oder entfernen.';
      var box = document.createElement('div');
      box.append(b, sub);
      wrap.appendChild(box);
    } else {
      var f = document.createElement('iframe');
      f.setAttribute('allow', 'autoplay; fullscreen; encrypted-media; clipboard-read; clipboard-write; picture-in-picture');
      f.src = originOf(w.type) + '/widgets/' + w.type + '/index.html';
      wrap.appendChild(f);
      t.frame = f;
    }
    return t;
  }

  // ---------------------------------------------------------------- Stapel
  // Ein Widget mit "stack": "<id>" liegt im Stapel des Widgets <id> (Anker). Position, Groesse und Seite
  // kommen vom Anker; senkrechtes Wischen wechselt das sichtbare Widget.

  function isNative(w) { var m = state.manifests[w.type]; return !!(m && m.native); }

  function anchorOf(w, byId) {
    var a = w.stack && byId[w.stack];
    return a && a !== w && !a.stack && !isNative(a) && !isNative(w) ? a : w;
  }

  function createSlot() {
    var el = document.createElement('div');
    el.className = 'slot';
    var dots = document.createElement('div');
    dots.className = 'sdots';
    el.appendChild(dots);
    stage.appendChild(el);
    return { el: el, dots: dots, ids: [], active: 0, dotsTimer: null, last: 0 };
  }

  /** Widget an Stelle i des Stapels zeigen. */
  function showInStack(s, i) {
    s.active = i;
    layoutSlot(s, true);
    // Browserfenster (YouTube) waehrend der Animation ausblenden, danach neu platzieren
    syncBrowsers(true);
    clearTimeout(browserTimer);
    browserTimer = setTimeout(function () { syncBrowsers(); }, 420);
  }

  function layoutSlot(s, flash) {
    s.active = Math.max(0, Math.min(s.ids.length - 1, s.active));
    s.ids.forEach(function (id, i) {
      var t = tiles[id];
      if (!t) return;
      t.inactive = i !== s.active;
      t.wrap.style.transform = i === s.active ? '' : 'translateY(' + ((i - s.active) * 100) + '%)';
      // Unsichtbare Widgets nicht per Tab/Fokus erreichbar machen
      if (t.frame) t.frame.tabIndex = t.inactive ? -1 : 0;
    });
    var n = s.ids.length, html = '';
    for (var i = 0; i < n; i++) html += '<i' + (i === s.active ? ' class="on"' : '') + '></i>';
    s.dots.innerHTML = n > 1 ? html : '';
    // Ueber Videos (Deck.clear) bleibt nichts liegen: eingebettete Player starten sonst nicht
    var front = tiles[s.ids[s.active]];
    s.dots.classList.toggle('away', !!(front && front.clear));
    if (flash && n > 1) {
      s.dots.classList.add('show');
      clearTimeout(s.dotsTimer);
      s.dotsTimer = setTimeout(function () { s.dots.classList.remove('show'); }, 2200);
    }
  }

  /** In den Einstellungen gewaehlte Kachel kurz umranden (die Rahmenfarbe ist die Akzentfarbe der Einstellungen). */
  function highlight(id) {
    var t = Object.prototype.hasOwnProperty.call(tiles, id) ? tiles[id] : null;
    var slot = t && t.wrap.parentNode;
    if (!slot || !slot.classList || !slot.classList.contains('slot')) return;
    slot.classList.remove('hl');
    void slot.offsetWidth;
    slot.classList.add('hl');
    clearTimeout(slot.hlTimer);
    slot.hlTimer = setTimeout(function () { slot.classList.remove('hl'); }, 1600);
  }

  /** Naechstes/voriges Widget im Stapel zeigen. */
  function switchStack(aid, dir) {
    var s = slots[aid];
    if (!s || s.ids.length < 2 || overview.isOpen()) return;
    var now = Date.now();
    if (now - s.last < 350) return;
    s.last = now;
    var target = Math.max(0, Math.min(s.ids.length - 1, s.active + dir));
    if (target === s.active) {
      // Am Ende des Stapels: kurz nachfedern
      var t = tiles[s.ids[s.active]];
      if (t) {
        t.wrap.style.transform = 'translateY(' + (dir > 0 ? -6 : 6) + '%)';
        setTimeout(function () { layoutSlot(s, true); }, 160);
      }
      return;
    }
    showInStack(s, target);
  }

  function slotAt(x, y) {
    for (var aid in slots) {
      var r = slots[aid].el.getBoundingClientRect();
      if (x >= r.left && x < r.right && y >= r.top && y < r.bottom) return aid;
    }
    return null;
  }

  function render() {
    var cfg = state.config;
    if (!cfg) return;
    var k = scale();
    var gap = Math.max(0, Number(cfg.gap) || 0);
    var radius = Math.max(0, Number(cfg.radius) || 0);
    // Eigener Eckenradius einer Kachel (am Anker, gilt fuer den ganzen Stapel), sonst der aus "Allgemein"
    function radiusOf(a) {
      var r = a.radius === undefined || a.radius === null || a.radius === '' ? NaN : Number(a.radius);
      return isFinite(r) ? Math.max(0, r) : radius;
    }
    background.render();

    var seen = {};
    var widgets = (cfg.widgets || []).filter(function (w) { return w && w.id && w.type; });

    // Stapel bilden: Anker zuerst, dann die gestapelten Widgets in Listenreihenfolge
    var byId = {}, groups = {}, order = [];
    widgets.forEach(function (w) { byId[w.id] = w; });
    widgets.forEach(function (w) {
      var a = anchorOf(w, byId);
      if (!groups[a.id]) { groups[a.id] = []; order.push(a.id); }
      if (a === w) groups[a.id].unshift(w.id); else groups[a.id].push(w.id);
    });
    order.forEach(function (aid) {
      var a = byId[aid], s = slots[aid] || (slots[aid] = createSlot());
      var ss = s.el.style;
      var pg = s.page = Math.max(0, Math.min(pageCount() - 1, Number(a.page) || 0));
      ss.left = (pg * window.innerWidth + ((a.x || 0) + gap / 2) * k) + 'px';
      ss.top = ((a.y || 0) + gap / 2) * k + 'px';
      ss.width = Math.max(0, (a.w || 0) - gap) * k + 'px';
      ss.height = Math.max(0, (a.h || 0) - gap) * k + 'px';
      ss.borderRadius = radiusOf(a) * k + 'px';
      ss.zIndex = String(a.z || 0);
      var prevActive = s.ids[s.active];
      s.ids = groups[aid];
      // Sichtbares Widget behalten, auch wenn sich der Stapel aendert
      var keep = s.ids.indexOf(prevActive);
      if (keep >= 0) s.active = keep;
    });
    Object.keys(slots).forEach(function (aid) { if (!groups[aid]) { slots[aid].el.remove(); delete slots[aid]; } });

    widgets.forEach(function (w) {
      seen[w.id] = true;
      var t = tiles[w.id];
      if (t && t.type !== w.type) { t.wrap.remove(); t = null; }
      if (!t) t = tiles[w.id] = createTile(w);
      var aid = anchorOf(w, byId).id;
      t.slot = aid;
      // In den richtigen Rahmen haengen (bei geaendertem Stapel laedt der iframe dabei einmal neu)
      if (t.wrap.parentNode !== slots[aid].el) slots[aid].el.insertBefore(t.wrap, slots[aid].dots);

      var st = t.wrap.style;
      var r = radiusOf(anchorOf(w, byId));
      st.borderRadius = r * k + 'px';
      t.radiusPx = Math.round(r * k);

      // Glas: verwischt den Hintergrund hinter der Kachel (wirkt bei transparentem Widget)
      var glass = w.glass === undefined ? 24 : Math.max(0, Number(w.glass) || 0);
      // Video-Widgets (z. B. Twitch) koennen Effekte abschalten – eingebettete Player starten sonst nicht
      var bf = glass && !t.clear ? 'blur(' + glass * k + 'px) saturate(1.15)' : '';
      st.backdropFilter = bf;
      st.webkitBackdropFilter = bf;

      t.settings = settingsFor(w);
      t.settingsJson = JSON.stringify(t.settings);
      if (t.sent !== null && t.sent !== t.settingsJson) sendSettings(t);

      var hs = state.native[w.id] || null;
      var hj = JSON.stringify(hs);
      if (hj !== t.hostJson) {
        t.hostJson = hj;
        t.host = hs;
        if (t.sent !== null && hs) post(t, { type: 'deck:host', data: hs });
      }
    });

    Object.keys(tiles).forEach(function (id) {
      if (!seen[id]) {
        if (tiles[id].browser) hostPost({ type: 'browser', widgetId: id, rect: null, visible: false });
        tiles[id].wrap.remove(); delete tiles[id];
      }
    });
    // Beim Neuaufbau ohne Animation einsortieren (sonst gleiten Widgets beim Start durchs Bild)
    Object.keys(slots).forEach(function (aid) {
      var s = slots[aid], sig = s.ids.join('|');
      // Unveraenderter Stapel (z. B. nur Discord-Update): laufende Wisch-Animation nicht abbrechen
      if (s.sig === sig) { layoutSlot(s, false); return; }
      s.sig = sig;
      s.el.classList.add('no-anim');
      // Neuer oder geaenderter Stapel (auch beim Start): Punkte kurz zeigen, damit man ihn ueberhaupt bemerkt
      layoutSlot(s, true);
      void s.el.offsetWidth;
      s.el.classList.remove('no-anim');
    });
    document.body.classList.toggle('is-empty', widgets.length === 0);
    if (overview.isOpen()) overview.layout();
    else if (page > pageCount() - 1) goTo(pageCount() - 1, false);
    else { stage.classList.add('no-anim'); stage.style.transform = 'translateX(' + (-page * window.innerWidth) + 'px)'; void stage.offsetWidth; stage.classList.remove('no-anim'); }
    syncBrowsers();
    // Beim ersten Aufbau die Seitenpunkte zeigen: sonst erfaehrt niemand, dass es weitere Seiten gibt
    renderDots(!dotsShown);
    dotsShown = true;
  }

  // ---------------------------------------------------------------- Browser-Widgets
  // Ein Widget meldet per Deck.request({type:'browser', rect, url, ...}) die Flaeche, auf die der
  // Host ein echtes Browserfenster legt (fuer Seiten, die sich nicht einbetten lassen, z. B. YouTube).
  var browserTimer = null;
  // Bereiche, in denen der Host (Raw Input) Wischgesten erkennen soll – z. B. ein laufendes
  // Twitch-Video, dessen Beruehrungen nur beim fremden Player ankommen.
  // In der Uebersicht liegt keine Kachel in voller Groesse: dann keine Bereiche.
  function syncZones() {
    var zones = [], off = overview.isOpen();
    Object.keys(tiles).forEach(function (id) {
      if (off) return;
      var z = tiles[id].swipeZone;
      if (!z) return;
      var tr = tiles[id].wrap.getBoundingClientRect();
      if (tiles[id].inactive || tr.left < -2 || tr.right > window.innerWidth + 2) return;
      zones.push({ x: Math.round(tr.left + z.x), y: Math.round(tr.top + z.y), w: Math.round(z.w), h: Math.round(z.h) });
    });
    hostPost({ type: 'swipeZones', zones: zones });
    // Knoepfe, deren Antippen der Host selbst erkennt (siehe Deck.tapZones)
    var taps = [];
    Object.keys(tiles).forEach(function (id) {
      var list = tiles[id].tapZones;
      if (off || !list || !list.length) return;
      var tr = tiles[id].wrap.getBoundingClientRect();
      if (tiles[id].inactive || tr.left < -2 || tr.right > window.innerWidth + 2) return;
      list.forEach(function (z) {
        taps.push({ widgetId: id, id: z.id, x: Math.round(tr.left + z.x), y: Math.round(tr.top + z.y), w: Math.round(z.w), h: Math.round(z.h) });
      });
    });
    hostPost({ type: 'tapZones', zones: taps });
  }

  function syncBrowsers(hideAll) {
    // Uebersicht: Browserfenster bleiben aus, die Bereiche werden abgemeldet
    var ov = overview.isOpen();
    if (ov || !hideAll) syncZones();
    hideAll = hideAll || ov;
    Object.keys(tiles).forEach(function (id) {
      var t = tiles[id], b = t.browser;
      if (!b || !b.rect) return;
      var tr = t.wrap.getBoundingClientRect();
      var onScreen = tr.left > -2 && tr.right < window.innerWidth + 2 && tr.width > 0 && !t.inactive;
      hostPost({
        type: 'browser', widgetId: id,
        rect: { x: Math.round(tr.left + b.rect.x), y: Math.round(tr.top + b.rect.y), w: Math.round(b.rect.w), h: Math.round(b.rect.h) },
        tile: { x: Math.round(tr.left), y: Math.round(tr.top), w: Math.round(tr.width), h: Math.round(tr.height) },
        visible: !hideAll && onScreen && !b.hidden, radius: t.radiusPx || 0,
        url: b.url, mobile: b.mobile !== false, zoom: b.zoom || 1
      });
    });
  }

  function tileIdBySource(src) {
    for (var id in tiles) if (tiles[id].frame && tiles[id].frame.contentWindow === src) return id;
    return null;
  }

  window.addEventListener('message', function (e) {
    if (!e.data) return;
    var d = e.data, id = tileIdBySource(e.source);
    // Nur Nachrichten aus der eigenen Kachel und von der Origin ihres Widget-Typs
    if (!id || e.origin !== originOf(tiles[id].type)) return;
    if (d.type === 'deck:ready') sendSettings(tiles[id]);
    else if (d.type === 'deck:swipe') goTo(page + (d.dir > 0 ? 1 : -1));
    else if (d.type === 'deck:vswipe' && !tiles[id].inactive) switchStack(tiles[id].slot, d.dir > 0 ? 1 : -1);
    else if (d.type === 'deck:attention') { if (d.on) attention.show(id); else attention.done(id); }
    else if (d.type === 'deck:clear') { tiles[id].clear = !!d.on; render(); }
    else if (d.type === 'deck:request' && d.request && d.request.type === 'browser') { tiles[id].browser = d.request; syncBrowsers(); }
    else if (d.type === 'deck:request' && d.request && d.request.type === 'tapZones') { tiles[id].tapZones = d.request.zones || []; syncZones(); }
    else if (d.type === 'deck:request' && d.request && d.request.type === 'swipeZone') { tiles[id].swipeZone = d.request.rect || null; syncZones(); }
    else if (d.type === 'deck:request' && d.request) hostPost({ type: 'widgetRequest', widgetId: id, request: d.request });
  });

  if (window.chrome && chrome.webview) {
    chrome.webview.addEventListener('message', function (e) {
      var d = e.data;
      if (!d) return;
      if (d.type === 'config') {
        state.config = d.config;
        state.manifests = d.manifests || {};
        state.canvas = d.canvas || state.canvas;
        state.wallpaper = d.wallpaper || null;
        state.native = d.native || {};
        render();
        // Host immer ueber die aktuelle Seite informieren (z. B. nach Neuladen wieder Seite 1)
        hostPost({ type: 'page', index: page, overview: overview.isOpen() });
      } else if (d.type === 'native') {
        state.native = d.native || {};
        render();
      } else if (d.type === 'tap') {
        var tt = tiles[d.widgetId];
        if (tt) post(tt, { type: 'deck:tap', id: d.id });
      } else if (d.type === 'swipe') {
        goTo(page + (d.dir > 0 ? 1 : -1));
      } else if (d.type === 'vswipe') {
        // Vom Host erkannt (z. B. ueber dem Twitch-Video, das die Beruehrung selbst schluckt)
        var va = slotAt(Number(d.x) || 0, Number(d.y) || 0);
        if (!va) return;
        // Zwei Finger: das Widget hat dabei selbst geblaettert -> dorthin zurueck, wo es vorher stand
        // (auch am Ende des Stapels, wo kein Wechsel folgt; ohne Stapel blaettert es einfach weiter)
        var touched = slots[va].ids.length > 1 && tiles[slots[va].ids[slots[va].active]];
        switchStack(va, d.dir > 0 ? 1 : -1);
        if (d.skipPages && touched) post(touched, { type: 'deck:undoScroll' });
      } else if (d.type === 'pinch') {
        // Zwei Finger zusammengezogen: Uebersicht aller Seiten; auseinander: zurueck (vom Host erkannt, RawTouch)
        if (d.dir < 0) overview.show(); else overview.hide();
      } else if (d.type === 'showPage') {
        if (overview.isOpen()) overview.hide(Number(d.index) || 0); else goTo(Number(d.index) || 0);
      } else if (d.type === 'highlight') {
        highlight(String(d.widgetId || ''));
      }
    });
    hostPost({ type: 'ready' });
  }

  window.addEventListener('resize', render);
  document.addEventListener('contextmenu', function (e) { e.preventDefault(); });
})();
