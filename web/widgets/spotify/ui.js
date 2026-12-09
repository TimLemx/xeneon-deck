// Elemente und kleine Hilfen fuer die Oberflaeche.
export var $ = function (id) { return document.getElementById(id); };
export var el = {
  bg: [$('bgA'), $('bgB')], cover: [$('coverA'), $('coverB')],
  ctx: $('ctx'), title: $('title'), artist: $('artist'),
  progress: $('progress'), bar: $('bar'), fill: $('fill'), knob: $('knob'), tCur: $('tCur'), tDur: $('tDur'),
  play: $('btnPlay'), prev: $('btnPrev'), next: $('btnNext'), shuffle: $('btnShuffle'), repeat: $('btnRepeat'),
  like: $('btnLike'), listBtn: $('btnList'), close: $('btnClose'), list: $('list'), toast: $('toast')
};
export var body = document.body;
export var HEART = '<svg viewBox="0 0 24 24"><path d="M12 20.2s-7.4-4.5-9.1-9.2C1.8 7.8 4 4.7 7.2 4.7c2 0 3.6 1.1 4.8 2.8 1.2-1.7 2.8-2.8 4.8-2.8 3.2 0 5.4 3.1 4.3 6.3-1.7 4.7-9.1 9.2-9.1 9.2z"/></svg>';

export function esc(s) { return String(s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }

export function fmt(ms) {
  var s = Math.floor((ms || 0) / 1000), m = Math.floor(s / 60);
  if (m >= 60) { var h = Math.floor(m / 60); m = m % 60; return h + ':' + (m < 10 ? '0' : '') + m + ':' + ((s % 60) < 10 ? '0' : '') + (s % 60); }
  return m + ':' + ((s % 60) < 10 ? '0' : '') + (s % 60);
}

export function tap(node, fn) {
  node.addEventListener('click', function (ev) { ev.preventDefault(); ev.stopPropagation(); fn(ev); });
}

export function pickImage(images, target) {
  if (!images || !images.length) return null;
  var best = images[0];
  for (var i = 0; i < images.length; i++) {
    var w = images[i].width || 0;
    if (w >= target && (!best.width || w < best.width)) best = images[i];
  }
  return best.url;
}

var toastTimer = null;
export function toast(text) {
  el.toast.textContent = text;
  el.toast.classList.add('show');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(function () { el.toast.classList.remove('show'); }, 2600);
}
