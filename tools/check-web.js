#!/usr/bin/env node
/*
 * Prueft die Web-Dateien ohne Browser und ohne Abhaengigkeiten (laeuft auch in CI):
 *   - Syntax aller .js-Dateien und aller Inline-<script>-Bloecke in .html
 *   - alle .json-Dateien lassen sich lesen
 *   - jede widget.json passt zum Schema web/shared/widget.schema.json
 *   - Ordnername = gueltiger Widget-Typ, index.html und icon vorhanden, keine doppelten Schluessel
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

// ---------------------------------------------------------------- Ablauf

var roots = process.argv.length > 2 ? process.argv.slice(2).map(function (p) { return path.resolve(p); })
                                    : [path.join(repo, 'web'), path.join(repo, 'templates')];
var files = [];
roots.forEach(function (r) { if (fs.existsSync(r)) walk(r, files); else fail(r, 'Ordner nicht gefunden'); });

files.forEach(function (f) {
  var ext = path.extname(f).toLowerCase();
  if (ext === '.js') checkScript(f, fs.readFileSync(f, 'utf8'));
  else if (ext === '.html') checkHtml(f);
  else if (ext === '.json') { try { JSON.parse(fs.readFileSync(f, 'utf8')); } catch (e) { fail(f, 'JSON-Fehler: ' + e.message); } }
});
files.filter(function (f) { return path.basename(f) === 'widget.json'; }).forEach(function (f) {
  var dir = path.dirname(f);
  checkWidget(dir, path.basename(dir) === 'widget' && path.basename(path.dirname(dir)) === 'templates');
});

errors.forEach(function (e) { console.log('FEHLER ' + e); });
console.log(errors.length ? errors.length + ' Fehler.' : 'Web-Dateien in Ordnung (' + files.length + ' Dateien).');
process.exitCode = Math.min(errors.length, 100);
