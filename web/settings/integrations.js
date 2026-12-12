/*
 * Xeneon Deck – Eigenschafts-Typen mit eigener Oberflaeche in den Einstellungen (Anmeldungen).
 *
 * Ein Eintrag in DeckSettingsTypes gehoert zu einem "type" in widget.json:
 *
 *   DeckSettingsTypes.meinTyp = {
 *     html: function (p, value, api) { return '<div>...</div>'; },   // Inhalt im Inspektor
 *     click: function (e, api) { return true; },                      // optional: Klick erledigt?
 *     input: function (e, api) { return true; },                      // optional: input/change erledigt?
 *     message: function (d, api) { return true; }                     // optional: Nachricht vom Host erledigt?
 *   };
 *
 * api (aus model.js, ergaenzt in settings.js): S (Zustand), $, esc, send(msg), selected(), find(id), manifest(type),
 * nativeOf(widgetId), save(delay), render() (Inspektor neu zeichnen).
 * Gegenstueck im Host: src/XeneonDeck/Integrations/ (HandleSettingsMessage).
 */
(function () {
  'use strict';
  var T = window.DeckSettingsTypes = window.DeckSettingsTypes || {};

  function msgClass(st) { return st.err ? ' err' : (st.ok ? ' ok' : ''); }

  // ------------------------------------------------------------ Spotify
  // Der Verbindungscode "SPW1.<base64 {c: id, s: secret, r: refreshToken}>" steht in den Widget-Einstellungen.

  var sp = { busy: false, msg: '', err: false };

  function decodeSpotify(code) {
    if (!code || String(code).indexOf('SPW1.') !== 0) return null;
    try {
      var b = String(code).slice(5).replace(/-/g, '+').replace(/_/g, '/');
      while (b.length % 4) b += '=';
      var o = JSON.parse(atob(b));
      return o && o.c && o.s && o.r ? o : null;
    } catch (e) { return null; }
  }

  function setSpotifyCode(api, widgetId, code, msg) {
    var w = api.find(widgetId);
    if (!w) return;
    var m = api.manifest(w.type);
    var p = m && (m.properties || []).find(function (x) { return x.type === 'spotify'; });
    w.settings = w.settings || {};
    w.settings[p ? p.key : 'spotifyCode'] = code;
    sp = { msg: msg, ok: !!code };
    api.save(0);
    if (api.S.sel === widgetId) api.render();
  }

  T.spotify = {
    html: function (p, value, api) {
      var esc = api.esc, conn = decodeSpotify(value);
      return '<div class="spotify-box" data-spotify="' + esc(p.key) + '">' +
        '<div class="sp-state' + (conn ? ' on' : '') + '"><i></i>' + (conn ? 'Mit Spotify verbunden' : (value ? 'Verbindungscode ungültig' : 'Nicht verbunden')) + '</div>' +
        '<div class="sp-fields">' +
          '<label>Client ID<input type="text" id="spId" autocomplete="off" spellcheck="false" value="' + esc(conn ? conn.c : (sp.id || '')) + '"></label>' +
          '<label>Client Secret<input type="password" id="spSecret" autocomplete="off" spellcheck="false" value="' + esc(conn ? conn.s : (sp.secret || '')) + '"></label>' +
        '</div>' +
        '<div class="sp-actions">' +
          (sp.busy
            ? '<button class="btn" id="spCancel">Abbrechen</button>'
            : '<button class="btn primary" id="spConnect">' + (conn ? 'Neu verbinden' : 'Mit Spotify verbinden') + '</button>') +
          (conn && !sp.busy ? '<button class="btn danger small" id="spDisconnect">Trennen</button>' : '') +
          '<span class="sp-msg' + msgClass(sp) + '">' + esc(sp.msg) + '</span>' +
        '</div>' +
        (conn ? '' : '<div class="sp-msg">Braucht Spotify Premium und eine eigene App im Spotify Developer Dashboard (einmalig, etwa 5 Minuten).</div>') +
        '<details><summary>So legst du die Spotify-App an</summary>' +
          '<div class="help">' +
          'Im <a href="https://developer.spotify.com/dashboard" target="_blank">Spotify Developer Dashboard</a> eine App anlegen ' +
          '(Web API anhaken). Als Redirect URI dort genau <code>' + esc((api.S.integrations.spotify || {}).redirectUri || '') + '</code> eintragen. ' +
          'Danach Client ID und Client Secret oben einfügen.</div>' +
        '</details>' +
        '<details><summary>Verbindungscode einfügen</summary>' +
          '<div class="help">Einen Verbindungscode (<code>SPW1.…</code>) aus einem anderen Spotify-Widget übernehmen:</div>' +
          '<input type="text" id="spCode" aria-label="Verbindungscode" placeholder="SPW1.…" spellcheck="false" value="">' +
        '</details>' +
      '</div>';
    },
    click: function (e, api) {
      var id = e.target.id;
      if (id === 'spConnect') {
        var cid = api.$('spId').value.trim(), secret = api.$('spSecret').value.trim();
        if (!cid || !secret) { sp = { msg: 'Client ID und Client Secret eintragen.', err: true, id: cid, secret: secret }; api.render(); return true; }
        sp = { busy: true, msg: 'Browser geöffnet – bei Spotify anmelden und zustimmen…', id: cid, secret: secret };
        api.send({ type: 'spotifyConnect', clientId: cid, clientSecret: secret, widgetId: api.S.sel });
        api.render();
        return true;
      }
      if (id === 'spCancel') { api.send({ type: 'spotifyCancel' }); return true; }
      if (id === 'spDisconnect') {
        if (confirm('Spotify-Verbindung für dieses Widget entfernen?')) setSpotifyCode(api, api.S.sel, '', 'Verbindung entfernt.');
        return true;
      }
      return false;
    },
    input: function (e, api) {
      if (e.target.id !== 'spCode') return false;
      if (e.type !== 'change') return true;
      var code = e.target.value.replace(/\s+/g, '');
      if (!decodeSpotify(code)) { sp = { msg: 'Das ist kein gültiger Verbindungscode.', err: true }; api.render(); return true; }
      setSpotifyCode(api, api.S.sel, code, 'Verbindungscode übernommen.');
      return true;
    },
    message: function (d, api) {
      if (d.type !== 'spotifyResult') return false;
      if (d.ok) setSpotifyCode(api, d.widgetId, d.code, 'Verbunden! Das Widget lädt jetzt deine Musik.');
      else { sp = { msg: d.error || 'Fehlgeschlagen.', err: true, id: sp.id, secret: sp.secret }; api.render(); }
      return true;
    }
  };

  // ------------------------------------------------------------ Twitch
  // Die Anmeldung liegt beim Host (TwitchIntegration) und gilt fuer alle Twitch-Widgets.

  var tw = { busy: false, msg: '', err: false };

  T.twitch = {
    html: function (p, value, api) {
      var esc = api.esc, it = api.selected();
      var st = api.nativeOf(it && it.id).twitch || {};
      var h = '<div class="spotify-box">' +
        '<div class="sp-state' + (st.connected ? ' on' : '') + '"><i></i>' + (st.connected ? 'Verbunden als ' + esc(st.login) : 'Nicht verbunden') + '</div>';
      if (!st.connected) {
        h += '<div class="sp-fields"><label>Client ID<input type="text" id="twId" autocomplete="off" spellcheck="false" value="' + esc(tw.id || st.clientId || '') + '"></label></div>';
      }
      h += '<div class="sp-actions">' +
        (tw.busy ? '<button class="btn" id="twCancel">Abbrechen</button>'
          : (st.connected ? '<button class="btn" id="twWebLogin">Im Player anmelden (Abo, ohne Werbung)</button><button class="btn danger small" id="twDisconnect">Trennen</button>' : '<button class="btn primary" id="twConnect">Mit Twitch verbinden</button>')) +
        '<span class="sp-msg' + msgClass(tw) + '">' + esc(tw.msg) + '</span></div>';
      if (tw.busy && tw.code) {
        h += '<div class="code-box">Im Browser ist <a href="' + esc(tw.uri) + '" target="_blank">' + esc(tw.uri) + '</a> offen. Dort anmelden und diesen Code bestätigen:<br>' +
          '<b class="code">' + esc(tw.code) + '</b></div>';
      }
      if (!st.connected) {
        h += '<details><summary>Hilfe: Client ID besorgen</summary><div class="help">' +
          '1. In der <a href="https://dev.twitch.tv/console/apps" target="_blank">Twitch Developer Console</a> „Anwendung registrieren“.<br>' +
          '2. Name beliebig, OAuth-Redirect-URL <code>http://localhost</code>, Kategorie „Application Integration“.<br>' +
          '3. Client-Typ <b>Öffentlich</b> wählen (wichtig – dann braucht es kein Secret).<br>' +
          '4. Client ID hier einfügen und auf „Mit Twitch verbinden“ klicken.</div></details>';
      }
      return h + '</div>';
    },
    click: function (e, api) {
      var id = e.target.id;
      if (id === 'twConnect') {
        var cid = (api.$('twId') && api.$('twId').value || '').trim();
        if (!cid) { tw = { msg: 'Client ID eintragen.', err: true }; api.render(); return true; }
        tw = { busy: true, msg: 'Verbindung wird vorbereitet …', id: cid };
        api.send({ type: 'twitchConnect', clientId: cid });
        api.render();
        return true;
      }
      if (id === 'twWebLogin') {
        api.send({ type: 'twitchWebLogin' });
        tw = { msg: 'Im Fenster bei Twitch anmelden und es danach schließen – das Edge lädt dann neu.' };
        api.render();
        return true;
      }
      if (id === 'twCancel') { api.send({ type: 'twitchCancel' }); return true; }
      if (id === 'twDisconnect') {
        if (confirm('Twitch-Konto trennen?')) { api.send({ type: 'twitchDisconnect' }); tw = { msg: '' }; }
        return true;
      }
      return false;
    },
    message: function (d, api) {
      if (d.type === 'twitchProgress') {
        tw = { busy: true, code: d.userCode, uri: d.uri, msg: 'Warte auf Bestätigung …', id: tw.id };
      } else if (d.type === 'twitchResult') {
        tw = d.ok ? { msg: 'Verbunden! Das Widget lädt jetzt deine Live-Kanäle.', ok: true } : { msg: d.error || 'Fehlgeschlagen.', err: true, id: tw.id };
      } else return false;
      api.render();
      return true;
    }
  };

  // ------------------------------------------------------------ Discord
  // Lokale RPC-Verbindung zum Discord-Client (DiscordIntegration), eigene Discord-App noetig.

  var dc = { busy: false, msg: '', err: false };

  T.discord = {
    html: function (p, value, api) {
      var esc = api.esc, it = api.selected();
      var st = api.nativeOf(it && it.id).discord || {};
      var h = '<div class="spotify-box">' +
        '<div class="sp-state' + (st.connected ? ' on' : '') + '"><i></i>' +
          (st.connected ? 'Verbunden' + (st.user ? ' als ' + esc(st.user.name) : '') : st.configured ? esc(st.status || 'Eingerichtet') : 'Nicht eingerichtet') + '</div>';
      if (!st.configured) {
        h += '<div class="sp-fields">' +
          '<label>Client ID<input type="text" id="dcId" autocomplete="off" spellcheck="false" value="' + esc(dc.id || st.clientId || '') + '"></label>' +
          '<label>Client Secret<input type="password" id="dcSecret" autocomplete="off" spellcheck="false" value="' + esc(dc.secret || '') + '"></label></div>';
      }
      h += '<div class="sp-actions">' +
        (dc.busy ? '<span class="sp-msg">In Discord auf „Autorisieren“ klicken …</span>'
          : st.configured ? '<button class="btn danger small" id="dcDisconnect">Trennen</button>'
          : '<button class="btn primary" id="dcConnect">Mit Discord verbinden</button>') +
        '<span class="sp-msg' + msgClass(dc) + '">' + esc(dc.msg) + '</span></div>';
      if (!st.configured) {
        h += '<details><summary>Hilfe: Discord-App anlegen</summary><div class="help">' +
          '1. Im <a href="https://discord.com/developers/applications" target="_blank">Discord Developer Portal</a> „New Application“ anlegen (Name beliebig).<br>' +
          '2. Links „OAuth2“: unter Redirects <code>http://localhost</code> eintragen und speichern.<br>' +
          '3. Dort <b>Client ID</b> und <b>Client Secret</b> (Reset Secret) kopieren und hier einfügen.<br>' +
          '4. Discord muss laufen. Nach „Verbinden“ fragt Discord einmal nach Erlaubnis – „Autorisieren“ klicken.</div></details>';
      }
      return h + '</div>';
    },
    click: function (e, api) {
      var id = e.target.id;
      if (id === 'dcConnect') {
        var did = (api.$('dcId').value || '').trim(), dsec = (api.$('dcSecret').value || '').trim();
        if (!did || !dsec) { dc = { msg: 'Client ID und Client Secret eintragen.', err: true, id: did, secret: dsec }; api.render(); return true; }
        if (dsec === did || /^[0-9]+$/.test(dsec)) {
          dc = { msg: 'Im Feld „Client Secret“ steht die Client ID. Das Secret findest du unter OAuth2 → Client Secret → „Reset Secret“.', err: true, id: did, secret: '' };
          api.render();
          return true;
        }
        dc = { busy: true, msg: '', id: did, secret: dsec };
        api.send({ type: 'discordConnect', clientId: did, clientSecret: dsec });
        api.render();
        return true;
      }
      if (id === 'dcDisconnect') {
        if (confirm('Discord-Verbindung trennen?')) { api.send({ type: 'discordDisconnect' }); dc = { msg: '' }; }
        return true;
      }
      return false;
    },
    message: function (d, api) {
      if (d.type !== 'discordResult') return false;
      dc = d.ok ? { msg: 'Verbunden!', ok: true } : { msg: d.error || 'Fehlgeschlagen.', err: true, id: dc.id, secret: dc.secret };
      api.render();
      return true;
    }
  };
  // ------------------------------------------------------------ Kalender
  // Konten liegen beim Host (CalendarIntegration, verschluesselt) und gelten fuer alle Kalender-Widgets.
  // Der Wert der Eigenschaft sind die Kalender, die DIESES Widget ausblendet. Passwoerter und ICS-Adressen
  // kommen nie zurueck in die Einstellungen; das Formular vergisst sie nach dem Absenden.

  var CAL_PROVIDERS = {
    icloud: {
      label: 'Apple iCloud', kind: 'caldav', url: 'https://caldav.icloud.com', fields: ['user', 'password'],
      user: 'Apple-ID (E-Mail)', password: 'App-spezifisches Passwort',
      help: '1. Auf <a href="https://account.apple.com" target="_blank">account.apple.com</a> anmelden.<br>' +
        '2. „Anmelden und Sicherheit“ → „App-spezifische Passwörter“ → neues Passwort, z. B. „Xeneon Deck“.<br>' +
        '3. Apple-ID und dieses Passwort hier eintragen (nicht das normale Apple-ID-Passwort).<br>' +
        'Xeneon Deck liest damit nur Kalender und schickt das Passwort nur an Apples Kalender-Server. Apple selbst erlaubt ' +
        'mit so einem Passwort auch Mail und Kontakte, aber kein Ändern der Apple-ID, keine Fotos und kein iCloud Drive. ' +
        'Es lässt sich dort jederzeit widerrufen. Ganz ohne Passwort: „Apple iCloud – öffentlicher Link“.'
    },
    icloudlink: {
      label: 'Apple iCloud – öffentlicher Link', kind: 'ics', fields: ['url'], url: '', urlLabel: 'Link des Kalenders (webcal://…)',
      help: 'Ohne Passwort, nur dieser eine Kalender, nur lesend:<br>' +
        '1. Auf dem iPhone in der Kalender-App unten „Kalender“ tippen, beim Kalender auf ⓘ.<br>' +
        '2. „Öffentlicher Kalender“ einschalten und „Link teilen …“ → kopieren (z. B. per AirDrop/Notiz auf den PC).<br>' +
        'Nachteil: Wer den Link kennt, kann den Kalender lesen. Er wird verschlüsselt gespeichert; Ausschalten in der Kalender-App macht ihn ungültig.'
    },
    google: {
      label: 'Google Kalender', kind: 'ics', fields: ['url'], url: '', urlLabel: 'Privatadresse im iCal-Format',
      help: '1. <a href="https://calendar.google.com/calendar/r/settings" target="_blank">Google Kalender → Einstellungen</a> öffnen.<br>' +
        '2. Links unter „Einstellungen für meine Kalender“ den Kalender wählen.<br>' +
        '3. Unter „Kalender integrieren“ die <b>Privatadresse im iCal-Format</b> kopieren (endet auf <code>basic.ics</code>).<br>' +
        'Je Kalender ein eigener Link. Wer den Link kennt, kann den Kalender lesen – er wird deshalb verschlüsselt gespeichert.'
    },
    microsoft: {
      label: 'Microsoft / Outlook', kind: 'ics', fields: ['url'], url: '', urlLabel: 'ICS-Link des veröffentlichten Kalenders',
      help: 'Gilt für Outlook.com, Microsoft 365 und den Kalender in Windows (neues Outlook).<br>' +
        '1. <a href="https://outlook.live.com/calendar/0/options/calendar/SharedCalendars" target="_blank">Outlook → Einstellungen → Kalender → Freigegebene Kalender</a> öffnen.<br>' +
        '2. Unter „Kalender veröffentlichen“ den Kalender und „Kann alle Details anzeigen“ wählen, „Veröffentlichen“.<br>' +
        '3. Den <b>ICS</b>-Link kopieren. Bei Firmenkonten muss die IT das Veröffentlichen erlauben.'
    },
    caldav: {
      label: 'Anderer CalDAV-Server', kind: 'caldav', fields: ['url', 'user', 'password'], url: '', urlLabel: 'Server-Adresse',
      user: 'Benutzername', password: 'Passwort (am besten ein App-Passwort)',
      help: 'Zum Beispiel: Nextcloud <code>https://cloud.example.de/remote.php/dav</code> · Posteo <code>https://posteo.de:8443</code> · ' +
        'mailbox.org <code>https://dav.mailbox.org</code> · GMX <code>https://caldav.gmx.net</code> · web.de <code>https://caldav.web.de</code> · ' +
        'Fastmail <code>https://caldav.fastmail.com</code>. Die Kalender des Kontos werden automatisch gefunden.'
    },
    ics: {
      label: 'ICS-Link (Abo)', kind: 'ics', fields: ['url'], url: '', urlLabel: 'Adresse (https:// oder webcal://)',
      help: 'Jeder Kalender, der sich abonnieren lässt: Feiertage, Müllabfuhr, Vereine, Spielpläne … Nur lesend.'
    }
  };

  var cal = { open: false, provider: 'icloud', name: '', url: '', user: '', password: '', busy: false, msg: '', err: false };

  function calHidden(api) {
    var it = api.selected(), v = it && it.settings && it.settings.calendars;
    return Array.isArray(v) ? v : [];
  }

  T.calendar = {
    html: function (p, value, api) {
      var esc = api.esc, it = api.selected();
      var st = api.nativeOf(it && it.id).calendar || {};
      var accounts = st.accounts || [], hidden = Array.isArray(value) ? value : [];
      var h = '<div class="spotify-box cal-box">';
      if (!accounts.length) h += '<div class="sp-state"><i></i>Noch kein Kalender verbunden</div>';
      accounts.forEach(function (a) {
        h += '<div class="cal-acc"><div class="sp-state' + (a.error ? '' : ' on') + '"><i></i><span class="cal-name">' + esc(a.name) + '</span>' +
          '<span class="cal-meta">' + esc((a.kind === 'ics' ? 'ICS · ' : '') + (a.user ? a.user + ' · ' : '') + a.host) + '</span>' +
          '<button class="btn danger small" data-cal-remove="' + esc(a.id) + '">Entfernen</button></div>';
        if (a.error) h += '<div class="sp-msg err">' + esc(a.error) + '</div>';
        h += '<div class="cal-cals">' + (a.calendars || []).map(function (c) {
          return '<label title="In diesem Widget anzeigen"><input type="checkbox" data-cal-show="' + esc(c.id) + '"' + (hidden.indexOf(c.id) < 0 ? ' checked' : '') + '>' +
            '<i style="background:' + esc(c.color || 'var(--accent)') + '"></i>' + esc(c.name) + '</label>';
        }).join('') + '</div></div>';
      });

      if (cal.open) {
        var pv = CAL_PROVIDERS[cal.provider];
        h += '<div class="cal-form"><div class="sp-fields">' +
          '<label>Anbieter<select id="calProv">' + Object.keys(CAL_PROVIDERS).map(function (k) {
            return '<option value="' + k + '"' + (k === cal.provider ? ' selected' : '') + '>' + esc(CAL_PROVIDERS[k].label) + '</option>';
          }).join('') + '</select></label>' +
          '<label>Name (optional)<input type="text" id="calName" autocomplete="off" value="' + esc(cal.name) + '"></label>';
        if (pv.fields.indexOf('url') >= 0) h += '<label class="wide">' + esc(pv.urlLabel) + '<input type="password" id="calUrl" autocomplete="off" spellcheck="false" value="' + esc(cal.url) + '"></label>';
        if (pv.fields.indexOf('user') >= 0) h += '<label>' + esc(pv.user) + '<input type="text" id="calUser" autocomplete="off" spellcheck="false" value="' + esc(cal.user) + '"></label>';
        if (pv.fields.indexOf('password') >= 0) h += '<label>' + esc(pv.password) + '<input type="password" id="calPass" autocomplete="off" spellcheck="false" value="' + esc(cal.password) + '"></label>';
        h += '</div><div class="help">' + pv.help + '</div>';
      }

      h += '<div class="sp-actions">' +
        (cal.busy ? '<span class="sp-msg">Verbinde und suche Kalender …</span>'
          : cal.open ? '<button class="btn primary" id="calConnect">Verbinden</button><button class="btn small" id="calCancel">Abbrechen</button>'
          : '<button class="btn" id="calAdd">+ Kalender verbinden</button>' +
            (accounts.length ? '<button class="btn small" id="calSync"' + (st.syncing ? ' disabled' : '') + '>' + (st.syncing ? 'Gleiche ab …' : 'Jetzt abgleichen') + '</button>' : '')) +
        '<span class="sp-msg' + msgClass(cal) + '">' + esc(cal.msg) + '</span></div>';
      if (cal.open) h += '</div>';   // .cal-form
      if (accounts.length) h += '<div class="help">Konten gelten für alle Kalender-Widgets. Die Haken bestimmen, was dieses Widget zeigt.</div>';
      return h + '</div>';
    },
    input: function (e, api) {
      var t = e.target;
      if (t.id === 'calProv') { cal.provider = t.value; cal.url = ''; cal.password = ''; api.render(); return true; }
      if (t.id === 'calName') { cal.name = t.value; return true; }
      if (t.id === 'calUrl') { cal.url = t.value; return true; }
      if (t.id === 'calUser') { cal.user = t.value; return true; }
      if (t.id === 'calPass') { cal.password = t.value; return true; }
      if (t.hasAttribute && t.hasAttribute('data-cal-show')) {
        if (e.type !== 'change') return true;
        var it = api.selected();
        if (!it) return true;
        var hidden = calHidden(api).filter(function (x) { return x !== t.dataset.calShow; });
        if (!t.checked) hidden.push(t.dataset.calShow);
        it.settings = it.settings || {};
        it.settings.calendars = hidden;
        api.save(80);
        return true;
      }
      return false;
    },
    click: function (e, api) {
      var t = e.target, id = t.id;
      if (id === 'calAdd') { cal = { open: true, provider: cal.provider, name: '', url: '', user: '', password: '', msg: '' }; api.render(); return true; }
      if (id === 'calCancel') { cal = { open: false, provider: cal.provider, msg: '' }; api.render(); return true; }
      if (id === 'calSync') { api.send({ type: 'calendarRefresh' }); return true; }
      if (id === 'calConnect') {
        var pv = CAL_PROVIDERS[cal.provider];
        var url = pv.fields.indexOf('url') >= 0 ? (cal.url || '').trim() : pv.url;
        if (!url || pv.fields.indexOf('user') >= 0 && (!(cal.user || '').trim() || !cal.password)) {
          cal.msg = 'Bitte alle Felder ausfüllen.'; cal.err = true; api.render(); return true;
        }
        api.send({ type: 'calendarAdd', kind: pv.kind, name: cal.name || '', url: url, user: (cal.user || '').trim(), password: cal.password || '' });
        cal = { open: true, busy: true, provider: cal.provider, name: cal.name, url: '', user: cal.user, password: '', msg: '' };
        api.render();
        return true;
      }
      var rm = t.closest && t.closest('[data-cal-remove]');
      if (rm) {
        if (confirm('Kalenderkonto entfernen? Es verschwindet aus allen Kalender-Widgets.')) api.send({ type: 'calendarRemove', account: rm.dataset.calRemove });
        return true;
      }
      return false;
    },
    message: function (d, api) {
      if (d.type !== 'calendarResult') return false;
      cal = d.ok ? { open: false, provider: cal.provider, msg: d.text || 'Verbunden.', ok: true }
        : { open: true, provider: cal.provider, name: cal.name, user: cal.user, url: '', password: '', msg: d.error || 'Fehlgeschlagen.', err: true };
      api.render();
      return true;
    }
  };
})();
