/*
 * Xeneon Deck – Widget-Bruecke (Deck.*). Jedes Widget bindet dieses Skript ein.
 * Funktionen, Theme-Variablen und Gesten: docs/WIDGETS.md (einzige Beschreibung, hier nicht wiederholen).
 * Ohne Shell (Datei direkt im Browser geoeffnet) gelten die Standardwerte aus widget.json.
 */
(function () {
  'use strict';
  /** Version der Widget-API. Muss zu WidgetCatalog.ApiVersion (C#) passen. */
  var API_VERSION = 4;
  // Nur mit der echten Shell sprechen: oberstes Fenster auf deck.xeneon.example. Bettet eine andere Seite
  // (z. B. ein fremdes Widget) dieses Widget ein, verhaelt es sich wie ohne App (Standardwerte, keine Anfragen).
  var SHELL_ORIGIN = 'https://deck.xeneon.example';
  var anc = location.ancestorOrigins;
  var inShell = window.parent !== window && window.parent === window.top && !!anc && anc[0] === SHELL_ORIGIN;
  function toShell(msg) { if (inShell) window.parent.postMessage(msg, SHELL_ORIGIN); }
  var settings = {};
  var received = false;
  var listeners = [];
  var hostListeners = [];
  var hostData = null;
  var tapListeners = [];
  var widgetId = 'standalone';
  function storeKey(key) { return 'deck:' + widgetId + ':' + key; }

  // Standard-Eigenschaften -> CSS-Variablen (nur mit <html data-deck-theme>)
  function applyTheme() {
    var root = document.documentElement;
    if (!root.hasAttribute('data-deck-theme')) return;
    var st = root.style;
    if (!empty(settings.textColor)) st.setProperty('--text-color', settings.textColor);
    if (!empty(settings.accentColor)) st.setProperty('--accent-color', settings.accentColor);
    if (!empty(settings.backgroundColor)) st.setProperty('--bg-color', settings.backgroundColor);
    if (!empty(settings.transparency)) st.setProperty('--bg-opacity', String(window.Deck.num('transparency', 100, 0, 100) / 100));
  }

  function emit() {
    applyTheme();
    for (var i = 0; i < listeners.length; i++) {
      try { listeners[i](settings); } catch (e) { console.error(e); }
    }
  }

  function empty(v) { return v === undefined || v === null || v === ''; }

  /** CSS fuer Deck.pager, einmal je Seite; ein Widget kann es mit eigenen Regeln ueberschreiben. */
  function pagerStyle() {
    if (document.getElementById('deck-pager-style')) return;
    var st = document.createElement('style');
    st.id = 'deck-pager-style';
    st.textContent =
      '.deck-pager{overflow-y:auto;overflow-x:hidden;overscroll-behavior:contain;scroll-snap-type:y mandatory;scrollbar-width:none}' +
      '.deck-pager::-webkit-scrollbar{display:none}' +
      '.deck-pager>*{scroll-snap-align:start;scroll-snap-stop:always}' +
      // Punkte am rechten Rand; die Trefferflaeche ist breiter als der Punkt
      '.deck-dots{position:absolute;right:0;top:50%;transform:translateY(-50%);z-index:5;display:none;flex-direction:column;align-items:center}' +
      '.deck-dots.on{display:flex}.deck-dots i{display:block;padding:8px 12px;cursor:pointer}' +
      '.deck-dots i::before{content:"";display:block;width:6px;height:6px;border-radius:3px;pointer-events:none;' +
      'background:color-mix(in srgb,var(--text-color,#fff) 35%,transparent);transition:height .25s ease,background .25s ease}' +
      '.deck-dots i.on::before{height:16px;background:var(--accent-color,#7c9cff)}';
    document.head.appendChild(st);
  }

  window.Deck = {
    /** Version der Widget-API, z. B. fuer Widgets, die neuere Funktionen nur nutzen, wenn es sie gibt. */
    version: API_VERSION,
    /** true, wenn das Widget nicht in Xeneon Deck laeuft (direkt im Browser geoeffnet). */
    get standalone() { return !inShell; },
    /** Id dieser Widget-Instanz (z. B. "clock-1"), gueltig ab dem ersten onSettings. */
    get id() { return widgetId; },
    /**
     * Daten dauerhaft speichern, getrennt je Widget-Instanz. Jeder Widget-Typ hat eigenen localStorage,
     * den sich aber alle Instanzen dieses Typs teilen – deshalb mit der Instanz-Id im Schluessel.
     * Erst ab onSettings benutzen.
     */
    load: function (key, fallback) {
      try {
        var v = localStorage.getItem(storeKey(key));
        if (v !== null) return JSON.parse(v);
      } catch (e) { }
      return fallback;
    },
    save: function (key, value) {
      try { localStorage.setItem(storeKey(key), JSON.stringify(value)); } catch (e) { console.error(e); }
    },
    get settings() { return settings; },
    get: function (name, fallback) {
      var v = settings[name];
      return empty(v) ? fallback : v;
    },
    bool: function (name, fallback) {
      var v = settings[name];
      if (empty(v)) return !!fallback;
      return v === true || v === 'true' || v === 1 || v === '1';
    },
    num: function (name, fallback, min, max) {
      var v = Number(settings[name]);
      if (empty(settings[name]) || !isFinite(v)) v = fallback;
      if (min !== undefined) v = Math.max(min, v);
      if (max !== undefined) v = Math.min(max, v);
      return v;
    },
    onHost: function (fn) {
      hostListeners.push(fn);
      if (hostData) { try { fn(hostData); } catch (e) { console.error(e); } }
    },
    /**
     * Senkrechtes Blaettern, wenn nicht alles in die Kachel passt (Gestaltungsregel: docs/DESIGN.md).
     * el: Container mit class="deck-pager", jedes sichtbare Kind ist eine Seite (volle Kachelhoehe).
     * opts.pages(): welche Kinder Seiten sind (Standard: alle sichtbaren), opts.dots: eigenes Element fuer die Punkte,
     * opts.idleMs: nach so langer Ruhe zurueck zur ersten Seite (Standard 45 s, 0 = nie).
     * Rueckgabe: { update() nach Aenderung der Seiten, show(i) }. Am Ende der Seiten wechselt Wischen den Stapel.
     */
    pager: function (el, opts) {
      opts = opts || {};
      pagerStyle();
      var dots = opts.dots;
      if (!dots) {
        dots = document.createElement('div');
        el.parentNode.appendChild(dots);
      }
      dots.classList.add('deck-dots');
      var idleMs = opts.idleMs === undefined ? 45000 : opts.idleMs, idle = null;
      function pages() {
        return opts.pages ? opts.pages() : Array.prototype.filter.call(el.children, function (c) { return c.offsetParent !== null; });
      }
      function mark() {
        var ps = pages(), y = el.scrollTop + el.clientHeight / 2, act = 0;
        for (var i = 0; i < ps.length; i++) if (ps[i].offsetTop <= y) act = i;
        for (var j = 0; j < dots.children.length; j++) dots.children[j].classList.toggle('on', j === act);
      }
      function update() {
        var n = pages().length;
        dots.classList.toggle('on', n > 1);
        if (dots.children.length !== n) dots.innerHTML = new Array(n + 1).join('<i></i>');
        mark();
      }
      function show(i) {
        var p = pages()[i];
        if (p) el.scrollTo({ top: p.offsetTop, behavior: 'smooth' });
      }
      el.addEventListener('scroll', function () {
        mark();
        clearTimeout(idle);
        if (idleMs && el.scrollTop > 0) idle = setTimeout(function () { show(0); }, idleMs);
      }, { passive: true });
      dots.addEventListener('click', function (e) {
        var i = Array.prototype.indexOf.call(dots.children, e.target.closest('i'));
        if (i >= 0) show(i);
      });
      update();
      return { update: update, show: show };
    },
    /** Glas-Effekt der Kachel abschalten (fuer eingebettete Videoplayer). */
    clear: function (on) {
      toShell({ type: 'deck:clear', on: !!on });
    },
    /** Alarm, der angetippt werden muss: holt die Kachel nach vorn (Seite, Stapel); false danach = zurueck. */
    attention: function (on) {
      toShell({ type: 'deck:attention', on: !!on });
    },
    request: function (req) {
      toShell({ type: 'deck:request', request: req });
    },
    onSettings: function (fn) {
      listeners.push(fn);
      if (received) { try { fn(settings); } catch (e) { console.error(e); } }
    },

    // ---- Bequeme Varianten von request() ----
    /** Zeile ins Log des Hosts schreiben (gekuerzt auf 400 Zeichen). */
    log: function (text) { window.Deck.request({ type: 'log', text: String(text) }); },
    /** Flaeche (Widget-Pixel) melden, auf die der Host ein echtes Browserfenster legt. */
    browser: function (opts) {
      var o = { type: 'browser' };
      for (var k in opts) o[k] = opts[k];
      window.Deck.request(o);
    },
    /** Browserfenster steuern: back | forward | reload | home | volume:0..1 | https-URL. */
    browserCmd: function (action) { window.Deck.request({ type: 'browserCmd', action: action }); },
    /** Flaeche, ueber der der Host Wischgesten selbst erkennt (null = keine). */
    swipeZone: function (rect) { window.Deck.request({ type: 'swipeZone', rect: rect || null }); },
    /** Knoepfe, deren Antippen der Host selbst erkennt: [{ id, x, y, w, h }] -> Deck.onTap(id). */
    tapZones: function (zones) { window.Deck.request({ type: 'tapZones', zones: zones || [] }); },
    onTap: function (fn) { tapListeners.push(fn); },
    /** Position eines Elements in Widget-Pixeln: { x, y, w, h }. */
    rect: function (el) {
      var r = el.getBoundingClientRect();
      return { x: r.left, y: r.top, w: r.width, h: r.height };
    },
    /** Hostnamen dieses Widgets und aller einbettenden Seiten (z. B. fuer den Twitch-Player: parent=...). */
    embedHosts: function () {
      var list = [location.hostname], a = location.ancestorOrigins || [];
      for (var i = 0; i < a.length; i++) {
        try { var h = new URL(a[i]).hostname; if (list.indexOf(h) < 0) list.push(h); } catch (e) { }
      }
      return list;
    }
  };

  // Langes Druecken auf dem Touchscreen oeffnet sonst das Rechtsklickmenue von WebView2 (Textfelder behalten es)
  document.addEventListener('contextmenu', function (e) {
    var t = e.target;
    if (!(t && t.closest && t.closest('input, textarea, [contenteditable]'))) e.preventDefault();
  });

  window.addEventListener('message', function (e) {
    if (!inShell || e.origin !== SHELL_ORIGIN || e.source !== window.parent) return;
    var d = e.data;
    if (d && d.type === 'deck:tap' && typeof d.id === 'string') {
      tapListeners.forEach(function (f) { try { f(d.id); } catch (x) { console.error(x); } });
      return;
    }
    if (d && d.type === 'deck:undoScroll') { undoScroll(); return; }
    if (d && d.type === 'deck:host') {
      hostData = d.data || {};
      hostListeners.forEach(function (f) { try { f(hostData); } catch (x) { console.error(x); } });
      return;
    }
    if (!d || d.type !== 'deck:settings') return;
    settings = d.settings || {};
    if (d.id) widgetId = String(d.id);
    received = true;
    emit();
  });

  // Wischen mit zwei Fingern wechselt den Stapel (erkennt der Host). Der Browser scrollt dabei das Widget mit,
  // das laesst sich nicht verhindern. Deshalb die Stellung vom Beginn der Beruehrung merken und wiederherstellen.
  var touchScroll = null;
  function undoScroll() {
    var saved = touchScroll;
    touchScroll = null;
    if (!saved || Date.now() - saved.t > 3000) return;
    function reset() { saved.list.forEach(function (s) { s.el.scrollTo({ top: s.top, behavior: 'instant' }); }); }
    // Die Finger liegen noch: solange nicht scrollbar, sonst liefe die Bewegung weiter
    saved.list.forEach(function (s) { s.overflow = s.el.style.overflowY; s.el.style.overflowY = 'hidden'; });
    reset();
    setTimeout(function () {
      saved.list.forEach(function (s) { s.el.style.overflowY = s.overflow; });
      reset();
    }, 800);
  }

  // ---- Wischgeste fuer den Seitenwechsel ----
  if (inShell) {
    // Horizontale Gesten nicht vom Browser zum Scrollen verbrauchen lassen
    document.documentElement.style.touchAction = 'pan-y';
    var sw = null, suppressClickUntil = 0;
    // Senkrechtes Wischen wechselt im Widget-Stapel – aber nur, wenn kein eigener scrollbarer Inhalt
    // in diese Richtung noch weiterscrollen kann (wie Ueberscrollen am Listenende).
    function scrollers(el) {
      var list = [];
      for (; el && el.nodeType === 1; el = el.parentElement) {
        if (el.scrollHeight > el.clientHeight + 1) {
          var oy = getComputedStyle(el).overflowY;
          if (oy === 'auto' || oy === 'scroll' || el === document.scrollingElement && oy !== 'hidden' && oy !== 'clip') list.push(el);
        }
      }
      return list;
    }
    function canLeave(el, dir) {
      // dir +1 = nach oben gewischt (Inhalt will nach unten weiter), -1 = nach unten gewischt
      return scrollers(el).every(function (s) {
        return dir > 0 ? s.scrollTop + s.clientHeight >= s.scrollHeight - 2 : s.scrollTop <= 1;
      });
    }
    function stackSwipe(dir) {
      suppressClickUntil = Date.now() + 400;
      toShell({ type: 'deck:vswipe', dir: dir });
    }

    document.addEventListener('pointerdown', function (e) {
      // Zweiter Finger (z. B. Zusammenziehen fuer die Seitenuebersicht): keine Wischgeste
      if (!e.isPrimary) { sw = null; return; }
      touchScroll = { t: Date.now(), list: scrollers(e.target).map(function (s) { return { el: s, top: s.scrollTop }; }) };
      var noswipe = e.target && e.target.closest && e.target.closest('[data-noswipe], input, textarea, select');
      sw = noswipe ? null : { x: e.clientX, y: e.clientY, t: Date.now(), id: e.pointerId, captured: false,
        vNext: canLeave(e.target, 1), vPrev: canLeave(e.target, -1) };
    }, true);
    // Nur ausdrueckliches setPointerCapture (Schieberegler) zaehlt – Touch faengt jede
    // Beruehrung sowieso automatisch ein (implizites Capture), das darf das Wischen nicht sperren.
    var origCapture = Element.prototype.setPointerCapture;
    Element.prototype.setPointerCapture = function (id) {
      if (sw && id === sw.id) sw.captured = true;
      return origCapture.apply(this, arguments);
    };
    function finish(x, y) {
      var g = sw; sw = null;
      var dx = x - g.x, dy = y - g.y;
      if (g.captured || Date.now() - g.t > 900) return;
      if (Math.abs(dx) > Math.max(70, window.innerWidth * 0.12) && Math.abs(dx) > 2 * Math.abs(dy)) {
        suppressClickUntil = Date.now() + 400;
        toShell({ type: 'deck:swipe', dir: dx < 0 ? 1 : -1 });
      } else if (Math.abs(dy) > Math.max(60, window.innerHeight * 0.12) && Math.abs(dy) > 2 * Math.abs(dx)) {
        var vd = dy < 0 ? 1 : -1;
        if (vd > 0 ? g.vNext : g.vPrev) stackSwipe(vd);
      }
    }
    // Mausrad (falls die Maus auf dem Edge freigegeben ist): gleiche Regel
    var wheelSum = 0, wheelT = 0, wheelBlockUntil = 0;
    document.addEventListener('wheel', function (e) {
      if (!e.deltaY || e.ctrlKey) return;
      var dir = e.deltaY > 0 ? 1 : -1, now = Date.now();
      if (!canLeave(e.target, dir)) { wheelSum = 0; return; }
      if (now < wheelBlockUntil) return;
      if (now - wheelT > 400 || (wheelSum > 0) !== (dir > 0)) wheelSum = 0;
      wheelT = now;
      wheelSum += e.deltaMode === 1 ? e.deltaY * 40 : e.deltaY;
      if (Math.abs(wheelSum) >= 100) { wheelSum = 0; wheelBlockUntil = now + 600; stackSwipe(dir); }
    }, { passive: true, capture: true });
    // Uebernimmt der Browser die Beruehrung zum Scrollen (scrollbare Listen), kommt pointercancel
    // und kein pointerup mehr – die Touch-Ereignisse laufen aber weiter, darueber zu Ende werten.
    document.addEventListener('pointercancel', function (e) {
      if (sw && e.pointerId === sw.id && e.pointerType === 'touch') sw.cancelled = true; else sw = null;
    }, true);
    document.addEventListener('touchend', function (e) {
      if (!sw || !sw.cancelled || !e.changedTouches.length) return;
      finish(e.changedTouches[0].clientX, e.changedTouches[0].clientY);
    }, true);
    document.addEventListener('touchcancel', function () { if (sw && sw.cancelled) sw = null; }, true);
    document.addEventListener('pointerup', function (e) {
      if (!sw || e.pointerId !== sw.id) return;
      finish(e.clientX, e.clientY);
    }, true);
    // Nach einem Wischen keinen Klick ausloesen
    document.addEventListener('click', function (e) {
      if (Date.now() < suppressClickUntil) { e.stopPropagation(); e.preventDefault(); }
    }, true);
  }

  if (inShell) {
    toShell({ type: 'deck:ready' });
  } else {
    fetch('widget.json').then(function (r) { return r.json(); }).then(function (m) {
      (m.properties || []).forEach(function (p) { if (p.key && !(p.key in settings)) settings[p.key] = p['default']; });
    }).catch(function () {}).then(function () { received = true; emit(); });
  }
})();
