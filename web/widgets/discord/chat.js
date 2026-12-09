// Text-Chat des Sprachkanals (nur lesen) und Bilder gross ansehen.
import { $, esc, cmd, current } from './shared.js';
import { fmtTime, fmtText, fmtParsed } from './format.js';
import { setView } from './view.js';

var lastChat = '';
export function renderChat(s) {
  var c = s.chat || {}, open = !!(c.open && s.channel);
  document.body.classList.toggle('chat-open', open);
  $('btnChat').classList.toggle('on', open);
  var n = c.unread || 0;
  $('chatCnt').textContent = n > 99 ? '99+' : n;
  $('chatCnt').classList.toggle('show', n > 0 && !open);
  if (!open) { lastChat = ''; return; }

  var key = JSON.stringify([c.allowed, c.authorizing, c.loading, c.error, c.channelId, c.messages]);
  if (key === lastChat) return;
  var first = !lastChat || JSON.parse(lastChat)[4] !== c.channelId;
  lastChat = key;
  var el = $('chat'), list = el.querySelector('.clist');
  var atBottom = first || !list || list.scrollHeight - list.scrollTop - list.clientHeight < 60;

  if (!c.allowed) {
    el.innerHTML = '<div class="cnote"><h2>Chat freigeben</h2><p>' +
      (c.authorizing ? 'Bitte jetzt im Discord-Fenster am PC auf „Autorisieren“ tippen …'
        : 'Zum Anzeigen des Kanal-Chats braucht das Widget einmalig die Erlaubnis „Nachrichten lesen“. Discord fragt danach am PC nach.') + '</p>' +
      (c.error ? '<p class="cerr">' + esc(c.error) + '</p>' : '') +
      '<button class="go" id="chatAuth"' + (c.authorizing ? ' disabled' : '') + '>' + (c.authorizing ? 'Warte auf Discord …' : 'Freigeben') + '</button></div>';
    return;
  }
  var msgs = c.messages || [];
  if (!msgs.length) {
    el.innerHTML = '<div class="cnote"><p>' + (c.loading ? 'Nachrichten werden geladen …' : 'Noch keine Nachrichten in diesem Kanal.') + '</p>' +
      (c.error ? '<p class="cerr">' + esc(c.error) + '</p>' : '') + '</div>';
    return;
  }
  var h = '', prev = null;
  msgs.forEach(function (m) {
    var t = m.time ? new Date(m.time) : null;
    // Wie in Discord: Folgenachrichten derselben Person innerhalb von 7 Minuten ohne Kopf
    // Blockierte Person: wie in Discord zugeklappt, Antippen zeigt die Nachricht
    if (m.blocked) {
      h += '<div class="cm first blocked"><div class="cav"></div><div class="cb"><button class="blkb">Blockierte Nachricht – anzeigen</button><div class="blkc">' +
        '<div class="who"><b>' + esc(m.author) + '</b><time>' + fmtTime(t) + '</time></div>' +
        (m.text || m.parsed ? '<div class="tx">' + (m.parsed ? fmtParsed(m.parsed) : fmtText(m.text)) + '</div>' : '') + '</div></div></div>';
      prev = null;
      return;
    }
    var grouped = prev && prev.authorId === m.authorId && t && prev.t && t - prev.t < 7 * 60000;
    h += '<div class="cm' + (grouped ? '' : ' first') + '"><div class="cav">' +
      (grouped ? '' : '<img alt="" src="' + esc(m.avatar || '') + '">') + '</div><div class="cb">' +
      (grouped ? '' : '<div class="who"><b' + (m.color ? ' style="color:' + esc(m.color) + '"' : '') + '>' + esc(m.author) + '</b><time>' + fmtTime(t) + '</time></div>') +
      (m.text || (m.parsed && m.parsed.length) ? '<div class="tx">' + (m.parsed ? fmtParsed(m.parsed) : fmtText(m.text)) + (m.edited ? ' <span class="ed">(bearbeitet)</span>' : '') + '</div>' : '') +
      ((m.images || []).length ? '<div class="pics">' + m.images.map(function (u) { return '<img alt="" src="' + esc(u) + '">'; }).join('') + '</div>' : '') +
      (m.files || []).map(function (f) { return '<div class="file">📎 ' + esc(f) + '</div>'; }).join('') +
      (m.embeds || []).map(function (e) { return '<div class="emb">' + (e.title ? '<b>' + esc(e.title) + '</b>' : '') + (e.text ? fmtText(e.text) : '') + '</div>'; }).join('') +
      '</div></div>';
    prev = { authorId: m.authorId, t: t };
  });
  var top = list ? list.scrollTop : 0;
  el.innerHTML = (c.error ? '<div class="cerr">' + esc(c.error) + '</div>' : '') +
    '<div class="clist">' + h + '<div class="chint">Nur lesen – schreiben geht in Discord.</div></div>';
  list = el.querySelector('.clist');
  if (atBottom) {
    list.scrollTop = list.scrollHeight;
    // Bilder laden nach -> unten bleiben
    list.querySelectorAll('img').forEach(function (img) { img.addEventListener('load', function () { if (stick) list.scrollTop = list.scrollHeight; }); });
  } else list.scrollTop = top;
  stick = atBottom;
  list.addEventListener('scroll', function () { stick = list.scrollHeight - list.scrollTop - list.clientHeight < 60; });
}
var stick = true;

