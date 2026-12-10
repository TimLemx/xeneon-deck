// Wiedergabe: Status abfragen, anzeigen, Fortschritt und Spulen, Steuerknoepfe, Lieblingssong-Herz.
import { S } from './state.js';
import { el, body, tap, toast, fmt, pickImage } from './ui.js';
import { api, errMsg } from './api.js';
import { setCover } from './cover.js';
import { syncVolume } from './volume.js';

// Wer auf neue Wiedergabe-Daten reagiert (Markierungen in den Listen, library.js)
var listeners = [];
export function onPlayback(fn) { listeners.push(fn); }
function playbackChanged() { listeners.forEach(function (fn) { fn(); }); }

// ---- Wiedergabe-Status abfragen ----
function schedulePoll(ms) {
  S.pollGen++;
  clearTimeout(S.pollTimer);
  S.pollTimer = setTimeout(poll, Math.max(250, ms));
}

export async function poll() {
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

export function setUiState(state, title, sub) {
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
    playbackChanged();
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
  playbackChanged();
  syncVolume(pb.device);
}

export function contextLabel(pb) {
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

// ---- Fortschritt ----
function currentProgress() {
  if (!S.duration) return 0;
  var p = S.base + (S.playing ? Date.now() - S.baseAt : 0);
  return Math.max(0, Math.min(S.duration, p));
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

requestAnimationFrame(frame);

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
export async function command(method, path, data, opts) {
  opts = opts || {};
  if (!S.conn) return false;
  try {
    var r = await api(method, path, data);
    if (r.status === 404 || (r.status === 403 && /device/i.test(errMsg(r)))) r = await retryOnDevice(method, path, data);
    if (r && !r.ok && r.status !== 404) toast(errMsg(r));
    schedulePoll(opts.pollIn || 450);
    return !!(r && r.ok);
  } catch (e) {
    toast(e.auth ? 'Verbindung abgelaufen – in den Einstellungen neu verbinden' : 'Keine Verbindung zu Spotify');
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
