/*
 * Xeneon Deck – Hintergrund der Shell: Windows-Hintergrundbild (mit dessen Anordnung) oder Farbe,
 * Abdunkeln und Weichzeichnen, dazu die Deckkraft, ab der Schrift darauf lesbar ist (DeckShellBackground(api)).
 */
(function () {
  'use strict';

  window.DeckShellBackground = function (api) {
    var bgImg = document.getElementById('bgImg');
    var bgDim = document.getElementById('bgDim');
    var loadedUrl = null;

    function render() {
      var cfg = api.state.config, wp = api.state.wallpaper;
      var mode = cfg.backgroundMode || 'wallpaper';
      var color = cfg.background || '#000000';
      var useImage = mode === 'wallpaper' && wp && wp.url;

      document.body.style.background = mode === 'wallpaper' && wp ? (wp.color || color) : color;
      bgDim.style.opacity = String(Math.max(0, Math.min(90, Number(cfg.backgroundDim) || 0)) / 100);

      if (!useImage) { bgImg.classList.remove('show'); return; }

      var blur = Math.max(0, Number(cfg.backgroundBlur) || 0);
      bgImg.style.filter = blur ? 'blur(' + blur + 'px)' : '';
      bgImg.style.inset = blur ? (-blur * 2) + 'px' : '0';
      layoutWallpaper(wp, blur * 2);

      if (loadedUrl !== wp.url) {
        // Erst zeigen, wenn das Bild geladen ist (kein Aufblitzen)
        var url = wp.url, probe = new Image();
        probe.onload = function () {
          if (api.state.wallpaper && api.state.wallpaper.url === url) {
            loadedUrl = url;
            bgImg.style.backgroundImage = 'url("' + url + '")';
            bgImg.classList.add('show');
          }
        };
        probe.onerror = function () { bgImg.classList.remove('show'); };
        probe.src = url;
      } else {
        bgImg.classList.add('show');
      }
    }

    // Windows-Anordnungen nachbilden: Füllen, Anpassen, Strecken, Kacheln, Zentriert, Über mehrere Bildschirme.
    function layoutWallpaper(wp, pad) {
      var st = bgImg.style, k = api.scale();
      st.backgroundRepeat = 'no-repeat';
      st.backgroundPosition = 'center';
      switch (wp.position) {
        case 'fit': st.backgroundSize = 'contain'; break;
        case 'stretch': st.backgroundSize = '100% 100%'; break;
        case 'center': st.backgroundSize = (wp.imgW * k) + 'px ' + (wp.imgH * k) + 'px'; break;
        case 'tile':
          st.backgroundSize = (wp.imgW * k) + 'px ' + (wp.imgH * k) + 'px';
          st.backgroundRepeat = 'repeat';
          st.backgroundPosition = pad + 'px ' + pad + 'px';
          break;
        case 'span':
          if (wp.imgW && wp.imgH && wp.virtual && wp.edge) {
            var V = wp.virtual, E = wp.edge;
            var s = Math.max(V.w / wp.imgW, V.h / wp.imgH);
            var dw = wp.imgW * s, dh = wp.imgH * s;
            var ox = (V.w - dw) / 2 - (E.x - V.x), oy = (V.h - dh) / 2 - (E.y - V.y);
            st.backgroundSize = (dw * k) + 'px ' + (dh * k) + 'px';
            st.backgroundPosition = (ox * k + pad) + 'px ' + (oy * k + pad) + 'px';
            break;
          }
          st.backgroundSize = 'cover';
          break;
        default: st.backgroundSize = 'cover';
      }
    }

    // ---------------------------------------------------------------- Lesbarkeit
    // Regel und Grenzwert: docs/DESIGN.md#colours-and-background

    var MIN_CONTRAST = 4.5, MUTED = .58, SURFACE = .08;   // Anteile wie --deck-muted und --deck-surface (widget.css)
    var SAMPLES = 8;
    var lumaData = null, lumaSrc = null;

    function rgb(hex) {
      var m = /^#([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(String(hex || ''));
      return m ? [parseInt(m[1], 16), parseInt(m[2], 16), parseInt(m[3], 16)] : null;
    }
    function mix(a, b, part) { return a.map(function (v, i) { return v * part + b[i] * (1 - part); }); }
    function luminance(c) {
      var l = c.map(function (v) { v /= 255; return v <= .04045 ? v / 12.92 : Math.pow((v + .055) / 1.055, 2.4); });
      return .2126 * l[0] + .7152 * l[1] + .0722 * l[2];
    }
    function contrast(a, b) {
      var x = luminance(a), y = luminance(b);
      return (Math.max(x, y) + .05) / (Math.min(x, y) + .05);
    }
    function grey(c) { return .2126 * c[0] + .7152 * c[1] + .0722 * c[2]; }

    /** Lage des Bildes in Edge-Pixeln, gleiche Anordnungen wie layoutWallpaper. */
    function imageRect(wp) {
      var W = api.state.canvas.width, H = api.state.canvas.height, s;
      if (wp.position === 'stretch') return { x: 0, y: 0, w: W, h: H };
      if (wp.position === 'tile') return { x: 0, y: 0, w: wp.imgW, h: wp.imgH, repeat: true };
      if (wp.position === 'span' && wp.virtual && wp.edge) {
        var V = wp.virtual, E = wp.edge;
        s = Math.max(V.w / wp.imgW, V.h / wp.imgH);
        return { x: (V.w - wp.imgW * s) / 2 - (E.x - V.x), y: (V.h - wp.imgH * s) / 2 - (E.y - V.y), w: wp.imgW * s, h: wp.imgH * s };
      }
      s = wp.position === 'center' ? 1 : (wp.position === 'fit' ? Math.min : Math.max)(W / wp.imgW, H / wp.imgH);
      return { x: (W - wp.imgW * s) / 2, y: (H - wp.imgH * s) / 2, w: wp.imgW * s, h: wp.imgH * s };
    }

    /** Dunkelste und hellste Stelle (0–255) unter einer Kachel, ohne Ausreisser. null = unbekannt. */
    function rangeUnder(w) {
      var cfg = api.state.config, wp = api.state.wallpaper;
      var wallpaper = (cfg.backgroundMode || 'wallpaper') === 'wallpaper';
      var plain = rgb(wallpaper && wp && wp.color || cfg.background || '#000000');
      if (!plain) return null;
      plain = grey(plain);
      var luma = wallpaper && wp && wp.url ? wp.luma : null;
      if (wallpaper && wp && wp.url && !(luma && wp.imgW && wp.imgH)) return null;
      var values = [plain];
      if (luma) {
        if (lumaSrc !== luma.data) { lumaSrc = luma.data; lumaData = atob(luma.data); }
        var r = imageRect(wp);
        values = [];
        for (var i = 0; i < SAMPLES * SAMPLES; i++) {
          var u = ((w.x || 0) + (i % SAMPLES + .5) / SAMPLES * (w.w || 0) - r.x) / r.w;
          var v = ((w.y || 0) + (Math.floor(i / SAMPLES) + .5) / SAMPLES * (w.h || 0) - r.y) / r.h;
          if (r.repeat) { u -= Math.floor(u); v -= Math.floor(v); }
          values.push(u < 0 || v < 0 || u >= 1 || v >= 1 ? plain
            : lumaData.charCodeAt(Math.floor(v * luma.h) * luma.w + Math.floor(u * luma.w)));
        }
        values.sort(function (a, b) { return a - b; });
      }
      var dim = 1 - Math.max(0, Math.min(90, Number(cfg.backgroundDim) || 0)) / 100, n = values.length;
      return [values[Math.floor(n * .1)] * dim, values[Math.ceil(n * .9) - 1] * dim];
    }

    /**
     * Deckkraft (0–100) fuer eine Kachel mit den Einstellungen s: ihr Wert, wenn Nebentext (--deck-muted) darauf
     * lesbar ist, sonst die kleinste Deckkraft, bei der er es ist.
     */
    function readableOpacity(w, s) {
      var want = Number(s.transparency), text = rgb(s.textColor), bg = rgb(s.backgroundColor), range = rangeUnder(w);
      if (!isFinite(want) || !text || !bg || !range) return s.transparency;
      function ok(op) {
        return range.every(function (v) {
          var under = mix(text, mix(bg, [v, v, v], op / 100), SURFACE);
          return contrast(mix(text, under, MUTED), under) >= MIN_CONTRAST;
        });
      }
      for (var op = want; op < 100; op += 5) if (ok(op)) return op;
      return ok(100) ? 100 : s.transparency;   // selbst gewaehlte Farben ohne Kontrast: daran aendert Deckkraft nichts
    }

    return { render: render, readableOpacity: readableOpacity };
  };
})();
