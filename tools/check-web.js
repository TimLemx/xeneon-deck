#!/usr/bin/env node
/*
 * Prueft die Web-Dateien ohne Browser und ohne Abhaengigkeiten (laeuft auch in CI):
 *   - Syntax aller .js-Dateien und aller Inline-<script>-Bloecke in .html
 *   - alle .json-Dateien lassen sich lesen
 *   - jede widget.json passt zum Schema web/shared/widget.schema.json
 *   - Ordnername = gueltiger Widget-Typ, index.html und icon vorhanden, keine doppelten Schluessel
 *   - Gestaltungsregeln aus docs/DESIGN.md, soweit sie sich am Code pruefen lassen (checkDesign)
 *   - kein Skript ueber MAX_LINES Zeilen (docs/ARCHITECTURE.md#rules-for-the-code-structure)
 *
 * Aufruf:  node tools/check-web.js            (web/ und templates/)
 *          node tools/check-web.js <ordner>   (z. B. eigene Widgets in %APPDATA%\XeneonDeck\widgets)
 * Rueckgabewert: Anzahl der Fehler.
 */
'use strict';
var fs = require('fs');
var os = require('os');
var childProcess = require('child_process');
var path = require('path');

var repo = path.resolve(__dirname, '..');
var schema = JSON.parse(fs.readFileSync(path.join(repo, 'web', 'shared', 'widget.schema.json'), 'utf8'));
var TYPE = /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/;   // wie WidgetCatalog.IsValidType
var errors = [];

function fail(file, msg) { errors.push(path.relative(repo, file) + ': ' + msg); }

function walk(dir, out) {
  fs.readdirSync(dir, { withFileTypes: true }).forEach(function (e) {
    var p = path.join(dir, e.name);
    if (e.isDirectory()) { if (e.name !== 'node_modules') walk(p, out); } else out.push(p);
  });
  return out;
}

// ---------------------------------------------------------------- Syntax

