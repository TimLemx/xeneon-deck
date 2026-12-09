(function () {
  'use strict';

  var PAGES = {
    home: 'https://m.youtube.com/',
    subs: 'https://m.youtube.com/feed/subscriptions',
    later: 'https://m.youtube.com/playlist?list=WL',
    history: 'https://m.youtube.com/feed/history'
  };
  var DESKTOP = {
    home: 'https://www.youtube.com/',
    subs: 'https://www.youtube.com/feed/subscriptions',
    later: 'https://www.youtube.com/playlist?list=WL',
    history: 'https://www.youtube.com/feed/history'
  };
  function pages() { return Deck.bool('mobile', true) ? PAGES : DESKTOP; }

  // Flaeche fuer das Browserfenster an den Host melden
  function report() {
    var rect = Deck.rect(document.getElementById('view'));
    Deck.browser({
      rect: rect,
      url: pages()[Deck.get('startPage', 'home')] || pages().home,
      mobile: Deck.bool('mobile', true),
      zoom: Deck.num('zoom', 125, 50, 300) / 100
    });
    // Waagerechtes Wischen ueber dem Browserfenster wechselt die Seite (erkennt der Host)
    Deck.swipeZone(rect);
  }

  // ---- Lautstaerke (m.youtube.com hat keinen eigenen Regler) ----
  var ICON_VOL = '<svg viewBox="0 0 24 24"><path d="M3 9h4l5-4v14l-5-4H3z" fill="currentColor" stroke="none"/><path d="M15.5 8.5a5 5 0 0 1 0 7M18 6a8.5 8.5 0 0 1 0 12"/></svg>';
  var ICON_MUTE = '<svg viewBox="0 0 24 24"><path d="M3 9h4l5-4v14l-5-4H3z" fill="currentColor" stroke="none"/><path d="M16 9l5 6M21 9l-5 6"/></svg>';
  var volume = 60, muted = false, volTimer = null;
  // Gespeicherte Lautstaerke (je Widget, frueher gemeinsam unter "ytVolume")
  var volumeLoaded = false;
  Deck.onSettings(function () {
    if (volumeLoaded) return;
    volumeLoaded = true;
    volume = Math.max(0, Math.min(100, Number(Deck.load('volume', 60)) || 0));
    showVolume(); sendVolume();
  });

  function showVolume() {
    var shown = muted ? 0 : volume;
    document.getElementById('volume').value = shown;
    document.getElementById('volume').style.setProperty('--p', shown + '%');
    document.getElementById('volOut').textContent = muted ? 'stumm' : volume + ' %';
    document.getElementById('mute').innerHTML = muted || volume === 0 ? ICON_MUTE : ICON_VOL;
  }
  function sendVolume() {
    clearTimeout(volTimer);
    volTimer = setTimeout(function () {
      Deck.browserCmd('volume:' + ((muted ? 0 : volume) / 100));
    }, 40);
  }
  function setVolume(v) {
    volume = Math.max(0, Math.min(100, Math.round(v)));
    muted = false;
    Deck.save('volume', volume);
    showVolume(); sendVolume();
  }
  document.getElementById('volume').addEventListener('input', function (e) { setVolume(Number(e.target.value)); });
  document.getElementById('volDown').addEventListener('click', function () { setVolume((muted ? 0 : volume) - 10); });
  document.getElementById('volUp').addEventListener('click', function () { setVolume((muted ? 0 : volume) + 10); });
  document.getElementById('mute').addEventListener('click', function () {
    muted = !muted;
    if (!muted && volume === 0) volume = 30;
    showVolume(); sendVolume();
  });
  showVolume();
  // Beim Start gemerkte Lautstaerke an YouTube geben
  setTimeout(sendVolume, 1500);

  // ---- Leiste an die Kachelbreite anpassen (docs/DESIGN.md: anordnen, weglassen) ----
  // Stufen f1..f9 in style.css; so wenige wie moeglich, so viele wie noetig
  var bar = document.querySelector('.bar'), FIT_STEPS = 9;
  function fitBar() {
    for (var i = 0; i <= FIT_STEPS; i++) {
      for (var k = 1; k <= FIT_STEPS; k++) bar.classList.toggle('f' + k, k <= i);
      if (bar.scrollWidth <= bar.clientWidth) return;
    }
  }
  fitBar();
  if (document.fonts) document.fonts.ready.then(fitBar);

  Deck.onSettings(function () {
    fitBar();
    report();
  });
  window.addEventListener('resize', function () { fitBar(); report(); });

  document.querySelector('.bar').addEventListener('click', function (e) {
    var b = e.target.closest('button');
    if (!b) return;
    if (b.dataset.cmd) Deck.browserCmd(b.dataset.cmd);
    else if (b.dataset.go) Deck.browserCmd(pages()[b.dataset.go]);
  });
})();
