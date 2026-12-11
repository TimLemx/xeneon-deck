/*
 * Xeneon Deck – Hintergrund der Shell: Windows-Hintergrundbild (mit dessen Anordnung) oder Farbe,
 * Abdunkeln und Weichzeichnen (DeckShellBackground(api)).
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

    return { render: render };
  };
})();
