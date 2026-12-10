(function () {
  'use strict';

  var $ = function (id) { return document.getElementById(id); };
  var data = null, geo = null, refreshTimer = null, geoTimer = null, lastLocation = null, lastUnits = null, loadedAt = 0;
  // Nach zwei verpassten Aktualisierungen (je 10 min) zeigt das Widget, von wann die Daten sind
  var STALE_MS = 25 * 60 * 1000;

  // ---------------------------------------------------------------- Symbole
  var CLOUD = 'M17 48h29a10 10 0 0 0 1.5-19.9A14 14 0 0 0 20.6 25 10 10 0 0 0 17 48z';
  function sun(cx, cy, r) {
    var rays = '';
    for (var i = 0; i < 8; i++) {
      var a = i * Math.PI / 4, x1 = cx + Math.cos(a) * (r + 4), y1 = cy + Math.sin(a) * (r + 4), x2 = cx + Math.cos(a) * (r + 9), y2 = cy + Math.sin(a) * (r + 9);
      rays += '<line x1="' + x1.toFixed(1) + '" y1="' + y1.toFixed(1) + '" x2="' + x2.toFixed(1) + '" y2="' + y2.toFixed(1) + '"/>';
    }
    return '<g class="rays" style="transform-origin:' + cx + 'px ' + cy + 'px" stroke="#ffc94a" stroke-width="3" stroke-linecap="round">' + rays + '</g>' +
      '<circle cx="' + cx + '" cy="' + cy + '" r="' + r + '" fill="url(#gSun)"/>';
  }
  function moon(cx, cy, r) {
    return '<path fill="url(#gMoon)" d="M' + (cx + r * .35) + ' ' + (cy - r) + 'a' + r + ' ' + r + ' 0 1 0 ' + (r * .65) + ' ' + (r * 1.55) +
      'A' + (r * .85) + ' ' + (r * .85) + ' 0 0 1 ' + (cx + r * .35) + ' ' + (cy - r) + 'z"/>';
  }
  function cloud(dark, dy) {
    return '<path transform="translate(0 ' + (dy || 0) + ')" fill="url(#' + (dark ? 'gDark' : 'gCloud') + ')" d="' + CLOUD + '"/>';
  }
  function icon(kind, day) {
    var s = '<svg viewBox="0 0 64 64">';
    switch (kind) {
      case 'clear': s += day ? sun(32, 32, 13) : moon(30, 32, 15); break;
      case 'partly': s += (day ? sun(24, 22, 10) : moon(22, 22, 11)) + cloud(false, 4); break;
      case 'cloudy': s += '<path transform="translate(8 -8) scale(.8)" fill="url(#gDark)" d="' + CLOUD + '"/>' + cloud(false, 4); break;
      case 'fog': s += cloud(false, -6) + '<g stroke="#c3d0e6" stroke-width="3.2" stroke-linecap="round"><line x1="12" y1="50" x2="48" y2="50"/><line x1="18" y1="57" x2="54" y2="57"/></g>'; break;
      case 'drizzle': case 'rain': case 'showers':
        s += (kind === 'showers' ? (day ? sun(46, 16, 8) : moon(46, 16, 8)) : '') + cloud(kind === 'rain', -6) + '<g stroke="#6ec6ff" stroke-width="3" stroke-linecap="round">' +
          [20, 32, 44].map(function (x) { return '<line class="drop" x1="' + x + '" y1="48" x2="' + (x - 3) + '" y2="' + (kind === 'drizzle' ? 52 : 56) + '"/>'; }).join('') + '</g>';
        break;
      case 'sleet':
        s += cloud(true, -6) + '<g><line class="drop" x1="22" y1="48" x2="19" y2="56" stroke="#6ec6ff" stroke-width="3" stroke-linecap="round"/><circle class="flake" cx="33" cy="52" r="2.6" fill="#fff"/><line class="drop" x1="44" y1="48" x2="41" y2="56" stroke="#6ec6ff" stroke-width="3" stroke-linecap="round"/></g>';
        break;
      case 'snow':
        s += cloud(false, -6) + '<g fill="#fff">' + [20, 32, 44].map(function (x, i) { return '<circle class="flake" cx="' + x + '" cy="' + (51 + (i % 2) * 4) + '" r="2.8"/>'; }).join('') + '</g>';
        break;
      case 'thunder':
        s += cloud(true, -6) + '<path class="bolt" fill="#ffd34d" d="M33 40l-9 13h7l-3 10 11-15h-7l4-8z"/>';
        break;
    }
    return s + '</svg>';
  }

  // WMO-Wettercode -> Text + Symbol
  function wmo(code) {
    var c = Number(code);
    if (c === 0) return ['Klar', 'clear'];
    if (c === 1) return ['Überwiegend klar', 'clear'];
    if (c === 2) return ['Teilweise bewölkt', 'partly'];
    if (c === 3) return ['Bedeckt', 'cloudy'];
    if (c === 45 || c === 48) return ['Nebel', 'fog'];
    if (c === 51 || c === 53 || c === 55) return ['Nieselregen', 'drizzle'];
    if (c === 56 || c === 57) return ['Gefrierender Niesel', 'sleet'];
    if (c === 61) return ['Leichter Regen', 'rain'];
    if (c === 63) return ['Regen', 'rain'];
    if (c === 65) return ['Starker Regen', 'rain'];
    if (c === 66 || c === 67) return ['Gefrierender Regen', 'sleet'];
    if (c === 71) return ['Leichter Schneefall', 'snow'];
    if (c === 73) return ['Schneefall', 'snow'];
    if (c === 75) return ['Starker Schneefall', 'snow'];
    if (c === 77) return ['Schneegriesel', 'snow'];
    if (c === 80) return ['Leichte Schauer', 'showers'];
    if (c === 81) return ['Regenschauer', 'showers'];
    if (c === 82) return ['Heftige Schauer', 'rain'];
    if (c === 85 || c === 86) return ['Schneeschauer', 'snow'];
    if (c === 95) return ['Gewitter', 'thunder'];
    if (c === 96 || c === 99) return ['Gewitter mit Hagel', 'thunder'];
    return ['—', 'cloudy'];
  }

  var ICO = {
    feels: '<svg viewBox="0 0 24 24"><path d="M14 14.8V5a2 2 0 0 0-4 0v9.8a4 4 0 1 0 4 0z"/></svg>',
    hum: '<svg viewBox="0 0 24 24"><path d="M12 3s6 6.6 6 11a6 6 0 0 1-12 0c0-4.4 6-11 6-11z"/></svg>',
    wind: '<svg viewBox="0 0 24 24"><path d="M3 8h11a3 3 0 1 0-3-3M3 12h16a3 3 0 1 1-3 3M3 16h8"/></svg>',
    rise: '<svg viewBox="0 0 24 24"><path d="M5 18a7 7 0 0 1 14 0M2 18h20M12 3v6M9 6l3-3 3 3"/></svg>',
    set: '<svg viewBox="0 0 24 24"><path d="M5 18a7 7 0 0 1 14 0M2 18h20M12 9V3M9 6l3 3 3-3"/></svg>',
    hi: '<svg viewBox="0 0 24 24"><path d="M12 19V5M6 11l6-6 6 6"/></svg>',
    lo: '<svg viewBox="0 0 24 24"><path d="M12 5v14M6 13l6 6 6-6"/></svg>'
  };

  // ---------------------------------------------------------------- Laden
  Deck.onSettings(function () {

    var loc = String(Deck.get('location', 'Berlin') || '').trim();
    var units = Deck.get('units', 'celsius');
    if (loc !== lastLocation || units !== lastUnits) {
      lastLocation = loc; lastUnits = units;
      // Beim Tippen in den Einstellungen nicht bei jedem Buchstaben suchen
      clearTimeout(geoTimer);
      geoTimer = setTimeout(function () { locate(loc).then(fetchWeather); }, data ? 900 : 0);
    } else if (data) render();
  });

  async function locate(name) {
    if (!name) { showMsg('Ort in den Einstellungen eintragen.'); geo = null; return; }
    // Bewusst gemeinsamer Cache (nicht Deck.save): gilt fuer alle Wetter-Widgets
    var key = 'geo:' + name.toLowerCase();
    try { var cached = JSON.parse(localStorage.getItem(key) || 'null'); if (cached) { geo = cached; return; } } catch (e) {}
    try {
      var r = await fetch('https://geocoding-api.open-meteo.com/v1/search?count=1&language=de&format=json&name=' + encodeURIComponent(name));
      var j = await r.json();
      var g = j.results && j.results[0];
      if (!g) { geo = null; showMsg('Ort „' + name + '“ nicht gefunden. Schreibweise prüfen oder eine größere Stadt in der Nähe eintragen.'); return; }
      geo = { lat: g.latitude, lon: g.longitude, name: g.name, region: g.admin1 || g.country || '' };
      localStorage.setItem(key, JSON.stringify(geo));
    } catch (e) {
      geo = null; showMsg('Wetterdienst nicht erreichbar.');
    }
  }

  async function fetchWeather() {
    clearTimeout(refreshTimer);
    refreshTimer = setTimeout(function () { fetchWeather(); }, 10 * 60 * 1000);
    if (!geo) return;
    var f = Deck.get('units', 'celsius') === 'fahrenheit';
    var url = 'https://api.open-meteo.com/v1/forecast?latitude=' + geo.lat + '&longitude=' + geo.lon +
      '&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day' +
      '&hourly=temperature_2m,weather_code,precipitation_probability,is_day' +
      '&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset' +
      '&timezone=auto&forecast_days=7' + (f ? '&temperature_unit=fahrenheit&wind_speed_unit=mph' : '');
    try {
      var r = await fetch(url);
      if (!r.ok) throw new Error(r.status);
      data = await r.json();
      loadedAt = Date.now();
      render();
    } catch (e) {
      if (!data) showMsg('Wetterdienst nicht erreichbar – neuer Versuch in Kürze.');
      else render();   // zeigt "Stand …", sobald die Daten zu alt sind
      clearTimeout(refreshTimer);
      refreshTimer = setTimeout(fetchWeather, 60 * 1000);
    }
  }

  function showMsg(t) { document.body.classList.add('state-msg'); $('msg').textContent = t; }

  // ---------------------------------------------------------------- Anzeigen
  function hm(iso) { return iso ? iso.slice(11, 16) : '–'; }
  var WD = ['So', 'Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa'];

  // Was passt in die Kachel? Kleine Kacheln zeigen nur das Wichtigste.
  var tier = {};
  function layout() {
    var W = window.innerWidth, H = window.innerHeight, wide = W / H >= 1.3;
    tier = {
      facts: W >= 520 && H >= 330,
      sun: W >= 900 || (!wide && H >= 900),
      range: H >= 220,
      hours: Deck.bool('showHourly', true) && (wide ? W >= 900 && H >= 380 : H >= 560 && W >= 380),
      days: Deck.bool('showDaily', true) && (wide ? W >= 760 && H >= 300 : H >= 760 && W >= 340)
    };
    // Sehr breite, niedrige Kachel: Stunden wichtiger als Tage
    if (wide && H < 380 && W >= 1300) tier.hours = Deck.bool('showHourly', true);
    // Was nicht passt, kommt auf eigene Seiten darunter (blaettern per Wischen oder Mausrad)
    tier.pageFacts = !tier.facts || !tier.sun || !tier.range;
    tier.pageHours = Deck.bool('showHourly', true) && !tier.hours;
    tier.pageDays = Deck.bool('showDaily', true) && !tier.days;
    var main = $('main'), sh = $('secHours'), sd = $('days');
    // Gibt es eine Detailseite, wandern die Stunden immer dorthin, damit sie nicht leer wirkt
    tier.combo = tier.pageFacts && Deck.bool('showHourly', true) && H >= 280;
    if (tier.combo) { tier.hours = false; tier.pageHours = true; }
    $('pgFacts').classList.toggle('combo', tier.combo);
    var th = tier.pageHours ? $(tier.combo ? 'pgFacts' : 'pgHours') : main, td = tier.pageDays ? $('pgDays') : main;
    if (sh.parentNode !== th) th.appendChild(sh);
    if (sd.parentNode !== td) td.appendChild(sd);
    $('pgFacts').classList.toggle('on', tier.pageFacts);
    $('pgHours').classList.toggle('on', tier.pageHours && !tier.combo);
    $('pgDays').classList.toggle('on', tier.pageDays);
    var b = document.body.classList;
    b.toggle('no-hours', !tier.hours);
    b.toggle('no-days', !tier.days);
    b.toggle('no-facts', !tier.facts);
    b.toggle('no-range', !tier.range);
    b.toggle('compact', H < 300);
  }

  function render() {
    if (!data || !data.current) return;
    layout();
    document.body.classList.remove('state-msg');
    var c = data.current, d = data.daily, h = data.hourly;
    var wind = Deck.get('units', 'celsius') === 'fahrenheit' ? ' mph' : ' km/h';
    var w = wmo(c.weather_code);

    $('place').textContent = geo ? geo.name : '';
    var stale = loadedAt && Date.now() - loadedAt > STALE_MS;
    $('stale').textContent = stale ? 'Stand ' + new Date(loadedAt).toLocaleTimeString('de-DE', { hour: '2-digit', minute: '2-digit' }) : '';
    $('nowIco').innerHTML = icon(w[1], c.is_day === 1);
    $('nowTemp').innerHTML = Math.round(c.temperature_2m) + '<sup>°</sup>';
    $('nowDesc').textContent = w[0];
    $('nowRange').textContent = 'H ' + Math.round(d.temperature_2m_max[0]) + '°  ·  T ' + Math.round(d.temperature_2m_min[0]) + '°';
    $('facts').innerHTML =
      '<span>' + ICO.feels + 'Gefühlt ' + Math.round(c.apparent_temperature) + '°</span>' +
      '<span>' + ICO.hum + c.relative_humidity_2m + ' %</span>' +
      '<span>' + ICO.wind + Math.round(c.wind_speed_10m) + wind + '</span>' +
      (tier.sun ? '<span>' + ICO.rise + hm(d.sunrise[0]) + '</span>' + '<span>' + ICO.set + hm(d.sunset[0]) + '</span>' : '');

    if (tier.pageFacts) renderDetails(c, d, wind);

    // Stunden ab der aktuellen (Ortszeit des Wetterdienstes)
    var nowKey = c.time.slice(0, 13);
    var start = Math.max(0, h.time.findIndex(function (t) { return t.slice(0, 13) === nowKey; }));
    var n = Math.round(Deck.num('hours', 12, 6, 24));
    var hw0 = document.querySelector('.hours').clientWidth;
    if (hw0 > 0) n = Math.max(3, Math.min(n, Math.floor(hw0 / 78)));
    // Schrift der Stunden nach Spaltenbreite und Kachelhoehe
    var hs = $('secHours'), hfs, chart = true;
    if (tier.pageHours) {
      // Eigene Seite: so gross, wie die Seitenhoehe erlaubt; wird es eng, faellt die Kurve weg
      var ah = hs.clientHeight, cw = hw0 / n * .21;
      hfs = Math.min(cw, ah / 14.6, 30);
      if (hfs < 16) { chart = false; hfs = Math.min(cw, ah / 10.6, 30); }
      hfs = Math.max(16, hfs);   // nie unter --deck-fs-min
    } else hfs = Math.max(16, Math.min(hw0 / n * .21, window.innerHeight * .045, 30));
    hs.classList.toggle('nochart', !chart);
    hs.style.setProperty('--hfs', hfs + 'px');
    var temps = [], html = '';
    for (var i = start; i < Math.min(h.time.length, start + n); i++) {
      var hw = wmo(h.weather_code[i]), p = h.precipitation_probability[i];
      temps.push(h.temperature_2m[i]);
      html += '<div class="h' + (i === start ? ' now-h' : '') + '"><span class="t">' + (i === start ? 'Jetzt' : h.time[i].slice(11, 13) + ' Uhr') + '</span>' +
        icon(hw[1], h.is_day[i] === 1) + '<span class="deg">' + Math.round(h.temperature_2m[i]) + '°</span>' +
        '<span class="pp">' + (p >= 10 ? p + ' %' : '') + '</span></div>';
    }
    $('hours').innerHTML = html;
    drawChart(temps);

    // 7 Tage mit Temperaturbalken
    // Schrift der Tage nach verfuegbarer Hoehe (7 Zeilen) und Breite
    var db = $('days');
    if (tier.pageDays) {
      // Eigene Seite: alle 7 Tage; reicht die Hoehe nicht, wird die Seite laenger und laesst sich weiterscrollen
      var pcs = getComputedStyle($('pgDays'));
      var ph = pager.clientHeight - parseFloat(pcs.paddingTop) - parseFloat(pcs.paddingBottom);
      db.style.setProperty('--dfs', Math.max(16, Math.min(ph / (7 * 3.3), db.clientWidth / 17, 30)) + 'px');
    } else if (db.clientHeight) db.style.setProperty('--dfs', Math.max(16, Math.min(db.clientHeight / (7 * 2.6), db.clientWidth / 17, 30)) + 'px');
    var lo = Math.min.apply(null, d.temperature_2m_min), hi = Math.max.apply(null, d.temperature_2m_max), span = Math.max(1, hi - lo);
    $('days').innerHTML = d.time.map(function (t, i) {
      var dw = wmo(d.weather_code[i]), p = d.precipitation_probability_max[i];
      var a = (d.temperature_2m_min[i] - lo) / span * 100, b = (d.temperature_2m_max[i] - lo) / span * 100;
      var wd = i === 0 ? 'Heute' : WD[new Date(t + 'T12:00').getDay()];
      return '<div class="d"><span class="wd">' + wd + '</span>' + icon(dw[1], true) +
        '<span class="pp">' + (p >= 10 ? p + ' %' : '') + '</span>' +
        '<span class="lo muted">' + Math.round(d.temperature_2m_min[i]) + '°</span>' +
        '<span class="bar"><i style="left:' + a + '%;width:' + Math.max(4, b - a) + '%"></i></span>' +
        '<span class="hi">' + Math.round(d.temperature_2m_max[i]) + '°</span></div>';
    }).join('');
    fitDays();
    fitNow();
    buildDots();
  }

  // Detailseite: nur das, was auf der ersten Seite keinen Platz hatte
  function renderDetails(c, d, wind) {
    var items = [];
    if (!tier.range) items.push([ICO.hi, 'Höchst', Math.round(d.temperature_2m_max[0]) + '°'], [ICO.lo, 'Tiefst', Math.round(d.temperature_2m_min[0]) + '°']);
    if (!tier.facts) items.push([ICO.feels, 'Gefühlt', Math.round(c.apparent_temperature) + '°'], [ICO.hum, 'Luftfeuchte', c.relative_humidity_2m + ' %'], [ICO.wind, 'Wind', Math.round(c.wind_speed_10m) + wind]);
    if (!tier.facts || !tier.sun) items.push([ICO.rise, 'Aufgang', hm(d.sunrise[0])], [ICO.set, 'Untergang', hm(d.sunset[0])]);
    var g = $('details'), pg = $('pgFacts'), cs = getComputedStyle(pg);
    var W = pg.clientWidth - parseFloat(cs.paddingLeft) - parseFloat(cs.paddingRight);
    var H = pg.clientHeight - parseFloat(cs.paddingTop) - parseFloat(cs.paddingBottom);
    if (tier.combo) H *= .36; // Rest bekommen die Stunden darunter
    // Spaltenzahl waehlen, bei der die Schrift am groessten wird
    var n = items.length, cols = 1, fs = 0;
    for (var k = 1; k <= n; k++) {
      var f = Math.min(H / Math.ceil(n / k) / 2.4, W / k / 5.2, 40);
      if (f > fs + .5) { fs = f; cols = k; }
    }
    g.style.setProperty('--cols', cols);
    g.style.setProperty('--xfs', Math.max(16, fs) + 'px');   // nie unter --deck-fs-min
    g.innerHTML = items.map(function (it) {
      return '<div class="x"><span class="l muted">' + it[0] + it[1] + '</span><span class="v">' + it[2] + '</span></div>';
    }).join('');
  }

  // ---------------------------------------------------------------- Blaettern
  // Blaettern, Punkte und Ruecksprung nach 45 s kommen aus Deck.pager (deck.js)
  var pager = $('pager');
  function pages() {
    return [$('main'), $('pgFacts'), $('pgHours'), $('pgDays')].filter(function (p, i) { return i === 0 || p.classList.contains('on'); });
  }
  var pagerCtl = Deck.pager(pager, { pages: pages, dots: $('dots') });
  function buildDots() { if (pagerCtl) pagerCtl.update(); }

  // Jetzt-Block so gross wie moeglich, ohne dass etwas abgeschnitten wird
  function fitNow() {
    var box = document.querySelector('.now'), inner = document.querySelector('.now-in');
    var W = box.clientWidth, H = box.clientHeight;
    if (!W || !H) return;
    var lo = 8, hi = Math.min(H * .6, W * .35, 260);
    for (var i = 0; i < 14; i++) {
      var mid = (lo + hi) / 2;
      inner.style.setProperty('--now', mid + 'px');
      if (inner.scrollHeight <= H && inner.scrollWidth <= W) lo = mid; else hi = mid;
    }
    inner.style.setProperty('--now', Math.floor(lo) + 'px');
  }

  function fitDays() {
    var box = $('days'), rows = box.children;
    for (var i = 0; i < rows.length; i++) rows[i].style.display = '';
    if (!box.clientHeight) return;
    for (var j = rows.length - 1; j > 2 && box.scrollHeight > box.clientHeight + 1; j--) rows[j].style.display = 'none';
  }

  // Temperaturkurve unter den Stunden
  function drawChart(t) {
    var svg = $('chart');
    if (t.length < 2) { svg.innerHTML = ''; return; }
    var W = 1000, H = 100, lo = Math.min.apply(null, t), hi = Math.max.apply(null, t), sp = Math.max(1, hi - lo);
    svg.setAttribute('viewBox', '0 0 ' + W + ' ' + H);
    var step = W / t.length;
    var pts = t.map(function (v, i) { return [step * (i + .5), 12 + (1 - (v - lo) / sp) * (H - 24)]; });
    var d = 'M' + pts[0][0] + ' ' + pts[0][1];
    for (var i = 1; i < pts.length; i++) {
      var p0 = pts[i - 1], p1 = pts[i], mx = (p0[0] + p1[0]) / 2;
      d += ' C' + mx + ' ' + p0[1] + ' ' + mx + ' ' + p1[1] + ' ' + p1[0] + ' ' + p1[1];
    }
    var area = d + ' L' + pts[pts.length - 1][0] + ' ' + H + ' L' + pts[0][0] + ' ' + H + 'Z';
    svg.innerHTML = '<defs><linearGradient id="gArea" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="var(--accent-color)" stop-opacity=".35"/><stop offset="1" stop-color="var(--accent-color)" stop-opacity="0"/></linearGradient></defs>' +
      '<path d="' + area + '" fill="url(#gArea)"/><path d="' + d + '" fill="none" stroke="var(--accent-color)" stroke-width="3" vector-effect="non-scaling-stroke"/>';
  }

  window.addEventListener('resize', function () { if (data) render(); });
})();
