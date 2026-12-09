// Spotify Web API: Verbindungscode, Access-Token (per Refresh-Token) und Anfragen.
import { S } from './state.js';

export var API = 'https://api.spotify.com/v1';
var TOKEN_URL = 'https://accounts.spotify.com/api/token';

export function parseCode(code) {
  if (!code) return null;
  code = code.replace(/\s+/g, '');
  if (code.indexOf('SPW1.') !== 0) return null;
  try {
    var b = code.slice(5).replace(/-/g, '+').replace(/_/g, '/');
    while (b.length % 4) b += '=';
    var o = JSON.parse(atob(b));
    return o && o.c && o.s && o.r ? o : null;
  } catch (e) { return null; }
}
// Bewusst nicht Deck.save: Der Refresh-Token gehoert zum Spotify-Konto und wird von allen Instanzen geteilt.
export function rtKey() { return 'spw.rt.' + S.conn.c + '.' + S.conn.r.slice(-16); }

function refreshToken() {
  if (S.refreshing) return S.refreshing;
  S.refreshing = (async function () {
    try {
      return await requestToken(S.rt);
    } catch (e) {
      // Gespeicherter (rotierter) Token kaputt? Dann den Original-Token aus dem Code probieren.
      if (e.auth && S.rt !== S.conn.r) {
        S.rt = S.conn.r;
        try { localStorage.removeItem(rtKey()); } catch (x) {}
        return await requestToken(S.rt);
      }
      throw e;
    }
  })();
  S.refreshing.then(function () { S.refreshing = null; }, function () { S.refreshing = null; });
  return S.refreshing;
}

async function requestToken(rt) {
  var r = await fetch(TOKEN_URL, {
    method: 'POST',
    headers: {
      'Authorization': 'Basic ' + btoa(S.conn.c + ':' + S.conn.s),
      'Content-Type': 'application/x-www-form-urlencoded'
    },
    body: 'grant_type=refresh_token&refresh_token=' + encodeURIComponent(rt)
  });
  var j = {};
  try { j = await r.json(); } catch (e) {}
  if (!r.ok || !j.access_token) {
    var err = new Error(j.error_description || j.error || ('HTTP ' + r.status));
    err.auth = r.status === 400 || r.status === 401;
    throw err;
  }
  S.token = j.access_token;
  S.exp = Date.now() + (j.expires_in || 3600) * 1000;
  if (j.refresh_token && j.refresh_token !== S.rt) {
    S.rt = j.refresh_token;
    try { localStorage.setItem(rtKey(), S.rt); } catch (e) {}
  }
  S.authFailed = false;
  return S.token;
}

async function getToken() {
  if (S.token && Date.now() < S.exp - 60000) return S.token;
  return refreshToken();
}

export async function api(method, path, data, isRetry) {
  var tok = await getToken();
  var opt = { method: method, headers: { 'Authorization': 'Bearer ' + tok } };
  if (data !== undefined) { opt.headers['Content-Type'] = 'application/json'; opt.body = JSON.stringify(data); }
  var r = await fetch(API + path, opt);
  if (r.status === 401 && !isRetry) { S.token = null; return api(method, path, data, true); }
  if (r.status === 429) {
    var ra = Number(r.headers.get('Retry-After')) || 5;
    S.backoffUntil = Date.now() + ra * 1000;
  }
  var out = null;
  if (r.status !== 204) {
    var txt = '';
    try { txt = await r.text(); } catch (e) {}
    if (txt) { try { out = JSON.parse(txt); } catch (e) { out = null; } }
  }
  return { ok: r.ok, status: r.status, data: out };
}

export function errMsg(r) {
  var m = r && r.data && r.data.error && (r.data.error.message || r.data.error);
  if (r && r.status === 403) {
    if (/premium/i.test(m || '')) return 'Spotify Premium erforderlich';
    if (/restrict/i.test(m || '')) return 'Gerade nicht moeglich';
    return 'Nicht erlaubt' + (m ? ': ' + m : '');
  }
  if (r && r.status === 429) return 'Zu viele Anfragen – kurz warten';
  return m ? String(m) : ('Fehler ' + (r ? r.status : ''));
}
