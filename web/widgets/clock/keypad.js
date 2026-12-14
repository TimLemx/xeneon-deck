// Ziffernblock des Timers: Ziffern ruecken wie an der Mikrowelle von rechts nach (1 3 0 = 01:30, 1 0 0 0 0 = 1:00:00).
const DIGITS = 6;          // hh mm ss
const COLUMNS = [3, 4, 6]; // moegliche Aufteilungen der 12 Tasten

const px = v => parseFloat(v) || 0;

/** root: Element mit .tpad-head (.tpad-time, .tpad-cancel) und .tpad-keys; onStart(sekunden) beim Druck auf Start. */
export function createKeypad(root, onStart) {
  const page = root.parentElement;
  const keys = root.querySelector('.tpad-keys'), time = root.querySelector('.tpad-time');
  const start = root.querySelector('[data-key=start]');
  let typed = '';

  function seconds() {
    const d = typed.padStart(DIGITS, '0');
    return +d.slice(0, 2) * 3600 + +d.slice(2, 4) * 60 + +d.slice(4);
  }

  /** Aufteilung mit den groessten Tasten (Kopf oben oder links); null, wenn keine die Mindestgroesse erreicht. */
  function layout() {
    const cs = getComputedStyle(root), gap = px(getComputedStyle(keys).columnGap), touch = px(cs.getPropertyValue('--deck-touch'));
    const w = root.clientWidth - px(cs.paddingLeft) - px(cs.paddingRight);
    const h = root.clientHeight - px(cs.paddingTop) - px(cs.paddingBottom);
    let best = null;
    for (const cols of COLUMNS) {
      for (const side of [false, true]) {
        const rows = 12 / cols;
        const headW = side ? Math.min(420, Math.max(150, w * .34)) : 0, headH = side ? h : Math.max(touch, h * .16);
        const kh = ((side ? h : h - headH - gap) - gap * (rows - 1)) / rows;
        const kw = Math.min(kh * 1.9, ((side ? w - headW - gap : w) - gap * (cols - 1)) / cols);
        const size = Math.min(kw, kh);
        if (size >= touch && (!best || size > best.size)) best = { size, cols, side, kw, kh, headH, headW: headW || kw * cols + gap * (cols - 1), touch, gap };
      }
    }
    return best;
  }

  function paint() {
    const l = layout();
    if (!l) { close(); return; }
    const d = typed.padStart(DIGITS, '0');
    const text = (typed.length > 4 ? d.slice(0, 2) + ':' : '') + d.slice(2, 4) + ':' + d.slice(4);
    time.textContent = text;
    time.classList.toggle('empty', !typed);
    start.disabled = seconds() === 0;

    root.classList.toggle('side', l.side);
    const room = l.side ? l.headW : l.headW - l.touch - l.gap;
    const set = (name, v) => root.style.setProperty(name, v);
    set('--cols', l.cols);
    set('--kw', l.kw + 'px');
    set('--kh', l.kh + 'px');
    set('--head-w', l.headW + 'px');
    set('--head-h', l.headH + 'px');
    set('--time', Math.min(l.headH * (l.side ? .3 : .85), room / (text.length * .56)) + 'px');
  }

  function open() {
    if (!layout()) return;
    typed = '';
    page.classList.add('entering');
    paint();
  }
  function close() { page.classList.remove('entering'); }

  root.querySelector('.tpad-cancel').addEventListener('click', close);
  keys.addEventListener('click', e => {
    const key = e.target.closest('[data-key]')?.dataset.key;
    if (!key) return;
    if (key === 'start') { close(); onStart(seconds()); return; }
    if (key === 'back') typed = typed.slice(0, -1);
    else if (typed.length < DIGITS && (typed || key !== '0')) typed += key;
    paint();
  });
  window.addEventListener('resize', () => { if (page.classList.contains('entering')) paint(); });

  return { open, close, fits: () => !!layout() };
}
