// Gemeinsames: Elemente, Maskieren, Symbole, Befehle an den Host und der letzte Zustand vom Host.
export var $ = function (id) { return document.getElementById(id); };
export function esc(s) { return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }

export var ICON = {
  mic: '<svg viewBox="0 0 24 24"><rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3"/></svg>',
  micOff: '<svg viewBox="0 0 24 24"><rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3M4 4l16 16"/></svg>',
  head: '<svg viewBox="0 0 24 24"><path d="M4 15v-3a8 8 0 0 1 16 0v3"/><rect x="3" y="14" width="5" height="7" rx="2"/><rect x="16" y="14" width="5" height="7" rx="2"/></svg>',
  headOff: '<svg viewBox="0 0 24 24"><path d="M4 15v-3a8 8 0 0 1 16 0v3"/><rect x="3" y="14" width="5" height="7" rx="2"/><rect x="16" y="14" width="5" height="7" rx="2"/><path d="M3 3l18 18"/></svg>',
  bMic: '<svg viewBox="0 0 24 24"><rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M4 4l16 16"/></svg>',
  bHead: '<svg viewBox="0 0 24 24"><path d="M4 15v-3a8 8 0 0 1 16 0v3"/><path d="M3 3l18 18"/></svg>'
};
export var SPK = '<svg viewBox="0 0 24 24"><path d="M3 9h4l5-4v14l-5-4H3z"/><path d="M16 8.5a5 5 0 0 1 0 7"/></svg>';
export var OPEN = '<svg class="open" viewBox="0 0 24 24"><path d="M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5"/></svg>';

/** Befehl an die Discord-Integration im Host (DiscordIntegration.HandleWidgetRequest). */
export function cmd(c, extra) {
  var r = { type: 'discord', cmd: c };
  for (var k in extra || {}) r[k] = extra[k];
  Deck.request(r);
}

export function initials(n) {
  return String(n || '?').split(/\s+/).filter(Boolean).slice(0, 3).map(function (w) { return w[0]; }).join('');
}

// Zustand vom Host (Deck.onHost), von widget.js gesetzt
var state = null;
export function current() { return state; }
export function setCurrent(s) { state = s; }
