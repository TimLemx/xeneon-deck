/*
 * Xeneon Deck – Seitenuebersicht der Shell: Zwei Finger zusammenziehen zeigt alle Seiten verkleinert
 * nebeneinander (wie Alt+Tab), Antippen einer Seite springt dorthin (DeckShellOverview(api)).
 * Die Kacheln werden dafuer nur verschoben und verkleinert, die Widgets laufen ungestoert weiter.
 */
(function () {
  'use strict';

  window.DeckShellOverview = function (api) {
    var layer = document.getElementById('overview');   // ein Knopf je Seite, ueber den Kacheln
    var plates = document.getElementById('ovBack');    // Abdunkeln und Seitenflaechen, unter den Kacheln
    var open = false, openedAt = 0;

    /** Kartenflaechen der Seiten: in 1–3 Reihen, so gross wie moeglich, jede Reihe mittig. */
    function cards(n) {
      var W = window.innerWidth, H = window.innerHeight;
      var ratio = (api.state.canvas.height || H) * api.scale() / W;   // Hoehe : Breite einer Seite
      var m = 48, g = 32, label = 48;   // Rand, Abstand, Platz fuer „Seite n“ unter der Karte
      var best = null;
      for (var r = 1; r <= Math.min(3, n); r++) {
        var c = Math.ceil(n / r);
        var cw = Math.min((W - 2 * m - (c - 1) * g) / c, ((H - 2 * m - (r - 1) * g) / r - label) / ratio);
        if (!best || cw > best.w) best = { r: r, c: c, w: cw };
      }
      var w = Math.max(1, best.w), h = w * ratio;
      var top = (H - (best.r * (h + label) + (best.r - 1) * g)) / 2;
      var list = [];
      for (var i = 0; i < n; i++) {
        var row = Math.floor(i / best.c), col = i - row * best.c, inRow = Math.min(best.c, n - row * best.c);
        var left = (W - (inRow * w + (inRow - 1) * g)) / 2;
        list.push({ x: left + col * (w + g), y: top + row * (h + label + g), w: w, h: h, s: w / W });
      }
      return list;
    }

    function place(el, c) {
      el.style.left = c.x + 'px'; el.style.top = c.y + 'px';
      el.style.width = c.w + 'px'; el.style.height = c.h + 'px';
    }

    /** Karten und Kacheln anordnen (beim Oeffnen und bei jedem Neuaufbau der Shell, solange offen). */
    function layout() {
      var n = api.pageCount(), list = cards(n), W = window.innerWidth;
      layer.style.setProperty('--ov-accent', (api.state.config && api.state.config.accentColor) || '#7c9cff');
      if (layer.children.length !== n) {
        layer.textContent = '';
        plates.textContent = '';
        for (var i = 0; i < n; i++) {
          var b = document.createElement('button');
          b.type = 'button';
          b.className = 'ov-page';
          b.tabIndex = -1;
          b.dataset.page = String(i);
          b.setAttribute('aria-label', 'Seite ' + (i + 1));
          var label = document.createElement('span');
          label.textContent = 'Seite ' + (i + 1);
          b.appendChild(label);
          layer.appendChild(b);
          plates.appendChild(document.createElement('i'));
        }
      }
      list.forEach(function (c, i) {
        place(layer.children[i], c);
        place(plates.children[i], c);
        layer.children[i].classList.toggle('on', i === api.page());
      });
      // Buehne nicht mehr verschieben: jede Kachel wandert selbst in die Karte ihrer Seite
      api.stage.style.transform = 'none';
      Object.keys(api.slots).forEach(function (aid) {
        var s = api.slots[aid], c = list[s.page] || list[0];
        var L = parseFloat(s.el.style.left) || 0, T = parseFloat(s.el.style.top) || 0;
        var x = c.x + (L - s.page * W) * c.s, y = c.y + T * c.s;
        s.el.style.transform = 'translate(' + (x - L) + 'px, ' + (y - T) + 'px) scale(' + c.s + ')';
      });
    }

    function show() {
      if (open || api.pageCount() < 2) return;
      open = true;
      openedAt = Date.now();
      document.body.classList.add('overview');
      layout();
      // Host parkt angedockte Fenster; Browserfenster aus, Wisch- und Tippbereiche abmelden
      api.hostPost({ type: 'page', index: api.page(), overview: true });
      api.syncBrowsers(true);
    }

    /** Schliessen, wahlweise mit Sprung auf eine Seite. */
    function hide(target) {
      if (!open) return;
      open = false;
      document.body.classList.remove('overview');
      Object.keys(api.slots).forEach(function (aid) { api.slots[aid].el.style.transform = ''; });
      var before = api.page();
      api.goTo(target === undefined ? before : target);
      // goTo meldet dem Host nur einen Seitenwechsel; bleibt die Seite, das Ende der Uebersicht hier melden
      if (api.page() === before) api.hostPost({ type: 'page', index: before });
    }

    layer.addEventListener('click', function (e) {
      // Die Finger des Zusammenziehens loesen beim Abheben nichts aus
      if (Date.now() - openedAt < 350) return;
      var b = e.target.closest && e.target.closest('.ov-page');
      hide(b ? Number(b.dataset.page) : undefined);
    });

    return { isOpen: function () { return open; }, show: show, hide: hide, layout: layout };
  };
})();
