// Startseite: wer ist gerade in welchem Sprachkanal (alle Server).
// Antippen tritt bei, langes Druecken zeigt, wer genau im Kanal ist.
import { $, esc, cmd, current, initials } from './shared.js';
import { setView, onView } from './view.js';
import { sortGuilds } from './channels.js';

var lastHome = '', voice = [];
export function renderHome(s) {
  var home = s.home || {}, here = s.channel ? s.channel.id : null;
  // Server in der eigenen Sortierung (wie in der Kanalwahl), darin Discords Reihenfolge; eigener Kanal zuerst
  var pos = {};
  sortGuilds(s.guilds || []).forEach(function (g, i) { pos[g.id] = i; });
  voice = (home.voice || []).map(function (c, i) { return { c: c, k: (c.guildId in pos ? pos[c.guildId] : 1e4) * 1e3 + i }; })
    .sort(function (a, b) { return (b.c.id === here) - (a.c.id === here) || a.k - b.k; })
    .map(function (x) { return x.c; });

  var key = JSON.stringify([voice, here, home.loading, !!home.voice]);
  if (key === lastHome) return;
  lastHome = key;

  var h = '<div class="sect">In Sprachkanälen' + (home.loading ? '<span class="spin"></span>' : '') + '</div>';
  if (!voice.length) h += '<div class="empty">' + (home.voice ? 'Gerade ist niemand in einem Sprachkanal.' : 'Server werden durchsucht …') + '</div>';
  else h += '<div class="hlist">' + voice.map(function (c) {
    var ppl = c.members || [], shown = ppl.slice(0, 6);
    // Zweite Zeile: Server und wer drin ist
    var who = ppl.map(function (m) { return m.name; }).join(', ');
    return '<button class="vc hv' + (c.id === here ? ' here' : '') + '" data-c="' + esc(c.id) + '">' +
      guildIcon(c) +
      '<span class="nn"><span class="n">' + esc(c.name) + '</span><span class="gn">' + esc((c.guild || '') + ' · ' + who) + '</span></span>' +
      '<span class="ppl">' + shown.map(function (m) { return '<img alt="" title="' + esc(m.name) + '" src="' + esc(m.avatar || '') + '">'; }).join('') + '</span>' +
      (ppl.length > shown.length ? '<span class="more">+' + (ppl.length - shown.length) + '</span>' : '') +
      '</button>';
  }).join('') + '</div>';
  var box = $('home'), top = box.scrollTop;
  box.innerHTML = h;
  box.scrollTop = top;
  renderWho();
}

function guildIcon(c) {
  return '<span class="gi">' + (c.guildIcon ? '<img alt="" src="' + esc(c.guildIcon) + '">' : esc(initials(c.guild))) + '</span>';
}

function join(id) {
  if (!(current() && current().channel && current().channel.id === id)) cmd('join', { channelId: id });
  setView('voice');
}

// ---- Antippen: beitreten; lange druecken: Teilnehmer zeigen ----
// Nach einem langen Druck schickt der Browser beim Loslassen noch ein click: das kurz danach verwerfen.
var LONG = 450, press = null, longPressed = false, suppressUntil = 0;
var box = $('home');
box.addEventListener('pointerdown', function (e) {
  longPressed = false;
  suppressUntil = 0;
  var c = e.target.closest('[data-c]');
  if (!c || !e.isPrimary || (e.pointerType === 'mouse' && e.button !== 0)) return;
  press = { pid: e.pointerId, x: e.clientX, y: e.clientY };
  press.timer = setTimeout(function () {
    press = null;
    longPressed = true;
    openWho(c.dataset.c);
  }, LONG);
});
box.addEventListener('pointermove', function (e) {
  if (press && e.pointerId === press.pid && Math.hypot(e.clientX - press.x, e.clientY - press.y) > 8) cancelPress();
});
function cancelPress() {
  if (press) { clearTimeout(press.timer); press = null; }
  if (longPressed) { longPressed = false; suppressUntil = Date.now() + 700; }
}
box.addEventListener('pointerup', cancelPress);
box.addEventListener('pointercancel', cancelPress);   // auch beim Scrollen der Liste
box.addEventListener('contextmenu', function (e) { e.preventDefault(); });   // langes Druecken: kein Kontextmenue
box.addEventListener('click', function (e) {
  if (longPressed || Date.now() < suppressUntil) return;
  var c = e.target.closest('[data-c]');
  if (c) join(c.dataset.c);
});

// ---- Teilnehmer eines Kanals (aktualisiert sich mit neuen Daten) ----
var whoId = null, whoChannel = null;
function openWho(id) {
  whoId = id;
  whoChannel = null;
  renderWho();
  $('who').hidden = false;
}
function closeWho() { whoId = null; $('who').hidden = true; }
function renderWho() {
  if (!whoId) return;
  // Verschwindet der Kanal aus der Liste (alle weg), bleiben Name und Server stehen
  var c = voice.find(function (v) { return v.id === whoId; });
  if (c) whoChannel = c;
  var ch = whoChannel || { name: '', members: [] }, ppl = c ? c.members || [] : [];
  var here = current() && current().channel && current().channel.id === whoId;
  $('whoHead').innerHTML = guildIcon(ch) + '<span class="nn"><span class="n">' + esc(ch.name) + '</span><span class="gn">' +
    esc((ch.guild || '') + ' · ' + (ppl.length === 1 ? '1 Person' : ppl.length + ' Personen')) + '</span></span>';
  $('whoJoin').hidden = !!here;
  $('whoList').innerHTML = ppl.length
    ? ppl.map(function (m) { return '<div class="wm"><img alt="" src="' + esc(m.avatar || '') + '"><span>' + esc(m.name) + '</span></div>'; }).join('')
    : '<div class="empty">Niemand mehr in diesem Kanal.</div>';
}
$('whoClose').addEventListener('click', closeWho);
$('whoJoin').addEventListener('click', function () { var id = whoId; closeWho(); join(id); });

/** Nach neuen Einstellungen komplett neu zeichnen. */
export function resetHome() { lastHome = ''; }

// Discord meldet Beitritte nicht fuer alle Server -> regelmaessig neu durchsuchen (Host begrenzt auf 20 s)
var homeTimer = null;
onView(function (view, was) {
  if (view !== 'home') closeWho();
  if (view === 'home' && was !== 'home') cmd('home');
  clearInterval(homeTimer);
  homeTimer = view === 'home' ? setInterval(function () { if (!document.hidden) cmd('home'); }, 30000) : null;
});
