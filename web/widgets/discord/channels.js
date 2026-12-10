// Kanalwahl: Server (Reihenfolge per langem Druecken), Sprachkanaele, Textkanaele mit "neu" und "@".
import { $, esc, cmd, current, SPK, OPEN, initials } from './shared.js';
import { setView, onView } from './view.js';

var lastGuilds = '', lastChans = '';

export function renderPicker(s) {
  var guilds = s.guilds || [], br = s.browse || {}, here = s.channel ? s.channel.id : null;
  var curGuild = s.channel ? s.channel.guildId : null;

  guilds = sortGuilds(guilds);
  var gk = JSON.stringify([guilds, br.guildId, curGuild]);
  if (gk !== lastGuilds && !drag) {   // waehrend des Verschiebens nicht neu aufbauen
    lastGuilds = gk;
    $('guilds').innerHTML = guilds.map(function (g) {
      return '<button class="gd' + (g.id === br.guildId ? ' on' : '') + (g.id === curGuild ? ' here' : '') + (g.id === picked ? ' picked' : '') + '" data-g="' + esc(g.id) + '" title="' + esc(g.name) + '">' +
        (g.icon ? '<img alt="" src="' + esc(g.icon) + '">' : esc(initials(g.name))) + '</button>';
    }).join('');
  }

  var chans = br.channels, gname = '', text = textView(br.text || []);
  guilds.forEach(function (g) { if (g.id === br.guildId) gname = g.name; });
  var ck = JSON.stringify([chans, here, br.loading, gname, guilds.length, text]);
  if (ck === lastChans) return;
  lastChans = ck;
  var h = '<div class="gname">' + esc(gname) + '</div>';
  if (!guilds.length) h = '<div class="empty">Server werden geladen …</div>';
  else if (!chans) h += '<div class="empty">' + (br.loading ? 'Kanäle werden geladen …' : 'Keine Sprachkanäle.') + '</div>';
  else if (!chans.length) h += '<div class="empty">Keine Sprachkanäle auf diesem Server.</div>';
  else h += chans.map(function (c) {
    var ppl = (c.members || []), shown = ppl.slice(0, 5);
    return '<button class="vc' + (c.id === here ? ' here' : '') + '" data-c="' + esc(c.id) + '">' + SPK +
      '<span class="n">' + esc(c.name) + '</span>' +
      (shown.length ? '<span class="ppl">' + shown.map(function (m) { return '<img alt="" title="' + esc(m.name) + '" src="' + esc(m.avatar || '') + '">'; }).join('') + '</span>' : '') +
      (ppl.length > shown.length ? '<span class="more">+' + (ppl.length - shown.length) + '</span>' : '') +
      '</button>';
  }).join('');
  if (guilds.length && text.length) {
    h += '<div class="sect">Textkanäle</div>' + text.map(function (t) {
      return '<button class="tc' + (t.isNew ? ' new' : '') + (t.ment ? ' ment' : '') + '" data-t="' + esc(t.id) + '">' +
        '<span class="hash">' + (t.news ? '📢' : '#') + '</span><span class="n">' + esc(t.name) + '</span>' +
        '<span class="at">@</span><span class="dot"></span>' + OPEN + '</button>';
    }).join('');
  }
  $('chans').innerHTML = h;
}

// RPC kennt den Lesestand von Discord nicht. Gelesen ist, was beim ersten Laden schon da war, was man
// hier angetippt hat und alles bis zur eigenen letzten Nachricht im Kanal.

