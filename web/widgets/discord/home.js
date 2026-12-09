// Startseite: wer ist gerade in welchem Sprachkanal (alle Server).
import { $, esc, cmd, current, initials } from './shared.js';
import { setView, onView } from './view.js';
import { sortGuilds } from './channels.js';

var lastHome = '';
export function renderHome(s) {
  var home = s.home || {}, here = s.channel ? s.channel.id : null;
  // Server in der eigenen Sortierung (wie in der Kanalwahl), darin Discords Reihenfolge; eigener Kanal zuerst
  var pos = {};
  sortGuilds(s.guilds || []).forEach(function (g, i) { pos[g.id] = i; });
  var voice = (home.voice || []).map(function (c, i) { return { c: c, k: (c.guildId in pos ? pos[c.guildId] : 1e4) * 1e3 + i }; })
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
      '<span class="gi">' + (c.guildIcon ? '<img alt="" src="' + esc(c.guildIcon) + '">' : esc(initials(c.guild))) + '</span>' +
      '<span class="nn"><span class="n">' + esc(c.name) + '</span><span class="gn">' + esc((c.guild || '') + ' · ' + who) + '</span></span>' +
      '<span class="ppl">' + shown.map(function (m) { return '<img alt="" title="' + esc(m.name) + '" src="' + esc(m.avatar || '') + '">'; }).join('') + '</span>' +
      (ppl.length > shown.length ? '<span class="more">+' + (ppl.length - shown.length) + '</span>' : '') +
      '</button>';
  }).join('') + '</div>';
  var box = $('home'), top = box.scrollTop;
  box.innerHTML = h;
  box.scrollTop = top;
}
$('home').addEventListener('click', function (e) {
  var c = e.target.closest('[data-c]');
  if (!c) return;
  if (!(current() && current().channel && current().channel.id === c.dataset.c)) cmd('join', { channelId: c.dataset.c });
  setView('voice');
});

/** Nach neuen Einstellungen komplett neu zeichnen. */
export function resetHome() { lastHome = ''; }

// Discord meldet Beitritte nicht fuer alle Server -> regelmaessig neu durchsuchen (Host begrenzt auf 20 s)
var homeTimer = null;
onView(function (view, was) {
  if (view === 'home' && was !== 'home') cmd('home');
  clearInterval(homeTimer);
  homeTimer = view === 'home' ? setInterval(function () { if (!document.hidden) cmd('home'); }, 30000) : null;
});
