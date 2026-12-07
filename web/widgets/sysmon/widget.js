// System-Monitor: Messwerte kommen jede Sekunde vom Host (Deck.onHost, data.sysmon; Messung in SystemMonitor.cs).
(function () {
  'use strict';

  const HISTORY = 60;          // Sekunden Verlauf
  const grid = document.getElementById('grid');
  const hist = { cpu: [], gpu: [], ram: [], down: [], up: [] };
  let data = null;
  let panels = [];             // sichtbare Bereiche in Reihenfolge
  let built = '';

  const nf1 = new Intl.NumberFormat('de-DE', { maximumFractionDigits: 1, minimumFractionDigits: 1 });
  const nf0 = new Intl.NumberFormat('de-DE', { maximumFractionDigits: 0 });
  const esc = (s) => String(s ?? '').replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));

  // ---------------------------------------------------------------- Einstellungen

  Deck.onSettings(() => {
    document.documentElement.style.setProperty('--warn-color', Deck.get('warnColor', '#ff5d5d'));
    document.body.classList.toggle('no-history', !Deck.bool('showHistory', true));
    document.body.classList.toggle('no-cores', !Deck.bool('showCores', true));
    built = '';   // Aufbau neu (Bereiche ein/aus)
    render();
  });

  Deck.onHost((d) => {
    if (!d || !d.sysmon || d.sysmon.starting) return;
    data = d.sysmon;
    push(hist.cpu, data.cpu?.load);
    push(hist.gpu, data.gpu?.load);
    push(hist.ram, data.ram?.total ? data.ram.used / data.ram.total * 100 : null);
    push(hist.down, data.net?.down);
    push(hist.up, data.net?.up);
    document.body.classList.add('ready');
    render();
  });

  function push(arr, v) {
    arr.push(typeof v === 'number' ? v : null);
    if (arr.length > HISTORY) arr.shift();
  }

  // ---------------------------------------------------------------- Aufteilung

  /** Raster, in dem die Bereiche am groessten werden (leicht breite Felder bevorzugt). */
  function fitGrid(n) {
    const W = grid.clientWidth || innerWidth, H = grid.clientHeight || innerHeight;
    let best = { cols: 1, rows: n, score: -1 };
    for (let cols = 1; cols <= n; cols++) {
      const rows = Math.ceil(n / cols);
      const score = Math.min(W / cols / 1.2, H / rows) - (cols * rows - n) * 0.5;   // leere Felder leicht bestrafen
      if (score > best.score) best = { cols, rows, score };
    }
    grid.style.setProperty('--cols', best.cols);
    grid.style.setProperty('--rows', best.rows);
  }
  new ResizeObserver(() => fitGrid(Math.max(1, panels.length))).observe(grid);

  // ---------------------------------------------------------------- Aufbau

  function wanted() {
    const list = [];
    if (Deck.bool('showCpu', true)) list.push('cpu');
    if (Deck.bool('showGpu', true) && (!data || data.gpu)) list.push('gpu');   // ohne GPU-Werte kein leerer Bereich
    if (Deck.bool('showRam', true)) list.push('ram');
    if (Deck.bool('showNet', true)) list.push('net');
    if (Deck.bool('showDisks', false)) list.push('disks');
    return list;
  }

  const GAUGE = '<div class="gauge"><svg viewBox="0 0 100 100"><circle class="track" cx="50" cy="50" r="44"/>' +
    '<circle class="val" cx="50" cy="50" r="44" pathLength="100" stroke-dasharray="100" stroke-dashoffset="100"/></svg>' +
    '<div class="num"><span><b>–</b><small>%</small></span></div></div>';
  const HIST = '<svg class="hist" viewBox="0 0 100 100" preserveAspectRatio="none"><path class="area"/><path class="line"/><path class="line2"/></svg>';

  const TEMPLATES = {
    cpu: () => `${HIST}<div class="head"><span class="label">CPU</span><span class="name"></span></div>
      <div class="body">${GAUGE}<div class="facts"></div></div><div class="cores"></div>`,
    gpu: () => `${HIST}<div class="head"><span class="label">GPU</span><span class="name"></span></div>
      <div class="body">${GAUGE}<div class="facts"></div></div>`,
    ram: () => `${HIST}<div class="head"><span class="label">RAM</span><span class="name"></span></div>
      <div class="body">${GAUGE}<div class="facts"></div></div>`,
    net: () => `${HIST}<div class="head"><span class="label">Netzwerk</span></div>
      <div class="rates"><div class="rate down"><span>Download</span><b>–</b></div><div class="rate up"><span>Upload</span><b>–</b></div></div>`,
    disks: () => `<div class="head"><span class="label">Laufwerke</span></div><div class="disks"></div>`,
  };

  function build(list) {
    grid.innerHTML = list.map((k) => `<section class="panel" data-k="${k}">${TEMPLATES[k]()}</section>`).join('');
    panels = list;
    fitGrid(list.length);
  }

  // ---------------------------------------------------------------- Anzeige

  function render() {
    const list = wanted();
    const key = list.join(',');
    if (key !== built) { built = key; build(list); }
    if (!data) return;
    const warnLoad = Deck.num('warnLoad', 90, 50, 100);
    for (const el of grid.children) {
      const k = el.dataset.k;
      if (k === 'cpu') cpu(el, warnLoad);
      else if (k === 'gpu') gpu(el, warnLoad);
      else if (k === 'ram') ram(el, warnLoad);
      else if (k === 'net') net(el);
      else if (k === 'disks') disks(el);
    }
  }

  function gauge(el, pct, warnLoad) {
    const g = el.querySelector('.gauge');
    const v = typeof pct === 'number' ? Math.max(0, Math.min(100, pct)) : 0;
    g.querySelector('.val').setAttribute('stroke-dashoffset', String(100 - v));
    g.querySelector('b').textContent = typeof pct === 'number' ? nf0.format(pct) : '–';
    g.classList.toggle('warn', v >= warnLoad);
  }

  function facts(el, list) {
    el.querySelector('.facts').innerHTML = list.filter((f) => f && f[1] != null)
      .map(([label, value, warn]) => `<div class="fact${warn ? ' warn' : ''}"><span>${esc(label)}</span><b>${esc(value)}</b></div>`).join('');
  }

  function cpu(el, warnLoad) {
    const c = data.cpu || {};
    el.querySelector('.name').textContent = shortName(c.name);
    gauge(el, c.load, warnLoad);
    facts(el, [
      ['Takt', c.mhz ? nf1.format(c.mhz / 1000) + ' GHz' : null],
      ['Threads', c.threads],
      ['Laufzeit', uptime(data.uptime)],
    ]);
    const cores = el.querySelector('.cores');
    const list = c.cores || [];
    if (cores.childElementCount !== list.length) cores.innerHTML = '<i></i>'.repeat(list.length);
    list.forEach((v, i) => {
      cores.children[i].style.setProperty('--v', v);
      cores.children[i].classList.toggle('warn', v >= warnLoad);
    });
    graph(el, hist.cpu, 100);
  }

  function gpu(el, warnLoad) {
    const g = data.gpu;
    if (!g) return;
    el.querySelector('.name').textContent = shortName(g.name);
    gauge(el, g.load, warnLoad);
    const warnTemp = Deck.num('warnTemp', 83, 60, 95);
    facts(el, [
      ['Temperatur', g.temp != null ? g.temp + ' °C' : null, g.temp >= warnTemp],
      ['Leistung', g.power != null ? g.power + ' W' : null],
      ['Speicher', g.memUsed != null ? gb(g.memUsed) + (g.memTotal ? ' / ' + gb(g.memTotal) : '') + ' GB' : null],
      ['Takt', g.mhz != null ? nf0.format(g.mhz) + ' MHz' : null],
      ['Lüfter', g.fan != null ? g.fan + ' %' : null],
    ]);
    graph(el, hist.gpu, 100);
  }

  function ram(el, warnLoad) {
    const r = data.ram || {};
    const pct = r.total ? r.used / r.total * 100 : null;
    el.querySelector('.name').textContent = r.total ? gb(r.total) + ' GB' : '';
    gauge(el, pct, warnLoad);
    facts(el, [
      ['Belegt', r.used != null ? gb(r.used) + ' GB' : null],
      ['Frei', r.total ? gb(r.total - r.used) + ' GB' : null],
    ]);
    graph(el, hist.ram, 100);
  }

  function net(el) {
    const n = data.net || {};
    const [down, up] = el.querySelectorAll('.rate b');
    down.innerHTML = rate(n.down);
    up.innerHTML = rate(n.up);
    // Gemeinsame Skala fuer beide Linien, mindestens 1 Mbit/s, damit Ruhe nicht wie Volllast aussieht
    const max = Math.max(125000, ...hist.down.filter(Number.isFinite), ...hist.up.filter(Number.isFinite));
    graph(el, hist.down, max, hist.up);
  }

  function disks(el) {
    const warnLoad = Deck.num('warnLoad', 90, 50, 100);
    el.querySelector('.disks').innerHTML = (data.disks || []).map((d) => {
      const pct = d.total ? d.used / d.total * 100 : 0;
      return `<div class="disk${pct >= warnLoad ? ' warn' : ''}"><div class="top"><span>${esc(d.name)} ${esc(d.label || '')}</span>` +
        `<b>${gb(d.total - d.used, 0)} GB frei</b></div><div class="bar"><i style="--v:${pct.toFixed(1)}"></i></div></div>`;
    }).join('');
  }

  /** Flaeche (und optional zweite Linie) ueber die letzte Minute; x laeuft von rechts (jetzt) nach links. */
  function graph(el, values, max, second) {
    const svg = el.querySelector('.hist');
    if (!svg) return;
    const pts = (arr) => {
      const out = [];
      const off = HISTORY - arr.length;
      arr.forEach((v, i) => {
        if (v == null) return;
        const x = (off + i) / (HISTORY - 1) * 100;
        const y = 100 - Math.max(0, Math.min(1, v / max)) * 96;
        out.push(x.toFixed(2) + ',' + y.toFixed(2));
      });
      return out;
    };
    const p = pts(values);
    const [area, line, line2] = svg.querySelectorAll('path');
    if (p.length < 2) { area.removeAttribute('d'); line.removeAttribute('d'); line2.removeAttribute('d'); return; }
    line.setAttribute('d', 'M' + p.join('L'));
    area.setAttribute('d', 'M' + p[0].split(',')[0] + ',100L' + p.join('L') + 'L' + p[p.length - 1].split(',')[0] + ',100Z');
    const q = second ? pts(second) : [];
    if (q.length >= 2) line2.setAttribute('d', 'M' + q.join('L')); else line2.removeAttribute('d');
  }

  // ---------------------------------------------------------------- Formate

  /** Bytes -> GB wie im Task-Manager (1024er-Einheiten). */
  function gb(bytes, digits = 1) {
    const v = bytes / 1073741824;
    return digits ? nf1.format(v) : nf0.format(v);
  }

  function rate(bytesPerSec) {
    if (typeof bytesPerSec !== 'number') return '–';
    if (Deck.get('netUnit', 'bit') === 'byte') {
      const kb = bytesPerSec / 1024;
      return kb >= 1024 ? nf1.format(kb / 1024) + '<small>MB/s</small>' : nf0.format(kb) + '<small>KB/s</small>';
    }
    const mbit = bytesPerSec * 8 / 1e6;
    return (mbit >= 10 ? nf0.format(mbit) : nf1.format(mbit)) + '<small>Mbit/s</small>';
  }

  function uptime(sec) {
    if (typeof sec !== 'number') return null;
    const d = Math.floor(sec / 86400), h = Math.floor(sec % 86400 / 3600), m = Math.floor(sec % 3600 / 60);
    return d ? `${d} T ${h} h` : h ? `${h} h ${m} min` : `${m} min`;
  }

  /** "13th Gen Intel(R) Core(TM) i7-13700KF" -> "Core i7-13700KF", "NVIDIA GeForce RTX 3070 Ti" -> "GeForce RTX 3070 Ti". */
  function shortName(name) {
    return String(name || '')
      .replace(/\((R|TM|C)\)/gi, '')
      .replace(/\b\d+(st|nd|rd|th) Gen\b/i, '')
      .replace(/\b(Intel|AMD|NVIDIA)\b/gi, '')
      .replace(/\bCPU\b|\bProcessor\b|@.*$|with Radeon.*$|\d+-Core/gi, '')
      .replace(/\s+/g, ' ').trim();
  }
})();