var seen = Deck.load('seenText', {});
if (!seen || typeof seen !== 'object') seen = {};
function idGt(a, b) {   // Discord-IDs sind Zahlen ueber 2^53: als Text vergleichen
  a = String(a || ''); b = String(b || '');
  return a.length !== b.length ? a.length > b.length : a > b;
}
function textView(list) {
  var changed = false;
  var out = list.map(function (t) {
    if (seen[t.id] === undefined && t.loaded) { seen[t.id] = t.last || '0'; changed = true; }
    var read = seen[t.id] || '';
    if (idGt(t.own, read)) read = t.own;
    return { id: t.id, name: t.name, news: !!t.news, isNew: read !== '' && idGt(t.last, read), ment: read !== '' && idGt(t.mention, read) };
  });
  if (changed) Deck.save('seenText', seen);
  return out;
}
export function markSeen(id) {
  var t = ((current() && current().browse && current().browse.text) || []).find(function (x) { return x.id === id; });
  if (!t) return;
  var v = [t.last, t.mention, seen[id]].reduce(function (a, b) { return idGt(b, a) ? b : a; }, '0');
  if (v === seen[id]) return;
  seen[id] = v;
  Deck.save('seenText', seen);
}
export function openText(channelId, guildId) {
  markSeen(channelId);
  cmd('openText', { channelId: channelId, guildId: guildId || null });
  lastChans = '';
  renderPicker(current() || {});
}
// ---- Server-Reihenfolge: lange druecken und verschieben (wird lokal gespeichert) ----
function guildOrder() {
  var o = Deck.load('guildOrder', []);
  return Array.isArray(o) ? o : [];
}
export function sortGuilds(list) {
  var order = guildOrder(), pos = {};
  order.forEach(function (id, i) { pos[id] = i; });
  // Bekannte nach gespeicherter Reihenfolge, neue Server hinten in Discord-Reihenfolge
  return list.map(function (g, i) { return { g: g, k: g.id in pos ? pos[g.id] : order.length + i }; })
    .sort(function (a, b) { return a.k - b.k; })
    .map(function (x) { return x.g; });
}

// Windows haelt bei stillstehendem Finger alle Bewegungen zurueck ("Gedrueckt halten = Rechtsklick")
// und bricht nach ~2 s ab. Darum: langes Druecken schaltet nur den Sortiermodus ein; darin wird
// sofort gezogen (ohne Halten), dann kommen die Bewegungen normal an.
// Gezogen wird nur der gewaehlte Server (antippen waehlt); auf allen anderen scrollt der Finger die Leiste.
var drag = null, press = null, sortMode = false, picked = null;
var box = $('guilds');
var LONG = 450;

function setSortMode(on) {
  sortMode = !!on;
  if (!sortMode) pick(null);
  box.classList.toggle('sortmode', sortMode);
  document.body.classList.toggle('sorting-guilds', sortMode);
}
function pick(id) {
  picked = id;
  box.querySelectorAll('.gd').forEach(function (n) { n.classList.toggle('picked', n.dataset.g === id); });
}
$('sortDone').addEventListener('click', function () { setSortMode(false); });

box.addEventListener('pointerdown', function (e) {
  var el = e.target.closest('.gd');
  if (!el || !e.isPrimary || drag || (e.pointerType === 'mouse' && e.button !== 0)) return;
  try { box.setPointerCapture(e.pointerId); } catch (x) { }   // unbekannter Zeiger (z. B. synthetisch): ohne Capture weiter
  press = { el: el, pid: e.pointerId, x: e.clientX, y: e.clientY, scroll: box.scrollTop, moved: false };
  if (sortMode) return;   // im Sortiermodus startet die erste Bewegung auf dem gewaehlten Server das Ziehen
  press.timer = setTimeout(function () {
    if (press && !press.moved) { setSortMode(true); pick(press.el.dataset.g); }
  }, LONG);
});
box.addEventListener('pointermove', function (e) {
  if (drag) { if (e.pointerId === drag.pid) moveDrag(e.clientY); return; }
  if (!press || e.pointerId !== press.pid) return;
  if (!press.moved && Math.hypot(e.clientX - press.x, e.clientY - press.y) > 6) {
    press.moved = true;
    clearTimeout(press.timer);
    if (sortMode && press.el.dataset.g === picked) { startDrag(press, e.clientY); return; }
  }
  if (press.moved) box.scrollTop = press.scroll - (e.clientY - press.y);   // normal: Leiste scrollen
});
function up(e) {
  if (drag) { if (e.pointerId === drag.pid) endDrag(); return; }   // auch bei Abbruch die Zielstelle uebernehmen
  if (!press || e.pointerId !== press.pid) return;
  clearTimeout(press.timer);
  var p = press; press = null;
  if (p.moved || e.type !== 'pointerup') return;
  if (sortMode) pick(p.el.dataset.g);               // im Sortiermodus: antippen waehlt den Server zum Ziehen
  else cmd('browse', { guildId: p.el.dataset.g });   // kurz antippen
}
box.addEventListener('pointerup', up);
box.addEventListener('pointercancel', up);

