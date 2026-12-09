// Hinweis "an dich": Direktnachrichten und Erwaehnungen (Discord-Benachrichtigungen).
import { $, esc, cmd, OPEN } from './shared.js';
import { fmtTime } from './format.js';
import { openText } from './channels.js';

var lastNotes = '', notesCount = 0;
export function renderNotes(s) {
  var list = (s.connected && s.notes && s.notes.list) || [];
  document.body.classList.toggle('has-notes', list.length > 0);
  $('notesCnt').textContent = list.length > 9 ? '9+' : list.length;
  if (list.length > notesCount) {   // neuer Hinweis: Glocke kurz wackeln lassen
    var nb = $('btnNotes');
    nb.classList.remove('ring'); void nb.offsetWidth; nb.classList.add('ring');
  }
  notesCount = list.length;
  if (!list.length) $('notes').hidden = true;
  var key = JSON.stringify(list);
  if (key === lastNotes) return;
  lastNotes = key;
  $('nlist').innerHTML = list.map(function (n) {
    return '<button class="nt" data-id="' + esc(n.id) + '" data-ch="' + esc(n.channelId) + '" data-g="' + esc(n.guildId || '') + '">' +
      '<img alt="" src="' + esc(n.icon || '') + '"><div class="nb2">' +
      '<div class="tt"><span>' + esc(n.title) + '</span><time>' + fmtTime(n.time ? new Date(n.time) : null) + '</time></div>' +
      '<div class="kind">' + (n.dm ? 'Direktnachricht' : 'Erwähnung') + '</div>' +
      '<div class="bd">' + esc(n.body) + '</div></div>' + OPEN + '</button>';
  }).join('');
}
$('btnNotes').addEventListener('click', function () { $('notes').hidden = false; });
$('notesClose').addEventListener('click', function () { $('notes').hidden = true; });
$('notesClear').addEventListener('click', function () { cmd('notesClear'); $('notes').hidden = true; });
$('nlist').addEventListener('click', function (e) {
  var n = e.target.closest('.nt');
  if (!n) return;
  if (notesCount <= 1) $('notes').hidden = true;
  openText(n.dataset.ch, n.dataset.g);   // der Host entfernt die Hinweise dieses Kanals
});
