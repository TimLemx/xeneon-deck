// ---- Einstellungen kommen von Xeneon Deck (shared/deck.js) ----
function prop(name, fallback) { return Deck.get(name, fallback); }
function bool(v) { return v === true || v === 'true' || v === 1 || v === '1'; }
function clamp(v, min, max, d) { v = Number(v); return isFinite(v) ? Math.max(min, Math.min(max, v)) : d; }

// ---- Elemente ----
var $ = function (id) { return document.getElementById(id); };
var el = {
  bg: [$('bgA'), $('bgB')], cover: [$('coverA'), $('coverB')],
  ctx: $('ctx'), title: $('title'), artist: $('artist'),
  progress: $('progress'), bar: $('bar'), fill: $('fill'), knob: $('knob'), tCur: $('tCur'), tDur: $('tDur'),
  play: $('btnPlay'), prev: $('btnPrev'), next: $('btnNext'), shuffle: $('btnShuffle'), repeat: $('btnRepeat'),
  like: $('btnLike'), listBtn: $('btnList'), close: $('btnClose'), list: $('list'), toast: $('toast')
};
var body = document.body;

var API = 'https://api.spotify.com/v1';
var TOKEN_URL = 'https://accounts.spotify.com/api/token';
var HEART = '<svg viewBox="0 0 24 24"><path d="M12 20.2s-7.4-4.5-9.1-9.2C1.8 7.8 4 4.7 7.2 4.7c2 0 3.6 1.1 4.8 2.8 1.2-1.7 2.8-2.8 4.8-2.8 3.2 0 5.4 3.1 4.3 6.3-1.7 4.7-9.1 9.2-9.1 9.2z"/></svg>';

// ---- Zustand ----
var S = {
  codeRaw: null, conn: null, rt: null, token: null, exp: 0, refreshing: null, authFailed: false,
  me: null, playlists: [], playlistsAt: 0, loadingLists: false,
  pb: null, itemUri: null, coverUrl: null, coverIdx: 0,
  base: 0, baseAt: 0, duration: 0, playing: false,
  liked: false, likeApi: null,
  pollTimer: null, pollGen: 0, backoffUntil: 0, lastErrToast: 0, dragging: false
};
var cfg = { dyn: true, bgArt: true, accent: '#1ed760' };
var lastKey = '';

// ---- Einstellungen ----
function applySettings() {
  var style = String(prop('coverStyle', 'cover')).toLowerCase();
  var next = {
    code: String(prop('spotifyCode', '') || '').trim(),
    vinyl: style === 'vinyl',
    dyn: bool(prop('dynamicColor', true)),
    bgArt: bool(prop('coverBackground', true)),
    text: prop('textColor', '#ffffff'),
    accent: prop('accentColor', '#1ed760'),
    bg: prop('backgroundColor', '#0b1526'),
    opacity: clamp(prop('transparency', 100), 0, 100, 100) / 100
  };
  var key = JSON.stringify(next);
  if (key === lastKey) return;
  lastKey = key;

  var root = document.documentElement.style;
  root.setProperty('--text-color', next.text);
  root.setProperty('--accent-color', next.accent);
  root.setProperty('--bg-color', next.bg);
  root.setProperty('--bg-opacity', String(next.opacity));
  body.classList.toggle('vinyl', next.vinyl);
  body.classList.toggle('no-bgart', !next.bgArt);

  var dynChanged = cfg.dyn !== next.dyn;
  cfg = { dyn: next.dyn, bgArt: next.bgArt, accent: next.accent };
  if (dynChanged) { if (cfg.dyn && S.coverUrl) extractAccent(S.coverUrl); else if (!cfg.dyn) root.removeProperty('--dyn-accent'); }

  if (next.code !== S.codeRaw) setConnection(next.code);
}


