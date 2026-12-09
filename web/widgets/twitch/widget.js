(function () {
  'use strict';

  var $ = function (id) { return document.getElementById(id); };
  var HELIX = 'https://api.twitch.tv/helix';
  var auth = null;                 // { connected, clientId, token, userId, login }
  var streams = [], avatars = {}, loading = false, pollTimer = null, lastLoad = 0, current = null;
  var fmtNum = new Intl.NumberFormat('de-DE');

  function esc(s) { return String(s == null ? '' : s).replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }

  // ---- Einstellungen ----
  Deck.onSettings(function () {
    document.documentElement.style.setProperty('--card', Deck.num('cardSize', 300, 160, 800) + 'px');
    updateChat();
  });

  // ---- Anmeldung kommt vom Host ----
  Deck.onHost(function (s) {
    var next = s && s.twitch;
    var was = auth && auth.connected && auth.userId;
    auth = next || { connected: false };
    if (!auth.connected) {
      streams = [];
      showMsg('Twitch verbinden', 'In den Xeneon-Deck-Einstellungen beim Twitch-Widget auf „Mit Twitch verbinden“ tippen.');
      return;
    }
    // Neuer Token (z. B. nach Erneuerung) oder erstmals verbunden -> laden
    if (!was || Date.now() - lastLoad > 15000) load();
  });

  function showMsg(title, text) {
    document.body.classList.add('state-msg');
    $('msgTitle').textContent = title;
    $('msgText').textContent = text;
    $('count').textContent = '';
  }

  async function helix(path) {
    var r = await fetch(HELIX + path, { headers: { 'Client-Id': auth.clientId, 'Authorization': 'Bearer ' + auth.token } });
    if (r.status === 401) { Deck.request({ type: 'twitchRefresh' }); throw { auth: true }; }
    if (!r.ok) throw { status: r.status };
    return r.json();
  }

  async function load() {
    if (!auth || !auth.connected || loading) return;
    loading = true;
    $('btnRefresh').classList.add('spin');
    try {
      var all = [], cursor = null;
      for (var i = 0; i < 3; i++) {
        var j = await helix('/streams/followed?user_id=' + encodeURIComponent(auth.userId) + '&first=100' + (cursor ? '&after=' + cursor : ''));
        all = all.concat(j.data || []);
        cursor = j.pagination && j.pagination.cursor;
        if (!cursor) break;
      }
      streams = all;
      lastLoad = Date.now();
      await loadAvatars();
      render();
    } catch (e) {
      if (e && e.auth) showMsg('Anmeldung wird erneuert …', 'Einen Moment.');
      else if (!streams.length) showMsg('Twitch nicht erreichbar', 'Neuer Versuch in Kürze.');
    } finally {
      loading = false;
      $('btnRefresh').classList.remove('spin');
      clearTimeout(pollTimer);
      pollTimer = setTimeout(load, 60000);
    }
  }

  async function loadAvatars() {
    var missing = streams.map(function (s) { return s.user_id; }).filter(function (id) { return !avatars[id]; });
    for (var i = 0; i < missing.length; i += 100) {
      try {
        var j = await helix('/users?' + missing.slice(i, i + 100).map(function (id) { return 'id=' + id; }).join('&'));
        (j.data || []).forEach(function (u) { avatars[u.id] = u.profile_image_url; });
      } catch (e) { break; }
    }
  }

  function uptime(iso) {
    var m = Math.max(0, Math.floor((Date.now() - new Date(iso).getTime()) / 60000));
    var h = Math.floor(m / 60);
    return h ? h + ':' + String(m % 60).padStart(2, '0') + ' h' : m + ' min';
  }

  function render() {
    if (!streams.length) {
      showMsg('Gerade ist niemand live', 'Sobald ein Kanal, dem du folgst, live geht, erscheint er hier.');
      return;
    }
    document.body.classList.remove('state-msg');
    $('count').textContent = streams.length + (streams.length === 1 ? ' Kanal' : ' Kanäle');
    var bust = Math.floor(Date.now() / 60000);
    $('grid').innerHTML = streams.map(function (s, i) {
      var thumb = (s.thumbnail_url || '').replace('{width}', '480').replace('{height}', '270') + '?t=' + bust;
      var av = avatars[s.user_id];
      return '<div class="card" data-i="' + i + '">' +
        '<div class="thumb"><img loading="lazy" alt="" src="' + esc(thumb) + '">' +
          '<span class="badge">LIVE</span>' +
          '<span class="viewers">' + fmtNum.format(s.viewer_count || 0) + ' Zuschauer</span>' +
          '<span class="viewers uptime">' + uptime(s.started_at) + '</span></div>' +
        '<div class="meta">' + (av ? '<img class="avatar" alt="" src="' + esc(av) + '">' : '<div class="avatar"></div>') +
          '<div class="meta-text"><div class="name">' + esc(s.user_name) + '</div>' +
          '<div class="game">' + esc(s.game_name || '') + '</div>' +
          '<div class="title">' + esc(s.title || '') + '</div></div></div>' +
      '</div>';
    }).join('');
  }

  // Antippen (kein Wischen/Scrollen) startet den Stream
  var down = null;
  $('grid').addEventListener('pointerdown', function (e) { down = { x: e.clientX, y: e.clientY }; });
  $('grid').addEventListener('click', function (e) {
    if (down && (Math.abs(e.clientX - down.x) > 12 || Math.abs(e.clientY - down.y) > 12)) return;
    var card = e.target.closest('.card');
    if (card) act('card:' + card.dataset.i);
  });

  // ---- Player (offizielle Twitch Embed API, grosse Touch-Steuerung daneben) ----
  var ICON = {
    play: '<svg viewBox="0 0 24 24"><path d="M7 4.5v15l13-7.5z"/></svg>',
    pause: '<svg viewBox="0 0 24 24"><rect x="5.5" y="4" width="4.5" height="16" rx="1"/><rect x="14" y="4" width="4.5" height="16" rx="1"/></svg>',
    vol: '<svg viewBox="0 0 24 24"><path d="M3 9h4l5-4v14l-5-4H3z"/><path d="M15.5 8.5a5 5 0 0 1 0 7M18 6a8.5 8.5 0 0 1 0 12" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"/></svg>',
    muted: '<svg viewBox="0 0 24 24"><path d="M3 9h4l5-4v14l-5-4H3z"/><path d="M16 9l5 6M21 9l-5 6" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round"/></svg>'
  };
  var player = null, apiLoading = null, chatOverride = null;
  var volume = 0.5, muted = false, paused = false;
  // Gespeicherte Lautstaerke (je Widget, frueher gemeinsam unter "twitchVolume")
  var volumeLoaded = false;
  Deck.onSettings(function () {
    if (volumeLoaded) return;
    volumeLoaded = true;
    volume = Math.max(0, Math.min(1, Number(Deck.load('volume', 0.5)) || 0));
    applyVolume(); renderControls();
  });

  function loadApi() {
    if (window.Twitch && Twitch.Player) return Promise.resolve();
    if (!apiLoading) apiLoading = new Promise(function (ok, fail) {
      var sc = document.createElement('script');
      sc.src = 'https://player.twitch.tv/js/embed/v1.js';
      sc.onload = ok; sc.onerror = function () { apiLoading = null; fail(); };
      document.head.appendChild(sc);
    });
    return apiLoading;
  }

  async function play(s) {
    if (!s) return;
    current = s;
    chatOverride = null;
    muted = Deck.bool('startMuted', false);
    paused = false;
    document.body.classList.add('playing');
    Deck.clear(true);
    reportZone();
    updateChat();
    renderControls();
    try { await loadApi(); } catch (e) { return; }
    if (current !== s) return;
    if (player) {
      player.setChannel(s.user_login);
      try { player.play(); } catch (e) {}
    } else {
      $('player').innerHTML = '';
      player = new Twitch.Player('player', {
        width: '100%', height: '100%', channel: s.user_login,
        parent: Deck.embedHosts(), autoplay: true, muted: muted
      });
      player.addEventListener(Twitch.Player.READY, function () { applyVolume(); try { player.play(); } catch (e) {} });
      player.addEventListener(Twitch.Player.PLAY, function () { paused = false; renderControls(); });
      player.addEventListener(Twitch.Player.PLAYING, function () { paused = false; applyVolume(); renderControls(); });
      player.addEventListener(Twitch.Player.PAUSE, function () { paused = true; renderControls(); });
    }
    applyVolume();
  }

  function stop() {
    current = null;
    if (player) { try { player.pause(); } catch (e) {} }
    $('player').innerHTML = '';
    player = null;
    $('chat').src = 'about:blank';
    document.body.classList.remove('playing', 'with-chat');
    Deck.clear(false);
    Deck.swipeZone(null);
    load();
  }

  function applyVolume() {
    if (!player) return;
    try { player.setVolume(volume); player.setMuted(muted); } catch (e) {}
  }

  function setVolume(v) {
    volume = Math.max(0, Math.min(1, Math.round(v * 100) / 100));
    if (volume > 0 && muted) muted = false;
    Deck.save('volume', volume);
    applyVolume();
    renderControls();
  }

  function renderControls() {
    $('btnPlay').innerHTML = paused ? ICON.play : ICON.pause;
    $('btnMute').innerHTML = muted || volume === 0 ? ICON.muted : ICON.vol;
    var shown = muted ? 0 : volume;
    $('volFill').style.height = (shown * 100) + '%';
    $('volKnob').style.top = ((1 - shown) * 100) + '%';
    $('volVal').textContent = muted ? 'stumm' : Math.round(volume * 100) + ' %';
  }

  // Knoepfe: Neben einem angedockten Fenster (Fenster-Widget) gibt Windows einen echten Finger oft an
  // das fremde Fenster. Deshalb meldet das Widget seine Knoepfe dem Host, der Tipps selbst erkennt (Deck.onTap).
  var ACTIONS = {
    btnRefresh: load,
    btnBack: stop,
    btnPlay: function () {
      if (!player) return;
      if (paused) player.play(); else player.pause();
      paused = !paused; renderControls();
    },
    btnMute: function () {
      muted = !muted;
      if (!muted && volume === 0) volume = 0.3;
      applyVolume(); renderControls();
    },
    btnVolDown: function () { setVolume((muted ? 0 : volume) - 0.1); },
    btnVolUp: function () { setVolume((muted ? 0 : volume) + 0.1); },
    btnChat: function () {
      chatOverride = !document.body.classList.contains('with-chat');
      updateChat();
    }
  };
  var lastAct = {};
  function act(id) {
    var now = Date.now();
    if (now - (lastAct[id] || 0) < 700) return;   // normaler Klick + Host-Tipp = nur einmal
    lastAct[id] = now;
    if (id.indexOf('card:') === 0) { if (!current) play(streams[+id.slice(5)]); }
    else if (ACTIONS[id]) ACTIONS[id]();
  }
  Object.keys(ACTIONS).forEach(function (id) { $(id).addEventListener('click', function () { act(id); }); });
  Deck.onTap(act);

  var lastZones = '';
  function reportTaps() {
    var zones = [];
    function add(id, r, clip) {
      var x1 = r.left, y1 = r.top, x2 = r.right, y2 = r.bottom;
      if (clip) { x1 = Math.max(x1, clip.left); y1 = Math.max(y1, clip.top); x2 = Math.min(x2, clip.right); y2 = Math.min(y2, clip.bottom); }
      if (x2 - x1 > 4 && y2 - y1 > 4) zones.push({ id: id, x: x1, y: y1, w: x2 - x1, h: y2 - y1 });
    }
    if (current) {
      ['btnBack', 'btnPlay', 'btnMute', 'btnVolUp', 'btnVolDown', 'btnChat'].forEach(function (id) { add(id, $(id).getBoundingClientRect()); });
    } else {
      add('btnRefresh', $('btnRefresh').getBoundingClientRect());
      var g = $('grid').getBoundingClientRect();
      Array.prototype.forEach.call($('grid').querySelectorAll('.card'), function (c) { add('card:' + c.dataset.i, c.getBoundingClientRect(), g); });
    }
    var key = JSON.stringify(zones);
    if (key === lastZones) return;
    lastZones = key;
    Deck.tapZones(zones);
  }
  // Layout/Liste aendern sich an vielen Stellen (Laden, Chat, Scrollen): regelmaessig abgleichen, nur Aenderungen senden
  setInterval(reportTaps, 500);
  $('grid').addEventListener('scroll', function () { reportTaps(); }, { passive: true });

  // Senkrechter Lautstaerkeregler (Pointer-Capture = kein Seitenwechsel beim Ziehen)
  (function () {
    var el = $('vol'), dragging = false;
    function at(e) {
      var r = el.getBoundingClientRect();
      setVolume(1 - (e.clientY - r.top) / r.height);
    }
    el.addEventListener('pointerdown', function (e) { dragging = true; el.setPointerCapture(e.pointerId); at(e); });
    el.addEventListener('pointermove', function (e) { if (dragging) at(e); });
    el.addEventListener('pointerup', function () { dragging = false; });
    el.addEventListener('pointercancel', function () { dragging = false; });
  })();

  function updateChat() {
    if (!current) return;
    var mode = Deck.get('showChat', 'auto');
    var on = chatOverride !== null ? chatOverride
      : mode === 'on' || (mode === 'auto' && window.innerWidth / window.innerHeight >= 2.1 && window.innerWidth >= 1100);
    document.body.classList.toggle('with-chat', on);
    setTimeout(reportZone, 0);
    var want = on ? 'https://www.twitch.tv/embed/' + encodeURIComponent(current.user_login) + '/chat?parent=' + Deck.embedHosts().join('&parent=') + '&darkpopout' : 'about:blank';
    if ($('chat').getAttribute('src') !== want) $('chat').src = want;
  }

  // Video-Bereich melden: dort erkennt der Host Wischgesten (der Twitch-Player schluckt die Beruehrung)
  function reportZone() {
    if (!current) return;
    Deck.swipeZone(Deck.rect(document.querySelector('.video')));
  }

  window.addEventListener('resize', function () { updateChat(); reportZone(); });
  renderControls();
})();
