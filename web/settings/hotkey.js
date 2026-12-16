/*
 * Xeneon Deck – Einstellungen: Tastenkuerzel anzeigen und aus einem Tastendruck lesen. Regeln wie
 * GlobalHotkey.TryParse im Host. Genutzt von general.js (Maus-Sperre) und inspector.js (Eigenschafts-Typ hotkey).
 */
(function () {
  'use strict';

  window.DeckHotkey = {
    /** "Ctrl+Alt+D" -> "Strg+Alt+D" */
    text: function (combo) { return combo.replace('Ctrl', 'Strg').replace('Shift', 'Umschalt'); },

    /**
     * Tastendruck waehrend einer Aufnahme: { combo } bei gueltiger Kombination, { hint } wenn etwas fehlt,
     * { cancel } bei Esc, null fuer reine Umschalttasten (weiter warten) und Tab (Aufnahme verlassen).
     * Ruft bei allem ausser Tab preventDefault auf.
     */
    fromKey: function (e) {
      if (e.key === 'Tab') return null;
      e.preventDefault();
      e.stopPropagation();
      if (e.key === 'Escape') return { cancel: true };
      if (/^(Control|Alt|AltGraph|Shift|Meta)$/.test(e.key)) return null;
      var altGr = e.getModifierState('AltGraph'), ctrl = e.ctrlKey || altGr, alt = e.altKey || altGr;
      var k = e.keyCode;             // folgt der Tastaturbelegung, anders als e.code
      var name = (k >= 65 && k <= 90) || (k >= 48 && k <= 57) ? String.fromCharCode(k) : k >= 112 && k <= 123 ? 'F' + (k - 111) : '';
      var hint = !name || e.metaKey ? 'Nur Buchstaben, Ziffern und F1 bis F12'
        : ctrl + alt + e.shiftKey < 2 ? 'Mindestens zwei von Strg, Alt und Umschalt dazu'
        // Strg+Alt ist dasselbe wie AltGr: @ oder € liessen sich sonst nirgends mehr tippen
        : ctrl && alt && e.key.length === 1 && name.length === 1 && !e.shiftKey && e.key.toUpperCase() !== name ? 'Damit tippst du „' + e.key + '“, bitte eine andere wählen'
        : '';
      if (hint) return { hint: hint };
      return { combo: (ctrl ? 'Ctrl+' : '') + (alt ? 'Alt+' : '') + (e.shiftKey ? 'Shift+' : '') + name };
    }
  };
})();
