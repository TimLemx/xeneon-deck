/*
 * Xeneon Deck – Alarme in der Shell: Meldet ein Widget per Deck.attention(true) etwas, das angetippt werden muss
 * (abgelaufener Timer), kommt seine Kachel nach vorn. Danach geht es dorthin zurueck, wo man war
 * (DeckShellAttention(api)).
 */
(function () {
  'use strict';

  window.DeckShellAttention = function (api) {
    var back = null;   // { id, page, front }: Widget mit Alarm, Seite davor, Widget, das im Stapel vorn lag

    function slotOf(id) { return api.tiles[id] && api.slots[api.tiles[id].slot]; }

    function show(id) {
      var s = slotOf(id);
      if (!s) return;
      if (!back || !api.tiles[back.id]) back = { id: id, page: api.page(), front: s.ids[s.active] };
      if (api.overview.isOpen()) api.overview.hide(s.page);
      else if (api.page() !== s.page) api.goTo(s.page);
      var i = s.ids.indexOf(id);
      if (i !== s.active) api.showInStack(s, i);
    }

    /** Alarm quittiert. Wer inzwischen selbst woanders hingewischt hat, bleibt dort. */
    function done(id) {
      if (!back || back.id !== id) return;
      var b = back;
      back = null;
      setTimeout(function () {
        var s = slotOf(id);
        if (!s || back || api.overview.isOpen() || api.page() !== s.page || s.ids[s.active] !== id) return;
        var i = s.ids.indexOf(b.front);
        if (i >= 0 && i !== s.active) api.showInStack(s, i);
        if (b.page !== s.page) api.goTo(b.page);
      }, 700);   // kurz stehen lassen, damit man sieht, dass der Alarm aus ist
    }

    return { show: show, done: done };
  };
})();
