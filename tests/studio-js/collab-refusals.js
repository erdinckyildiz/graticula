// The sentences the server's collaboration code refuses with, read out of its source: what a page may have to show — ADR-372.
const fs = require("node:fs");
const path = require("node:path");

const HOST = path.join(__dirname, "../../src/Graticula.Host");

/** The strings of one argument list, those joined with `+` as one, and each value written into them as {0}, {1} … */
function strings(code) {
  const found = [];
  let now = null, joined = false;
  for (let i = 0; i < code.length;) {
    const at = /^(\$?)"/.exec(code.slice(i, i + 2));
    if (at) {
      i += at[0].length;
      let text = "";
      while (code[i] !== '"') {
        if (code[i] === "\\") { text += code[i + 1]; i += 2; continue; }
        if (at[1] && code[i] === "{" && code[i + 1] !== "{") {
          let deep = 0;
          do { if (code[i] === "{") deep++; if (code[i] === "}") deep--; i++; } while (deep);
          text += "\u0000";
          continue;
        }
        if (at[1] && (code.startsWith("{{", i) || code.startsWith("}}", i))) i++;
        text += code[i++];
      }
      i++;
      if (joined && now !== null) found[found.length - 1] += text; else found.push(text);
      now = text;
      joined = false;
      continue;
    }
    if (code[i] === "+") joined = true;
    else if (!/\s/.test(code[i])) joined = false;
    i++;
  }
  return found.map(t => { let n = 0; return t.replace(/\u0000/g, () => `{${n++}}`); });
}

function argumentsAt(code, at) {
  let deep = 0, inText = false, i = at;
  for (; i < code.length; i++) {
    if (inText) { if (code[i] === "\\") i++; else if (code[i] === '"') inText = false; continue; }
    if (code[i] === '"') inText = true;
    else if (code[i] === "(") deep++;
    else if (code[i] === ")" && --deep === 0) break;
  }
  return code.slice(at + 1, i);
}

/** Every sentence of the server's that names a refusal or a failure, once. */
module.exports = function refusals() {
  const files = [path.join(HOST, "PortalEndpoints.Collaborations.cs"),
    ...fs.readdirSync(path.join(HOST, "Collaboration")).map(f => path.join(HOST, "Collaboration", f))];
  const all = new Set();
  for (const file of files) {
    const code = fs.readFileSync(file, "utf8").replace(/^\s*\/\/.*$/gm, "");
    for (const found of code.matchAll(/(?:new CollaborationException|PortalError)\(/g)) {
      for (const text of strings(argumentsAt(code, found.index + found[0].length - 1))) if (/ /.test(text)) all.add(text);
    }
  }
  return [...all].sort();
};
if (require.main === module) console.log(module.exports().join("\n"));
