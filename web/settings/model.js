/*
 * Xeneon Deck – Einstellungen: Zustand (S), Verbindung zum Host und Hilfen fuer Widgets, Seiten und Stapel.
 * Erzeugt das api-Objekt, das alle anderen Teile der Einstellungen teilen.
 */
(function () {
  'use strict';

  window.DeckSettingsModel = function () {

    var host = window.chrome && chrome.webview;
    var $ = function (id) { return document.getElementById(id); };

    var S = {
      config: null, manifests: {}, canvas: { width: 2560, height: 720 }, screens: [], edgeScreen: null,
      autostart: false, taskbarAll: null, devMode: false,
      mouseHotkeyTaken: false,   // eingestelltes Tastenkuerzel ist von einem anderen Programm belegt
      integrations: {},     // feste Angaben der Host-Integrationen (IHostIntegration.AddSettingsInfo)
      sel: null,            // Id des gewaehlten Widgets
      saveTimer: null, savePending: false,
      page: 0,
      extensions: [],
      native: {},
      // Eigene Widgets: Ordner, Typen, nicht geladene (mit Grund), letzte Meldung, laufendes Entfernen
      widgetFolder: '', userWidgets: [], widgetProblems: [], widgetMsg: null, pendingRemove: null,
      // Version und Updates (UpdateService.Status): active, busy, text, latest
      version: '', update: null
    };

    // Raster = sichtbare Felder in der Vorschau (Standard 80 px -> 32 x 9 Felder auf 2560 x 720)
    function gridSize() { var g = Number(S.config && S.config.grid); return g > 0 ? g : 80; }

    function send(msg) { if (host) host.postMessage(msg); }
    function esc(s) { return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }
    function uid(prefix) { return prefix + '-' + Math.random().toString(36).slice(2, 8); }
    function clamp(v, a, b) { return Math.max(a, Math.min(b, v)); }

    // ------------------------------------------------------------ Speichern

    /** Geaenderte Konfiguration speichern. Nach jeder Aenderung aufrufen: daran haengt auch der Verlauf (undo.js). */
    function save(delay) {
      if (api.onSave) api.onSave();
      S.savePending = true;
      clearTimeout(S.saveTimer);
      S.saveTimer = setTimeout(flushSave, delay == null ? 120 : delay);
    }
    /** Ausstehendes Speichern sofort senden (z. B. bevor der Edge eine gerade angelegte Seite zeigen soll). */
    function flushSave() {
      clearTimeout(S.saveTimer);
      if (!S.savePending) return;
      S.savePending = false;
      syncStacks();
      send({ type: 'saveConfig', config: S.config });
    }

    // ------------------------------------------------------------ Hilfen fuer Elemente

    function widgets() { return S.config.widgets || (S.config.widgets = []); }
    // ---- Seiten ----
    function pageCount() { return Math.max(1, Math.min(12, Number(S.config && S.config.pages) || 1)); }
    function pageOf(it) { return Math.max(0, Number(it.page) || 0); }
    // Gestapelte Widgets erscheinen nicht selbst in der Vorschau, sondern nur ihr Stapel (Anker)
    /** Widgets einer Seite (Standard: der gewaehlten), ohne gestapelte (die liegen in der Kachel ihres Ankers). */
    function pageItems(page) {
      if (page === undefined) page = S.page;
      return widgets().filter(function (w) { return pageOf(w) === page && !stackAnchor(w); });
    }

    // ---- Stapel: Widget mit "stack": "<id>" liegt im Stapel des Widgets <id> und wechselt dort per senkrechtem Wischen ----
    function isNativeType(type) { var m = manifest(type); return !!(m && m.native); }
    function canStack(w) { return !!w && !isNativeType(w.type); }
    /** Anker des Stapels, in dem w liegt (null = w liegt in keinem Stapel). */
    function stackAnchor(w) {
      if (!w || !w.stack) return null;
      var a = find(w.stack);
      return a && a !== w && !a.stack && canStack(a) && canStack(w) ? a : null;
    }
    function stackMembers(a) { return widgets().filter(function (w) { return stackAnchor(w) === a; }); }
    /** Gestapelte Widgets uebernehmen Position, Groesse, Seite und Eckenradius ihres Ankers; ungueltige Verweise fallen weg. */
    function syncStacks() {
      widgets().forEach(function (w) {
        if (!w.stack) return;
        var a = stackAnchor(w);
        if (!a) { delete w.stack; return; }
        w.x = a.x; w.y = a.y; w.w = a.w; w.h = a.h; w.page = pageOf(a);
        if (a.radius === undefined) delete w.radius; else w.radius = a.radius;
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
      place(w, pageOf(a));
    }
    /** Loest alle Widgets aus dem Stapel von a; jedes bekommt einen freien Platz. */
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
      // Der Edge begrenzt auf die Seitenzahl, die er kennt: erst die Konfiguration, dann die Seite
      flushSave();
      send({ type: 'showPage', index: S.page });
    }

    function find(id) {
      var list = widgets();
      for (var i = 0; i < list.length; i++) if (list[i].id === id) return list[i];
      return null;
    }
    function selected() { return S.sel ? find(S.sel) : null; }
    function manifest(type) { return S.manifests[type] || null; }
    function itemName(it) {
      var m = manifest(it.type);
      return m ? m.name : it.type;
    }
    function minSize(it) {
      var m = manifest(it.type);
      return (m && m.minSize) || { w: 120, h: 120 };
    }
    function iconUrl(type) {
      var m = manifest(type);
      // Widget-Dateien liegen auf der Origin ihres Typs (auch eigene Widgets aus %APPDATA%, siehe WidgetCatalog.cs)
      return m && m.icon ? 'https://' + type + '.widgets.xeneon.example/widgets/' + type + '/' + m.icon : '';
    }

    function normalize(it) {
      var W = S.canvas.width, H = S.canvas.height, min = minSize(it);
      it.w = clamp(Math.round(it.w || 0), Math.min(min.w, W), W);
      it.h = clamp(Math.round(it.h || 0), Math.min(min.h, H), H);
      it.x = clamp(Math.round(it.x || 0), 0, W - it.w);
      it.y = clamp(Math.round(it.y || 0), 0, H - it.h);
    }

    // ------------------------------------------------------------ Platz finden

    function hits(o, x, y, x2, y2) { return x < o.x + o.w && x2 > o.x && y < o.y + o.h && y2 > o.y; }

    /**
     * Freie Flaeche fuer w auf einer Seite: in seiner Groesse, sonst so gross wie moeglich, aber nie unter der
     * Mindestgroesse. Moegliche Ecken sind die Kanten der anderen Widgets. null = kein Platz.
     */
    function freeSpot(w, page) {
      var W = S.canvas.width, H = S.canvas.height, min = minSize(w), best = null;
      var items = pageItems(page).filter(function (o) { return o !== w; });
      var ww = Math.min(w.w, W), wh = Math.min(w.h, H);
      var asc = function (a, b) { return a - b; };
      var lefts = [0].concat(items.map(function (o) { return o.x + o.w; })).sort(asc);
      var tops = [0].concat(items.map(function (o) { return o.y + o.h; })).sort(asc);
      var rights = [W].concat(items.map(function (o) { return o.x; }));
      var bottoms = [H].concat(items.map(function (o) { return o.y; }));
      tops.forEach(function (y) {
        lefts.forEach(function (x) {
          rights.forEach(function (x2) {
            bottoms.forEach(function (y2) {
              var cw = Math.min(ww, x2 - x), ch = Math.min(wh, y2 - y);
              if (cw < Math.min(min.w, ww) || ch < Math.min(min.h, wh) || best && cw * ch <= best.w * best.h) return;
              if (!items.some(function (o) { return hits(o, x, y, x + cw, y + ch); })) best = { x: x, y: y, w: cw, h: ch };
            });
          });
        });
      });
      return best;
    }

    function put(w, page, spot) {
      w.page = page;
      w.x = spot.x; w.y = spot.y; w.w = spot.w; w.h = spot.h;
    }

    /** w auf einen freien Platz legen: auf der Seite page, sonst auf einer anderen, sonst auf einer neuen. */
    function place(w, page) {
      var n = pageCount(), order = [page];
      for (var i = 1; i < n; i++) order.push((page + i) % n);
      if (n < 12) order.push(n);
      for (var k = 0; k < order.length; k++) {
        var spot = freeSpot(w, order[k]);
        if (!spot) continue;
        if (order[k] === n) S.config.pages = n + 1;
        put(w, order[k], spot);
        return;
      }
      w.page = page;   // zwoelf volle Seiten: uebereinander
    }

    /** w auf genau diese Seite legen (auch eine neue). Ein Widget im Stapel verlaesst ihn. False = es ueberdeckt dort andere. */
    function moveToPage(w, page) {
      if (stackAnchor(w)) delete w.stack;
      if (page >= pageCount()) S.config.pages = page + 1;
      var free = !pageItems(page).some(function (o) { return o !== w && hits(o, w.x, w.y, w.x + w.w, w.y + w.h); });
      var spot = free ? w : freeSpot(w, page);
      put(w, page, spot || w);
      return !!spot;
    }

    function switchHtml(attr, checked) {
      return '<span class="switch"><input type="checkbox" ' + attr + (checked ? ' checked' : '') + '><span></span></span>';
    }

    /** Ruft fn fuer jeden eigenen Typ auf, bis einer true liefert. */
    function eachType(fn) {
      var types = window.DeckSettingsTypes || {};
      for (var k in types) if (fn(types[k])) return true;
      return false;
    }

    var api = {
      S: S, $: $, send: send, esc: esc, uid: uid, clamp: clamp, gridSize: gridSize, save: save, switchHtml: switchHtml,
      widgets: widgets, pageCount: pageCount, pageOf: pageOf, pageItems: pageItems, showPage: showPage,
      canStack: canStack, stackAnchor: stackAnchor, stackMembers: stackMembers, syncStacks: syncStacks, stackOnto: stackOnto,
      unstack: unstack, dissolveStack: dissolveStack, stackToFront: stackToFront,
      find: find, selected: selected, manifest: manifest, itemName: itemName, minSize: minSize, iconUrl: iconUrl,
      normalize: normalize, place: place, moveToPage: moveToPage, eachType: eachType,
      nativeOf: function (widgetId) { return S.native[widgetId] || {}; },
      host: host,
      onSave: null   // Verlauf (undo.js)
    };
    return api;
  };
})();
