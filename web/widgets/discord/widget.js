var $ = function (id) { return document.getElementById(id); };
var state = null, popUser = null, popTimer = null;
function esc(s) { return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }

var ICON = {
  mic: '<svg viewBox="0 0 24 24"><rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3"/></svg>',
  micOff: '<svg viewBox="0 0 24 24"><rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3M4 4l16 16"/></svg>',
  head: '<svg viewBox="0 0 24 24"><path d="M4 15v-3a8 8 0 0 1 16 0v3"/><rect x="3" y="14" width="5" height="7" rx="2"/><rect x="16" y="14" width="5" height="7" rx="2"/></svg>',
  headOff: '<svg viewBox="0 0 24 24"><path d="M4 15v-3a8 8 0 0 1 16 0v3"/><rect x="3" y="14" width="5" height="7" rx="2"/><rect x="16" y="14" width="5" height="7" rx="2"/><path d="M3 3l18 18"/></svg>',
  bMic: '<svg viewBox="0 0 24 24"><rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M4 4l16 16"/></svg>',
  bHead: '<svg viewBox="0 0 24 24"><path d="M4 15v-3a8 8 0 0 1 16 0v3"/><path d="M3 3l18 18"/></svg>'
};

function cmd(c, extra) {
  var r = { type: 'discord', cmd: c };
  for (var k in extra || {}) r[k] = extra[k];
  Deck.request(r);
}

Deck.onSettings(function () {
  document.documentElement.style.setProperty('--speak-color', Deck.get('speakColor', '#23a55a'));
  document.body.classList.toggle('no-names', !Deck.bool('showNames', true));
  document.body.classList.toggle('no-leave', !Deck.bool('showLeave', true));
  lastHome = '';
  setView(view);
});

// ---- Ansicht: Startseite, Sprachkanal oder Kanalwahl ----
var view = 'voice', homeTimer = null;
function setView(v) {
  var was = view;
  view = v === 'channels' || v === 'home' ? v : 'voice';
  document.body.classList.toggle('channels', view === 'channels');
  document.body.classList.toggle('view-home', view === 'home');
  if (view !== 'channels' && sortMode) setSortMode(false);
  document.querySelectorAll('.tab').forEach(function (t) { t.classList.toggle('on', t.dataset.view === view); });
  // Beim Oeffnen der Kanalwahl Server und Kanaele frisch laden (Leute in den Kanaelen)
  if (view === 'channels' && was !== 'channels') {
    if (state && state.guilds && state.browse) cmd('browse', { guildId: state.browse.guildId });
    else cmd('guilds', { prefer: guildOrder()[0] });   // oberster Server der eigenen Sortierung
  }
  // Startseite: Discord meldet Beitritte nicht fuer alle Server -> regelmaessig neu durchsuchen (Host begrenzt auf 20 s)
  if (view === 'home' && was !== 'home') cmd('home');
  clearInterval(homeTimer);
  homeTimer = view === 'home' ? setInterval(function () { if (!document.hidden) cmd('home'); }, 30000) : null;
  layout();
}
document.querySelector('.tabs').addEventListener('click', function (e) {
  var t = e.target.closest('.tab');
  if (t) setView(t.dataset.view);
});
$('btnPick').addEventListener('click', function () { setView('channels'); });

Deck.onHost(function (d) {
  state = d && d.discord;
  render();
});