// ES-Module (import/export) lassen sich nicht mit new Function pruefen: dann node --check auf eine .mjs-Kopie
var MODULE = /(^|\n)\s*(import\s*[\w{*'"]|export\s)/;

function checkModule(file, code, where) {
  var tmp = path.join(os.tmpdir(), 'check-web-' + process.pid + '-' + Math.random().toString(36).slice(2) + '.mjs');
  fs.writeFileSync(tmp, code);
  var r = childProcess.spawnSync(process.execPath, ['--check', tmp], { encoding: 'utf8' });
  fs.unlinkSync(tmp);
  if (r.status !== 0) {
    var msg = (r.stderr || '').split('\n').filter(function (l) { return /Error/.test(l); })[0] || 'Syntaxfehler';
    fail(file, (where || '') + 'JavaScript-Fehler: ' + msg.trim());
  }
}

function checkScript(file, code, where, isModule) {
  if (isModule || MODULE.test(code)) { checkModule(file, code, where); return; }
  try { new Function(code); } catch (e) { fail(file, (where || '') + 'JavaScript-Fehler: ' + e.message); }
}

// Klassische .js-Dateien (keine Module): Code in einer IIFE mit 'use strict', damit nichts global wird (CLAUDE.md)
var IIFE = /^\(function\s*\(\)\s*\{\s*['"]use strict['"]/;
function checkIife(file, code) {
  if (MODULE.test(code)) return;
  var start = code.replace(/^(\s*(\/\/[^\n]*|\/\*[\s\S]*?\*\/))*\s*/, '');
  if (!IIFE.test(start)) fail(file, "Skript nicht in (function () { 'use strict'; … })() verpackt");
}

function checkHtml(file) {
  var html = fs.readFileSync(file, 'utf8');
  var re = /<script(\s[^>]*)?>([\s\S]*?)<\/script>/gi, m, n = 0;
  while ((m = re.exec(html))) {
    n++;
    var attrs = m[1] || '';
    if (/\bsrc=/.test(attrs) || /type=["']?(application\/(ld\+)?json|text\/template)/.test(attrs)) continue;
    checkScript(file, m[2], 'Skript ' + n + ': ', /type=["']?module/.test(attrs));
  }
}

// ---------------------------------------------------------------- Schema (nur die benutzten Teile von draft-07)

function resolve(s) {
  if (s && s.$ref) return s.$ref.replace(/^#\//, '').split('/').reduce(function (o, k) { return o[k]; }, schema);
  return s;
}

function typeOk(type, v) {
  if (type === 'integer') return typeof v === 'number' && Math.floor(v) === v;
  if (type === 'array') return Array.isArray(v);
  if (type === 'object') return v !== null && typeof v === 'object' && !Array.isArray(v);
  return typeof v === type;
}

function validate(s, v, at, file) {
  s = resolve(s);
  if (!s) return;
  if (s.type && !typeOk(s.type, v)) { fail(file, at + ': erwartet ' + s.type); return; }
  if (s.enum && s.enum.indexOf(v) < 0) fail(file, at + ': erlaubt sind ' + s.enum.join(', ') + ' (ist ' + JSON.stringify(v) + ')');
  if (typeof s.minimum === 'number' && typeof v === 'number' && v < s.minimum) fail(file, at + ': mindestens ' + s.minimum);
  if (typeOk('object', v) && (s.properties || s.required)) {
    (s.required || []).forEach(function (k) { if (!(k in v)) fail(file, at + ': "' + k + '" fehlt'); });
    Object.keys(v).forEach(function (k) {
      if (s.properties && s.properties[k]) validate(s.properties[k], v[k], at + '.' + k, file);
      else if (s.additionalProperties === false) fail(file, at + ': unbekanntes Feld "' + k + '"');
    });
  }
  if (Array.isArray(v) && s.items) v.forEach(function (x, i) { validate(s.items, x, at + '[' + i + ']', file); });
}

function checkWidget(dir, isTemplate) {
  var file = path.join(dir, 'widget.json');
  var name = path.basename(dir);
  if (!isTemplate && !TYPE.test(name)) fail(dir, 'Ordnername "' + name + '" ist kein gueltiger Widget-Typ (Kleinbuchstaben, Ziffern, "-")');
  if (!fs.existsSync(path.join(dir, 'index.html'))) fail(dir, 'index.html fehlt');
  var m;
  try { m = JSON.parse(fs.readFileSync(file, 'utf8')); } catch (e) { return; }   // schon als JSON-Fehler gemeldet
  validate(schema, m, 'widget.json', file);
  if (m.icon && !fs.existsSync(path.join(dir, m.icon))) fail(file, 'icon "' + m.icon + '" nicht gefunden');
  var seen = {};
  (m.properties || []).forEach(function (p) {
    if (!p || !p.key) return;
    if (seen[p.key]) fail(file, 'Schluessel "' + p.key + '" doppelt');
    seen[p.key] = true;
    if (p.type === 'select' && !(p.options && p.options.length)) fail(file, p.key + ': select ohne options');
    if (p.type === 'weblogin' && !/^https:\/\//.test(p.url || '')) fail(file, p.key + ': weblogin braucht eine https-url');
    if (p.secret && p.type !== 'text') fail(file, p.key + ': secret gibt es nur bei type text');
  });
}

// ---------------------------------------------------------------- Gestaltung (docs/DESIGN.md)
//
// Jede Regel hier steht in docs/DESIGN.md. Eine begruendete Ausnahme steht als Kommentar in derselben
// Zeile: /* design-ausnahme: <Grund> */ – nur, wenn sich die Regel wirklich nicht einhalten laesst.

var STANDARD_PROPS = ['transparency', 'textColor', 'accentColor', 'backgroundColor'];
var EXCEPTION = /design-ausnahme:\s*\S/;

function lineOf(text, index) { return text.slice(0, index).split('\n').length; }

/** CSS-Quellen eines Widgets: alle .css-Dateien und <style>-Bloecke, mit Zeilenversatz. */
function cssSources(dir) {
  var out = [];
  walk(dir, []).forEach(function (f) {
    var ext = path.extname(f).toLowerCase();
    var text = fs.readFileSync(f, 'utf8');
    if (ext === '.css') out.push({ file: f, css: text, offset: 0 });
    else if (ext === '.html') {
      var re = /<style[^>]*>([\s\S]*?)<\/style>/gi, m;
      while ((m = re.exec(text))) out.push({ file: f, css: m[1], offset: lineOf(text, m.index) - 1 });
    }
  });
  return out;
}

/** Schriftgroesse ohne Untergrenze oder unter --deck-fs-min? Liefert die Fehlermeldung oder null. */
function fontSizeProblem(v) {
  if (/var\(--deck-fs-/.test(v)) return null;
  // Groesse aus einer eigenen Variablen: deren Wert prueft niemand, also hier die Untergrenze verlangen
  if (/var\(--/.test(v)) return 'Schrift aus einer Variablen ohne Untergrenze, z. B. max(var(--deck-fs-min), var(--x))';
  var px = (v.match(/(\d*\.?\d+)px/g) || []).map(parseFloat);
  if (px.some(function (n) { return n < 16; })) return 'Schrift unter 16 px, Untergrenze ist var(--deck-fs-min)';
  // Relativ verkleinert (.8em, 75 %, .9rem): kann je nach Eltern-Schrift unter die Untergrenze fallen
  var shrunk = (v.match(/\d*\.?\d+(r?em|%)/g) || []).some(function (m) { return parseFloat(m) < (/%$/.test(m) ? 100 : 1); });
  if (shrunk && !/^(clamp|max)\(\s*\d/.test(v.trim())) return 'Schrift relativ verkleinert ohne Untergrenze, z. B. max(var(--deck-fs-min), .8em)';
  var floating = /(vmin|vmax|vw|vh|cq[a-z]+)\b/.test(v) || /calc\(|min\(/.test(v);
  var floored = /^(clamp|max)\(\s*\d/.test(v.trim()) && px.length > 0;
  if (floating && !floored) return 'Schrift ohne Untergrenze, z. B. max(var(--deck-fs-min), 3vmin)';
  return null;
}

/** Farbe, die nicht aus dem Theme kommt? (Schatten in Schwarz sind erlaubt.) */
function colorProblem(v) {
  if (/#[0-9a-f]{3,8}\b/i.test(v)) return 'feste Farbe ' + v.match(/#[0-9a-f]{3,8}\b/i)[0] + ', Theme-Variablen nehmen (--text-color, --accent-color, --deck-muted …)';
  var fn = v.match(/\b(rgba?|hsla?)\([^)]*\)/gi) || [];
  var bad = fn.filter(function (c) { return !/^rgba?\(\s*0\s*,\s*0\s*,\s*0\s*[,)]/i.test(c); });
  if (bad.length) return 'feste Farbe ' + bad[0] + ', nur Schwarz fuer Schatten ist erlaubt';
  if (/\b(white|black|red|green|blue|gray|grey)\b/i.test(v) && !/var\(/.test(v)) return 'feste Farbe "' + v.trim() + '"';
  return null;
}

/** Farbiges Leuchten: ein Schatten ohne Versatz mit Unschaerfe, nicht schwarz. Ringe (Unschaerfe 0) sind erlaubt. */
function glowProblem(v) {
  return v.split(/,(?![^(]*\))/).some(function (s) {
    var n = s.trim().match(/^(inset\s+)?0(px)?\s+0(px)?\s+([\d.]+)/);
    return n && parseFloat(n[4]) > 0 && !/rgba?\(\s*0\s*,\s*0\s*,\s*0/.test(s) && !/\bblack\b/.test(s);
  });
}

function checkDesign(dir) {
  var index = path.join(dir, 'index.html');
  if (fs.existsSync(index)) {
    var html = fs.readFileSync(index, 'utf8');
    if (!/href=["']\/shared\/widget\.css["']/.test(html)) fail(index, 'bindet /shared/widget.css nicht ein (Mindestgroessen, Theme, .deck-bg)');
    if (!/<html[^>]*\sdata-deck-theme/.test(html)) fail(index, '<html> ohne data-deck-theme (Farben aus den Eigenschaften)');
    if (!/class=["'][^"']*\bdeck-bg\b/.test(html)) fail(index, 'keine Hintergrundebene <div class="deck-bg">');
  }
  var manifest;
  try { manifest = JSON.parse(fs.readFileSync(path.join(dir, 'widget.json'), 'utf8')); } catch (e) { manifest = null; }
  if (manifest) {
    var keys = (manifest.properties || []).map(function (p) { return p && p.key; });
    STANDARD_PROPS.forEach(function (k) {
      if (keys.indexOf(k) < 0) fail(path.join(dir, 'widget.json'), 'Standard-Eigenschaft "' + k + '" fehlt (docs/DESIGN.md#colours-and-background)');
    });
  }
  cssSources(dir).forEach(function (src) {
    var css = src.css.replace(/\/\*[\s\S]*?\*\//g, function (c) { return EXCEPTION.test(c) ? '/*!ok*/' + c.replace(/[^\n]/g, ' ').slice(7) : c.replace(/[^\n]/g, ' '); });
    var lines = css.split('\n');
    var re = /(^|[{;\s])(-?-?[a-z][a-z-]*)\s*:\s*([^;{}]+)/gi, m;
    while ((m = re.exec(css))) {
      var prop = m[2].toLowerCase(), v = m[3], line = lineOf(css, m.index + m[1].length);
      if (lines[line - 1].indexOf('/*!ok*/') >= 0) continue;
      var where = src.file + ':' + (src.offset + line);
      var p = null;
      if (prop === 'font-size') p = fontSizeProblem(v);
      else if (prop === 'font-family' && !/monospace|^\s*inherit\s*$/.test(v)) p = 'eigene Schriftart, widget.css legt sie fest';
      else if (prop === 'font' && /\d/.test(v)) p = 'Kurzform font mit Groesse, font-size einzeln setzen';
      else if (prop === 'scroll-snap-type' && /\by\b|block|both/.test(v)) p = 'eigenes senkrechtes Blaettern, dafuer Deck.pager nehmen (docs/DESIGN.md#paging)';
      else if (/^(-webkit-)?background-clip$/.test(prop) && /\btext\b/.test(v)) p = 'Schrift mit Farbverlauf ist Deko, eine Farbe nehmen (docs/DESIGN.md#motion-and-decoration)';
      else if (/shadow$/.test(prop) && glowProblem(v)) p = 'Leuchten (Schatten ohne Versatz in Farbe) ist Deko (docs/DESIGN.md#motion-and-decoration)';
      else if (/^(background|border)/.test(prop) && /color-mix\(\s*in \w+\s*,\s*var\(--text-color\)\s*\d/.test(v)) p = 'eigene Mischung aus der Textfarbe, dafuer --deck-surface/-surface-strong/-pressed/-line nehmen (docs/DESIGN.md#tokens)';
      if (!p && /color|background|border|shadow|fill|stroke|outline/.test(prop)) p = colorProblem(v);
      if (p) errors.push(path.relative(repo, where) + ': ' + prop + ': ' + p);
    }
  });
}

// Grosse Skripte aufteilen (Widgets in ES-Module, Einstellungen in Fabrik-Dateien), statt sie wachsen zu lassen
var MAX_LINES = 500;
function checkLength(file, code) {
  var n = code.split('\n').length;
  if (n > MAX_LINES) fail(file, n + ' Zeilen, hoechstens ' + MAX_LINES + ': in Module bzw. Teile aufteilen (docs/ARCHITECTURE.md#rules-for-the-code-structure)');
}

// ---------------------------------------------------------------- Ablauf

var roots = process.argv.length > 2 ? process.argv.slice(2).map(function (p) { return path.resolve(p); })
                                    : [path.join(repo, 'web'), path.join(repo, 'templates')];
var files = [];
roots.forEach(function (r) { if (fs.existsSync(r)) walk(r, files); else fail(r, 'Ordner nicht gefunden'); });

files.forEach(function (f) {
  var ext = path.extname(f).toLowerCase();
  if (ext === '.js') { var js = fs.readFileSync(f, 'utf8'); checkScript(f, js); checkIife(f, js); checkLength(f, js); }
  else if (ext === '.html') checkHtml(f);
  else if (ext === '.json') { try { JSON.parse(fs.readFileSync(f, 'utf8')); } catch (e) { fail(f, 'JSON-Fehler: ' + e.message); } }
});
files.filter(function (f) { return path.basename(f) === 'widget.json'; }).forEach(function (f) {
  var dir = path.dirname(f);
  checkWidget(dir, path.basename(dir) === 'widget' && path.basename(path.dirname(dir)) === 'templates');
  checkDesign(dir);
});

errors.forEach(function (e) { console.log('FEHLER ' + e); });
console.log(errors.length ? errors.length + ' Fehler.' : 'Web-Dateien in Ordnung (' + files.length + ' Dateien).');
process.exitCode = Math.min(errors.length, 100);
