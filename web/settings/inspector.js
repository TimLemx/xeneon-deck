/*
 * Xeneon Deck – Einstellungen: Eigenschaften des gewaehlten Widgets (Position, Stapel, Manifest-Eigenschaften,
 * Kachel). Eigene Eigenschafts-Typen kommen aus integrations.js. Wird von settings.js mit dem api erzeugt (model.js).
 */
(function () {
  'use strict';

  window.DeckSettingsInspector = function (api) {

    var S = api.S, $ = api.$, esc = api.esc, send = api.send, save = api.save, switchHtml = api.switchHtml,
      selected = api.selected, manifest = api.manifest, itemName = api.itemName, normalize = api.normalize,
      canStack = api.canStack, stackAnchor = api.stackAnchor, stackMembers = api.stackMembers, eachType = api.eachType;

    function geoHtml(it) {
      // Kurze Beschriftung im Feld, die lange als Tooltip (Pixel auf dem Edge)
      return '<div class="geo">' + ['x', 'y', 'w', 'h'].map(function (k) {
        var l = { x: ['X', 'Abstand von links'], y: ['Y', 'Abstand von oben'], w: ['B', 'Breite'], h: ['H', 'Höhe'] }[k];
        return '<label title="' + l[1] + ' in Pixel"><span>' + l[0] + '</span><input type="number" id="geo-' + k + '" aria-label="' + l[1] + ' in Pixel" data-geo="' + k + '" value="' + it[k] + '" step="1"></label>';
      }).join('') + '</div>';
    }

    function updateGeoInputs(it) {
      var ins = document.querySelectorAll('#inspector [data-geo]');
      for (var i = 0; i < ins.length; i++) {
        if (document.activeElement !== ins[i]) ins[i].value = it[ins[i].dataset.geo];
      }
    }

    /** Typ list: eingeschaltete Eintraege in ihrer Reihenfolge oben, danach die ausgeschalteten. */
    function listHtml(p, value) {
      var opts = p.options || [], on = Array.isArray(value) ? value.map(String) : [];
      var find = function (v) { return opts.find(function (o) { return String(o.value) === v; }); };
      var rows = on.map(find).filter(Boolean).concat(opts.filter(function (o) { return on.indexOf(String(o.value)) < 0; }));
      return '<div class="plist" data-list="' + esc(p.key) + '">' + rows.map(function (o) {
        var id = esc(fieldId(p) + '-' + o.value);
        return '<div class="pl-row" data-val="' + esc(o.value) + '">' + switchHtml('data-list-on id="' + id + '"', on.indexOf(String(o.value)) >= 0) +
          '<label class="pl-name" for="' + id + '">' + esc(o.label) + '</label>' +
          '<button class="btn icon" data-list-move="-1" title="Nach oben" aria-label="Nach oben"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 15l6-6 6 6" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg></button>' +
          '<button class="btn icon" data-list-move="1" title="Nach unten" aria-label="Nach unten"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 9l6 6 6-6" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"/></svg></button></div>';
      }).join('') + '</div>';
    }

    /** Wert einer list-Eigenschaft aus der Reihenfolge im Inspektor speichern. */
    function saveList(box) {
      var it = selected();
      if (!it) return;
      var rows = box.querySelectorAll('.pl-row'), val = [];
      for (var i = 0; i < rows.length; i++) if (rows[i].querySelector('[data-list-on]').checked) val.push(rows[i].dataset.val);
      it.settings = it.settings || {};
      it.settings[box.dataset.list] = val;
      save(80);
    }

    /** Id des Eingabefelds einer Eigenschaft: verbindet die Beschriftung damit. */
    function fieldId(p) { return 'prop-' + p.key; }

    function propHtml(p, value) {
      var id = esc(fieldId(p)), a = 'id="' + id + '" data-prop="' + esc(p.key) + '"';
      // Eigene Typen (Anmeldungen) aus integrations.js
      var custom = window.DeckSettingsTypes && DeckSettingsTypes[p.type];
      if (custom) return custom.html(p, value, api);
      var text = esc(p.label || p.key) + (p.help ? '<span class="sub">' + esc(p.help) + '</span>' : '');
      var label = '<label for="' + id + '">' + text + '</label>';
      var title = '<span class="lbl">' + text + '</span>';   // ohne einzelnes Eingabefeld
      switch (p.type) {
        case 'switch':
          return '<div class="row">' + label + switchHtml(a, value === true || value === 'true') + '</div>';
        case 'select':
          return '<div class="row">' + label + '<select ' + a + '>' + (p.options || []).map(function (o) {
            return '<option value="' + esc(o.value) + '"' + (String(o.value) === String(value) ? ' selected' : '') + '>' + esc(o.label) + '</option>';
          }).join('') + '</select></div>';
        case 'list':
          return '<div class="row stack" role="group" aria-label="' + esc(p.label || p.key) + '">' + title + listHtml(p, value) + '</div>';
        case 'color':
          return '<div class="row">' + label + '<input type="color" ' + a + ' value="' + esc(value || '#000000') + '"></div>';
        case 'slider':
          var lo = p.min || 0, hi = p.max == null ? 100 : p.max;
          var shown = p.invert ? lo + hi - Number(value) : value;
          return '<div class="row">' + label + '<span class="slider"><input type="range" ' + a + ' min="' + lo + '" max="' + hi +
            '" step="' + (p.step || 1) + '" value="' + esc(shown) + '"><output>' + esc(shown) + esc(p.unit || '') + '</output></span></div>';
        case 'number':
          return '<div class="row">' + label + '<input type="number" ' + a + ' value="' + esc(value) + '"></div>';
        case 'hotkey':
          return hotkeyHtml(p, value, text);
        case 'weblogin':
          return '<div class="row">' + title + '<button class="btn" data-weblogin="' + esc(p.url) + '" data-title="' + esc(p.title || p.label) + '">' + esc(p.button || 'Anmelden') + '</button></div>';
        default:
          return '<div class="row stack">' + label + '<input type="' + (p.secret ? 'password' : 'text') + '" autocomplete="off" spellcheck="false" ' + a + ' value="' + esc(value) + '"></div>';
      }
    }

    /** Akzentfarbe eines Widgets, wenn unter "Allgemein" eine einheitliche Farbe gilt (own: eigener Wert oder undefined). */
    function accentPropHtml(p, own) {
      var mine = own !== undefined;
      return '<div class="row"><label for="' + esc(fieldId(p)) + '">' + esc(p.label || p.key) + '<span class="sub">' +
        (mine ? 'Eigene Farbe' : 'Einheitlich (Allgemein)') + '</span></label>' +
        (mine ? '<button class="btn small ghost" data-accent-reset title="Einheitliche Akzentfarbe aus „Allgemein“ verwenden">Einheitlich</button>' : '') +
        '<input type="color" id="' + esc(fieldId(p)) + '" data-prop="' + esc(p.key) + '" value="' + esc(mine ? own : S.config.accentColor) + '"></div>';
    }

    // ---- Typ hotkey: systemweites Tastenkuerzel, das der Host fuer das Widget anmeldet (Regeln in hotkey.js) ----
    var recordingKey = null;   // Eigenschaft, deren Knopf gerade auf die Tasten wartet

    /** Hat der Host das Kuerzel nicht bekommen? Meldet die Integration in native[id][name].hotkeysTaken. */
    function hotkeyTaken(key) {
      var it = selected(), n = (it && S.native[it.id]) || {};
      return Object.keys(n).some(function (k) { return n[k] && Array.isArray(n[k].hotkeysTaken) && n[k].hotkeysTaken.indexOf(key) >= 0; });
    }
    function hotkeyHint(p, value) {
      if (value && hotkeyTaken(p.key)) return 'Von einem anderen Programm belegt, bitte eine andere wählen';
      return p.help || (value ? 'Zum Ändern anklicken' : 'Zum Festlegen anklicken');
    }
    function hotkeyHtml(p, value, text) {
      var id = esc(fieldId(p)), taken = value && hotkeyTaken(p.key);
      if (p.key === recordingKey) recordingKey = null;   // neu gezeichnet: Aufnahme ist vorbei
      return '<div class="row' + (taken ? ' problem' : '') + '"><span class="lbl" id="' + id + '-lbl">' + esc(p.label || p.key) +
        '<span class="sub" role="status">' + esc(hotkeyHint(p, value)) + '</span></span>' +
        (value ? '<button class="btn small ghost" data-hotkey-clear="' + esc(p.key) + '">Entfernen</button>' : '') +
        '<button class="btn small" id="' + id + '" data-hotkey="' + esc(p.key) + '" aria-describedby="' + id + '-lbl">' +
        esc(value ? DeckHotkey.text(String(value)) : 'Keins') + '</button></div>';
    }
    function stopHotkey() {
      recordingKey = null;
      renderInspector();
    }

    /** Eckenradius der Kachel: eigener Wert oder der einheitliche aus "Allgemein" (gilt fuer den ganzen Stapel). */
    function radiusHtml(it) {
      var mine = it.radius !== undefined, r = mine ? Number(it.radius) || 0 : Number(S.config.radius) || 0;
      return '<div class="row"><label for="tileRadius">Eckenradius<span class="sub">' +
        (mine ? 'Eigener Wert' : 'Einheitlich (Allgemein)') + '</span></label>' +
        (mine ? '<button class="btn small ghost" data-radius-reset title="Eckenradius aus „Allgemein“ verwenden">Einheitlich</button>' : '') +
        '<span class="slider"><input type="range" id="tileRadius" data-tile="radius" min="0" max="60" step="2" value="' + r + '"><output>' + r + ' px</output></span></div>';
    }

    // Zustand des Virtual Stream Deck (vom Host, StreamDeckIntegration)
    function streamDeckHtml(it) {
      var st = (S.native[it.id] || {}).streamdeck || {};
      var html = '<div class="spotify-box">';
      if (st.found) {
        html += '<div class="sp-state on"><i></i>Angedockt: „' + esc(st.title) + '“' + (st.w ? '  ·  ' + st.w + '×' + st.h : '') + '</div>';
        if (st.w && (st.w > it.w || st.h > it.h)) html += '<div class="sp-msg err">Das Stream Deck ist größer als die Kachel – Kachel vergrößern oder in der Stream-Deck-App kleiner stellen.</div>';
      } else if (st.appRunning === false) {
        html += '<div class="sp-state"><i></i>Stream-Deck-App läuft nicht</div>';
      } else {
        html += '<div class="sp-state"><i></i>Virtual Stream Deck nicht gefunden</div>' +
          '<div class="sp-msg">In der Elgato Stream Deck App ein <b>Virtual Stream Deck</b> anlegen und anzeigen. Xeneon Deck holt es automatisch in diese Kachel.</div>';
        var wins = st.windows || [];
        if (wins.length) {
          html += '<div class="sp-msg">Sichtbare Fenster der Stream-Deck-App – zum Übernehmen anklicken:</div><div class="sp-actions">' +
            wins.map(function (w) { return '<button class="btn small" data-pick-window="' + esc(w) + '">' + esc(w) + '</button>'; }).join('') + '</div>';
        }
      }
      return html + '</div>';
    }

    /** Eine Gruppe im Inspektor; Gruppen verteilen sich bei genug Breite auf zwei Spalten. */
    function grp(title, body, wide) {
      return '<div class="grp' + (wide ? ' wide' : '') + '">' + (title ? '<div class="group-title">' + esc(title) + '</div>' : '') + body + '</div>';
    }

    function renderInspector() {
      var box = $('inspector');
      var it = selected();
      $('btnRemove').hidden = !it;
      $('btnDup').hidden = !it;
      if (!it) {
        $('inspTitle').textContent = 'Eigenschaften';
        box.innerHTML = '<div class="empty">Wähle ein Element in der Vorschau oder in der Liste.</div>';
        return;
      }
      $('inspTitle').textContent = itemName(it);
      var html, sa = stackAnchor(it), sm = sa ? [] : stackMembers(it);
      if (sa) {
        html = grp('Stapel',
          '<div class="note">Liegt im Stapel von <b>' + esc(itemName(sa)) + '</b> und übernimmt dessen Position und Größe. ' +
          'Auf dem Edge senkrecht wischen, um zu wechseln.</div>' +
          '<div class="actions"><button class="btn small" data-stack-act="stackfront">Nach vorne</button>' +
          '<button class="btn small" data-stack-act="unstack">Aus Stapel lösen</button></div>');
      } else {
        var geo = geoHtml(it);
        if (sm.length) geo += '<div class="note spaced">Im Stapel darunter: ' + sm.map(function (m) { return '<b>' + esc(itemName(m)) + '</b>'; }).join(', ') +
          '. Auf dem Edge senkrecht wischen, um zu wechseln.</div>' +
          '<div class="actions"><button class="btn small" data-stack-act="dissolve">Stapel auflösen</button></div>';
        else if (canStack(it)) geo += '<p class="tip">Rechtsklick → „Stapeln auf …“ legt mehrere Widgets übereinander.</p>';
        html = grp('Position und Größe', geo);
      }

      {
        var m = manifest(it.type);
        if (!m) {
          html += grp('', '<div class="note warn">Widget-Typ „' + esc(it.type) + '“ wurde nicht gefunden.</div>');
        } else {
          var settings = it.settings || (it.settings = {});
          if (m.native === 'streamdeck') html += grp('Status', streamDeckHtml(it));
          var groups = [], cur = null;
          (m.properties || []).forEach(function (p) {
            if (!cur || p.group !== cur.title) groups.push(cur = { title: p.group, body: '' });
            // Boxen mit eigener Oberflaeche (Anmeldungen) wachsen beim Bedienen: volle Breite, sonst springen die Spalten um
            if (window.DeckSettingsTypes && DeckSettingsTypes[p.type]) cur.wide = true;
            var v = settings[p.key];
            if (p.key === 'accentColor' && p.type === 'color' && S.config.accentColor) { cur.body += accentPropHtml(p, v); return; }
            if (v === undefined) v = p['default'];
            cur.body += propHtml(p, v);
          });
          groups.forEach(function (g) { html += grp(g.title || 'Einstellungen', g.body, g.wide); });
          var glass = it.glass === undefined ? 24 : it.glass;
          html += grp('Kachel',
            (sa ? '' : radiusHtml(it)) +
            '<div class="row"><label for="tileGlass">Glas-Unschärfe<span class="sub">Wirkt nur bei Transparenz</span></label>' +
            '<span class="slider"><input type="range" id="tileGlass" data-tile="glass" min="0" max="60" step="2" value="' + glass + '"><output>' + glass + ' px</output></span></div>');
        }
      }
      // Fokus auf einem Kuerzel-Knopf bleibt erhalten (z. B. wenn der Host meldet, dass es belegt ist)
      var ae = document.activeElement, focusKey = ae && box.contains(ae) && ae.dataset ? ae.dataset.hotkey : null;
      box.innerHTML = html;
      var again = focusKey && box.querySelector('[data-hotkey="' + focusKey + '"]');
      if (again) again.focus();
    }

    var inspector = $('inspector');

    // Aufnahme eines Tastenkuerzels: Klick startet, Taste speichert, Esc oder Fokus woanders bricht ab
    inspector.addEventListener('keydown', function (e) {
      var b = e.target.closest && e.target.closest('[data-hotkey]');
      if (!b || b.dataset.hotkey !== recordingKey) return;
      var r = DeckHotkey.fromKey(e);
      if (!r) return;
      if (r.cancel) { stopHotkey(); $(b.id).focus(); return; }
      if (r.hint) { b.parentNode.querySelector('.sub').textContent = r.hint; return; }
      var it = selected();
      if (!it) return;
      it.settings = it.settings || {};
      it.settings[recordingKey] = r.combo;
      save(0);
      var id = b.id;
      stopHotkey();
      if ($(id)) $(id).focus();
    });
    inspector.addEventListener('focusout', function (e) {
      if (recordingKey && e.target.dataset && e.target.dataset.hotkey === recordingKey) stopHotkey();
    });

    function onInspectorInput(e) {
      var it = selected();
      if (!it) return;
      if (eachType(function (x) { return x.input && x.input(e, api); })) return;
      var t = e.target;

      if (t.dataset.geo) {
        var v = parseInt(t.value, 10);
        if (!isFinite(v)) return;
        it[t.dataset.geo] = v;
        if (e.type === 'change') { normalize(it); updateGeoInputs(it); }
        api.renderPreview(); api.updateItemList(); save();
        return;
      }
      if (t.dataset.tile) {
        it[t.dataset.tile] = Number(t.value);
        var o = t.parentNode.querySelector('output');
        if (o) o.textContent = t.value + ' px';
        save(60);
        if (t.dataset.tile === 'radius') {
          api.renderPreview();
          // Aus "Einheitlich" wird "Eigener Wert" (erst nach dem Loslassen, sonst endet das Ziehen am Regler)
          if (e.type === 'change' && !t.closest('.row').querySelector('[data-radius-reset]')) renderInspector();
        }
        return;
      }
      if (t.hasAttribute('data-list-on')) { saveList(t.closest('[data-list]')); return; }
      if (t.dataset.prop) {
        var m = manifest(it.type), p = m && (m.properties || []).find(function (x) { return x.key === t.dataset.prop; });
        var val;
        if (t.type === 'checkbox') val = t.checked;
        else if (t.type === 'range' || t.type === 'number') {
          val = Number(t.value);
          if (p && p.invert) val = (p.min || 0) + (p.max == null ? 100 : p.max) - val;
          var out = t.parentNode.querySelector('output');
          if (out) out.textContent = t.value + ((p && p.unit) || '');
        } else val = t.value;
        it.settings = it.settings || {};
        it.settings[t.dataset.prop] = val;
        save(t.type === 'text' ? 300 : 80);
        // Aus "Einheitlich" wird "Eigene Farbe" (erst nach dem Auswaehlen, sonst schliesst der Farbwaehler)
        if (t.dataset.prop === 'accentColor' && S.config.accentColor && e.type === 'change') renderInspector();
      }
    }
    inspector.addEventListener('input', onInspectorInput);
    inspector.addEventListener('change', onInspectorInput);

    inspector.addEventListener('click', function (e) {
      var t = e.target;
      if (t.dataset.stackAct) {
        var sit = selected();
        if (sit) api.stackAct(t.dataset.stackAct, sit);
        return;
      }
      if (t.hasAttribute('data-accent-reset')) {
        var ait = selected();
        if (ait && ait.settings) { delete ait.settings.accentColor; save(0); renderInspector(); }
        return;
      }
      if (t.dataset.hotkey && recordingKey !== t.dataset.hotkey) {
        recordingKey = t.dataset.hotkey;
        t.textContent = 'Tasten drücken…';
        t.parentNode.querySelector('.sub').textContent = 'Esc bricht ab';
        return;
      }
      if (t.dataset.hotkeyClear) {
        var hit = selected();
        if (hit && hit.settings) { delete hit.settings[t.dataset.hotkeyClear]; save(0); renderInspector(); }
        return;
      }
      if (t.hasAttribute('data-radius-reset')) {
        var rit = selected();
        if (rit) { delete rit.radius; save(0); api.renderPreview(); renderInspector(); }
        return;
      }
      if (t.dataset.pickWindow) {
        var it = selected();
        if (it) { it.settings = it.settings || {}; it.settings.windowTitle = t.dataset.pickWindow; save(0); renderInspector(); }
        return;
      }
      var mv = t.closest('[data-list-move]');
      if (mv) {
        var row = mv.closest('.pl-row'), dir = Number(mv.dataset.listMove);
        var other = dir < 0 ? row.previousElementSibling : row.nextElementSibling;
        if (other) {
          row.parentNode.insertBefore(row, dir < 0 ? other : other.nextElementSibling);
          saveList(row.closest('[data-list]'));
        }
        return;
      }
      var wl = t.closest('[data-weblogin]');
      if (wl) { send({ type: 'webLogin', url: wl.dataset.weblogin, title: wl.dataset.title }); return; }
      // Knoepfe der Anmelde-Boxen (integrations.js)
      eachType(function (x) { return x.click && x.click(e, api); });
    });

    return {
      render: renderInspector,
      updateGeo: updateGeoInputs,
      /** Tastaturfokus auf das erste Feld (Eingabetaste in Liste oder Vorschau). */
      focusFirst: function () {
        var f = inspector.querySelector('input, select, textarea, button');
        if (f) f.focus();
      },
      /** Fokus auf einem Feld, das Neuzeichnen stoeren wuerde (ein Kuerzel-Knopf ausserhalb der Aufnahme stoert nicht). */
      hasFocus: function () {
        var ae = document.activeElement;
        if (!ae || !inspector.contains(ae)) return false;
        return !(ae.dataset.hotkey && ae.dataset.hotkey !== recordingKey);
      }
    };
  };
})();