// Waehrend des Ziehens bleibt die Reihenfolge im DOM unveraendert; eine Linie zeigt die Zielstelle.
function startDrag(p, y) {
  var el = p.el;
  press = null;
  var others = Array.prototype.filter.call(box.querySelectorAll('.gd'), function (n) { return n !== el; });
  drag = { el: el, pid: p.pid, startY: p.y, startScroll: box.scrollTop, others: others, index: -1, line: document.createElement('div') };
  drag.line.className = 'dropline';
  box.appendChild(drag.line);
  el.classList.add('drag');
  box.classList.add('sorting');
  moveDrag(y);
}
function moveDrag(y) {
  // Am Rand automatisch weiterscrollen
  var br = box.getBoundingClientRect();
  if (y < br.top + 40) box.scrollTop -= 10; else if (y > br.bottom - 40) box.scrollTop += 10;
  var dy = y - drag.startY + (box.scrollTop - drag.startScroll);
  drag.el.style.transform = 'translateY(' + dy + 'px) scale(1.12)';

  // Zielstelle: vor dem ersten Icon, dessen Mitte unter dem Finger liegt
  var idx = drag.others.length;
  for (var i = 0; i < drag.others.length; i++) {
    var r = drag.others[i].getBoundingClientRect();
    if (y < r.top + r.height / 2) { idx = i; break; }
  }
  drag.index = idx;
  var top, n = drag.others;
  if (!n.length) top = 0;
  else if (idx === 0) top = Math.max(2, n[0].offsetTop - 5);
  else top = n[idx - 1].offsetTop + n[idx - 1].offsetHeight + 4;
  drag.line.style.top = top + 'px';
}
function endDrag() {
  var d = drag;
  drag = null;
  d.line.remove();
  d.el.style.transform = '';
  d.el.classList.remove('drag');
  box.classList.remove('sorting');
  if (d.index >= 0) {
    var order = d.others.map(function (n) { return n.dataset.g; });
    order.splice(d.index, 0, d.el.dataset.g);
    Deck.save('guildOrder', order);
  }
  lastGuilds = '';
  renderPicker(current() || {});
}
$('chans').addEventListener('click', function (e) {
  var tc = e.target.closest('.tc');
  if (tc) { openText(tc.dataset.t, current() && current().browse && current().browse.guildId); return; }
  var c = e.target.closest('.vc');
  if (!c) return;
  if (current() && current().channel && current().channel.id === c.dataset.c) { setView('voice'); return; }
  cmd('join', { channelId: c.dataset.c });
  setView('voice');
});

onView(function (view, was) {
  if (view !== 'channels' && sortMode) setSortMode(false);
  // Beim Oeffnen der Kanalwahl Server und Kanaele frisch laden (Leute in den Kanaelen)
  if (view === 'channels' && was !== 'channels') {
    var s = current();
    if (s && s.guilds && s.browse) cmd('browse', { guildId: s.browse.guildId });
    else cmd('guilds', { prefer: guildOrder()[0] });   // oberster Server der eigenen Sortierung
  }
});
