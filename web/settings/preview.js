/*
 * Xeneon Deck – Einstellungen: Vorschau des Edge mit Ziehen, Groesse aendern, Einrasten und Pfeiltasten.
 * Wird von settings.js mit dem gemeinsamen api erzeugt (model.js).
 */
(function () {
  'use strict';

  window.DeckSettingsPreview = function (api) {

    var S = api.S, $ = api.$, esc = api.esc, clamp = api.clamp, gridSize = api.gridSize, save = api.save,
      find = api.find, selected = api.selected, pageItems = api.pageItems, stackAnchor = api.stackAnchor,
      stackMembers = api.stackMembers, itemName = api.itemName, iconUrl = api.iconUrl, minSize = api.minSize,
      normalize = api.normalize;
    var SNAP = 12;

    var preview = $('preview');
    var pvEls = {};

    /** Eigenschaft eines Widgets, sonst ihr Standard aus widget.json. */
    function prop(w, key, fallback) {
      var v = w.settings ? w.settings[key] : undefined;
      if (v === undefined || v === null || v === '') {
        var m = api.manifest(w.type), p = m && (m.properties || []).filter(function (x) { return x.key === key; })[0];
        v = p ? p.default : undefined;
      }
      return v === undefined || v === null || v === '' ? fallback : v;
    }

    function renderPreview() {
      var W = S.canvas.width, H = S.canvas.height;
      preview.style.aspectRatio = W + ' / ' + H;
      // Wie auf dem Edge: Hintergrundfarbe (beim Windows-Hintergrund dunkel), Ecken im Massstab der Vorschau
      var cfg = S.config || {};
      preview.style.setProperty('--pv-bg', cfg.backgroundMode === 'color' ? (cfg.background || '#000000') : '');
      preview.style.setProperty('--pv-r', ((Number(cfg.radius) || 0) * (preview.clientWidth || W) / W) + 'px');
      var g = gridSize();
      preview.style.setProperty('--gx', (g / W * 100) + '%');
      preview.style.setProperty('--gy', (g / H * 100) + '%');
      var gs = $('gridSel');
      if (gs && document.activeElement !== gs) gs.value = String(g);
      var seen = {};
      var selIt = selected(), items = pageItems();
      function isSelected(w) { return !!selIt && (selIt === w || stackAnchor(selIt) === w); }
      // Ein Tab-Stopp fuer die ganze Vorschau: die gewaehlte Kachel, sonst die erste. Andere waehlt man in der Liste.
      var stop = items.filter(isSelected)[0] || items[0];
      items.forEach(function (w) {
        seen[w.id] = true;
        var el = pvEls[w.id];
        if (!el) {
          el = document.createElement('div');
          el.dataset.id = w.id;
          el.setAttribute('role', 'button');
          preview.appendChild(el);
          pvEls[w.id] = el;
        }
        var cls = 'pv-item ' + w.type;
        if (isSelected(w)) cls += ' selected';
        el.tabIndex = w === stop ? 0 : -1;
        if (el.classList.contains('dragging')) cls += ' dragging';
        el.className = cls;
        var label = itemName(w);
        var members = stackMembers(w);
        if (members.length) label += ' + ' + members.map(itemName).join(' + ');
        var sig = label + '|' + w.type;
        if (el.dataset.sig !== sig) {
          el.dataset.sig = sig;
          el.setAttribute('aria-label', label);
          var ico = iconUrl(w.type) ? '<img alt="" src="' + esc(iconUrl(w.type)) + '">' : '';
          el.innerHTML = ico + '<div class="pv-name">' + esc(label) + '</div><div class="pv-size"></div><div class="pv-handle"></div>';
        }
        // Kachel in ihren eigenen Farben (Hintergrund mit Deckkraft), wie sie auf dem Edge erscheint
        var op = Math.max(0, Math.min(100, Number(prop(w, 'transparency', 100))));
        el.style.setProperty('--tile-bg', 'color-mix(in srgb, ' + prop(w, 'backgroundColor', '#0b1526') + ' ' + Math.max(op, 35) + '%, transparent)');
        // Eigener Eckenradius der Kachel, sonst gilt --pv-r der Vorschau
        if (w.radius === undefined) el.style.removeProperty('--pv-r');
        else el.style.setProperty('--pv-r', ((Number(w.radius) || 0) * (preview.clientWidth || W) / W) + 'px');
        placePv(el, w);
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
      pageItems().forEach(function (w) {
        if (w === except) return;
        xs.push(w.x, w.x + w.w);
        ys.push(w.y, w.y + w.h);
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
      if (!el) { api.select(null); return; }
      var it = find(el.dataset.id);
      if (!it) return;
      api.select(it.id);
      el.focus({ preventScroll: true });   // danach bewegen die Pfeiltasten diese Kachel
      var r = preview.getBoundingClientRect();
      drag = {
        el: el, it: it, resize: e.target.classList.contains('pv-handle'),
        sx: e.clientX, sy: e.clientY, ox: it.x, oy: it.y, ow: it.w, oh: it.h,
        k: S.canvas.width / r.width, lines: snapLines(it)
      };
      el.classList.add('dragging');
      el.setPointerCapture(e.pointerId);
      e.preventDefault();
    });

    preview.addEventListener('pointermove', function (e) {
      if (!drag) return;
      var it = drag.it, W = S.canvas.width, H = S.canvas.height, min = minSize(it);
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
      api.updateGeo(it);
      api.updateItemList();
      save(60);
    });

    function endDrag() {
      if (!drag) return;
      drag.el.classList.remove('dragging');
      drag = null;
      save(0);
    }
    preview.addEventListener('focusin', function (e) {
      var el = e.target.closest('.pv-item'), sel = selected();
      if (!el || S.sel === el.dataset.id) return;
      // Ist ein Widget in diesem Stapel gewaehlt, bleibt es das (Tab durch die Seite aendert die Auswahl nicht)
      if (sel && stackAnchor(sel) === find(el.dataset.id)) return;
      api.select(el.dataset.id);
    });
    preview.addEventListener('pointerup', endDrag);
    preview.addEventListener('pointercancel', endDrag);

    // Nur mit dem Fokus auf einer Kachel: Pfeiltasten verschieben sie (Umschalt = 1 px), Entf entfernt,
    // Eingabe springt in die Eigenschaften. Die Kachel eines Stapels steht fuer den ganzen Stapel.
    preview.addEventListener('keydown', function (e) {
      var el = e.target.closest('.pv-item'), it = el && find(el.dataset.id);
      if (!it || drag || e.ctrlKey || e.altKey || e.metaKey) return;
      var step = e.shiftKey ? 1 : gridSize(), dx = 0, dy = 0;
      if (e.key === 'ArrowLeft') dx = -step; else if (e.key === 'ArrowRight') dx = step;
      else if (e.key === 'ArrowUp') dy = -step; else if (e.key === 'ArrowDown') dy = step;
      else if (e.key === 'Delete') { e.preventDefault(); api.removeFrom(preview); return; }
      else if (e.key === 'Enter') { e.preventDefault(); api.focusInspector(); return; }
      else return;
      e.preventDefault();
      it.x += dx; it.y += dy;
      normalize(it);
      renderPreview(); api.updateGeo(it); api.updateItemList();
      save();
    });

    return { render: renderPreview, dragging: function () { return !!drag; } };
  };
})();
