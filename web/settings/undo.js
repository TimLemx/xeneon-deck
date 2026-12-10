/*
 * Xeneon Deck – Einstellungen: Rueckgaengig fuer Entfernen (Widget, Seite) statt Rueckfrage.
 * Leiste unten fuer 8 s, dazu Strg+Z. Gemerkt wird der Zustand der Widgets davor (DeckSettingsUndo(api)).
 */
(function () {
  'use strict';

  window.DeckSettingsUndo = function (api) {
    var S = api.S;
    var bar = document.createElement('div');
    bar.className = 'undo';
    bar.hidden = true;
    bar.setAttribute('role', 'status');
    bar.innerHTML = '<span></span><button class="btn small" type="button">Rückgängig</button>';
    document.body.appendChild(bar);
    var saved = null, timer = null;

    function hide() { bar.hidden = true; saved = null; clearTimeout(timer); }

    /** Zustand vor einer Aenderung merken (vor dem Entfernen aufrufen). */
    function snapshot() {
      return { widgets: JSON.parse(JSON.stringify(api.widgets())), pages: S.config.pages, sel: S.sel, page: S.page };
    }

    /** Nach der Aenderung: Leiste mit Text zeigen, bis sie rueckgaengig gemacht wird oder 8 s vergehen. */
    function offer(text, before) {
      saved = before;
      bar.firstChild.textContent = text;
      bar.hidden = false;
      clearTimeout(timer);
      timer = setTimeout(hide, 8000);
    }

    function undo() {
      if (!saved) return;
      var s = saved;
      hide();
      S.config.widgets = s.widgets;
      S.config.pages = s.pages;
      S.sel = s.sel;
      api.save(0);
      api.showPage(s.page);
      api.renderAll();
    }

    bar.querySelector('button').addEventListener('click', undo);
    document.addEventListener('keydown', function (e) {
      var tag = (e.target.tagName || '').toLowerCase();
      if (tag === 'input' || tag === 'textarea' || tag === 'select') return;
      if (saved && (e.ctrlKey || e.metaKey) && !e.shiftKey && e.key.toLowerCase() === 'z') { e.preventDefault(); undo(); }
    });

    return { snapshot: snapshot, offer: offer };
  };
})();
