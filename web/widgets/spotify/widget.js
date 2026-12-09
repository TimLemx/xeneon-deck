// Spotify-Widget: Einstellungen von Xeneon Deck (shared/deck.js), Verbindung und Start.
// Die Teile liegen als ES-Module daneben: state, ui, api, cover, player, volume, library.
import { S, cfg } from './state.js';
import { body } from './ui.js';
import { parseCode, rtKey } from './api.js';
import { extractAccent } from './cover.js';
import { poll, setUiState } from './player.js';
import { loadPlaylists, renderList } from './library.js';

function prop(name, fallback) { return Deck.get(name, fallback); }
function bool(v) { return v === true || v === 'true' || v === 1 || v === '1'; }

var lastKey = '';

function applySettings() {
  var style = String(prop('coverStyle', 'cover')).toLowerCase();
  var next = {
    code: String(prop('spotifyCode', '') || '').trim(),
    vinyl: style === 'vinyl',
    dyn: bool(prop('dynamicColor', true)),
    bgArt: bool(prop('coverBackground', true)),
    accent: prop('accentColor', '#1ed760')
  };
  var key = JSON.stringify(next);
  if (key === lastKey) return;
  lastKey = key;

  // Theme-Farben setzt deck.js (data-deck-theme)
  var root = document.documentElement.style;
  body.classList.toggle('vinyl', next.vinyl);
  body.classList.toggle('no-bgart', !next.bgArt);

  var dynChanged = cfg.dyn !== next.dyn;
  Object.assign(cfg, { dyn: next.dyn, bgArt: next.bgArt, accent: next.accent });
  if (dynChanged) { if (cfg.dyn && S.coverUrl) extractAccent(S.coverUrl); else if (!cfg.dyn) root.removeProperty('--dyn-accent'); }

  if (next.code !== S.codeRaw) setConnection(next.code);
}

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

setInterval(function () { if (S.conn && !S.authFailed) loadPlaylists(true); }, 10 * 60 * 1000);
document.addEventListener('visibilitychange', function () { if (!document.hidden && S.conn) poll(); });

renderList();
Deck.onSettings(applySettings);
