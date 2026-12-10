// Playlists, Lieblingssongs und die Songliste einer Playlist (Schublade bzw. Spalte).
import { S } from './state.js';
import { $, el, body, HEART, esc, fmt, tap, toast, pickImage } from './ui.js';
import { API, api, errMsg } from './api.js';
import { poll, command, contextLabel, onPlayback } from './player.js';

// ---- Playlists ----
export async function loadPlaylists(force) {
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
    if (!S.playlists.length) renderList(e && e.auth ? 'Verbindung abgelaufen. In den Einstellungen neu mit Spotify verbinden.' : 'Playlists konnten nicht geladen werden. Tippe zum erneuten Versuch.');
  } finally {
    S.loadingLists = false;
  }
}

export function renderList(msg) {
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

onPlayback(function () { markActivePlaylist(); markActiveTrack(); });
