// Cover mit Ueberblendung und die Akzentfarbe aus dem Cover.
import { S, cfg } from './state.js';
import { el, body } from './ui.js';

export function setCover(url) {
  S.coverUrl = url;
  if (!url) {
    body.classList.remove('has-cover');
    el.cover.forEach(function (c) { c.classList.remove('show'); });
    el.bg.forEach(function (b) { b.classList.remove('show'); });
    document.documentElement.style.removeProperty('--dyn-accent');
    return;
  }
  var nextIdx = 1 - S.coverIdx;
  var img = el.cover[nextIdx];
  img.onload = function () {
    if (S.coverUrl !== url) return;
    body.classList.add('has-cover');
    el.cover[nextIdx].classList.add('show');
    el.cover[S.coverIdx].classList.remove('show');
    el.bg[nextIdx].style.backgroundImage = 'url("' + url + '")';
    el.bg[nextIdx].classList.add('show');
    el.bg[S.coverIdx].classList.remove('show');
    S.coverIdx = nextIdx;
  };
  img.src = url;
  if (cfg.dyn) extractAccent(url);
}

export function extractAccent(url) {
  var im = new Image();
  im.crossOrigin = 'anonymous';
  im.onload = function () {
    if (S.coverUrl !== url || !cfg.dyn) return;
    try {
      var n = 40, cv = document.createElement('canvas');
      cv.width = n; cv.height = n;
      var cx = cv.getContext('2d', { willReadFrequently: true });
      cx.drawImage(im, 0, 0, n, n);
      var d = cx.getImageData(0, 0, n, n).data;
      var buckets = [];
      for (var b = 0; b < 12; b++) buckets.push({ w: 0, r: 0, g: 0, b: 0 });
      for (var i = 0; i < d.length; i += 4) {
        var hsl = rgbToHsl(d[i], d[i + 1], d[i + 2]);
        var score = hsl[1] * (1 - Math.abs(hsl[2] - .5) * 1.7);
        if (score <= 0.05) continue;
        score *= score;
        var k = Math.floor(hsl[0] * 12) % 12;
        buckets[k].w += score; buckets[k].r += d[i] * score; buckets[k].g += d[i + 1] * score; buckets[k].b += d[i + 2] * score;
      }
      var top = buckets.reduce(function (a, c) { return c.w > a.w ? c : a; });
      var root = document.documentElement.style;
      if (top.w < 2) { root.removeProperty('--dyn-accent'); return; }
      var c = rgbToHsl(top.r / top.w, top.g / top.w, top.b / top.w);
      var s = Math.max(.5, Math.min(.9, c[1] * 1.15));
      var l = Math.max(.56, Math.min(.72, c[2]));
      root.setProperty('--dyn-accent', 'hsl(' + Math.round(c[0] * 360) + ' ' + Math.round(s * 100) + '% ' + Math.round(l * 100) + '%)');
    } catch (e) {
      document.documentElement.style.removeProperty('--dyn-accent'); // CORS: Fallback auf Akzentfarbe
    }
  };
  im.src = url;
}

function rgbToHsl(r, g, b) {
  r /= 255; g /= 255; b /= 255;
  var max = Math.max(r, g, b), min = Math.min(r, g, b), h = 0, s = 0, l = (max + min) / 2;
  if (max !== min) {
    var d = max - min;
    s = l > .5 ? d / (2 - max - min) : d / (max + min);
    if (max === r) h = (g - b) / d + (g < b ? 6 : 0);
    else if (max === g) h = (b - r) / d + 2;
    else h = (r - g) / d + 4;
    h /= 6;
  }
  return [h, s, l];
}
