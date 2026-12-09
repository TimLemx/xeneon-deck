(function () {
  'use strict';

  var $ = function (id) { return document.getElementById(id); };
  var state = {}, browsersOnly = true, switching = false, refreshTimer = null;
  function esc(s) { return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }

  function requestList() { Deck.request({ type: 'windowList', browsersOnly: browsersOnly }); }

  Deck.onSettings(function () {
    document.body.classList.toggle('no-bar', !Deck.bool('showBar', true));
    render();
    requestList();
  });

  Deck.onHost(function (d) {
    state = (d && d.window) || {};
    if (state.docked) switching = false;
    render();
  });

  function render() {
    var d = state.docked, picking = !d;
    document.body.classList.toggle('picking', picking);
    $('btnAll').hidden = $('btnRefresh').hidden = !picking;
    $('btnSwitch').hidden = $('btnRelease').hidden = picking;
    $('allLbl').textContent = browsersOnly ? 'Nur Browser' : 'Alle Fenster';
    $('btnAll').classList.toggle('on', !browsersOnly);
    setTimeout(reportTaps, 0);
    if (d) {
      $('barIcon').hidden = !d.icon; if (d.icon) $('barIcon').src = d.icon;
      $('barTitle').textContent = d.title || d.process;
      $('barSub').textContent = d.process;
      stopRefresh();
      return;
    }
    $('barIcon').hidden = true;
    $('barTitle').textContent = 'Fenster wählen';
    $('barSub').textContent = 'Tippe auf ein Fenster, um es in diese Kachel zu holen';
    $('wait').style.display = state.waitingFor ? 'block' : 'none';
    $('wait').textContent = state.waitingFor ? 'Sobald ' + state.waitingFor + ' wieder offen ist, wird es automatisch angedockt – oder unten ein anderes Fenster wählen.' : '';
    var list = state.list || [];
    $('grid').innerHTML = list.length ? list.map(function (w) {
      return '<button class="w" data-hwnd="' + esc(w.hwnd) + '">' + (w.icon ? '<img alt="" src="' + w.icon + '">' : '<i class="ph"></i>') +
        '<div class="tt"><b>' + esc(w.title) + '</b><span>' + esc(w.process) + '</span></div></button>';
    }).join('') : '<div class="empty">' + (browsersOnly ? 'Kein Browserfenster offen.<br>Öffne z. B. Firefox oder tippe auf „Nur Browser“, um alle Fenster zu sehen.' : 'Keine passenden Fenster gefunden.') + '</div>';
    startRefresh();
  }

  // Liste aktuell halten, solange sie zu sehen ist
  function startRefresh() { if (!refreshTimer) refreshTimer = setInterval(requestList, 3000); }
  function stopRefresh() { clearInterval(refreshTimer); refreshTimer = null; }

  // Leisten-Knoepfe: Neben einem angedockten Fenster gibt Windows einen echten Finger oft an das fremde
  // Fenster. Deshalb meldet das Widget die Knoepfe dem Host, der Tipps darauf selbst erkennt (Deck.onTap).
  var ACTIONS = {
    btnAll: function () { browsersOnly = !browsersOnly; render(); requestList(); },
    btnRefresh: requestList,
    btnRelease: function () { Deck.request({ type: 'undockWindow' }); requestList(); },
    btnSwitch: function () { Deck.request({ type: 'undockWindow' }); requestList(); }
  };
  var lastAct = {};
  function act(id) {
    var now = Date.now();
    if (now - (lastAct[id] || 0) < 700) return;   // normaler Klick + Host-Tipp = nur einmal
    lastAct[id] = now;
    ACTIONS[id]();
  }
  Object.keys(ACTIONS).forEach(function (id) { $(id).addEventListener('click', function () { act(id); }); });
  Deck.onTap(function (id) { if (ACTIONS[id]) act(id); });
  var lastZones = '';
  function reportTaps() {
    var zones = Object.keys(ACTIONS).map(function (id) {
      var el = $(id);
      if (el.hidden || document.body.classList.contains('no-bar')) return null;
      var r = el.getBoundingClientRect();
      return r.width ? { id: id, x: r.left, y: r.top, w: r.width, h: r.height } : null;
    }).filter(Boolean);
    var key = JSON.stringify(zones);
    if (key === lastZones) return;
    lastZones = key;
    Deck.tapZones(zones);
  }
  window.addEventListener('resize', function () { lastZones = ''; reportTaps(); });

  $('grid').addEventListener('click', function (e) {
    var w = e.target.closest('.w');
    if (w) Deck.request({ type: 'dockWindow', hwnd: w.dataset.hwnd });
  });
})();
