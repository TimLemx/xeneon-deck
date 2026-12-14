// Teilnehmer des Sprachkanals: Avatare passend zur Flaeche, Lautstaerke pro Person (antippen).
import { $, esc, cmd, current, ICON } from './shared.js';
import { onView } from './view.js';

var popUser = null, popTimer = null;

var lastKey = '';
export function renderMembers(list) {
  var box = $('members');
  // Nur neu aufbauen, wenn sich die Teilnehmer aendern – Sprechen nur per Klasse
  var key = list.map(function (m) { return m.id + (m.avatar || '') + m.name; }).join('|');
  if (key !== lastKey) {
    lastKey = key;
    box.innerHTML = list.map(function (m) {
      return '<div class="m" data-id="' + esc(m.id) + '"><div class="av"><img alt="" src="' + esc(m.avatar || '') + '"><div class="badges"></div></div>' +
        '<div class="name">' + esc(m.name) + '</div></div>';
    }).join('');
    layout();
  }
  list.forEach(function (m) {
    var el = box.querySelector('.m[data-id="' + m.id + '"]');
    if (!el) return;
    el.classList.toggle('speaking', !!m.speaking);
    el.classList.toggle('localmute', !!m.localMute);
    var badges = (m.deaf ? '<span class="badge">' + ICON.bHead + '</span>' : '') + (m.mute && !m.deaf ? '<span class="badge">' + ICON.bMic + '</span>' : '');
    var bx = el.querySelector('.badges');
    if (bx.innerHTML !== badges) bx.innerHTML = badges;
  });
}

// Avatar-Groesse so waehlen, dass alle Teilnehmer in die Flaeche passen
function layout() {
  var box = $('members'), n = box.children.length;
  if (!n) return;
  var W = box.clientWidth, H = box.clientHeight;
  if (!W || !H) return;
  var names = Deck.bool('showNames', true), best = 0, bestCols = 1;
  for (var cols = 1; cols <= n; cols++) {
    var rows = Math.ceil(n / cols);
    var gap = Math.min(W, H) * .05;
    var cellW = (W - gap * (cols - 1)) / cols, cellH = (H - gap * (rows - 1)) / rows;
    var av = Math.min(cellW / 1.25, cellH / (names ? 1.45 : 1.1));
    if (av > best) { best = av; bestCols = cols; }
  }
  best = Math.min(best, 220);
  var r = box.style;
  r.setProperty('--av', Math.floor(best) + 'px');
  r.setProperty('--gap', Math.floor(Math.min(W, H) * .05) + 'px');
  r.setProperty('--nfs', Math.max(16, Math.min(26, best * .17)) + 'px');   // nie unter --deck-fs-min
  r.gridTemplateColumns = 'repeat(' + bestCols + ', ' + Math.floor(best * 1.25) + 'px)';
}
// Auch beim Wiedereinblenden: solange der Chat offen ist, hat die Flaeche keine Groesse und layout() kann nichts ausrechnen
new ResizeObserver(layout).observe($('members'));
onView(layout);   // neue Einstellungen (Namen an/aus)

// ---- Lautstaerke pro Person (Teilnehmer antippen) ----
$('members').addEventListener('click', function (e) {
  var el = e.target.closest('.m');
  if (!el) return;
  var m = member(el.dataset.id);
  if (!m || m.self) return;
  popUser = m.id;
  updatePop(true);
  $('pop').classList.add('show');
  bumpPop();
});
function member(id) { return ((current() && current().members) || []).find(function (m) { return m.id === id; }); }
function updatePop(full) {
  var m = member(popUser);
  if (!m) { closePop(); return; }
  $('popAv').src = m.avatar || '';
  $('popName').textContent = m.name;
  $('popMute').classList.toggle('on', !!m.localMute);
  $('popMute').textContent = m.localMute ? 'Stumm' : 'Ton an';
  if (full || document.activeElement !== $('popVol')) setVolUi(m.volume == null ? 100 : m.volume);
}
function setVolUi(v) {
  $('popVol').value = v;
  $('popVol').style.setProperty('--p', (v / 2) + '%');
  $('popVal').textContent = v + ' %';
}
var volTimer = null;
$('popVol').addEventListener('input', function (e) {
  var v = Number(e.target.value);
  setVolUi(v);
  bumpPop();
  clearTimeout(volTimer);
  volTimer = setTimeout(function () { cmd('userVolume', { userId: popUser, volume: v }); }, 60);
});
$('popMute').addEventListener('click', function () { cmd('userMute', { userId: popUser }); bumpPop(); });
function bumpPop() { clearTimeout(popTimer); popTimer = setTimeout(closePop, 6000); }
function closePop() { popUser = null; $('pop').classList.remove('show'); }
document.addEventListener('pointerdown', function (e) {
  if (popUser && !e.target.closest('.pop') && !e.target.closest('.m')) closePop();
});

/** Offenes Lautstaerke-Fenster an neue Daten anpassen. */
export function refreshPop() { if (popUser) updatePop(); }