var prevChannel = null, wasConnected = false;
function render() {
  var s = state || {};
  var b = document.body.classList;
  b.toggle('unconfigured', !s.configured);
  var inChannel = !!(s.connected && s.channel);
  b.toggle('no-channel', !inChannel);
  b.toggle('offline', !s.connected);
  b.toggle('idle', !!s.connected && !s.channel);
  if (!s.connected && view !== 'voice') setView('voice');   // ohne Verbindung: Hinweis in der Sprach-Ansicht
  // Standard-Tab ist "Start": beim Start bzw. sobald Discord verbunden ist
  if (s.connected && !wasConnected) setView('home');
  wasConnected = !!s.connected;
  // Sprachkanal verlassen (Auflegen hier oder am PC) -> gleich zur Startseite
  var chId = s.connected && s.channel ? s.channel.id : null;
  if (prevChannel && !chId && s.connected && view === 'voice') setView('home');
  if (prevChannel && !chId && s.chat && s.chat.open) cmd('chatClose');   // naechster Kanal startet wieder mit den Avataren
  prevChannel = chId;
  if (s.focus) markSeen(s.focus);   // Discord zeigt den Kanal gerade im Vordergrund -> gelesen
  renderPicker(s);
  renderHome(s);

  $('btnMute').innerHTML = s.mute ? ICON.micOff : ICON.mic;
  $('btnMute').classList.toggle('on', !!s.mute);
  $('btnDeaf').innerHTML = s.deaf ? ICON.headOff : ICON.head;
  $('btnDeaf').classList.toggle('on', !!s.deaf);

  if (!s.configured) { msg('Discord verbinden', 'In den Xeneon-Deck-Einstellungen beim Discord-Widget einrichten.'); header('Discord', ''); }
  else if (!s.connected) { msg(s.status || 'Discord läuft nicht', 'Sobald Discord läuft, verbindet sich das Widget automatisch.'); header('Discord', ''); }
  else if (!s.channel) { msg('Nicht in einem Sprachkanal', 'Wähle hier einen Sprachkanal oder tritt in Discord einem bei.'); header('Discord', s.user ? s.user.name : ''); }
  else header(s.channel.name || 'Sprachkanal', s.channel.guild || '');
  renderPing(s.conn);

  if (inChannel) renderMembers(s.members || []);
  renderChat(s);
  renderNotes(s);
  fitHeader();
  if (popUser) updatePop();
}

