// Kalender: Termine kommen vom Host (Deck.onHost, data.calendar; Konten und Abgleich in CalendarService.cs).
// Gestaltung nach docs/DESIGN.md: breit = Monat neben der Liste, sonst Liste und Monat als zwei Seiten.
(function () {
  'use strict';

  const $ = (id) => document.getElementById(id);
  const esc = (s) => String(s ?? '').replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const REFRESH_MS = 5 * 60 * 1000;
  const DAY = 86400000;

  const fmtTime = new Intl.DateTimeFormat('de-DE', { hour: '2-digit', minute: '2-digit' });
  const fmtWeekday = new Intl.DateTimeFormat('de-DE', { weekday: 'long' });
  const fmtDate = new Intl.DateTimeFormat('de-DE', { day: 'numeric', month: 'long', year: 'numeric' });
  const fmtShort = new Intl.DateTimeFormat('de-DE', { weekday: 'short', day: 'numeric', month: 'short' });
  const fmtMonth = new Intl.DateTimeFormat('de-DE', { month: 'long', year: 'numeric' });

  let data = null;          // letzter Zustand vom Host
  let events = [];          // aufbereitet: { ...e, s: Date, e: Date, color, calName }
  let monthOffset = 0;      // 0 = aktueller Monat
  let refreshTimer = null;

  // ---------------------------------------------------------------- Daten

  /** "2026-12-07" (ganztaegig, lokal) oder "2026-12-07T15:00:00" (Ortszeit). */
  function parse(s) {
    const m = /^(\d{4})-(\d{2})-(\d{2})(?:T(\d{2}):(\d{2}):(\d{2}))?/.exec(s || '');
    return m ? new Date(+m[1], m[2] - 1, +m[3], +(m[4] || 0), +(m[5] || 0), +(m[6] || 0)) : null;
  }

  const dayStart = (d) => new Date(d.getFullYear(), d.getMonth(), d.getDate());
  const addDays = (d, n) => new Date(d.getFullYear(), d.getMonth(), d.getDate() + n);
  const sameDay = (a, b) => a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();

  function prepare() {
    const hidden = Deck.get('calendars', []);
    const cals = {};
    for (const c of data?.calendars || []) cals[c.id] = c;
    events = (data?.events || [])
      .filter((e) => !(Array.isArray(hidden) && hidden.includes(e.cal)) && cals[e.cal])
      .map((e) => ({ ...e, s: parse(e.start), e: parse(e.end), color: cals[e.cal].color, calName: cals[e.cal].name }))
      .filter((e) => e.s && e.e);
  }

  /** Termine, die den Tag [d, d+1) beruehren. */
  function eventsOn(d) {
    const a = dayStart(d), b = addDays(a, 1);
    return events.filter((e) => e.e > a && e.s < b || +e.s === +e.e && e.s >= a && e.s < b);
  }

  // ---------------------------------------------------------------- Liste

  /** Uhrzeiten eines Termins an einem Tag, null = ganztägig. */
  function timeLabel(e, day) {
    if (e.allDay) return null;
    const startsToday = sameDay(e.s, day), endsToday = e.e <= addDays(day, 1);
    if (startsToday && endsToday) return [fmtTime.format(e.s), +e.e > +e.s ? fmtTime.format(e.e) : ''];
    if (startsToday) return [fmtTime.format(e.s), '→'];
    if (endsToday) return ['bis', fmtTime.format(e.e)];
    return null;
  }

  /** Zeile eines Termins. Ganztägig ohne Zeitspalte: der Titel bekommt die ganze Breite, der Hinweis steht darunter. */
  function eventRow(e, day, { loc, running = false, tag = '' }) {
    const time = timeLabel(e, day);
    const info = [time ? '' : 'ganztägig', loc && e.location || ''].filter(Boolean).join(' · ');
    return `<button class="ev${running ? ' running' : ''}" data-ev="${events.indexOf(e)}" style="--c:${esc(e.color)}">` +
      (time ? `<span class="t"><b>${esc(time[0])}</b><small>${esc(time[1])}</small></span>` : '') +
      `<span class="x"><b>${esc(e.title)}</b>${tag}${info ? `<small>${esc(info)}</small>` : ''}</span></button>`;
  }

  function relative(e, now) {
    if (e.allDay) return '';
    if (e.s <= now && e.e > now) return '<span class="tag now">jetzt</span>';
    const min = Math.round((e.s - now) / 60000);
    if (min > 0 && min <= 90) return `<span class="tag">in ${min} min</span>`;
    return '';
  }

  function renderList() {
    const now = new Date(), today = dayStart(now);
    const days = Deck.num('days', 14, 1, 60);
    const hidePast = Deck.bool('hidePast', true);
    const loc = Deck.bool('showLocation', true);
    $('todayDay').textContent = fmtWeekday.format(now);
    $('todayDate').textContent = fmtDate.format(now);

    let html = '';
    for (let i = 0; i < days; i++) {
      const d = addDays(today, i);
      let list = eventsOn(d);
      if (i === 0 && hidePast) list = list.filter((e) => e.allDay || e.e > now || +e.s === +e.e && e.s >= now);
      if (!list.length && i > 0) continue;
      const head = i === 0 ? 'Heute' : i === 1 ? 'Morgen' : fmtShort.format(d);
      html += `<div class="day${i === 0 ? ' is-today' : ''}"><h3>${esc(head)}</h3>`;
      if (!list.length) html += '<p class="none">Keine Termine mehr</p>';
      for (const e of list) {
        const running = !e.allDay && e.s <= now && e.e > now;
        html += eventRow(e, d, { loc, running, tag: relative(e, now) });
      }
      html += '</div>';
    }
    if (!events.some((e) => e.e > now)) html += '<p class="none">Keine weiteren Termine</p>';
    $('list').innerHTML = html;

    const errs = data?.errors || [];
    const sync = $('sync');
    sync.textContent = errs.length ? '⚠ Abgleich fehlgeschlagen' : data?.syncing ? 'Gleiche ab …' : '';
    sync.title = errs.join('\n');
    sync.classList.toggle('err', errs.length > 0);
    $('btnReload').classList.toggle('busy', !!data?.syncing);
  }

  // ---------------------------------------------------------------- Monat

  function renderMonth() {
    const now = new Date();
    const first = new Date(now.getFullYear(), now.getMonth() + monthOffset, 1);
    $('mTitle').textContent = fmtMonth.format(first);
    // Daten reichen vom Wochenbeginn vor diesem Monat bis drei Monate voraus (CalendarService.Window)
    $('mPrev').disabled = monthOffset <= 0;
    $('mNext').disabled = monthOffset >= 2;
    const start = addDays(first, -((first.getDay() + 6) % 7));   // Montag
    let html = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'].map((w) => `<i class="wd">${w}</i>`).join('');
    for (let i = 0; i < 42; i++) {
      const d = addDays(start, i);
      const list = eventsOn(d);
      const colors = [...new Set(list.map((e) => e.color))].slice(0, 3);
      const cls = ['d', d.getMonth() !== first.getMonth() ? 'out' : '', sameDay(d, now) ? 'today' : '', list.length ? 'has' : ''].filter(Boolean).join(' ');
      html += `<button class="${cls}" data-day="${+d}"><span>${d.getDate()}</span><em>${colors.map((c) => `<i style="background:${esc(c)}"></i>`).join('')}</em></button>`;
    }
    $('mGrid').innerHTML = html;
  }

  // ---------------------------------------------------------------- Details

  function openSheet(title, body) {
    $('sheetTitle').textContent = title;
    $('sheetBody').innerHTML = body;
    $('sheetBody').scrollTop = 0;
    $('sheet').hidden = false;
  }

  function eventDetail(e) {
    const range = e.allDay
      ? (+e.e - +e.s > DAY ? `${fmtShort.format(e.s)} – ${fmtShort.format(addDays(e.e, -1))}` : `${fmtShort.format(e.s)}, ganztägig`)
      : sameDay(e.s, e.e) || +e.e === +e.s
        ? `${fmtShort.format(e.s)}, ${fmtTime.format(e.s)}${+e.e > +e.s ? ' – ' + fmtTime.format(e.e) : ''}`
        : `${fmtShort.format(e.s)} ${fmtTime.format(e.s)} – ${fmtShort.format(e.e)} ${fmtTime.format(e.e)}`;
    return `<div class="detail" style="--c:${esc(e.color)}"><p class="when">${esc(range)}</p>` +
      `<p class="cal"><i></i>${esc(e.calName)}</p>` +
      (e.location ? `<p class="where">${esc(e.location)}</p>` : '') +
      (e.description ? `<p class="desc">${esc(e.description)}</p>` : '') + '</div>';
  }

  function dayDetail(d) {
    const list = eventsOn(d);
    if (!list.length) return '<p class="none">Keine Termine</p>';
    return list.map((e) => eventRow(e, d, { loc: true })).join('');
  }

  document.body.addEventListener('click', (ev) => {
    const t = ev.target;
    const evBtn = t.closest('[data-ev]');
    if (evBtn) {
      const e = events[+evBtn.dataset.ev];
      if (e) openSheet(e.title, eventDetail(e));
    } else if (t.closest('[data-day]')) {
      const d = new Date(+t.closest('[data-day]').dataset.day);
      openSheet(fmtShort.format(d), dayDetail(d));
    } else if (t.closest('#sheetClose')) {
      $('sheet').hidden = true;
    } else if (t.closest('#mPrev')) { monthOffset = Math.max(0, monthOffset - 1); renderMonth(); }
    else if (t.closest('#btnReload')) refresh(true);
    else if (t.closest('#mNext')) { monthOffset = Math.min(2, monthOffset + 1); renderMonth(); }
    // Fokus nicht auf Knoepfen lassen (docs/DESIGN.md, "Interaction")
    if (document.activeElement && document.activeElement !== document.body) document.activeElement.blur();
  });

  // ---------------------------------------------------------------- Aufteilung

  const pager = $('pager');
  const pagerCtl = Deck.pager(pager, { pages: () => [$('pgMain'), $('pgMonth')].filter((p) => !p.hidden) });

  /** Breit: Monat neben der Liste. Sonst: Monat als zweite Seite (wenn eingeschaltet und genug Hoehe). */
  function layout() {
    const W = innerWidth, H = innerHeight, month = $('month');
    const showMonth = Deck.bool('showMonth', true);
    const wide = showMonth && W >= 640 && W / H >= 1.35;
    const paged = showMonth && !wide && H >= 240;
    if (wide && month.parentNode !== $('pgMain')) $('pgMain').prepend(month);
    if (paged && month.parentNode !== $('pgMonth')) $('pgMonth').append(month);
    month.hidden = !wide && !paged;
    $('pgMonth').hidden = !paged;
    document.body.classList.toggle('wide', wide);
    document.body.classList.toggle('paged', paged);
    pagerCtl.update();
  }

  // ---------------------------------------------------------------- Ablauf

  function render() {
    layout();
    const st = data;
    const msg = !st ? 'Lade Kalender …'
      : !st.accounts ? 'Noch kein Kalender verbunden.\nIn den Einstellungen dieses Widget wählen und „Kalender verbinden“.'
      : !st.updated && st.syncing ? 'Lade Kalender …' : '';
    $('msg').textContent = msg;
    document.body.classList.toggle('state-msg', !!msg);
    if (msg) return;
    prepare();
    renderList();
    renderMonth();
  }

  /** force: Knopf in der Kachel, gleicht ohne die Minutensperre des Hosts ab. */
  function refresh(force) { Deck.request({ type: 'calendarRefresh', force: force === true }); }

  Deck.onSettings(() => {
    if (!refreshTimer) {
      refresh();
      refreshTimer = setInterval(refresh, REFRESH_MS);
    }
    render();
  });

  Deck.onHost((d) => {
    if (!d || !d.calendar) return;
    data = d.calendar;
    render();
  });

  // Uhrzeiten ("jetzt", "in 5 min") und Tageswechsel
  setInterval(() => { if (data) render(); }, 30000);
  new ResizeObserver(() => layout()).observe(document.body);
})();