$('btnChat').addEventListener('click', function () {
  var open = !!(current() && current().chat && current().chat.open);
  cmd(open ? 'chatClose' : 'chatOpen');
  // sofort umschalten, der Dienst bestaetigt gleich
  document.body.classList.toggle('chat-open', !open);
  $('btnChat').classList.toggle('on', !open);
  if (!open) setView('voice');
});
$('chat').addEventListener('click', function (e) {
  if (e.target.closest('#chatAuth')) { cmd('chatAuthorize'); return; }
  var pic = e.target.closest('.pics img');
  if (pic) {
    var all = Array.prototype.slice.call($('chat').querySelectorAll('.pics img'));
    openLb(all.map(function (x) { return x.src; }), all.indexOf(pic));
    return;
  }
  var blk = e.target.closest('.blkb');
  if (blk) { blk.closest('.cm').classList.add('show'); return; }
  var sp = e.target.closest('.spo');
  // Verdeckter Spoiler: erstes Antippen deckt nur auf, oeffnet noch keinen Link darin
  if (sp && !sp.classList.contains('open')) { sp.classList.add('open'); e.preventDefault(); }
});

// ---- Bilder gross ansehen: wischen oder Pfeile fuer das naechste, Hintergrund antippen schliesst ----
var lb = { list: [], i: 0, down: null };
function openLb(list, i) {
  lb.list = list;
  showLb(Math.max(0, i));
  $('lb').hidden = false;
}
function showLb(i) {
  var n = lb.list.length;
  lb.i = (i + n) % n;
  $('lbImg').src = lb.list[lb.i];
  $('lbCnt').textContent = n > 1 ? (lb.i + 1) + ' / ' + n : '';
  $('lbPrev').hidden = $('lbNext').hidden = n < 2;
}
function closeLb() { $('lb').hidden = true; $('lbImg').removeAttribute('src'); }
$('lbPrev').addEventListener('click', function () { showLb(lb.i - 1); });
$('lbNext').addEventListener('click', function () { showLb(lb.i + 1); });
$('lbClose').addEventListener('click', closeLb);
$('lb').addEventListener('pointerdown', function (e) {
  if (e.target.closest('button')) return;
  lb.down = { x: e.clientX, y: e.clientY, id: e.pointerId };
  $('lb').setPointerCapture(e.pointerId);
});
$('lb').addEventListener('pointerup', function (e) {
  var d = lb.down;
  lb.down = null;
  if (!d || d.id !== e.pointerId) return;
  var dx = e.clientX - d.x, dy = e.clientY - d.y;
  if (Math.abs(dx) > 50 && Math.abs(dx) > Math.abs(dy)) { if (lb.list.length > 1) showLb(lb.i + (dx < 0 ? 1 : -1)); }
  else if (Math.hypot(dx, dy) < 10 && e.target !== $('lbImg')) closeLb();
});
$('lb').addEventListener('pointercancel', function () { lb.down = null; });