// ---- Text-Chat des Sprachkanals (nur lesen) ----
var lastChat = '';
function renderChat(s) {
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

function fmtTime(t) {
  if (!t || isNaN(t)) return '';
  var now = new Date(), hm = t.toLocaleTimeString('de-DE', { hour: '2-digit', minute: '2-digit' });
  if (t.toDateString() === now.toDateString()) return hm;
  var y = new Date(now); y.setDate(now.getDate() - 1);
  if (t.toDateString() === y.toDateString()) return 'Gestern ' + hm;
  return t.toLocaleDateString('de-DE', { day: '2-digit', month: '2-digit', year: '2-digit' }) + ' ' + hm;
}

// Discord-Markdown (Grundzuege): Code, fett/kursiv/unterstrichen/durchgestrichen, Spoiler, Emojis, Zeitstempel
function fmtText(raw) {
  return String(raw).split(/(```[\s\S]*?```|`[^`\n]+`)/).map(function (part, i) {
    if (i % 2) {
      if (part.slice(0, 3) === '```') return '<pre>' + esc(part.slice(3, -3).replace(/^[\w+-]*\n/, '')) + '</pre>';
      return '<code>' + esc(part.slice(1, -1)) + '</code>';
    }
    // Links, Emojis und Zeitstempel vorher beiseitelegen, damit die Formatierung sie nicht zerlegt
    var keep = [];
    function hold(html) { keep.push(html); return '\u0000' + (keep.length - 1) + '\u0000'; }
    return esc(part)
      .replace(/\[([^\]\n]+)\]\((?:&lt;)?(https?:\/\/[^\s)]+?)(?:&gt;)?\)/g, function (_, t, u) { return hold(link(u, t)); })
      .replace(/&lt;(https?:\/\/[^\s]+?)&gt;/g, function (_, u) { return hold(link(u)); })
      // Link endet an Leerraum, "<", ">" und am Spoiler-Zeichen "||"
      .replace(/https?:\/\/(?:(?!&lt;|&gt;)[^\s\u0000|]|\|(?!\|))+/g, function (u) {
        // Satzzeichen am Ende gehoeren nicht zum Link (wie in Discord), ")" nur ohne passende "("
        var tail = '', m;
        function open() { return (u.match(/\(/g) || []).length - (u.match(/\)/g) || []).length; }
        while ((m = u.match(/(?:[.,:;!?'|]|&quot;|\))$/)) && !(m[0] === ')' && open() >= 0)) {
          tail = m[0] + tail;
          u = u.slice(0, -m[0].length);
        }
        return hold(link(u)) + tail;
      })
      .replace(/&lt;(a?):(\w+):(\d+)&gt;/g, function (_, an, name, id) {
        return hold('<img class="emo" alt=":' + name + ':" title=":' + name + ':" src="https://cdn.discordapp.com/emojis/' + id + '.' + (an ? 'gif' : 'webp') + '?size=48">');
      })
      .replace(/&lt;t:(-?\d+)(?::\w)?&gt;/g, function (_, s) { return hold(fmtTime(new Date(Number(s) * 1000))); })
      .replace(/(^|\s)(@[^\s@\u0000]+|#Kanal)/g, function (_, a, m) { return a + hold('<span class="men">' + m + '</span>'); })
      .replace(/\|\|([\s\S]+?)\|\|/g, '<span class="spo">$1</span>')
      .replace(/\*\*([\s\S]+?)\*\*/g, '<b>$1</b>')
      .replace(/__([\s\S]+?)__/g, '<u>$1</u>')
      .replace(/~~([\s\S]+?)~~/g, '<s>$1</s>')
      .replace(/(^|[^\w*])\*(?!\s)([^*\n]+?)\*(?!\w)/g, '$1<i>$2</i>')
      .replace(/(^|[^\w])_(?!\s)([^_\n]+?)_(?!\w)/g, '$1<i>$2</i>')
      .replace(/\u0000(\d+)\u0000/g, function (_, i) { return keep[i]; });
  }).join('');
}
// Discords eigene Zerlegung (content_parsed): Bausteine mit "type" und "content" (Text oder weitere
// Bausteine). Unbekannte Typen zeigen ihren Inhalt als Text, damit nichts verloren geht.
var COLOR_RX = /^#[0-9a-f]{6}$/i;
function fmtParsed(nodes) {
  if (nodes == null) return '';
  if (typeof nodes !== 'object') return esc(nodes);
  if (!Array.isArray(nodes)) nodes = [nodes];
  return nodes.map(function (n) {
    if (!n || typeof n !== 'object') return esc(n);
    var inner = function () { return fmtParsed(n.content); };
    switch (n.type) {
      case 'text': return esc(n.content);
      case 'br': return '\n';
      case 'strong': return '<b>' + inner() + '</b>';
      case 'em': return '<i>' + inner() + '</i>';
      case 'u': return '<u>' + inner() + '</u>';
      case 's': case 'strikethrough': case 'del': return '<s>' + inner() + '</s>';
      case 'spoiler': return '<span class="spo">' + inner() + '</span>';
      case 'inlineCode': return '<code>' + esc(typeof n.content === 'string' ? n.content : '') + '</code>';
      case 'codeBlock': return '<pre>' + esc(typeof n.content === 'string' ? n.content : '') + '</pre>';
      case 'blockQuote': return '<span class="quote">' + inner() + '</span>';
      case 'subtext': return '<span class="sub">' + inner() + '</span>';
      case 'link': case 'attachmentLink':
        var target = n.target || n.attachmentUrl;
        var label = n.type === 'attachmentLink' && n.attachmentName ? esc(n.attachmentName) : inner();
        return /^https?:\/\//i.test(target || '') ? link(esc(target), label) : label;
      case 'mention':
        var color = typeof n.colorString === 'string' && COLOR_RX.test(n.colorString) ? n.colorString
          : typeof n.roleColor === 'number' && n.roleColor ? '#' + ('00000' + n.roleColor.toString(16)).slice(-6) : '';
        return '<span class="men"' + (color ? ' style="color:' + color + ';background:' + color + '33"' : '') + '>' + inner() + '</span>';
      case 'channel':
        var name = inner();
        return '<span class="men">' + (name.charAt(0) === '#' ? '' : '#') + name + '</span>';
      case 'emoji':
        if (n.emojiId && /^\d+$/.test(n.emojiId)) {
          return '<img class="emo" alt="' + esc(n.name) + '" title="' + esc(n.name) + '" src="https://cdn.discordapp.com/emojis/' + n.emojiId + '.' + (n.animated ? 'gif' : 'webp') + '?size=48">';
        }
        return esc(n.surrogate || n.name || '');
      case 'timestamp':
        var ts = Number(n.timestamp);
        return ts ? fmtTime(new Date(ts * 1000)) : inner();
      default: return inner();
    }
  }).join('');
}

// u und text kommen bereits maskiert (esc). target=_blank oeffnet der Host im Standardbrowser (docs/WIDGETS.md)
function link(u, text) {
  return '<a class="url" href="' + u + '" target="_blank" rel="noopener noreferrer">' + (text || u) + '</a>';
}

$('btnChat').addEventListener('click', function () {
  var open = !!(state && state.chat && state.chat.open);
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

// ---- Hinweis "an dich": Direktnachrichten und Erwaehnungen (Discord-Benachrichtigungen) ----
var lastNotes = '', notesCount = 0;
function renderNotes(s) {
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

function header(ch, g) {
  $('ch').innerHTML = (state && state.channel ? '<svg viewBox="0 0 24 24"><path d="M3 9h4l5-4v14l-5-4H3z"/><path d="M16 8.5a5 5 0 0 1 0 7"/></svg>' : '') + '<span class="chn">' + esc(ch) + '</span>';
  $('g').textContent = g;
}
// Passt der Kanalname nicht neben die Reiter, zeigen die Reiter nur ihre Symbole (Name geht vor)
function fitHeader() {
  var n = document.querySelector('#ch .chn'), body = document.body;
  if (!n) return;
  body.classList.remove('tabs-compact');
  if (n.scrollWidth > n.clientWidth + 1) body.classList.add('tabs-compact');
}
// Sprachverbindung: Ping in Ampelfarben, waehrend des Verbindens "Verbinde …"
function renderPing(c) {
  var el = $('ping');
  if (!c || !c.state || c.state === 'DISCONNECTED') { el.textContent = ''; el.className = 'ping'; return; }
  var ok = c.state === 'VOICE_CONNECTED';
  var level = !ok ? 'mid' : c.ping >= 150 ? 'bad' : c.ping >= 80 ? 'mid' : 'good';
  el.className = 'ping ' + level;
  el.textContent = ok ? c.ping + ' ms' : c.state === 'NO_ROUTE' ? 'Keine Verbindung' : 'Verbinde …';
}
function msg(t, p) { $('msgT').textContent = t; $('msgP').textContent = p; }

// ---- Kanalwahl ----
var SPK = '<svg viewBox="0 0 24 24"><path d="M3 9h4l5-4v14l-5-4H3z"/><path d="M16 8.5a5 5 0 0 1 0 7"/></svg>';
var lastGuilds = '', lastChans = '';
function initials(n) {
  return String(n || '?').split(/\s+/).filter(Boolean).slice(0, 3).map(function (w) { return w[0]; }).join('');
}
function renderPicker(s) {
  var guilds = s.guilds || [], br = s.browse || {}, here = s.channel ? s.channel.id : null;
  var curGuild = s.channel ? s.channel.guildId : null;

  guilds = sortGuilds(guilds);
  var gk = JSON.stringify([guilds, br.guildId, curGuild]);
  if (gk !== lastGuilds && !drag) {   // waehrend des Verschiebens nicht neu aufbauen
    lastGuilds = gk;
    $('guilds').innerHTML = guilds.map(function (g) {
      return '<button class="gd' + (g.id === br.guildId ? ' on' : '') + (g.id === curGuild ? ' here' : '') + '" data-g="' + esc(g.id) + '" title="' + esc(g.name) + '">' +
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

// ---- Startseite: wer ist gerade in welchem Sprachkanal (alle Server) ----
var lastHome = '';
function renderHome(s) {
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
  if (!(state && state.channel && state.channel.id === c.dataset.c)) cmd('join', { channelId: c.dataset.c });
  setView('voice');
});

// ---- Textkanaele: "neu" und "@" ----
// RPC kennt den Lesestand von Discord nicht. Gelesen ist, was beim ersten Laden schon da war, was man
// hier angetippt hat und alles bis zur eigenen letzten Nachricht im Kanal.
var OPEN = '<svg class="open" viewBox="0 0 24 24"><path d="M14 4h6v6M20 4l-9 9M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5"/></svg>';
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
function markSeen(id) {
  var t = ((state && state.browse && state.browse.text) || []).find(function (x) { return x.id === id; });
  if (!t) return;
  var v = [t.last, t.mention, seen[id]].reduce(function (a, b) { return idGt(b, a) ? b : a; }, '0');
  if (v === seen[id]) return;
  seen[id] = v;
  Deck.save('seenText', seen);
}
function openText(channelId, guildId) {
  markSeen(channelId);
  cmd('openText', { channelId: channelId, guildId: guildId || null });
  lastChans = '';
  renderPicker(state || {});
}
// ---- Server-Reihenfolge: lange druecken und verschieben (wird lokal gespeichert) ----
function guildOrder() {
  var o = Deck.load('guildOrder', [], 'dcGuildOrder');
  return Array.isArray(o) ? o : [];
}
function sortGuilds(list) {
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
var drag = null, press = null, sortMode = false;
var box = $('guilds');
var LONG = 450;

function setSortMode(on) {
  sortMode = !!on;
  box.classList.toggle('sortmode', sortMode);
  document.body.classList.toggle('sorting-guilds', sortMode);
}
$('sortDone').addEventListener('click', function () { setSortMode(false); });

box.addEventListener('pointerdown', function (e) {
  var el = e.target.closest('.gd');
  if (!el || !e.isPrimary || drag || (e.pointerType === 'mouse' && e.button !== 0)) return;
  box.setPointerCapture(e.pointerId);
  press = { el: el, pid: e.pointerId, x: e.clientX, y: e.clientY, scroll: box.scrollTop, moved: false };
  if (sortMode) return;   // im Sortiermodus startet die erste Bewegung das Ziehen
  press.timer = setTimeout(function () {
    if (press && !press.moved) { setSortMode(true); press.el.classList.add('picked'); }
  }, LONG);
});
box.addEventListener('pointermove', function (e) {
  if (drag) { if (e.pointerId === drag.pid) moveDrag(e.clientY); return; }
  if (!press || e.pointerId !== press.pid) return;
  if (!press.moved && Math.hypot(e.clientX - press.x, e.clientY - press.y) > 6) {
    press.moved = true;
    clearTimeout(press.timer);
    if (sortMode) { startDrag(press, e.clientY); return; }
  }
  if (press.moved) box.scrollTop = press.scroll - (e.clientY - press.y);   // normal: Leiste scrollen
});
function up(e) {
  if (drag) { if (e.pointerId === drag.pid) endDrag(); return; }   // auch bei Abbruch die Zielstelle uebernehmen
  if (!press || e.pointerId !== press.pid) return;
  clearTimeout(press.timer);
  var p = press; press = null;
  p.el.classList.remove('picked');
  if (!p.moved && !sortMode && e.type === 'pointerup') cmd('browse', { guildId: p.el.dataset.g });   // kurz antippen
}
box.addEventListener('pointerup', up);
box.addEventListener('pointercancel', up);
box.addEventListener('contextmenu', function (e) { e.preventDefault(); });   // langes Druecken: kein Kontextmenue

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
  renderPicker(state || {});
}
$('chans').addEventListener('click', function (e) {
  var tc = e.target.closest('.tc');
  if (tc) { openText(tc.dataset.t, state && state.browse && state.browse.guildId); return; }
  var c = e.target.closest('.vc');
  if (!c) return;
  if (state && state.channel && state.channel.id === c.dataset.c) { setView('voice'); return; }
  cmd('join', { channelId: c.dataset.c });
  setView('voice');
});

var lastKey = '';
function renderMembers(list) {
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
  r.setProperty('--nfs', Math.max(12, Math.min(26, best * .17)) + 'px');
  r.gridTemplateColumns = 'repeat(' + bestCols + ', ' + Math.floor(best * 1.25) + 'px)';
}
window.addEventListener('resize', function () { layout(); fitHeader(); });

// ---- Knoepfe ----
$('btnMute').addEventListener('click', function () { cmd('toggleMute'); });
$('btnDeaf').addEventListener('click', function () { cmd('toggleDeaf'); });
$('btnLeave').addEventListener('click', function () { cmd('leave'); });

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
function member(id) { return ((state && state.members) || []).find(function (m) { return m.id === id; }); }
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

render();