// ---- Verbindung / Auth ----
function parseCode(code) {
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
function rtKey() { return 'spw.rt.' + S.conn.c + '.' + S.conn.r.slice(-16); }

function setConnection(code) {
  S.codeRaw = code;
  S.conn = parseCode(code);
  S.token = null; S.exp = 0; S.authFailed = false; S.me = null;
  S.playlists = []; S.playlistsAt = 0; S.likeApi = null;
  clearTimeout(S.pollTimer);
  if (!S.conn) {
    setUiState('no-conn', code ? 'Verbindungscode ungueltig' : 'Spotify verbinden',
      code ? 'Bitte in den Einstellungen neu mit Spotify verbinden' : 'In den Xeneon-Deck-Einstellungen mit Spotify verbinden');
    renderList();
    return;
  }
  var stored = null;
  try { stored = localStorage.getItem(rtKey()); } catch (e) {}
  S.rt = stored || S.conn.r;
  setUiState('idle', 'Verbinde…', 'Spotify');
  renderList();
  poll();
  loadPlaylists();
}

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

async function api(method, path, data, isRetry) {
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

function errMsg(r) {
  var m = r && r.data && r.data.error && (r.data.error.message || r.data.error);
  if (r && r.status === 403) {
    if (/premium/i.test(m || '')) return 'Spotify Premium erforderlich';
    if (/restrict/i.test(m || '')) return 'Gerade nicht moeglich';
    return 'Nicht erlaubt' + (m ? ': ' + m : '');
  }
  if (r && r.status === 429) return 'Zu viele Anfragen – kurz warten';
  return m ? String(m) : ('Fehler ' + (r ? r.status : ''));
}

// ---- Wiedergabe-Status abfragen ----
function schedulePoll(ms) {
  S.pollGen++;
  clearTimeout(S.pollTimer);
  S.pollTimer = setTimeout(poll, Math.max(250, ms));
}

async function poll() {
  clearTimeout(S.pollTimer);
  if (!S.conn) return;
  if (Date.now() < S.backoffUntil) { schedulePoll(S.backoffUntil - Date.now() + 100); return; }
  var gen = ++S.pollGen;
  var delay = 4000;
  try {
    var r = await api('GET', '/me/player?additional_types=episode');
    if (r.status === 204 || (r.ok && !r.data)) setPlayback(null);
    else if (r.ok) setPlayback(r.data);
    else if (r.status === 403 && /premium/i.test(errMsg(r))) setUiState('idle', 'Premium erforderlich', 'Die Steuerung per API braucht Spotify Premium');
    if (S.playing) {
      var remaining = S.duration - currentProgress();
      delay = Math.min(1500, Math.max(400, remaining + 350));
    }
  } catch (e) {
    if (e.auth) {
      S.authFailed = true;
      setUiState('no-conn', 'Verbindung abgelaufen', 'In den Einstellungen erneut mit Spotify verbinden');
      delay = 60000;
    } else {
      delay = 8000;
      if (Date.now() - S.lastErrToast > 60000) { S.lastErrToast = Date.now(); toast('Keine Verbindung zu Spotify'); }
    }
  }
  // Hat ein Befehl inzwischen eine schnellere Abfrage geplant, diese nicht ueberschreiben.
  if (gen === S.pollGen) schedulePoll(delay);
}

function setUiState(state, title, sub) {
  body.classList.toggle('no-conn', state === 'no-conn');
  body.classList.toggle('idle', state === 'idle');
  if (state !== 'ready') {
    body.classList.remove('playing', 'has-cover');
    S.playing = false; S.itemUri = null; S.coverUrl = null; S.duration = 0;
    el.cover.forEach(function (c) { c.classList.remove('show'); });
    el.bg.forEach(function (b) { b.classList.remove('show'); });
    document.documentElement.style.removeProperty('--dyn-accent');
    el.title.textContent = title;
    el.artist.textContent = sub;
    el.ctx.textContent = state === 'no-conn' ? 'Spotify' : 'Bereit';
    el.tCur.textContent = '0:00'; el.tDur.textContent = '0:00';
    setBar(0);
  }
}

function setPlayback(pb) {
  S.pb = pb;
  var item = pb && pb.item;
  if (!item) {
    setUiState('idle', 'Gerade läuft nichts', S.playlists.length ? 'Wähle eine Playlist' : 'Starte Spotify auf einem Gerät');
    markActivePlaylist();
    return;
  }
  body.classList.remove('no-conn', 'idle');

  var isEp = item.type === 'episode';
  var images = isEp ? (item.images || (item.show && item.show.images)) : (item.album && item.album.images);
  var artists = isEp ? (item.show ? [{ kind: 'show', id: item.show.id, name: item.show.name }] : [])
    : (item.artists || []).map(function (a) { return { kind: 'artist', id: a.id, name: a.name }; });

  if (item.uri !== S.itemUri) {
    S.itemUri = item.uri;
    el.title.textContent = item.name || '';
    renderArtists(artists);
    var url = pickImage(images, 640);
    if (url !== S.coverUrl) setCover(url);
    checkLiked(item);
  }

  S.playing = !!pb.is_playing;
  body.classList.toggle('playing', S.playing);
  S.duration = item.duration_ms || 0;
  if (!S.dragging) { S.base = pb.progress_ms || 0; S.baseAt = Date.now(); }
  el.tDur.textContent = fmt(S.duration);

  el.shuffle.classList.toggle('on', !!pb.shuffle_state);
  var rep = pb.repeat_state || 'off';
  el.repeat.classList.toggle('on', rep !== 'off');
  el.repeat.classList.toggle('repeat-track', rep === 'track');

  el.ctx.textContent = contextLabel(pb);
  markActivePlaylist();
  markActiveTrack();
  syncVolume(pb.device);
}

function contextLabel(pb) {
  var parts = [];
  var uri = pb.context && pb.context.uri;
  if (uri) {
    if (/:collection$/.test(uri)) parts.push('Lieblingssongs');
    else {
      var pl = S.playlists.find(function (p) { return p.uri === uri; });
      if (pl) parts.push(pl.name);
      else if (pb.context.type === 'album' && pb.item && pb.item.album) parts.push(pb.item.album.name);
      else if (pb.context.type === 'artist') parts.push('Künstler');
      else if (pb.context.type === 'playlist') parts.push('Playlist');
    }
  }
  if (pb.device && pb.device.name) parts.push(pb.device.name);
  return parts.join('  ·  ') || 'Spotify';
}

function pickImage(images, target) {
  if (!images || !images.length) return null;
  var best = images[0];
  for (var i = 0; i < images.length; i++) {
    var w = images[i].width || 0;
    if (w >= target && (!best.width || w < best.width)) best = images[i];
  }
  return best.url;
}

// ---- Cover & Farben ----
function setCover(url) {
  S.coverUrl = url;
  if (!url) {
    body.classList.remove('has-cover');
    el.cover.forEach(function (c) { c.classList.remove('show'); });
    el.bg.forEach(function (b) { b.classList.remove('show'); });
    document.documentElement.style.removeProperty('--dyn-accent');
    return;
  }
  var nextIdx = 1 - S.coverIdx;
  var img = el.cover[nextIdx];
  img.onload = function () {
    if (S.coverUrl !== url) return;
    body.classList.add('has-cover');
    el.cover[nextIdx].classList.add('show');
    el.cover[S.coverIdx].classList.remove('show');
    el.bg[nextIdx].style.backgroundImage = 'url("' + url + '")';
    el.bg[nextIdx].classList.add('show');
    el.bg[S.coverIdx].classList.remove('show');
    S.coverIdx = nextIdx;
  };
  img.src = url;
  if (cfg.dyn) extractAccent(url);
}

function extractAccent(url) {
  var im = new Image();
  im.crossOrigin = 'anonymous';
  im.onload = function () {
    if (S.coverUrl !== url || !cfg.dyn) return;
    try {
      var n = 40, cv = document.createElement('canvas');
      cv.width = n; cv.height = n;
      var cx = cv.getContext('2d', { willReadFrequently: true });
      cx.drawImage(im, 0, 0, n, n);
      var d = cx.getImageData(0, 0, n, n).data;
      var buckets = [];
      for (var b = 0; b < 12; b++) buckets.push({ w: 0, r: 0, g: 0, b: 0 });
      for (var i = 0; i < d.length; i += 4) {
        var hsl = rgbToHsl(d[i], d[i + 1], d[i + 2]);
        var score = hsl[1] * (1 - Math.abs(hsl[2] - .5) * 1.7);
        if (score <= 0.05) continue;
        score *= score;
        var k = Math.floor(hsl[0] * 12) % 12;
        buckets[k].w += score; buckets[k].r += d[i] * score; buckets[k].g += d[i + 1] * score; buckets[k].b += d[i + 2] * score;
      }
      var top = buckets.reduce(function (a, c) { return c.w > a.w ? c : a; });
      var root = document.documentElement.style;
      if (top.w < 2) { root.removeProperty('--dyn-accent'); return; }
      var c = rgbToHsl(top.r / top.w, top.g / top.w, top.b / top.w);
      var s = Math.max(.5, Math.min(.9, c[1] * 1.15));
      var l = Math.max(.56, Math.min(.72, c[2]));
      root.setProperty('--dyn-accent', 'hsl(' + Math.round(c[0] * 360) + ' ' + Math.round(s * 100) + '% ' + Math.round(l * 100) + '%)');
    } catch (e) {
      document.documentElement.style.removeProperty('--dyn-accent'); // CORS: Fallback auf Akzentfarbe
    }
  };
  im.src = url;
}

function rgbToHsl(r, g, b) {
  r /= 255; g /= 255; b /= 255;
  var max = Math.max(r, g, b), min = Math.min(r, g, b), h = 0, s = 0, l = (max + min) / 2;
  if (max !== min) {
    var d = max - min;
    s = l > .5 ? d / (2 - max - min) : d / (max + min);
    if (max === r) h = (g - b) / d + (g < b ? 6 : 0);
    else if (max === g) h = (b - r) / d + 2;
    else h = (r - g) / d + 4;
    h /= 6;
  }
  return [h, s, l];
}

// ---- Fortschritt ----
function currentProgress() {
  if (!S.duration) return 0;
  var p = S.base + (S.playing ? Date.now() - S.baseAt : 0);
  return Math.max(0, Math.min(S.duration, p));
}
function fmt(ms) {
  var s = Math.floor((ms || 0) / 1000), m = Math.floor(s / 60);
  if (m >= 60) { var h = Math.floor(m / 60); m = m % 60; return h + ':' + (m < 10 ? '0' : '') + m + ':' + ((s % 60) < 10 ? '0' : '') + (s % 60); }
  return m + ':' + ((s % 60) < 10 ? '0' : '') + (s % 60);
}
function setBar(frac) {
  var pct = (Math.max(0, Math.min(1, frac)) * 100).toFixed(3) + '%';
  el.fill.style.width = pct;
  el.knob.style.left = pct;
}
var lastSecShown = -1;
function frame() {
  if (!S.dragging && S.duration) {
    var p = currentProgress();
    setBar(p / S.duration);
    var sec = Math.floor(p / 1000);
    if (sec !== lastSecShown) { lastSecShown = sec; el.tCur.textContent = fmt(p); }
  }
  requestAnimationFrame(frame);
}

// Spulen per Tippen/Ziehen
function fracFromEvent(ev) {
  var r = el.bar.getBoundingClientRect();
  return Math.max(0, Math.min(1, (ev.clientX - r.left) / (r.width || 1)));
}
var dragFrac = 0;
el.progress.addEventListener('pointerdown', function (ev) {
  if (!S.duration || body.classList.contains('idle')) return;
  S.dragging = true;
  el.progress.classList.add('dragging');
  try { el.progress.setPointerCapture(ev.pointerId); } catch (e) {}
  dragFrac = fracFromEvent(ev);
  setBar(dragFrac);
  el.tCur.textContent = fmt(dragFrac * S.duration);
});
el.progress.addEventListener('pointermove', function (ev) {
  if (!S.dragging) return;
  dragFrac = fracFromEvent(ev);
  setBar(dragFrac);
  el.tCur.textContent = fmt(dragFrac * S.duration);
});
function endDrag() {
  if (!S.dragging) return;
  S.dragging = false;
  el.progress.classList.remove('dragging');
  var pos = Math.round(dragFrac * S.duration);
  S.base = pos; S.baseAt = Date.now(); lastSecShown = -1;
  command('PUT', '/me/player/seek?position_ms=' + pos);
}
el.progress.addEventListener('pointerup', endDrag);
el.progress.addEventListener('pointercancel', endDrag);

// ---- Steuerbefehle ----
async function command(method, path, data, opts) {
  opts = opts || {};
  if (!S.conn) return false;
  try {
    var r = await api(method, path, data);
    if (r.status === 404 || (r.status === 403 && /device/i.test(errMsg(r)))) r = await retryOnDevice(method, path, data);
    if (r && !r.ok && r.status !== 404) toast(errMsg(r));
    schedulePoll(opts.pollIn || 450);
    return !!(r && r.ok);
  } catch (e) {
    toast(e.auth ? 'Verbindung abgelaufen' : 'Keine Verbindung zu Spotify');
    schedulePoll(2000);
    return false;
  }
}

// Kein aktives Geraet: eines aussuchen und den Befehl dorthin schicken.
async function retryOnDevice(method, path, data) {
  var d = await api('GET', '/me/player/devices');
  var list = (d.ok && d.data && d.data.devices) || [];
  list = list.filter(function (x) { return !x.is_restricted && x.id; });
  if (!list.length) { toast('Kein Spotify-Gerät gefunden – öffne Spotify'); return null; }
  var dev = list.find(function (x) { return x.is_active; })
         || list.find(function (x) { return x.type === 'Computer'; })
         || list[0];
  var p = path + (path.indexOf('?') >= 0 ? '&' : '?') + 'device_id=' + encodeURIComponent(dev.id);
  var r = await api(method, p, data);
  if (r.status === 404) toast('Gerät „' + dev.name + '“ reagiert nicht');
  return r;
}

function tap(node, fn) {
  node.addEventListener('click', function (ev) { ev.preventDefault(); ev.stopPropagation(); fn(ev); });
}

// ---- Interpreten: antippen oeffnet die Kuenstler- bzw. Podcast-Seite in der Spotify-App ----
function renderArtists(list) {
  el.artist.textContent = '';
  list.forEach(function (a, i) {
    if (i) el.artist.appendChild(document.createTextNode(', '));
    var node = document.createElement('span');
    node.textContent = a.name || '';
    if (a.id) {
      node.className = 'artist-link';
      node.dataset.kind = a.kind;
      node.dataset.id = a.id;
    }
    el.artist.appendChild(node);
  });
}

tap(el.artist, function (ev) {
  var links = el.artist.querySelectorAll('.artist-link');
  // Neben den Namen getippt: bei nur einem Interpreten trotzdem oeffnen
  var link = (ev.target.closest && ev.target.closest('.artist-link')) || (links.length === 1 ? links[0] : null);
  if (!link) return;
  Deck.request({ type: 'spotifyOpen', kind: link.dataset.kind, id: link.dataset.id });
  toast('Öffne „' + link.textContent + '“ in Spotify');
});

tap(el.play, function () {
  if (!S.conn) return;
  var wasPlaying = S.playing;
  if (S.duration) { S.base = currentProgress(); S.baseAt = Date.now(); }
  S.playing = !wasPlaying;
  body.classList.toggle('playing', S.playing);
  command('PUT', wasPlaying ? '/me/player/pause' : '/me/player/play');
});
tap(el.next, function () { command('POST', '/me/player/next', undefined, { pollIn: 350 }); });
tap(el.prev, function () {
  // Wie in Spotify: nach 3 s erst zum Liedanfang
  if (currentProgress() > 3000) { S.base = 0; S.baseAt = Date.now(); command('PUT', '/me/player/seek?position_ms=0'); }
  else command('POST', '/me/player/previous', undefined, { pollIn: 350 });
});
tap(el.shuffle, function () {
  var on = !el.shuffle.classList.contains('on');
  el.shuffle.classList.toggle('on', on);
  command('PUT', '/me/player/shuffle?state=' + on);
});
tap(el.repeat, function () {
  var cur = el.repeat.classList.contains('repeat-track') ? 'track' : el.repeat.classList.contains('on') ? 'context' : 'off';
  var nxt = cur === 'off' ? 'context' : cur === 'context' ? 'track' : 'off';
  el.repeat.classList.toggle('on', nxt !== 'off');
  el.repeat.classList.toggle('repeat-track', nxt === 'track');
  command('PUT', '/me/player/repeat?state=' + nxt);
});

// ---- Lautstaerke ----
var vol = { wrap: $('volume'), bar: $('vbar'), fill: $('vfill'), knob: $('vknob'), val: $('vval'), mute: $('btnMute') };
var V = { cur: null, dragging: false, lastSent: 0, lastUserAt: 0, timer: null, beforeMute: 40, pending: null };

function showVolume(v) {
  V.cur = v;
  var pct = Math.max(0, Math.min(100, v)) + '%';
  vol.fill.style.width = pct;
  vol.knob.style.left = pct;
  vol.val.textContent = Math.round(v);
  vol.wrap.classList.toggle('muted', v === 0);
  vol.wrap.classList.toggle('low', v > 0 && v < 50);
}

function syncVolume(dev) {
  if (!dev) return;
  var supported = dev.supports_volume !== false && typeof dev.volume_percent === 'number';
  body.classList.toggle('no-volume', !supported);
  if (!supported) return;
  // Kurz nach einer eigenen Aenderung keine (evtl. veralteten) Werte vom Poll uebernehmen
  if (V.dragging || Date.now() - V.lastUserAt < 2500) return;
  showVolume(dev.volume_percent);
}

async function sendVolume(v) {
  V.lastSent = Date.now();
  V.lastUserAt = Date.now();
  try {
    var r = await api('PUT', '/me/player/volume?volume_percent=' + Math.round(v));
    if (!r.ok) {
      if (r.status === 403) toast('Lautstärke ist auf diesem Gerät nicht steuerbar');
      else if (r.status === 404) toast('Kein aktives Spotify-Gerät');
      else toast(errMsg(r));
    }
  } catch (e) { toast('Keine Verbindung zu Spotify'); }
}

// Waehrend des Ziehens hoechstens alle 300 ms senden, beim Loslassen den Endwert
function queueVolume(v, final) {
  V.pending = v;
  clearTimeout(V.timer);
  var wait = final ? 0 : Math.max(0, 300 - (Date.now() - V.lastSent));
  V.timer = setTimeout(function () { if (V.pending !== null) { var p = V.pending; V.pending = null; sendVolume(p); } }, wait);
}

function volFromEvent(ev) {
  var r = vol.bar.getBoundingClientRect();
  return Math.round(Math.max(0, Math.min(1, (ev.clientX - r.left) / (r.width || 1))) * 100);
}
vol.bar.addEventListener('pointerdown', function (ev) {
  if (!S.conn || body.classList.contains('idle')) return;
  V.dragging = true;
  vol.wrap.classList.add('dragging');
  try { vol.bar.setPointerCapture(ev.pointerId); } catch (e) {}
  var v = volFromEvent(ev);
  showVolume(v);
  queueVolume(v);
});
vol.bar.addEventListener('pointermove', function (ev) {
  if (!V.dragging) return;
  var v = volFromEvent(ev);
  if (v === V.cur) return;
  showVolume(v);
  queueVolume(v);
});
function endVol() {
  if (!V.dragging) return;
  V.dragging = false;
  vol.wrap.classList.remove('dragging');
  queueVolume(V.cur, true);
}
vol.bar.addEventListener('pointerup', endVol);
vol.bar.addEventListener('pointercancel', endVol);

tap(vol.mute, function () {
  if (V.cur === null) return;
  var v;
  if (V.cur > 0) { V.beforeMute = V.cur; v = 0; }
  else v = V.beforeMute || 40;
  showVolume(v);
  queueVolume(v, true);
});

// ---- Lieblingssongs ----
async function checkLiked(item) {
  el.like.classList.remove('on');
  if (item.type !== 'track' || S.likeApi === 'none') { el.like.classList.add('hidden'); return; }
  el.like.classList.remove('hidden');
  var uri = item.uri;
  try {
    var r = null;
    if (S.likeApi !== 'tracks') {
      r = await api('GET', '/me/library/contains?uris=' + encodeURIComponent(uri));
      if (r.ok && Array.isArray(r.data)) S.likeApi = 'library';
      else if (S.likeApi === 'library') return;
      else r = null;
    }
    if (!r) {
      r = await api('GET', '/me/tracks/contains?ids=' + encodeURIComponent(item.id));
      if (r.ok && Array.isArray(r.data)) S.likeApi = 'tracks';
      else { S.likeApi = 'none'; el.like.classList.add('hidden'); return; }
    }
    if (S.itemUri !== uri) return;
    S.liked = !!r.data[0];
    el.like.classList.toggle('on', S.liked);
  } catch (e) {}
}
tap(el.like, async function () {
  var item = S.pb && S.pb.item;
  if (!item || item.type !== 'track' || !S.likeApi || S.likeApi === 'none') return;
  var want = !el.like.classList.contains('on');
  el.like.classList.toggle('on', want);
  var path = S.likeApi === 'library'
    ? '/me/library?uris=' + encodeURIComponent(item.uri)
    : '/me/tracks?ids=' + encodeURIComponent(item.id);
  try {
    var r = await api(want ? 'PUT' : 'DELETE', path);
    if (!r.ok) { el.like.classList.toggle('on', !want); toast(errMsg(r)); return; }
    toast(want ? 'Zu Lieblingssongs hinzugefügt' : 'Aus Lieblingssongs entfernt');
  } catch (e) { el.like.classList.toggle('on', !want); toast('Keine Verbindung zu Spotify'); }
});

// ---- Playlists ----
async function loadPlaylists(force) {
  if (!S.conn || S.loadingLists) return;
  if (!force && S.playlists.length && Date.now() - S.playlistsAt < 120000) return;
  S.loadingLists = true;
  if (!S.playlists.length) renderList('Playlists werden geladen…');
  try {
    if (!S.me) {
      var me = await api('GET', '/me');
      if (me.ok) S.me = me.data;
    }
    var all = [];
    var path = '/me/playlists?limit=50';
    for (var page = 0; path && page < 6; page++) {
      var r = await api('GET', path);
      if (!r.ok || !r.data) { if (!all.length) throw r; break; }
      (r.data.items || []).forEach(function (p) {
        if (!p || !p.uri) return;
        var meta = p.items || p.tracks || {};
        var total = typeof meta.total === 'number' ? meta.total : null;
        all.push({
          uri: p.uri, name: p.name || 'Playlist',
          img: pickImage(p.images, 120),
          sub: (total !== null ? total + ' Songs' : 'Playlist') + (p.owner && p.owner.display_name ? '  ·  ' + p.owner.display_name : '')
        });
      });
      path = r.data.next ? r.data.next.replace(API, '') : null;
    }
    if (S.me && S.me.id) all.unshift({ uri: 'spotify:user:' + S.me.id + ':collection', name: 'Lieblingssongs', sub: 'Deine gespeicherten Songs', liked: true });
    S.playlists = all;
    S.playlistsAt = Date.now();
    renderList();
    if (S.pb) el.ctx.textContent = contextLabel(S.pb);
    if (!S.pb && body.classList.contains('idle') && !S.authFailed) el.artist.textContent = 'Wähle eine Playlist';
  } catch (e) {
    if (!S.playlists.length) renderList(e && e.auth ? 'Verbindung abgelaufen' : 'Playlists konnten nicht geladen werden. Tippe zum erneuten Versuch.');
  } finally {
    S.loadingLists = false;
  }
}

function esc(s) { return String(s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }

function renderList(msg) {
  if (!S.conn) {
    el.list.innerHTML = '<div class="list-msg">Noch nicht verbunden.<br>Öffne die <b>Xeneon-Deck-Einstellungen</b> (Tray-Symbol), wähle das Spotify-Widget und klicke auf <b>Mit Spotify verbinden</b>.</div>';
    return;
  }
  if (msg) { el.list.innerHTML = '<div class="list-msg">' + esc(msg) + '</div>'; return; }
  if (!S.playlists.length) { el.list.innerHTML = '<div class="list-msg">Keine Playlists gefunden.</div>'; return; }
  el.list.innerHTML = S.playlists.map(function (p, i) {
    var img = p.liked ? '<div class="pl-img liked">' + HEART + '</div>'
            : p.img ? '<img class="pl-img" loading="lazy" alt="" src="' + esc(p.img) + '" />'
            : '<div class="pl-img"></div>';
    return '<div class="pl" data-i="' + i + '">' + img +
           '<div class="pl-text"><div class="pl-t">' + esc(p.name) + '</div><div class="pl-s">' + esc(p.sub) + '</div></div>' +
           '<span class="eq"><i></i><i></i><i></i></span></div>';
  }).join('');
  markActivePlaylist();
}

function markActivePlaylist() {
  var uri = S.pb && S.pb.item && S.pb.context && S.pb.context.uri;
  var nodes = el.list.querySelectorAll('.pl');
  for (var i = 0; i < nodes.length; i++) {
    var p = S.playlists[+nodes[i].getAttribute('data-i')];
    nodes[i].classList.toggle('active', !!(p && uri && p.uri === uri));
  }
}

// Tippen in der Liste (Wischen zum Scrollen loest kein Abspielen aus)
var downY = 0, downX = 0;
el.list.addEventListener('pointerdown', function (ev) { downY = ev.clientY; downX = ev.clientX; });
el.list.addEventListener('click', function (ev) {
  if (Math.abs(ev.clientY - downY) > 12 || Math.abs(ev.clientX - downX) > 12) return;
  var msg = ev.target.closest('.list-msg');
  if (msg && S.conn) { loadPlaylists(true); return; }
  var node = ev.target.closest('.pl');
  if (!node) return;
  var p = S.playlists[+node.getAttribute('data-i')];
  if (p) openTracks(p);
});

// ---- Songliste einer Playlist ----
var panel = $('panel');
var tv = { img: $('tvImg'), title: $('tvTitle'), sub: $('tvSub'), list: $('tracks'), play: $('tvPlay'), shuffle: $('tvShuffle'), back: $('btnBack'), head: $('panelTitle') };
var T = { pl: null, items: [], next: null, alt: null, loading: false, error: null, gen: 0 };

function playlistId(uri) { return String(uri).split(':').pop(); }

function openTracks(p) {
  T = { pl: p, items: [], next: null, alt: null, loading: false, error: null, gen: T.gen + 1 };
  panel.classList.add('show-tracks');
  tv.head.textContent = 'Songs';
  tv.title.textContent = p.name;
  tv.sub.textContent = p.sub || '';
  tv.img.className = 'tv-img' + (p.liked ? ' liked' : '');
  tv.img.innerHTML = p.liked ? HEART : (p.img ? '<img alt="" src="' + esc(p.img) + '" />' : '');
  tv.list.scrollTop = 0;
  if (p.liked) T.next = '/me/tracks?limit=50';
  else {
    var id = encodeURIComponent(playlistId(p.uri));
    T.next = '/playlists/' + id + '/items?limit=50&additional_types=track,episode';
    T.alt = '/playlists/' + id + '/tracks?limit=50&additional_types=track,episode';
  }
  renderTracks();
  loadMoreTracks();
}

function closeTracks() {
  panel.classList.remove('show-tracks');
  tv.head.textContent = 'Playlists';
  T.gen++;
  markActivePlaylist();
}

async function loadMoreTracks() {
  if (T.loading || !T.next || !S.conn) return;
  var gen = T.gen;
  T.loading = true;
  renderTracks();
  try {
    var r = await api('GET', T.next);
    // Aeltere Apps kennen nur /tracks statt /items
    if (!r.ok && T.alt && !T.items.length && r.status !== 429) r = await api('GET', T.alt);
    if (gen !== T.gen) return;
    T.alt = null;
    if (!r.ok || !r.data) {
      T.next = null;
      T.error = (r.status === 403 || r.status === 404)
        ? 'Spotify gibt die Songliste dieser Playlist nicht frei (nur eigene Playlists). Abspielen geht trotzdem.'
        : errMsg(r);
    } else {
      (r.data.items || []).forEach(function (it) {
        var t = it && (it.item || it.track);
        var idx = T.items.length;
        T.items.push(t ? {
          uri: t.uri,
          name: t.name || 'Unbekannt',
          sub: t.type === 'episode' ? (t.show && t.show.name) || 'Podcast' : (t.artists || []).map(function (a) { return a.name; }).join(', '),
          img: pickImage(t.type === 'episode' ? t.images : (t.album && t.album.images), 64),
          dur: t.duration_ms || 0,
          pos: idx
        } : null);
      });
      T.next = r.data.next ? r.data.next.replace(API, '') : null;
    }
  } catch (e) {
    if (gen === T.gen) T.error = e && e.auth ? 'Verbindung abgelaufen' : 'Keine Verbindung zu Spotify';
  } finally {
    if (gen === T.gen) { T.loading = false; renderTracks(); }
  }
}

function renderTracks() {
  var html = '';
  T.items.forEach(function (t, i) {
    if (!t) return;
    html += '<div class="tr" data-i="' + i + '">' +
      '<span class="tr-n"><span class="num">' + (i + 1) + '</span><span class="eq"><i></i><i></i><i></i></span></span>' +
      (t.img ? '<img class="tr-img" loading="lazy" alt="" src="' + esc(t.img) + '" />' : '<div class="tr-img"></div>') +
      '<div class="tr-text"><div class="tr-t">' + esc(t.name) + '</div><div class="tr-s">' + esc(t.sub) + '</div></div>' +
      '<span class="tr-d">' + fmt(t.dur) + '</span></div>';
  });
  if (T.loading) html += '<div class="list-msg">Songs werden geladen…</div>';
  else if (T.error) html += '<div class="list-msg">' + esc(T.error) + '</div>';
  else if (!T.items.length) html += '<div class="list-msg">Diese Playlist ist leer.</div>';
  tv.list.innerHTML = html;
  markActiveTrack();
}

function markActiveTrack() {
  var cur = S.pb && S.pb.item && S.pb.item.uri;
  var inCtx = T.pl && S.pb && S.pb.context && S.pb.context.uri === T.pl.uri;
  var nodes = tv.list.querySelectorAll('.tr');
  for (var i = 0; i < nodes.length; i++) {
    var t = T.items[+nodes[i].getAttribute('data-i')];
    nodes[i].classList.toggle('active', !!(t && cur && inCtx && t.uri === cur));
  }
}

// Beim Scrollen ans Ende weitere Songs nachladen
tv.list.addEventListener('scroll', function () {
  if (tv.list.scrollTop + tv.list.clientHeight > tv.list.scrollHeight - 800) loadMoreTracks();
});

function playContext(offset, label) {
  if (!T.pl) return;
  var data = { context_uri: T.pl.uri };
  if (offset !== undefined) data.offset = { position: offset };
  toast('▶  ' + label);
  if (getComputedStyle(panel).position === 'absolute') body.classList.remove('drawer-open'); // nur in der einblendbaren Variante schliessen
  return command('PUT', '/me/player/play', data, { pollIn: 600 });
}

function sleep(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }

// Startet die Playlist bei genau diesem Song. Primaer per Song-URI (zuverlaessig auch bei
// langen Playlists), danach wird geprueft, ob wirklich der Song laeuft; sonst Versuch per Position.
async function playTrack(t) {
  if (!T.pl) return;
  var pl = T.pl;
  var isLocal = !t.uri || t.uri.indexOf('spotify:local:') === 0;
  var offsets = isLocal ? [{ position: t.pos }] : [{ uri: t.uri }, { position: t.pos }];
  toast('▶  ' + t.name);
  if (getComputedStyle(panel).position === 'absolute') body.classList.remove('drawer-open');

  for (var i = 0; i < offsets.length; i++) {
    var ok = await command('PUT', '/me/player/play', { context_uri: pl.uri, offset: offsets[i] }, { pollIn: 2500 });
    if (!ok) return;
    if (await isPlaying(t)) { poll(); return; }
  }
  poll();
  toast('Spotify hat einen anderen Song gestartet');
}

async function isPlaying(t) {
  for (var k = 0; k < 4; k++) {
    await sleep(k === 0 ? 600 : 700);
    try {
      var r = await api('GET', '/me/player/currently-playing?additional_types=episode');
      var it = r.ok && r.data && r.data.item;
      if (it && (it.uri === t.uri || it.name === t.name)) return true;
    } catch (e) { return true; } // Netzwerkfehler: nicht doppelt starten
  }
  return false;
}

tv.list.addEventListener('pointerdown', function (ev) { downY = ev.clientY; downX = ev.clientX; });
tv.list.addEventListener('click', function (ev) {
  if (Math.abs(ev.clientY - downY) > 12 || Math.abs(ev.clientX - downX) > 12) return;
  var node = ev.target.closest('.tr');
  if (!node) return;
  var t = T.items[+node.getAttribute('data-i')];
  if (!t) return;
  var nodes = tv.list.querySelectorAll('.tr');
  for (var i = 0; i < nodes.length; i++) nodes[i].classList.toggle('active', nodes[i] === node);
  playTrack(t);
});

tap(tv.play, function () { playContext(undefined, T.pl ? T.pl.name : ''); });
tap(tv.shuffle, async function () {
  if (!T.pl) return;
  // Erst Zufall an (falls ein Geraet aktiv ist), dann abspielen, danach Zufall sicherheitshalber erneut setzen
  var pre = null;
  try { pre = await api('PUT', '/me/player/shuffle?state=true'); } catch (e) {}
  await playContext(undefined, T.pl.name + ' (Zufall)');
  if (!pre || !pre.ok) setTimeout(function () { command('PUT', '/me/player/shuffle?state=true'); }, 700);
});
tap(tv.back, closeTracks);

tap(el.listBtn, function () {
  var open = !body.classList.contains('drawer-open');
  body.classList.toggle('drawer-open', open);
  if (open) loadPlaylists();
});
tap(el.close, function () { body.classList.remove('drawer-open'); });

// ---- Toast ----
var toastTimer = null;
function toast(text) {
  el.toast.textContent = text;
  el.toast.classList.add('show');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(function () { el.toast.classList.remove('show'); }, 2600);
}

// ---- Start ----
setInterval(function () { if (S.conn && !S.authFailed) loadPlaylists(true); }, 10 * 60 * 1000);
document.addEventListener('visibilitychange', function () { if (!document.hidden && S.conn) poll(); });

renderList();
requestAnimationFrame(frame);
Deck.onSettings(applySettings);
