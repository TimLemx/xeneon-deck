(function () {
  'use strict';

  var $ = function (id) { return document.getElementById(id); };
  var el = {
    hh: $('hh'), mm: $('mm'), ss: $('ss'), ampm: $('ampm'),
    weekday: $('weekday'), day: $('day'),
    arc: $('arc'), hour: $('hHour'), min: $('hMin')
  };

  (function buildDots() {
    var ns = 'http://www.w3.org/2000/svg', g = $('dots');
    for (var i = 0; i < 12; i++) {
      var a = i * Math.PI / 6, major = i % 3 === 0;
      var c = document.createElementNS(ns, 'circle');
      c.setAttribute('cx', (Math.sin(a) * 78).toFixed(2));
      c.setAttribute('cy', (-Math.cos(a) * 78).toFixed(2));
      c.setAttribute('r', major ? '3.2' : '1.9');
      c.setAttribute('class', 'dot' + (major ? ' major' : ''));
      g.appendChild(c);
    }
  })();

  // ---- Einstellungen ----
  var cfg = { style: 'combined', h24: true, seconds: true, date: true, smooth: false };
  var lastSecond = -1, lastDate = '';

  Deck.onSettings(function () {
    var style = String(Deck.get('clockStyle', 'combined')).toLowerCase();
    if (['combined', 'digital', 'analog'].indexOf(style) < 0) style = 'combined';

    cfg = {
      style: style,
      h24: Deck.bool('use24h', true),
      seconds: Deck.bool('showSeconds', true),
      date: Deck.bool('showDate', true),
      smooth: Deck.bool('smoothSeconds', false)
    };


    document.body.className = 'mode-' + cfg.style +
      (cfg.seconds ? '' : ' no-seconds') +
      (cfg.date ? '' : ' no-date') +
      (cfg.h24 ? '' : ' h12');
    lastSecond = -1;
    lastDate = '';
    render();
    fit();
    timerSettings();
  });

  // ---- Groesse: Platz der Kachel je nach Stil und Einstellungen ausnutzen ----
  var mainEl = document.querySelector('.main-content'), timeEl = document.querySelector('.time'), dateEl = document.querySelector('.date');
  function px(v) { return parseFloat(v) || 0; }
  function fit() {
    var b = document.body.style, cs = getComputedStyle(mainEl);
    var aw = mainEl.clientWidth - px(cs.paddingLeft) - px(cs.paddingRight);
    var ah = mainEl.clientHeight - px(cs.paddingTop) - px(cs.paddingBottom);
    if (aw <= 0 || ah <= 0) return;
    if (cfg.style === 'analog') { b.setProperty('--dial', Math.min(aw, ah) + 'px'); return; }

    var column = cs.flexDirection === 'column', dial = cfg.style === 'combined';
    var dialR = column ? 2.9 : 2.6, gapR = column ? .3 : .4;
    // Bei einer Referenzgroesse messen, danach linear skalieren. F so gross, dass das Datum beim Messen
    // ueber der Untergrenze --deck-fs-min liegt (sonst misst es zu breit und wird zu klein).
    var F = 200;
    b.setProperty('--fs', F + 'px');
    b.setProperty('--dial', '0px');
    b.setProperty('--gap', '0px');
    var tw = timeEl.scrollWidth, th = timeEl.offsetHeight, dfs = 0, dw = 0, dh = 0;
    if (cfg.date) {
      b.setProperty('--dfs', F * .2 + 'px');
      var w0 = dateEl.scrollWidth;
      dfs = Math.max(F * .14, Math.min(F * .34, F * .2 * tw / Math.max(1, w0)));
      b.setProperty('--dfs', dfs + 'px');
      dw = dateEl.scrollWidth;
      dh = dateEl.offsetHeight + F * .16;
    }
    var digW = Math.max(tw, dw), digH = th + dh;
    var needW, needH;
    if (!dial) { needW = digW; needH = digH; }
    else if (column) { needW = Math.max(dialR * F, digW); needH = (dialR + gapR) * F + digH; }
    else { needW = (dialR + gapR) * F + digW; needH = Math.max(dialR * F, digH); }
    var s = Math.min(aw / needW, ah / needH) * .97;
    b.setProperty('--fs', F * s + 'px');
    b.setProperty('--dfs', dfs * s + 'px');
    b.setProperty('--dial', dial ? dialR * F * s + 'px' : '0px');
    b.setProperty('--gap', dial ? gapR * F * s + 'px' : '0px');
  }
  window.addEventListener('resize', fit);
  if (document.fonts && document.fonts.ready) document.fonts.ready.then(fit);

  // ---- Uhr ----
  var pad = function (n) { return n < 10 ? '0' + n : '' + n; };
  var fmtWeekday = new Intl.DateTimeFormat('de-DE', { weekday: 'long' });
  var fmtDay = new Intl.DateTimeFormat('de-DE', { day: 'numeric', month: 'long' });

  function rot(node, deg) { node.setAttribute('transform', 'rotate(' + deg.toFixed(3) + ')'); }

  function render() {
    var now = new Date();
    var s = now.getSeconds(), m = now.getMinutes(), h = now.getHours();
    var sf = cfg.smooth ? s + now.getMilliseconds() / 1000 : s;

    el.arc.style.strokeDashoffset = (100 - sf / 60 * 100).toFixed(3);

    if (s === lastSecond) return;
    lastSecond = s;

    var mf = m + s / 60;
    rot(el.min, mf * 6);
    rot(el.hour, ((h % 12) + mf / 60) * 30);

    el.hh.textContent = pad(cfg.h24 ? h : (h % 12 || 12));
    el.mm.textContent = pad(m);
    el.ss.textContent = pad(s);
    el.ampm.textContent = h < 12 ? 'AM' : 'PM';

    var dk = now.toDateString();
    if (dk !== lastDate) {
      lastDate = dk;
      el.weekday.textContent = fmtWeekday.format(now);
      el.day.textContent = fmtDay.format(now);
      if (typeof fit === 'function') fit(); // Wochentage sind unterschiedlich lang
    }
  }

  // ================================================================ Timer
  var MAX_SEC = 99 * 3600 + 59 * 60 + 59;
  var T = {
    enabled: true, sound: true, badge: true,
    state: 'idle',      // idle | running | paused | done
    dur: 300,           // eingestellte Dauer in s
    total: 300,         // Dauer des laufenden Durchgangs in s (fuer den Ring)
    endAt: 0,           // ms, wenn running/done
    left: 0             // ms Rest, wenn paused
  };
  var tel = {
    page: $('pgTimer'), dial: $('tDial'), arc: $('tArc'), time: $('tTime'), label: $('tLabel'), sub: $('tSub'),
    start: $('tStart'), startTxt: $('tStartTxt'), startIco: $('tStartIco'), reset: $('tReset'),
    presets: $('tPresets'), badge: $('tBadge'), badgeTime: $('tBadgeTime'), dots: $('pdots')
  };
  // Blaettern und Punkte: Deck.pager (deck.js); zurueck zur Uhr nur ohne laufenden Timer (armIdleBack)
  var pager = $('pager'), pagerCtl = null;
  var ICO_PLAY = '<path class="fill" d="M8 5.5v13l10.5-6.5z"/>';
  var ICO_PAUSE = '<path class="fill" d="M7 5h3.5v14H7zM13.5 5H17v14h-3.5z"/>';
  var ICO_STOP = '<path class="fill" d="M6.5 6.5h11v11h-11z"/>';
  var fmtClock = new Intl.DateTimeFormat('de-DE', { hour: '2-digit', minute: '2-digit' });

  function timerSettings() {
    var was = T.enabled;
    T.enabled = Deck.bool('timerEnabled', true);
    T.sound = Deck.bool('timerSound', true);
    T.badge = Deck.bool('timerBadge', true);
    if (!T.enabled && was) { timerReset(); pager.scrollTop = 0; }
    tel.page.hidden = !T.enabled;
    if (pagerCtl) pagerCtl.update();
    buildPresets(String(Deck.get('timerPresets', '1, 3, 5, 10, 15, 30')));
    timerPaint(true);
  }

  function buildPresets(text) {
    var list = [];
    text.split(/[,;\s]+/).forEach(function (p) {
      var m = parseFloat(p.replace(',', '.'));
      var s = Math.round(m * 60);
      if (isFinite(s) && s > 0 && s <= MAX_SEC && list.indexOf(s) < 0) list.push(s);
    });
    list = list.slice(0, 6);
    tel.presets.innerHTML = list.map(function (s) {
      var lbl = s < 60 ? s + ' s' : s % 3600 === 0 ? s / 3600 + ' h' : s % 60 === 0 ? s / 60 + ' min' : fmtDur(s);
      return '<button class="tbtn" type="button" data-set="' + s + '">' + lbl + '</button>';
    }).join('');
    tel.presets.style.setProperty('--n', Math.min(3, Math.max(1, list.length)));
    tel.presets.hidden = !list.length;
  }

  function fmtDur(sec) {
    var neg = sec < 0; sec = Math.abs(sec);
    var h = Math.floor(sec / 3600), m = Math.floor(sec / 60) % 60, s = sec % 60;
    return (neg ? '+' : '') + (h ? h + ':' + pad(m) : pad(m)) + ':' + pad(s);
  }

  function remainingMs() {
    if (T.state === 'running' || T.state === 'done') return T.endAt - Date.now();
    if (T.state === 'paused') return T.left;
    return T.dur * 1000;
  }

  // ---- Aktionen ----
  function timerStart() {
    unlockAudio();
    if (T.state === 'idle') {
      if (T.dur <= 0) return;
      T.total = T.dur;
      T.endAt = Date.now() + T.dur * 1000;
    } else if (T.state === 'paused') {
      T.endAt = Date.now() + T.left;
    } else return;
    T.state = 'running';
    timerPaint(true);
  }
  function timerPause() {
    if (T.state !== 'running') return;
    T.left = Math.max(0, T.endAt - Date.now());
    T.state = 'paused';
    timerPaint(true);
  }
  function timerReset() {
    if (T.state === 'done') Deck.attention(false);
    T.state = 'idle';
    stopAlarm();
    timerPaint(true);
  }
  function timerAdd(sec) {
    if (T.state === 'idle') {
      T.dur = Math.max(0, Math.min(MAX_SEC, T.dur + sec));
    } else if (T.state === 'running' || T.state === 'paused') {
      var rem = Math.max(1000, Math.min(MAX_SEC * 1000, remainingMs() + sec * 1000));
      if (T.state === 'running') T.endAt = Date.now() + rem; else T.left = rem;
      T.total = Math.max(1, Math.min(MAX_SEC, T.total + sec), Math.ceil(rem / 1000));
    }
    timerPaint(true);
  }
  function timerSet(sec) {
    if (T.state === 'done') { stopAlarm(); Deck.attention(false); }
    T.state = 'idle';
    T.dur = sec;
    timerPaint(true);
  }
  function timerFinish() {
    T.state = 'done';
    timerPaint(true);
    if (T.sound) startAlarm();
    // Zum Timer springen, damit man sieht, was klingelt – auch wenn die Uhr auf einer anderen Seite oder hinten im Stapel liegt
    Deck.attention(true);
    intended();
    if (pager.scrollTop < tel.page.offsetTop - 2) pager.scrollTo({ top: tel.page.offsetTop, behavior: 'smooth' });
  }

  // ---- Anzeige ----
  var lastShown = '';
  function timerPaint(force) {
    if (T.state === 'running' && Date.now() >= T.endAt) { timerFinish(); return; }
    var ms = remainingMs(), st = T.state;
    var sec = st === 'done' ? -Math.floor(-ms / 1000) : Math.ceil(ms / 1000);
    var txt = fmtDur(st === 'done' ? -Math.max(0, -sec) : sec);

    var p = st === 'idle' ? (T.dur > 0 ? 1 : 0) : st === 'done' ? 0 : Math.max(0, Math.min(1, ms / (T.total * 1000)));
    tel.arc.style.strokeDashoffset = (100 - p * 100).toFixed(3);

    if (!force && txt === lastShown) return;
    lastShown = txt;
    tel.time.textContent = txt;
    tel.time.classList.toggle('long', txt.length > 6);
    tel.badgeTime.textContent = txt;

    document.body.classList.toggle('t-done', st === 'done');
    document.body.classList.toggle('t-active', st !== 'idle');
    tel.badge.classList.toggle('on', T.enabled && T.badge && st !== 'idle');
    tel.badge.classList.toggle('paused', st === 'paused');

    tel.label.textContent = st === 'done' ? 'Abgelaufen' : st === 'paused' ? 'Pausiert' : 'Timer';
    tel.sub.textContent = st === 'running' ? 'Ende ' + fmtClock.format(new Date(T.endAt))
      : st === 'paused' ? 'von ' + fmtDur(T.total) : ' ';

    var ico = st === 'running' ? ICO_PAUSE : st === 'done' ? ICO_STOP : ICO_PLAY;
    if (tel.startIco.innerHTML !== ico) tel.startIco.innerHTML = ico;
    tel.startTxt.textContent = st === 'running' ? 'Pause' : st === 'done' ? 'Stopp' : st === 'paused' ? 'Weiter' : 'Start';
    tel.start.disabled = st === 'idle' && T.dur <= 0;
    tel.reset.disabled = st === 'idle';
    tel.page.classList.toggle('locked', st === 'done');
  }

  // ---- Bedienung ----
  tel.start.addEventListener('click', function () {
    if (T.state === 'running') timerPause();
    else if (T.state === 'done') timerReset();
    else timerStart();
  });
  tel.reset.addEventListener('click', timerReset);
  tel.dial.addEventListener('click', function () { if (T.state === 'done') timerReset(); });
  tel.presets.addEventListener('click', function (e) {
    var b = e.target.closest('[data-set]');
    if (b) timerSet(+b.dataset.set);
  });
  tel.badge.addEventListener('click', function () {
    intended();
    pager.scrollTo({ top: tel.page.offsetTop, behavior: 'smooth' });
  });

  // +/- Knoepfe: Tippen = einmal, Gedrueckthalten = wiederholen
  (function () {
    var hold = null, rep = null, repeated = false;
    function stop() { clearTimeout(hold); clearInterval(rep); hold = rep = null; }
    document.querySelector('.tadj').addEventListener('pointerdown', function (e) {
      var b = e.target.closest('[data-add]');
      if (!b) return;
      stop(); repeated = false;
      var n = 0;
      hold = setTimeout(function () {
        rep = setInterval(function () {
          repeated = true;
          timerAdd(+b.dataset.add * (++n > 12 ? 5 : 1));
        }, 140);
      }, 480);
    });
    ['pointerup', 'pointercancel', 'pointerleave'].forEach(function (t) {
      document.querySelector('.tadj').addEventListener(t, stop);
    });
    document.querySelector('.tadj').addEventListener('click', function (e) {
      var b = e.target.closest('[data-add]');
      if (!b) return;
      if (repeated) { repeated = false; return; }
      timerAdd(+b.dataset.add);
    });
  })();

  // ---- Seiten ----
  var idleBack = null;
  function onPage() { return pager.scrollTop > pager.clientHeight / 2 ? 1 : 0; }
  function armIdleBack() {
    clearTimeout(idleBack);
    // Ohne laufenden Timer nach einer Minute zurueck zur Uhr
    if (onPage() === 1 && T.state === 'idle') {
      idleBack = setTimeout(function () { if (T.state === 'idle') pager.scrollTo({ top: 0, behavior: 'smooth' }); }, 60000);
    }
  }
  pagerCtl = Deck.pager(pager, { dots: tel.dots, idleMs: 0 });
  pager.addEventListener('scroll', function () {
    var a = onPage();
    armIdleBack();
    // Nur der Wechsel Uhr -> Timer wird geprueft (Groessenaenderungen auf dem Timer bleiben unberuehrt)
    if (a === 1 && shownPage === 0 && guardJump()) a = 0;
    shownPage = a;
  }, { passive: true });
  var shownPage = 0;
  tel.page.addEventListener('pointerdown', armIdleBack);

  // ---- Sicherheitsnetz: zum Timer nur nach eigener Eingabe oder bewusstem Sprung ----
  // Gelegentlich stand die Uhr ploetzlich auf dem Timer, ohne dass sie beruehrt wurde. Ursache
  // unklar (Fokus? Einrasten?) – darum: solche Spruenge sofort zuruecknehmen und ins Log schreiben.
  var lastInput = 0, lastIntent = 0, recent = [];
  function intended() { lastIntent = Date.now(); }
  ['pointerdown', 'pointermove', 'pointerup', 'wheel', 'keydown', 'touchmove'].forEach(function (t) {
    document.addEventListener(t, function (e) {
      // pointermove ohne gedrueckten Finger/Knopf (Maus schwebt nur) zaehlt nicht als Eingabe
      if (t === 'pointermove' && !e.buttons && e.pointerType === 'mouse') return;
      lastInput = Date.now();
    }, { capture: true, passive: true });
  });
  // Kleiner Verlauf fuer die Diagnose (Fokus, Groesse, Eingaben)
  ['focus', 'blur', 'resize', 'pointerdown', 'wheel', 'keydown'].forEach(function (t) {
    window.addEventListener(t, function (e) {
      recent.push(t + (e.key ? ':' + e.key : '') + (e.pointerType ? ':' + e.pointerType : '') + '@' + (Date.now() % 100000));
      if (recent.length > 12) recent.shift();
    }, { capture: true, passive: true });
  });
  var guarding = false;
  function guardJump() {
    if (guarding) return true;
    var now = Date.now();
    if (now - lastInput < 2500 || now - lastIntent < 2500) return false;
    guarding = true;
    var ae = document.activeElement;
    Deck.log('Uhr sprang ohne Eingabe zum Timer – zurückgesetzt. Fokus=' + document.hasFocus() +
      ' aktiv=' + (ae ? ae.tagName + '.' + (ae.className || '') + '#' + (ae.id || '') : '-') +
      ' Timer=' + T.state + ' letzteEingabe=' + (lastInput ? Math.round((now - lastInput) / 1000) + 's' : 'nie') +
      ' Verlauf=' + recent.join(','));
    if (ae && ae !== document.body && ae.blur) ae.blur();   // Fokus auf einem Timer-Knopf koennte die Ursache sein
    pager.scrollTo({ top: 0, behavior: 'auto' });
    setTimeout(function () { guarding = false; }, 500);
    return true;
  }
  // Nach dem Antippen keinen Fokus auf Knoepfen lassen: ein spaeter wiederhergestellter Fokus
  // wuerde den Knopf (und damit die Timer-Seite) ins Bild scrollen.
  document.addEventListener('click', function (e) {
    var b = e.target.closest && e.target.closest('button');
    if (b) setTimeout(function () { if (document.activeElement === b) b.blur(); }, 0);
  }, true);

  // ---- Signalton (WebAudio, wird beim ersten Start freigeschaltet) ----
  var actx = null, alarmTimer = null, alarmStop = null;
  function unlockAudio() {
    try {
      if (!actx) actx = new (window.AudioContext || window.webkitAudioContext)();
      if (actx.state === 'suspended') actx.resume();
    } catch (e) { actx = null; }
  }
  function beep(at, f) {
    var o = actx.createOscillator(), g = actx.createGain();
    o.type = 'sine';
    o.frequency.value = f;
    g.gain.setValueAtTime(0.0001, at);
    g.gain.exponentialRampToValueAtTime(0.35, at + 0.02);
    g.gain.exponentialRampToValueAtTime(0.0001, at + 0.22);
    o.connect(g); g.connect(actx.destination);
    o.start(at); o.stop(at + 0.25);
  }
  function ring() {
    if (!actx) return;
    var t = actx.currentTime + 0.02;
    beep(t, 880); beep(t + 0.28, 880); beep(t + 0.56, 1175);
  }
  function startAlarm() {
    unlockAudio();
    stopAlarm();
    ring();
    alarmTimer = setInterval(ring, 1600);
    alarmStop = setTimeout(stopAlarm, 60000); // nach einer Minute verstummen, Anzeige bleibt
  }
  function stopAlarm() {
    clearInterval(alarmTimer); clearTimeout(alarmStop);
    alarmTimer = alarmStop = null;
  }

  timerPaint(true);

  // Eigener Takt: requestAnimationFrame ruht, solange die Kachel nicht zu sehen ist, der Timer muss trotzdem klingeln
  setInterval(function () { if (T.state !== 'idle') timerPaint(false); }, 200);

  function loop() {
    render();
    if (cfg.smooth && cfg.seconds) requestAnimationFrame(loop);
    else setTimeout(loop, 200);
  }
  loop();
})();
