/*
 * Xeneon Deck – Einstellungen: Rechtsklickmenue eines Elements (Vorschau und Liste), auch ganz per Tastatur:
 * Menue-Taste oeffnet, Pfeile waehlen, rechts/links oeffnet und schliesst Untermenues, Escape schliesst.
 * Wird von settings.js mit dem gemeinsamen api erzeugt (DeckSettingsMenu(api)).
 */
(function () {
  'use strict';

  window.DeckSettingsMenu = function (api) {
    var esc = api.esc, widgets = api.widgets, pageCount = api.pageCount, pageOf = api.pageOf, canStack = api.canStack,
      stackAnchor = api.stackAnchor, stackMembers = api.stackMembers, itemName = api.itemName;
    var CHEVRON = '<span class="chev"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 6l6 6-6 6" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg></span>';

    var ctx = document.createElement('div');
    ctx.className = 'menu ctx';
    ctx.setAttribute('role', 'menu');
    document.body.appendChild(ctx);
    var origin = null;   // Vorschau oder Liste, aus der das Menue geoeffnet wurde

    function close() { ctx.style.display = 'none'; }
    /** Schliessen und den Fokus zurueck auf das gewaehlte Element geben. */
    function closeToItem() {
      close();
      api.focusItem(origin);
    }

    function btn(attrs, label) { return '<button type="button" role="menuitem" tabindex="-1" ' + attrs + '>' + label + '</button>'; }
    // Kompakt: lange Listen (Stapelziele, Seiten) stehen in Untermenues
    function sub(label, items) {
      return '<div class="sub" role="none">' + btn('class="sub-open" aria-haspopup="menu" aria-expanded="false"', label + CHEVRON) +
        '<div class="menu sub-menu" role="menu" aria-label="' + label + '">' + items + '</div></div>';
    }

    function html(it) {
      var stackHtml = '';
      if (canStack(it)) {
        // Stapel: mehrere Widgets in einer Kachel, senkrecht wischen zum Wechseln
        if (stackAnchor(it)) {
          stackHtml += btn('data-act="stackfront"', 'Im Stapel nach vorne') + btn('data-act="unstack"', 'Aus Stapel lösen');
        } else {
          var targets = widgets().filter(function (o) { return o !== it && !stackAnchor(o) && canStack(o) && pageOf(o) === pageOf(it); });
          if (targets.length) stackHtml += sub('Stapeln auf', targets.map(function (o) {
            return btn('data-act="stack" data-target="' + esc(o.id) + '"', esc(itemName(o)));
          }).join(''));
          if (stackMembers(it).length) stackHtml += btn('data-act="dissolve"', 'Stapel auflösen');
        }
      }
      var pages = '';
      for (var i = 0; i < pageCount(); i++) if (i !== pageOf(it)) pages += btn('data-act="page" data-page="' + i + '"', 'Seite ' + (i + 1));
      if (pageCount() < 12) pages += btn('data-act="page" data-page="' + pageCount() + '"', 'Neue Seite');
      return btn('data-act="dup"', 'Duplizieren') +
        (stackHtml ? '<hr>' + stackHtml : '') +
        '<hr>' + btn('data-act="front"', 'Nach vorne') + btn('data-act="back"', 'Nach hinten') +
        (pages ? sub('Auf Seite verschieben', pages) : '') +
        '<hr>' + btn('data-act="remove" class="danger-item"', 'Entfernen');
    }

    document.addEventListener('contextmenu', function (e) {
      var tag = (e.target.tagName || '').toLowerCase();
      if (tag === 'input' || tag === 'textarea') return;          // Kopieren/Einfuegen in Feldern behalten
      e.preventDefault();
      if (ctx.contains(e.target)) return;
      var el = e.target.closest('.pv-item, .item');
      if (!el) { close(); return; }
      // Kontextmenue-Taste / Umschalt+F10: ohne Mausposition am Element oeffnen
      var byKey = !e.clientX && !e.clientY, px = e.clientX, py = e.clientY;
      if (byKey) { var r = el.getBoundingClientRect(); px = r.left + 12; py = r.top + Math.min(r.height, 28); }
      origin = el.closest('#preview, #items');
      // Per Tastatur auf der Kachel eines Stapels gilt das Menue dem gewaehlten Widget darin
      var sel = api.selected();
      if (!(byKey && sel && stackAnchor(sel) === api.find(el.dataset.id))) api.select(el.dataset.id);
      var it = api.selected();
      if (!it) { close(); return; }
      ctx.setAttribute('aria-label', itemName(it));
      ctx.innerHTML = html(it);
      ctx.style.display = 'block';
      // Am Rand: Menue nach innen schieben, Untermenues nach links aufklappen
      var x = Math.max(4, Math.min(px, window.innerWidth - ctx.offsetWidth - 4));
      var y = Math.max(4, Math.min(py, window.innerHeight - ctx.offsetHeight - 4));
      ctx.classList.toggle('flip', x + ctx.offsetWidth + 220 > window.innerWidth);
      ctx.style.left = x + 'px';
      ctx.style.top = y + 'px';
      focusAt(ctx, 0);
    });
    document.addEventListener('click', function (e) { if (!ctx.contains(e.target)) close(); });
    window.addEventListener('blur', close);
    window.addEventListener('scroll', function (e) { if (!ctx.contains(e.target)) close(); }, true);   // lange Untermenues scrollen selbst

    // ------------------------------------------------------------ Tastatur

    /** Eintraege einer Ebene: direkt im Menue oder als Kopf eines Untermenues. */
    function entries(menu) { return menu.querySelectorAll(':scope > button, :scope > .sub > button'); }
    function focusAt(menu, i) {
      var list = entries(menu);
      if (list.length) list[(i + list.length) % list.length].focus({ preventScroll: menu === ctx });
    }
    function setSub(box, open) {
      box.classList.toggle('open', open);
      box.firstElementChild.setAttribute('aria-expanded', String(open));
    }
    function openSub(head) {
      setSub(head.parentNode, true);
      focusAt(head.nextElementSibling, 0);
    }

    ctx.addEventListener('keydown', function (e) {
      var b = e.target.closest('button');
      if (!b) return;
      var menu = b.closest('.menu'), inSub = menu !== ctx, i = Array.prototype.indexOf.call(entries(menu), b);
      if (e.key === 'ArrowDown') focusAt(menu, i + 1);
      else if (e.key === 'ArrowUp') focusAt(menu, i - 1);
      else if (e.key === 'Home') focusAt(menu, 0);
      else if (e.key === 'End') focusAt(menu, -1);
      else if (e.key === 'ArrowRight' && b.classList.contains('sub-open')) openSub(b);
      else if ((e.key === 'ArrowLeft' || e.key === 'Escape') && inSub) {
        setSub(menu.parentNode, false);
        menu.previousElementSibling.focus({ preventScroll: true });
      }
      else if (e.key === 'Escape' || e.key === 'Tab') closeToItem();
      else return;
      e.preventDefault();
      e.stopPropagation();
    });

    // ------------------------------------------------------------ Ausfuehren

    ctx.addEventListener('click', function (e) {
      var so = e.target.closest('.sub-open');
      if (so) {
        // detail 0 = Eingabetaste: gleich in das Untermenue; mit der Maus nur auf- und zuklappen
        if (e.detail === 0) openSub(so); else setSub(so.parentNode, !so.parentNode.classList.contains('open'));
        return;
      }
      var b = e.target.closest('button[data-act]');
      if (!b) return;
      close();
      var it = api.selected();
      if (!it) return;
      if (b.dataset.act === 'remove') { api.removeFrom(origin); return; }
      run(b.dataset.act, it, b.dataset);
      api.focusItem(origin);
    });

    function run(act, it, data) {
      if (act === 'dup') api.duplicateSelected();
      else if (act === 'page') api.moveSelectedTo(Number(data.page));
      else if (act === 'front' || act === 'back') {
        // Reihenfolge = Ueberlagerung, wenn sich Elemente ueberschneiden
        var list = widgets();
        list.splice(list.indexOf(it), 1);
        if (act === 'front') list.push(it); else list.unshift(it);
        list.forEach(function (x, n) { x.z = n; });
        api.save(0);
        api.renderPreview(); api.updateItemList();
      }
      else api.stackAct(act, it, data.target && api.find(data.target));
    }
  };
})();
