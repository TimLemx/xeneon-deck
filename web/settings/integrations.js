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
 * api (aus settings.js): S (Zustand), $, esc, send(msg), selected(), find(kind, id), manifest(type),
 * nativeOf(widgetId), save(delay), render() (Inspektor neu zeichnen).
 * Gegenstueck im Host: src/XeneonDeck/Integrations/ (HandleSettingsMessage).
 */
(function () {
  'use strict';
  var T = window.DeckSettingsTypes = window.DeckSettingsTypes || {};
  var HELP = 'color:var(--muted);font-size:12.5px;line-height:1.6';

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
    var w = api.find('widget', widgetId);
    if (!w) return;
    var m = api.manifest(w.type);
    var p = m && (m.properties || []).find(function (x) { return x.type === 'spotify'; });
    w.settings = w.settings || {};
    w.settings[p ? p.key : 'spotifyCode'] = code;
    sp = { msg: msg, ok: !!code };
    api.save(0);
    if (api.S.sel && api.S.sel.id === widgetId) api.render();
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
            : '<button class="btn spotify" id="spConnect">' + (conn ? 'Neu verbinden' : 'Mit Spotify verbinden') + '</button>') +
          (conn && !sp.busy ? '<button class="btn danger small" id="spDisconnect">Trennen</button>' : '') +
          '<span class="sp-msg' + msgClass(sp) + '">' + esc(sp.msg) + '</span>' +
        '</div>' +
        '<details><summary>Hilfe &amp; vorhandenen Code einfügen</summary>' +
          '<div class="sub" style="' + HELP + '">' +
          'Du brauchst eine eigene App im <a href="https://developer.spotify.com/dashboard" target="_blank">Spotify Developer Dashboard</a> ' +
          '(Web API, Spotify Premium). Als Redirect URI dort genau <code>' + esc(api.S.redirectUri) + '</code> eintragen. ' +
          'Hast du schon einen Verbindungscode (<code>SPW1.…</code>) aus dem alten Setup-Skript, kannst du ihn hier einfügen:</div>' +
          '<input type="text" id="spCode" placeholder="SPW1.…" spellcheck="false" style="margin-top:8px" value="">' +
        '</details>' +
      '</div>';
    },
    click: function (e, api) {
      var id = e.target.id;
      if (id === 'spConnect') {
        var cid = api.$('spId').value.trim(), secret = api.$('spSecret').value.trim();
        if (!cid || !secret) { sp = { msg: 'Client ID und Client Secret eintragen.', err: true, id: cid, secret: secret }; api.render(); return true; }
        sp = { busy: true, msg: 'Browser geöffnet – bei Spotify anmelden und zustimmen…', id: cid, secret: secret };
        api.send({ type: 'spotifyConnect', clientId: cid, clientSecret: secret, widgetId: api.S.sel.id });
        api.render();
        return true;
      }
      if (id === 'spCancel') { api.send({ type: 'spotifyCancel' }); return true; }
      if (id === 'spDisconnect') {
        if (confirm('Spotify-Verbindung für dieses Widget entfernen?')) setSpotifyCode(api, api.S.sel.id, '', 'Verbindung entfernt.');
        return true;
      }
      return false;
    },
    input: function (e, api) {
      if (e.target.id !== 'spCode') return false;
      if (e.type !== 'change') return true;
      var code = e.target.value.replace(/\s+/g, '');
      if (!decodeSpotify(code)) { sp = { msg: 'Das ist kein gültiger Verbindungscode.', err: true }; api.render(); return true; }
      setSpotifyCode(api, api.S.sel.id, code, 'Verbindungscode übernommen.');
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
          : (st.connected ? '<button class="btn twitch" id="twWebLogin">Im Player anmelden (Abo, ohne Werbung)</button><button class="btn danger small" id="twDisconnect">Trennen</button>' : '<button class="btn twitch" id="twConnect">Mit Twitch verbinden</button>')) +
        '<span class="sp-msg' + msgClass(tw) + '">' + esc(tw.msg) + '</span></div>';
      if (tw.busy && tw.code) {
        h += '<div class="code-box">Im Browser ist <a href="' + esc(tw.uri) + '" target="_blank">' + esc(tw.uri) + '</a> offen. Dort anmelden und diesen Code bestätigen:<br>' +
          '<b class="code">' + esc(tw.code) + '</b></div>';
      }
      if (!st.connected) {
        h += '<details><summary>Hilfe: Client ID besorgen</summary><div class="sub" style="' + HELP + '">' +
          '1. In der <a href="https://dev.twitch.tv/console/apps" target="_blank">Twitch Developer Console</a> „Anwendung registrieren“.<br>' +
          '2. Name beliebig, OAuth-Redirect-URL <code>http://localhost</code>, Kategorie „Application Integration“.<br>' +
          '3. Client-Typ <b>Öffentlich</b> wählen (wichtig – dann braucht es kein Secret).<br>' +
          '4. Client ID hier einfügen und auf „Mit Twitch verbinden“ tippen.</div></details>';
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
          : '<button class="btn" id="dcConnect" style="background:#5865f2;color:#fff;border-color:transparent">Mit Discord verbinden</button>') +
        '<span class="sp-msg' + msgClass(dc) + '">' + esc(dc.msg) + '</span></div>';
      if (!st.configured) {
        h += '<details><summary>Hilfe: Discord-App anlegen</summary><div class="sub" style="' + HELP + '">' +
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
})();
