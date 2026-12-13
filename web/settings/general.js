/*
 * Xeneon Deck – Einstellungen, Reiter „Allgemein“: Karten fuer Bildschirm, Maus, Hintergrund, Kacheln,
 * eigene Widgets, Windows, Updates, Erweiterungen. Wird von settings.js mit dem gemeinsamen api erzeugt (model.js).
 */
(function () {
  'use strict';

  window.DeckSettingsGeneral = function (api) {

    var S = api.S, $ = api.$, esc = api.esc, send = api.send, save = api.save, widgets = api.widgets,
      manifest = api.manifest, switchHtml = api.switchHtml;
    var general = $('general');
    var HOTKEY = 'Ctrl+Alt+D';   // Standard wie ConfigStore.MouseHotkey
    var recording = false;       // Knopf des Tastenkuerzels wartet auf die neue Kombination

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
          '<div class="row"><label for="gTop">Immer im Vordergrund<span class="sub">Andere Fenster verdecken das Edge nicht</span></label>' + switchHtml('id="gTop"', !!c.alwaysOnTop) + '</div>') +

        card('', 'Maus und Touch',
          '<div class="row"><label for="gMouse">Maus auf dem Edge sperren<span class="sub">Nur Touch bedient das Edge</span></label>' + switchHtml('id="gMouse"', c.blockMouse !== false) + '</div>' +
          '<div class="row"><label for="gMouseBtn">Maus-Knopf auf dem Edge<span class="sub">Hebt die Sperre per Touch auf</span></label>' + switchHtml('id="gMouseBtn"', c.mouseButton !== false) + '</div>' +
          (c.mouseButton !== false ? '<div class="row"><label for="gMouseCorner">Ecke des Knopfs</label><select id="gMouseCorner">' +
            [['top-left', 'Oben links'], ['top-right', 'Oben rechts'], ['bottom-left', 'Unten links'], ['bottom-right', 'Unten rechts']].map(function (o) {
              return '<option value="' + o[0] + '"' + ((c.mouseButtonCorner || 'top-left') === o[0] ? ' selected' : '') + '>' + o[1] + '</option>';
            }).join('') + '</select></div>' : '') +
          hotkeyRows()) +

        card('', 'Hintergrund',
          '<div class="row"><label for="gBgMode">Quelle</label><select id="gBgMode">' +
            '<option value="wallpaper"' + (!bgColor ? ' selected' : '') + '>Windows-Hintergrund</option>' +
            '<option value="color"' + (bgColor ? ' selected' : '') + '>Farbe</option></select></div>' +
          '<div class="row"><label for="gBg">' + (bgColor ? 'Farbe' : 'Ersatzfarbe<span class="sub">Falls kein Hintergrundbild da ist</span>') + '</label>' +
            '<input type="color" id="gBg" value="' + esc(c.background || '#000000') + '"></div>' +
          '<div class="row"><label for="gDim">Abdunkeln</label>' + slider('gDim', 0, 90, 5, c.backgroundDim || 0, '%') + '</div>' +
          '<div class="row"><label for="gBlur">Unschärfe</label>' + slider('gBlur', 0, 40, 2, c.backgroundBlur || 0, 'px') + '</div>') +

        card('', 'Kacheln',
          '<div class="row"><label for="gGap">Abstand</label>' + slider('gGap', 0, 48, 2, c.gap || 0, 'px') + '</div>' +
          '<div class="row"><label for="gRadius">Eckenradius</label>' + slider('gRadius', 0, 60, 2, c.radius || 0, 'px') + '</div>' +
          accentRows(c)) +

        card('cardOwn', 'Eigene Widgets', renderOwnWidgets()) +

        card('', 'Windows',
          '<div class="row"><label for="gAuto">Mit Windows starten</label>' + switchHtml('id="gAuto"', S.autostart) + '</div>' +
          '<div class="row"><label for="gTaskbar">Taskleiste auf allen Bildschirmen<span class="sub">Aus: nur auf dem Hauptbildschirm' +
            (tb === null ? ' (jetzt: Windows-Standard)' : '') + '</span></label>' + switchHtml('id="gTaskbar"', tb !== false) + '</div>') +

        card('cardUpdate', 'Updates', renderUpdate(c)) +

        (S.extensions.length ? card('', 'Browser-Erweiterungen',
          S.extensions.map(function (x) {
            return '<div class="row"><span class="lbl">' + esc(x.name) + '</span>' +
              (x.hasOptions ? '<button class="btn small" data-ext="' + esc(x.id) + '">Einstellungen</button>' : '') + '</div>';
          }).join('')) : '') +

        (S.devMode ? card('', 'Entwicklung',
          '<p class="lead">Änderungen in web/ werden sofort geladen.</p>' +
          '<div class="actions"><button class="btn" id="gDevEdge">DevTools Edge</button><button class="btn" id="gDevSettings">DevTools Einstellungen</button></div>') : '');
    }

    // ------------------------------------------------------------ Tastenkuerzel fuer die Maus-Sperre

    function hotkeyText(combo) { return combo.replace('Ctrl', 'Strg').replace('Shift', 'Umschalt'); }

    function hotkey() { return S.config.mouseHotkey === undefined ? HOTKEY : S.config.mouseHotkey; }
    function hotkeyHint() { return S.mouseHotkeyTaken ? 'Von einem anderen Programm belegt, bitte eine andere wählen' : 'Zum Ändern anklicken'; }

    function hotkeyRows() {
      var combo = hotkey();
      recording = false;
      return '<div class="row"><label for="gHotkeyOn">Tastenkürzel<span class="sub">Gibt Maus und Tastatur auf dem Edge frei und sperrt sie wieder</span></label>' +
        switchHtml('id="gHotkeyOn"', !!combo) + '</div>' +
        (combo ? '<div class="row' + (S.mouseHotkeyTaken ? ' problem' : '') + '"><span class="lbl" id="gHotkeyLbl">Tastenkombination<span class="sub" id="gHotkeySub" role="status">' +
          hotkeyHint() + '</span></span>' +
          '<button class="btn small" id="gHotkey" aria-describedby="gHotkeyLbl">' + esc(hotkeyText(combo)) + '</button></div>' : '');
    }

    function startRecording() {
      recording = true;
      $('gHotkey').textContent = 'Tasten drücken…';
      $('gHotkeySub').textContent = 'Esc bricht ab';
    }

    /** Ohne neu zu zeichnen: sonst ginge der Klick verloren, der die Aufnahme gerade beendet. */
    function stopRecording() {
      recording = false;
      if (!$('gHotkey')) return;
      $('gHotkey').textContent = hotkeyText(hotkey());
      $('gHotkeySub').textContent = hotkeyHint();
    }

    /** Taste waehrend der Aufnahme: gueltige Kombination speichern, sonst sagen, was fehlt. Regeln wie GlobalHotkey.TryParse. */
    function recordKey(e) {
      if (e.key === 'Tab') return;   // weiter zum naechsten Feld, focusout bricht ab
      e.preventDefault();
      e.stopPropagation();
      if (e.key === 'Escape') { stopRecording(); return; }
      if (/^(Control|Alt|AltGraph|Shift|Meta)$/.test(e.key)) return;
      var altGr = e.getModifierState('AltGraph'), ctrl = e.ctrlKey || altGr, alt = e.altKey || altGr;
      var k = e.keyCode;             // folgt der Tastaturbelegung, anders als e.code
      var name = (k >= 65 && k <= 90) || (k >= 48 && k <= 57) ? String.fromCharCode(k) : k >= 112 && k <= 123 ? 'F' + (k - 111) : '';
      var hint = !name || e.metaKey ? 'Nur Buchstaben, Ziffern und F1 bis F12'
        : ctrl + alt + e.shiftKey < 2 ? 'Mindestens zwei von Strg, Alt und Umschalt dazu'
        // Strg+Alt ist dasselbe wie AltGr: @ oder € liessen sich sonst nirgends mehr tippen
        : ctrl && alt && e.key.length === 1 && name.length === 1 && !e.shiftKey && e.key.toUpperCase() !== name ? 'Damit tippst du „' + e.key + '“, bitte eine andere wählen'
        : '';
      if (hint) { $('gHotkeySub').textContent = hint; return; }
      S.config.mouseHotkey = (ctrl ? 'Ctrl+' : '') + (alt ? 'Alt+' : '') + (e.shiftKey ? 'Shift+' : '') + name;
      S.mouseHotkeyTaken = false;    // meldet der Host nach dem Speichern neu
      save(0);
      renderGeneral();               // beendet auch die Aufnahme
      $('gHotkey').focus();
    }

    general.addEventListener('keydown', function (e) { if (recording && e.target.id === 'gHotkey') recordKey(e); });
    general.addEventListener('focusout', function (e) { if (recording && e.target.id === 'gHotkey') stopRecording(); });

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
      var h = '<div class="row"><label for="gAccentOn">Einheitliche Akzentfarbe<span class="sub">' +
        (on ? 'Für alle Widgets ohne eigene Farbe' : 'Aus: jedes Widget nutzt seine Standardfarbe') + '</span></label>' +
        switchHtml('id="gAccentOn"', on) + '</div>';
      if (!on) return h;
      h += '<div class="row"><label for="gAccent">Akzentfarbe</label><input type="color" id="gAccent" value="' + esc(c.accentColor) + '"></div>';
      if (own) h += '<div class="row"><span class="lbl">' + (own === 1 ? '1 Widget hat' : own + ' Widgets haben') + ' eine eigene Farbe' +
        '<span class="sub">Ändern lässt sie sich in den Eigenschaften des Widgets</span></span>' +
        '<button class="btn small" id="gAccentAll">Alle angleichen</button></div>';
      return h;
    }

    /** Eigene Widgets (%APPDATA%\XeneonDeck\widgets): Liste, nicht geladene mit Grund, Installieren aus ZIP. */
    function renderOwnWidgets() {
      var h = '';
      S.widgetProblems.forEach(function (p) {
        h += '<div class="row problem"><span class="lbl">' + esc(p.name) + ' <em class="tag warn">nicht geladen</em>' +
          '<span class="sub">' + esc(p.reason) + '</span></span></div>';
      });
      S.userWidgets.forEach(function (t) {
        var m = manifest(t) || {};
        var used = widgets().filter(function (w) { return w.type === t; }).length;
        h += '<div class="row"><span class="lbl">' + esc(m.name || t) +
          '<span class="sub">' + (used ? used + (used === 1 ? ' Kachel' : ' Kacheln') : 'Nicht im Layout') + '</span></span>' +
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

    /** Version, Stand der Suche (UpdateService.Status), automatisch aktualisieren, Suchen/Installieren. */
    function renderUpdate(c) {
      var u = S.update || {}, off = u.busy ? ' disabled' : '';
      var h = '<div class="row"><span class="lbl">Version ' + esc(S.version) + '<span class="sub" id="gUpdText">' + esc(u.text || '') + '</span></span>' +
        (u.active ? '<button class="btn small" id="gUpdCheck"' + off + '>Jetzt suchen</button>' : '') + '</div>';
      if (!u.active) return h;
      h += '<div class="row"><label for="gAutoUpd">Automatisch aktualisieren<span class="sub">Neue Versionen von GitHub installieren und Xeneon Deck neu starten</span></label>' +
        switchHtml('id="gAutoUpd"', c.autoUpdate !== false) + '</div>';
      if (u.latest) h += '<div class="actions"><button class="btn primary" id="gUpdInstall"' + off + '>Version ' + esc(u.latest) + ' installieren und neu starten</button></div>';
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
          api.select(w.id);
          api.removeSelected(true);   // still: der Widget-Typ selbst ist weg
        });
      }
      renderGeneral();
    }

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
      else if (t.id === 'gHotkeyOn') {
        if (t.checked) delete c.mouseHotkey; else c.mouseHotkey = '';
        save(0); renderGeneral();
      }
      else if (t.id === 'gAccentOn') {
        if (t.checked) c.accentColor = '#7c9cff'; else delete c.accentColor;
        save(0); renderGeneral(); api.render();
      }
      else if (t.id === 'gTop') { c.alwaysOnTop = t.checked; save(0); }
      else if (t.id === 'gAuto') send({ type: 'setAutostart', on: t.checked });
      else if (t.id === 'gTaskbar') send({ type: 'setTaskbarAllDisplays', on: t.checked });
      else if (t.id === 'gAutoUpd') { c.autoUpdate = t.checked; save(0); }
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
      if (add) { S.widgetMsg = null; api.addWidget(add.dataset.addWidget); renderGeneral(); return; }
      if (e.target.id === 'gHotkey') { if (!recording) startRecording(); return; }
      if (e.target.id === 'gAccentAll') {
        ownAccentWidgets().forEach(function (w) { delete w.settings.accentColor; });
        save(0); renderGeneral(); api.render();
        return;
      }
      if (e.target.id === 'gWidgetZip') { S.widgetMsg = null; send({ type: 'installWidget' }); return; }
      if (e.target.id === 'gWidgetDir') { send({ type: 'openWidgetFolder' }); return; }
      if (e.target.id === 'gUpdCheck') { send({ type: 'updateCheck' }); return; }
      if (e.target.id === 'gUpdInstall') { send({ type: 'updateInstall' }); return; }
      if (e.target.id === 'gDevEdge') send({ type: 'devtools', target: 'edge' });
      else if (e.target.id === 'gDevSettings') send({ type: 'devtools', target: 'settings' });
    });

    return { render: renderGeneral, onWidgetResult: onWidgetResult };
  };
})();
