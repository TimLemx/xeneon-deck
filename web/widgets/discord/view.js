// Ansicht: Startseite, Sprachkanal oder Kanalwahl (Reiter oben). Andere Teile melden sich per onView an.
import { $ } from './shared.js';

var view = 'voice', listeners = [];
export function currentView() { return view; }
/** fn(neu, vorher) nach jedem Wechsel (auch auf dieselbe Ansicht, z. B. nach neuen Einstellungen). */
export function onView(fn) { listeners.push(fn); }

export function setView(v) {
  var was = view;
  view = v === 'channels' || v === 'home' ? v : 'voice';
  document.body.classList.toggle('channels', view === 'channels');
  document.body.classList.toggle('view-home', view === 'home');
  document.querySelectorAll('.tab').forEach(function (t) { t.classList.toggle('on', t.dataset.view === view); });
  listeners.forEach(function (fn) { fn(view, was); });
}
document.querySelector('.tabs').addEventListener('click', function (e) {
  var t = e.target.closest('.tab');
  if (t) setView(t.dataset.view);
});
$('btnPick').addEventListener('click', function () { setView('channels'); });
