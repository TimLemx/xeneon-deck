// Text von Discord als HTML: Zeit, Discord-Markdown, Discords eigene Zerlegung (content_parsed), Links.
import { esc } from './shared.js';

export function fmtTime(t) {
  if (!t || isNaN(t)) return '';
  var now = new Date(), hm = t.toLocaleTimeString('de-DE', { hour: '2-digit', minute: '2-digit' });
  if (t.toDateString() === now.toDateString()) return hm;
  var y = new Date(now); y.setDate(now.getDate() - 1);
  if (t.toDateString() === y.toDateString()) return 'Gestern ' + hm;
  return t.toLocaleDateString('de-DE', { day: '2-digit', month: '2-digit', year: '2-digit' }) + ' ' + hm;
}

// Discord-Markdown (Grundzuege): Code, fett/kursiv/unterstrichen/durchgestrichen, Spoiler, Emojis, Zeitstempel
export function fmtText(raw) {
  return String(raw).split(/(```[\s\S]*?```|`[^`\n]+`)/).map(function (part, i) {
    if (i % 2) {
      if (part.slice(0, 3) === '```') return '<pre>' + esc(part.slice(3, -3).replace(/^[\w+-]*\n/, '')) + '</pre>';
      return '<code>' + esc(part.slice(1, -1)) + '</code>';
    }
    // Links, Emojis und Zeitstempel vorher beiseitelegen, damit die Formatierung sie nicht zerlegt
    var keep = [];
    function hold(html) { keep.push(html); return '\u0000' + (keep.length - 1) + '\u0000'; }
    return esc(part)
      .replace(/\[([^\]\n]+)\]\((?:&lt;)?(https?:\/\/[^\s)]+?)(?:&gt;)?\)/g, function (_, t, u) { return hold(link(u, t)); })
      .replace(/&lt;(https?:\/\/[^\s]+?)&gt;/g, function (_, u) { return hold(link(u)); })
      // Link endet an Leerraum, "<", ">" und am Spoiler-Zeichen "||"
      .replace(/https?:\/\/(?:(?!&lt;|&gt;)[^\s\u0000|]|\|(?!\|))+/g, function (u) {
        // Satzzeichen am Ende gehoeren nicht zum Link (wie in Discord), ")" nur ohne passende "("
        var tail = '', m;
        function open() { return (u.match(/\(/g) || []).length - (u.match(/\)/g) || []).length; }
        while ((m = u.match(/(?:[.,:;!?'|]|&quot;|\))$/)) && !(m[0] === ')' && open() >= 0)) {
          tail = m[0] + tail;
          u = u.slice(0, -m[0].length);
        }
        return hold(link(u)) + tail;
      })
      .replace(/&lt;(a?):(\w+):(\d+)&gt;/g, function (_, an, name, id) {
        return hold('<img class="emo" alt=":' + name + ':" title=":' + name + ':" src="https://cdn.discordapp.com/emojis/' + id + '.' + (an ? 'gif' : 'webp') + '?size=48">');
      })
      .replace(/&lt;t:(-?\d+)(?::\w)?&gt;/g, function (_, s) { return hold(fmtTime(new Date(Number(s) * 1000))); })
      .replace(/(^|\s)(@[^\s@\u0000]+|#Kanal)/g, function (_, a, m) { return a + hold('<span class="men">' + m + '</span>'); })
      .replace(/\|\|([\s\S]+?)\|\|/g, '<span class="spo">$1</span>')
      .replace(/\*\*([\s\S]+?)\*\*/g, '<b>$1</b>')
      .replace(/__([\s\S]+?)__/g, '<u>$1</u>')
      .replace(/~~([\s\S]+?)~~/g, '<s>$1</s>')
      .replace(/(^|[^\w*])\*(?!\s)([^*\n]+?)\*(?!\w)/g, '$1<i>$2</i>')
      .replace(/(^|[^\w])_(?!\s)([^_\n]+?)_(?!\w)/g, '$1<i>$2</i>')
      .replace(/\u0000(\d+)\u0000/g, function (_, i) { return keep[i]; });
  }).join('');
}
// Discords eigene Zerlegung (content_parsed): Bausteine mit "type" und "content" (Text oder weitere
// Bausteine). Unbekannte Typen zeigen ihren Inhalt als Text, damit nichts verloren geht.
var COLOR_RX = /^#[0-9a-f]{6}$/i;
export function fmtParsed(nodes) {
  if (nodes == null) return '';
  if (typeof nodes !== 'object') return esc(nodes);
  if (!Array.isArray(nodes)) nodes = [nodes];
  return nodes.map(function (n) {
    if (!n || typeof n !== 'object') return esc(n);
    var inner = function () { return fmtParsed(n.content); };
    switch (n.type) {
      case 'text': return esc(n.content);
      case 'br': return '\n';
      case 'strong': return '<b>' + inner() + '</b>';
      case 'em': return '<i>' + inner() + '</i>';
      case 'u': return '<u>' + inner() + '</u>';
      case 's': case 'strikethrough': case 'del': return '<s>' + inner() + '</s>';
      case 'spoiler': return '<span class="spo">' + inner() + '</span>';
      case 'inlineCode': return '<code>' + esc(typeof n.content === 'string' ? n.content : '') + '</code>';
      case 'codeBlock': return '<pre>' + esc(typeof n.content === 'string' ? n.content : '') + '</pre>';
      case 'blockQuote': return '<span class="quote">' + inner() + '</span>';
      case 'subtext': return '<span class="sub">' + inner() + '</span>';
      case 'link': case 'attachmentLink':
        var target = n.target || n.attachmentUrl;
        var label = n.type === 'attachmentLink' && n.attachmentName ? esc(n.attachmentName) : inner();
        return /^https?:\/\//i.test(target || '') ? link(esc(target), label) : label;
      case 'mention':
        var color = typeof n.colorString === 'string' && COLOR_RX.test(n.colorString) ? n.colorString
          : typeof n.roleColor === 'number' && n.roleColor ? '#' + ('00000' + n.roleColor.toString(16)).slice(-6) : '';
        return '<span class="men"' + (color ? ' style="color:' + color + ';background:' + color + '33"' : '') + '>' + inner() + '</span>';
      case 'channel':
        var name = inner();
        return '<span class="men">' + (name.charAt(0) === '#' ? '' : '#') + name + '</span>';
      case 'emoji':
        if (n.emojiId && /^\d+$/.test(n.emojiId)) {
          return '<img class="emo" alt="' + esc(n.name) + '" title="' + esc(n.name) + '" src="https://cdn.discordapp.com/emojis/' + n.emojiId + '.' + (n.animated ? 'gif' : 'webp') + '?size=48">';
        }
        return esc(n.surrogate || n.name || '');
      case 'timestamp':
        var ts = Number(n.timestamp);
        return ts ? fmtTime(new Date(ts * 1000)) : inner();
      default: return inner();
    }
  }).join('');
}

// u und text kommen bereits maskiert (esc). target=_blank oeffnet der Host im Standardbrowser (docs/WIDGETS.md)
function link(u, text) {
  return '<a class="url" href="' + u + '" target="_blank" rel="noopener noreferrer">' + (text || u) + '</a>';
}
