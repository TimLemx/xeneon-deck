// Lautstaerke des aktiven Spotify-Geraets.
import { S } from './state.js';
import { $, body, tap, toast } from './ui.js';
import { api, errMsg } from './api.js';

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

export function syncVolume(dev) {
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
