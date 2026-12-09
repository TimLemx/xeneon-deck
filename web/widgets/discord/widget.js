// Discord-Widget: Zustand vom Host (DiscordIntegration) anzeigen. Die Teile liegen als ES-Module daneben:
// shared, format, view, channels, home, chat, notes, members.
import { $, esc, cmd, ICON, current, setCurrent } from './shared.js';
import { setView, currentView } from './view.js';
import { renderPicker, markSeen } from './channels.js';
import { renderHome, resetHome } from './home.js';
import { renderChat } from './chat.js';
import { renderNotes } from './notes.js';
import { renderMembers, refreshPop } from './members.js';

Deck.onSettings(function () {
  document.documentElement.style.setProperty('--speak-color', Deck.get('speakColor', '#23a55a'));
  document.body.classList.toggle('no-names', !Deck.bool('showNames', true));
  document.body.classList.toggle('no-leave', !Deck.bool('showLeave', true));
  resetHome();
  setView(currentView());
});

Deck.onHost(function (d) {
  setCurrent(d && d.discord);
  render();
});

var prevChannel = null, wasConnected = false;
function render() {
  var s = current() || {};
  var b = document.body.classList;
  b.toggle('unconfigured', !s.configured);
  var inChannel = !!(s.connected && s.channel);
  b.toggle('no-channel', !inChannel);
  b.toggle('offline', !s.connected);
  b.toggle('idle', !!s.connected && !s.channel);
  if (!s.connected && currentView() !== 'voice') setView('voice');   // ohne Verbindung: Hinweis in der Sprach-Ansicht
  // Standard-Tab ist "Start": beim Start bzw. sobald Discord verbunden ist
  if (s.connected && !wasConnected) setView('home');
  wasConnected = !!s.connected;
  // Sprachkanal verlassen (Auflegen hier oder am PC) -> gleich zur Startseite
  var chId = s.connected && s.channel ? s.channel.id : null;
  if (prevChannel && !chId && s.connected && currentView() === 'voice') setView('home');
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
  refreshPop();
}

function header(ch, g) {
  $('ch').innerHTML = (current() && current().channel ? '<svg viewBox="0 0 24 24"><path d="M3 9h4l5-4v14l-5-4H3z"/><path d="M16 8.5a5 5 0 0 1 0 7"/></svg>' : '') + '<span class="chn">' + esc(ch) + '</span>';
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

window.addEventListener('resize', fitHeader);

// ---- Knoepfe ----
$('btnMute').addEventListener('click', function () { cmd('toggleMute'); });
$('btnDeaf').addEventListener('click', function () { cmd('toggleDeaf'); });
$('btnLeave').addEventListener('click', function () { cmd('leave'); });

render();
