/*
  Studio's notebooks, the part with no page in it — ADR-385 §5.1 and §5.7: a notebook file (nbformat 4) read, changed and
  written; Python coloured; Markdown; which form of an output is shown; the values a run may be given; a schedule in words.
  Runs, and is tested, in Node.
*/
(function (root) {
  "use strict";

  const isObject = v => !!v && typeof v === "object" && !Array.isArray(v);
  const list = v => (Array.isArray(v) ? v : []);
  const esc = v => String(v ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  /** A text of the format: a string, or its lines. */
  const textOf = v => (Array.isArray(v) ? v.map(l => String(l ?? "")).join("") : typeof v === "string" ? v : "");
  /** As Jupyter writes one: its lines, each with its end. */
  const linesOf = s => (s === "" ? [] : String(s).match(/[^\n]*\n|[^\n]+$/g));

  let made = 0;
  function newId(taken = new Set()) {
    const letters = "abcdefghijklmnopqrstuvwxyz0123456789";
    for (;;) {
      const bytes = root.crypto && root.crypto.getRandomValues ? root.crypto.getRandomValues(new Uint8Array(8)) : Array.from({ length: 8 }, () => (made += 7919));
      const id = Array.from(bytes, b => letters[b % letters.length]).join("");
      if (!taken.has(id)) return id;
    }
  }

  // -------------------------------------------------------------------------------------------------------- the file

  /** A notebook's cells as the page holds them, and the rest of the file kept beside them; or why it is not one. */
  function read(json) {
    if (!isObject(json) || !Array.isArray(json.cells)) return { why: isObject(json) && json.worksheets ? "old" : "none" };
    const taken = new Set();
    const cells = json.cells.filter(isObject).map((c, i) => {
      const type = c.cell_type === "markdown" || c.cell_type === "raw" ? c.cell_type : "code";
      // Before nbformat 4.5 a cell had no id. The server names those by their place (NotebookDocument.IdOf), so they are here.
      let id = typeof c.id === "string" && c.id ? c.id : `cell-${i}`;
      if (taken.has(id)) id = newId(taken);
      taken.add(id);
      return { id, type, source: textOf(c.source), outputs: type === "code" ? list(c.outputs).filter(isObject) : [], count: Number.isInteger(c.execution_count) ? c.execution_count : null,
        metadata: isObject(c.metadata) ? c.metadata : {}, attachments: isObject(c.attachments) ? c.attachments : null };
    });
    const { cells: _, ...rest } = json;
    return { rest, cells };
  }

  /** The file again. */
  function write(doc) {
    const minor = Math.max(5, Number(doc.rest.nbformat_minor) || 0);
    return { cells: doc.cells.map(c => ({ cell_type: c.type, ...(c.type === "code" ? { execution_count: c.count } : {}), id: c.id, metadata: c.metadata,
      ...(c.attachments ? { attachments: c.attachments } : {}), ...(c.type === "code" ? { outputs: c.outputs } : {}), source: linesOf(c.source) })), ...doc.rest, nbformat: 4, nbformat_minor: minor };
  }

  const cell = (type, source = "", taken) => ({ id: newId(taken), type, source, outputs: [], count: null, metadata: {}, attachments: null });

  function blank(title) {
    const doc = { rest: { metadata: { kernelspec: { display_name: "Python 3", language: "python", name: "python3" }, language_info: { name: "python" } }, nbformat: 4, nbformat_minor: 5 }, cells: [] };
    if (title) doc.cells.push(cell("markdown", `# ${title}`));
    doc.cells.push(cell("code", "import graticula\n\ngraticula.layers()"));
    return doc;
  }

  const idsOf = doc => new Set(doc.cells.map(c => c.id));
  const at = (doc, id) => doc.cells.findIndex(c => c.id === id);

  function insert(doc, type, after, source = "") {
    const c = cell(type, source, idsOf(doc)), i = after === null ? -1 : after === undefined ? doc.cells.length - 1 : at(doc, after);
    doc.cells.splice(i + 1, 0, c);
    return c;
  }
  function move(doc, id, by) {
    const i = at(doc, id), to = i + by;
    if (i < 0 || to < 0 || to >= doc.cells.length) return false;
    const [c] = doc.cells.splice(i, 1);
    doc.cells.splice(to, 0, c);
    return true;
  }
  function remove(doc, id) {
    const i = at(doc, id);
    return i < 0 ? null : { cell: doc.cells.splice(i, 1)[0], at: i };
  }
  function duplicate(doc, id) {
    const i = at(doc, id), c = doc.cells[i];
    if (!c) return null;
    const twin = { ...JSON.parse(JSON.stringify(c)), id: newId(idsOf(doc)) };
    // Two cells tagged for the values would leave which one a run writes after to chance.
    if (isParameters(twin)) setParameters(twin, false);
    doc.cells.splice(i + 1, 0, twin);
    return twin;
  }
  function retype(c, type) {
    c.type = type;
    if (type !== "code") { c.outputs = []; c.count = null; setParameters(c, false); }
  }

  const isParameters = c => list(c.metadata && c.metadata.tags).includes("parameters");
  function setParameters(c, on) {
    const tags = list(c.metadata.tags).filter(t => t !== "parameters");
    if (on) tags.push("parameters");
    const { tags: _, ...rest } = c.metadata;
    c.metadata = tags.length ? { ...rest, tags } : rest;
  }

  // --------------------------------------------------------------------------------------------- the values of a run

  /**
   * What a run may be given: the plain values the cell tagged `parameters` gives names to, in its order. A value worked
   * out by code is not one; it is left as the cell has it.
   */
  function parametersOf(doc) {
    const c = doc.cells.find(x => x.type === "code" && isParameters(x));
    if (!c) return [];
    const found = new Map();
    for (const line of c.source.split("\n")) {
      const m = /^([A-Za-z_]\w*)\s*(?::[^=]+)?=\s*(.+?)\s*$/.exec(line);
      if (!m) continue;
      const v = literal(m[2]);
      if (v) found.set(m[1], { name: m[1], ...v });
    }
    return [...found.values()];
  }

  /** A Python literal of one line: `{ kind, value }`, or null. A comment behind it is not part of it. */
  function literal(text) {
    const string = /^([rRuU]?)("(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*')\s*(?:#.*)?$/.exec(text);
    if (string) {
      const inner = string[2].slice(1, -1);
      return { kind: "text", value: /r/i.test(string[1]) ? inner : inner.replace(/\\(.)/g, (m, c) => ({ n: "\n", t: "\t", "\\": "\\", "'": "'", '"': '"' }[c] ?? m)) };
    }
    const bare = text.replace(/\s*#.*$/, "");
    if (/^[+-]?(\d[\d_]*\.?\d*([eE][+-]?\d+)?|\.\d+([eE][+-]?\d+)?)$/.test(bare)) return { kind: "number", value: Number(bare.replace(/_/g, "")) };
    if (bare === "True" || bare === "False") return { kind: "yes", value: bare === "True" };
    return null;
  }

  // ---------------------------------------------------------------------------------------------------- Python's colours

  const WORDS = new Set(("False None True and as assert async await break class continue def del elif else except finally for from global if import in is lambda "
    + "nonlocal not or pass raise return try while with yield match case").split(" "));
  const KNOWN = new Set(("abs all any bool bytes callable dict dir display enumerate Exception filter float format getattr hasattr help id input int isinstance "
    + "issubclass iter len list map max min next object open ord pow print property range repr reversed round self set setattr slice sorted staticmethod str sum super "
    + "tuple type ValueError KeyError TypeError RuntimeError vars zip").split(" "));
  const TOKEN = new RegExp([
    "(#[^\\n]*)",                                                                       // 1 a comment
    "((?:[rRbBuUfF]{1,2})?(?:\"\"\"[\\s\\S]*?(?:\"\"\"|$)|'''[\\s\\S]*?(?:'''|$)|\"(?:[^\"\\\\\\n]|\\\\[\\s\\S])*(?:\"|(?=\\n)|$)|'(?:[^'\\\\\\n]|\\\\[\\s\\S])*(?:'|(?=\\n)|$)))", // 2 a string, ended or not
    "(\\b(?:0[xXoObB][\\da-fA-F_]+|\\d[\\d_]*\\.?[\\d_]*(?:[eE][+-]?\\d+)?j?)|\\.\\d+)",  // 3 a number
    "(@[A-Za-z_][\\w.]*)",                                                              // 4 a decorator
    "([A-Za-z_\\u0080-\\uffff][\\w\\u0080-\\uffff]*)",                                  // 5 a name
  ].join("|"), "g");

  /** The code in pieces: `[kind, text]`, kind one of comment, string, number, word, known, named, or "" for the rest. */
  function tokens(code) {
    const out = [];
    let from = 0, before = "";
    const put = (kind, text) => { const last = out[out.length - 1]; if (last && last[0] === kind) last[1] += text; else out.push([kind, text]); };
    TOKEN.lastIndex = 0;
    for (let m; (m = TOKEN.exec(code)); from = TOKEN.lastIndex) {
      if (m.index > from) put("", code.slice(from, m.index));
      const [text, comment, string, number, decorator, name] = m;
      const attribute = code[m.index - 1] === ".";
      // `@` is also a product of two matrices: a decorator is alone at the start of its line.
      if (decorator && !/(^|\n)[ \t]*$/.test(code.slice(0, m.index))) { put("", "@"); TOKEN.lastIndex = m.index + 1; before = ""; continue; }
      put(comment ? "comment" : string ? "string" : number ? "number" : decorator ? "named"
        : name && !attribute && WORDS.has(name) ? "word" : name && (before === "def" || before === "class") ? "named" : name && !attribute && KNOWN.has(name) ? "known" : "", text);
      before = name || "";
    }
    if (from < code.length) put("", code.slice(from));
    return out;
  }
  const painted = code => tokens(code).map(([k, s]) => (k ? `<span class="py-${k}">${esc(s)}</span>` : esc(s))).join("");

  /** The code and the selection with the lines selected set in or out by four spaces. */
  function indent(code, from, to, out = false) {
    const start = code.lastIndexOf("\n", from - 1) + 1;
    if (!out && from === to) {
      const pad = " ".repeat(4 - ((from - start) % 4));
      return { code: code.slice(0, from) + pad + code.slice(from), from: from + pad.length, to: from + pad.length };
    }
    // A selection that ends at the start of a line does not hold that line.
    const until = to > from && code[to - 1] === "\n" ? to - 1 : to;
    const lines = code.slice(start, until).split("\n");
    let first = 0, all = 0;
    const next = lines.map((line, i) => {
      const cut = out ? (/^( {1,4}|\t)/.exec(line) || [""])[0].length : line ? -4 : 0;
      if (i === 0) first = cut;
      all += cut;
      return cut > 0 ? line.slice(cut) : cut < 0 ? "    " + line : line;
    }).join("\n");
    return { code: code.slice(0, start) + next + code.slice(until), from: Math.max(start, from - first), to: Math.max(start, to - all) };
  }

  /** What a new line begins with: the last one's indent, and four more after a colon. */
  function newline(code, from) {
    const line = code.slice(code.lastIndexOf("\n", from - 1) + 1, from);
    return "\n" + (/^[ \t]*/.exec(line)[0]) + (/:\s*(#.*)?$/.test(line) ? "    " : "");
  }

  // ------------------------------------------------------------------------------------------------------------ Markdown

  /**
   * Markdown as HTML: headings, lists, tables, quotes, fences, links, pictures and emphasis — CommonMark's common part with
   * GitHub's tables. HTML written in it is left in it, so the whole goes through the page's sanitiser and never without.
   */
  function markdown(source, attachments = null) {
    const lines = String(source ?? "").replace(/\r\n?/g, "\n").split("\n");
    return blocks(lines, attachments);
  }

  const MARK = /^(\s*)([-*+]|\d{1,9}[.)])(\s+|$)/;
  function blocks(lines, files, tight = false) {
    let html = "", i = 0;
    const blankAt = n => !lines[n].trim();
    while (i < lines.length) {
      const line = lines[i];
      if (blankAt(i)) { i++; continue; }
      let m = /^\s{0,3}(`{3,}|~{3,})\s*(\S*)/.exec(line);
      if (m) {
        const held = [];
        for (i++; i < lines.length && !new RegExp(`^\\s{0,3}${m[1][0]}{${m[1].length},}\\s*$`).test(lines[i]); i++) held.push(lines[i]);
        i++;
        html += `<pre><code>${/^py/i.test(m[2]) ? painted(held.join("\n")) : esc(held.join("\n"))}</code></pre>`;
        continue;
      }
      m = /^\s{0,3}(#{1,6})\s+(.*?)\s*#*\s*$/.exec(line);
      if (m) { html += `<h${m[1].length}>${inline(m[2], files)}</h${m[1].length}>`; i++; continue; }
      if (/^\s{0,3}([-*_])(\s*\1){2,}\s*$/.test(line)) { html += "<hr>"; i++; continue; }
      if (/^\s{0,3}>/.test(line)) {
        const held = [];
        for (; i < lines.length && !blankAt(i) && (/^\s{0,3}>/.test(lines[i]) || held.length); i++) held.push(lines[i].replace(/^\s{0,3}>\s?/, ""));
        html += `<blockquote>${blocks(held, files)}</blockquote>`;
        continue;
      }
      if (line.includes("|") && i + 1 < lines.length && /^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$/.test(lines[i + 1]) && lines[i + 1].includes("-")) {
        const split = l => l.trim().replace(/^\||\|$/g, "").split(/(?<!\\)\|/).map(c => c.trim().replace(/\\\|/g, "|"));
        const how = split(lines[i + 1]).map(c => (/^:-+:$/.test(c) ? "center" : /-:$/.test(c) ? "end" : null));
        const row = (l, tag) => `<tr>${split(l).slice(0, how.length).map((c, n) => `<${tag}${how[n] ? ` style="text-align: ${how[n]}"` : ""}>${inline(c, files)}</${tag}>`).join("")}</tr>`;
        html += `<table><thead>${row(line, "th")}</thead><tbody>`;
        for (i += 2; i < lines.length && !blankAt(i) && lines[i].includes("|"); i++) html += row(lines[i], "td");
        html += "</tbody></table>";
        continue;
      }
      m = MARK.exec(line);
      if (m && m[1].length < 4) {
        const ordered = /\d/.test(m[2]), items = [];
        let loose = false;
        while (i < lines.length) {
          const n = MARK.exec(lines[i]);
          if (!n || /\d/.test(n[2]) !== ordered || n[1].length > 3) break;
          const inset = n[0].length, held = [lines[i].slice(inset)];
          for (i++; i < lines.length; i++) {
            if (blankAt(i)) { const next = MARK.exec(lines[i + 1] ?? ""); if (/^\s+\S/.test(lines[i + 1] ?? "") || (next && /\d/.test(next[2]) === ordered)) { if (/^\s/.test(lines[i + 1])) held.push(""); loose = true; continue; } break; }
            const lead = /^\s*/.exec(lines[i])[0].length;
            if (lead >= Math.min(inset, 2) && lead > n[1].length) held.push(lines[i].slice(Math.min(lead, inset)));
            else if (MARK.test(lines[i]) || /^\s{0,3}(#{1,6}\s|>|`{3})/.test(lines[i])) break;
            else held.push(lines[i]);
          }
          items.push(held);
          if (i < lines.length && blankAt(i)) break;
        }
        const tag = ordered ? "ol" : "ul";
        html += `<${tag}>${items.map(held => `<li>${blocks(held, files, !loose)}</li>`).join("")}</${tag}>`;
        continue;
      }
      if (/^ {4}|^\t/.test(line)) {
        const held = [];
        for (; i < lines.length && (/^( {4}|\t)/.test(lines[i]) || blankAt(i)); i++) held.push(lines[i].replace(/^( {4}|\t)/, ""));
        html += `<pre><code>${esc(held.join("\n").replace(/\s+$/, ""))}</code></pre>`;
        continue;
      }
      if (/^\s{0,3}<\/?[A-Za-z!]/.test(line)) {
        const held = [];
        for (; i < lines.length && !blankAt(i); i++) held.push(lines[i]);
        html += held.join("\n");
        continue;
      }
      const held = [line.trimStart()];
      for (i++; i < lines.length && !blankAt(i) && !/^\s{0,3}(#{1,6}\s|>|`{3}|~{3})/.test(lines[i]) && !(MARK.test(lines[i]) && !/^\s*\d*[2-9]\d*[.)]/.test(lines[i]) && MARK.exec(lines[i])[1].length < 4); i++) {
        if (/^\s{0,3}(=+|-+)\s*$/.test(lines[i])) break;
        held.push(lines[i].trimStart());
      }
      const under = i < lines.length && /^\s{0,3}(=+|-+)\s*$/.exec(lines[i]);
      if (under && held.length === 1) { const n = under[1][0] === "=" ? 1 : 2; html += `<h${n}>${inline(held[0], files)}</h${n}>`; i++; continue; }
      const words = inline(held.join("\n"), files);
      html += tight ? words : `<p>${words}</p>`;
    }
    return html;
  }

  function inline(text, files) {
    const kept = [];
    const keep = html => `\u0001${kept.push(html) - 1}\u0001`;
    const link = url => esc(url.replace(/^<|>$/g, ""));
    let s = String(text).replace(/\u0001/g, "")
      .replace(/(`+)([\s\S]*?[^`])\1(?!`)/g, (m, q, c) => keep(`<code>${esc(c.replace(/^ (.*) $/, "$1"))}</code>`))
      .replace(/\\([!-/:-@[-`{-~])/g, (m, c) => keep(esc(c)))
      .replace(/<(https?:\/\/[^\s<>]+)>/g, (m, u) => keep(`<a href="${esc(u)}" target="_blank">${esc(u)}</a>`))
      .replace(/<\/?[A-Za-z][^<>]*>|<!--[\s\S]*?-->/g, m => keep(m));
    s = s.replace(/&(?!#?\w+;)/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
    s = s.replace(/!\[([^\]]*)\]\(\s*([^\s)]+)(?:\s+(?:"([^"]*)"|&quot;(.*?)&quot;))?\s*\)/g, (m, alt, url) => {
      const name = /^attachment:(.+)$/.exec(url);
      const file = name && isObject(files) && isObject(files[decode(name[1])]) ? files[decode(name[1])] : null;
      const kind = file && Object.keys(file).find(k => /^image\/(png|jpeg|gif|webp)$/.test(k));
      return keep(`<img src="${kind ? `data:${kind};base64,${textOf(file[kind]).replace(/\s/g, "")}` : link(url)}" alt="${alt.replace(/"/g, "&quot;")}">`);
    });
    s = s.replace(/\[((?:[^[\]]|\[[^\]]*\])*)\]\(\s*([^\s)]+)(?:\s+"([^"]*)")?\s*\)/g, (m, words, url, title) =>
      `${keep(`<a href="${link(url)}"${title ? ` title="${esc(title)}"` : ""}${/^#/.test(url) ? "" : ' target="_blank"'}>`)}${words}${keep("</a>")}`);
    s = s.replace(/(^|[\s(])(https?:\/\/[^\s<>\u0001]*[^\s<>\u0001.,;:!?)'"])/g, (m, before, url) => `${before}${keep(`<a href="${url}" target="_blank">${url}</a>`)}`);
    s = s.replace(/\*\*(?=\S)([\s\S]*?\S)\*\*/g, "<strong>$1</strong>").replace(/(^|[^\w])__(?=\S)([\s\S]*?\S)__(?!\w)/g, "$1<strong>$2</strong>")
      .replace(/\*(?=[^\s*])([\s\S]*?[^\s*])\*/g, "<em>$1</em>").replace(/(^|[^\w])_(?=[^\s_])([\s\S]*?[^\s_])_(?!\w)/g, "$1<em>$2</em>")
      .replace(/~~(?=\S)([\s\S]*?\S)~~/g, "<s>$1</s>").replace(/ {2,}\n/g, "<br>");
    while (/\u0001\d+\u0001/.test(s)) s = s.replace(/\u0001(\d+)\u0001/g, (m, n) => kept[n]);
    return s;
  }
  const decode = s => { try { return decodeURIComponent(s); } catch { return s; } };

  /**
   * HTML a cell or a Markdown text gave, through the page's sanitiser. The sanitiser lets no `data:` address by, and a
   * notebook's own pictures are written so: those that are pictures are set aside and put back after it.
   */
  function safe(html, sanitize) {
    const held = [];
    const marked = String(html ?? "").replace(/(\ssrc\s*=\s*)(["'])(data:image\/(?:png|jpeg|gif|webp);base64,[A-Za-z0-9+/=\s]+)\2/gi, (m, name, q, url) => ` src="nb-held-${held.push(url.replace(/\s/g, "")) - 1}"`);
    return sanitize(marked).replace(/src="nb-held-(\d+)"/g, (m, n) => (held[n] ? `src="${held[n]}"` : 'src=""'));
  }

  // ------------------------------------------------------------------------------------------------------------- outputs

  const MAP = "application/vnd.graticula.map+json";
  const FORMS = [MAP, "text/html", "image/svg+xml", "image/png", "image/jpeg", "image/gif", "text/markdown", "application/json", "text/latex", "text/plain"];
  /** The form of an output that is shown: the richest this page draws. `{ form, value }`, or null. */
  function shown(output) {
    if (!isObject(output.data)) return null;
    const form = FORMS.find(f => output.data[f] !== undefined && output.data[f] !== null);
    return form ? { form, value: /json$/.test(form) ? output.data[form] : textOf(output.data[form]) } : null;
  }
  /** A traceback or a print without the terminal's colour codes; a line written over itself keeps what was last. */
  const plain = text => String(text ?? "").replace(/\u001b\[[0-9;?]*[A-Za-z]/g, "").replace(/\r\n/g, "\n").replace(/[^\n]*\r(?!\n)/g, "");

  // -------------------------------------------------------------------------------------------------------------- a schedule

  /** What a schedule's form says as the fields of the portal's task; the time is in UTC, as the portal keeps it. */
  function fieldsOf({ every, hour = 0, minute = 0, weekday = "MON", day = 1 }) {
    const base = { minute: String(minute), hour: String(hour), dayOfMonth: "*", month: "*", dayOfWeek: "?" };
    return every === "hour" ? { ...base, hour: "*" } : every === "week" ? { ...base, dayOfMonth: "?", dayOfWeek: weekday } : every === "month" ? { ...base, dayOfMonth: String(day) } : base;
  }
  /** The other way: `{ every, … }`, or null for one written elsewhere that the form cannot say. */
  function whenOf(c) {
    const n = (v, most) => (/^\d+$/.test(v) && Number(v) <= most ? Number(v) : null);
    const minute = n(c.minute, 59), hour = n(c.hour, 23);
    if (minute === null || c.month !== "*") return null;
    const daily = /^[*?]$/.test(c.dayOfMonth) && /^[*?]$/.test(c.dayOfWeek);
    if (c.hour === "*" && daily) return { every: "hour", minute };
    if (hour === null) return null;
    if (daily) return { every: "day", hour, minute };
    if (/^[*?]$/.test(c.dayOfMonth) && /^(MON|TUE|WED|THU|FRI|SAT|SUN)$/i.test(c.dayOfWeek)) return { every: "week", hour, minute, weekday: c.dayOfWeek.toUpperCase() };
    return /^[*?]$/.test(c.dayOfWeek) && n(c.dayOfMonth, 31) ? { every: "month", hour, minute, day: Number(c.dayOfMonth) } : null;
  }

  const API = { read, write, blank, cell, insert, move, remove, duplicate, retype, isParameters, setParameters, parametersOf, literal, tokens, painted, indent, newline,
    markdown, safe, shown, plain, fieldsOf, whenOf, textOf, esc, MAP };
  if (typeof module === "object" && module.exports) module.exports = API;
  else root.GraticulaNotebook = API;
})(typeof window === "undefined" ? globalThis : window);
