"""
Physical left and right in our style sheets made logical, so a right-to-left page (Arabic, ADR-349) is turned whole.

    python tools/logical-css.py          rewrite wwwroot's own .css files and the <style> blocks of its pages
    python tools/logical-css.py --check  exit 1 if anything is still physical that this would rewrite

In a left-to-right page every rewritten property means what it meant, so English is drawn exactly as before:
margin-left is margin-inline-start, text-align: left is start, left: 8px is inset-inline-start: 8px. Left alone:
centring by left: 50% (a translateX(-50%) beside it would move the wrong way), what is inside @keyframes, a four-value
shorthand, and the libraries' sheets (ol.css).
"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
WWW = os.path.join(ROOT, "src", "Graticula.Host", "wwwroot")
SKIP = {"ol.css"}

SIDE = {"left": "inline-start", "right": "inline-end"}
RULES = [
    # margin-left: x → margin-inline-start: x (and padding, and border-left[-width|-color|-style])
    (re.compile(r"(?<![\w-])(margin|padding)-(left|right)(\s*:)"), lambda m: f"{m.group(1)}-{SIDE[m.group(2)]}{m.group(3)}"),
    (re.compile(r"(?<![\w-])border-(left|right)(-width|-color|-style)?(\s*:)"),
     lambda m: f"border-{SIDE[m.group(1)]}{m.group(2) or ''}{m.group(3)}"),
    (re.compile(r"(?<![\w-])border-(top|bottom)-(left|right)-radius(\s*:)"),
     lambda m: f"border-{'start' if m.group(1) == 'top' else 'end'}-{'start' if m.group(2) == 'left' else 'end'}-radius{m.group(3)}"),
    (re.compile(r"(?<![\w-])text-align(\s*:\s*)(left|right)\b"), lambda m: f"text-align{m.group(1)}{'start' if m.group(2) == 'left' else 'end'}"),
    (re.compile(r"(?<![\w-])float(\s*:\s*)(left|right)\b"), lambda m: f"float{m.group(1)}inline-{'start' if m.group(2) == 'left' else 'end'}"),
    (re.compile(r"(?<![\w-])clear(\s*:\s*)(left|right)\b"), lambda m: f"clear{m.group(1)}inline-{'start' if m.group(2) == 'left' else 'end'}"),
]
POSITION = re.compile(r"(?<![\w-])(left|right)(\s*:\s*)([^;}]+)")
# margin: top right bottom left, with right and left unequal, is a side the page would keep in Arabic: the heading
# of Content's "Item type" sat against the edge (2026-12-13). Written as block and inline pairs instead. A value
# with a function in it — calc(), var() with a fallback — is left as it is rather than split on its spaces.
SHORTHAND = re.compile(r"(?<![\w-])(margin|padding)(\s*:\s*)([^;}]+)")


def shorthand(m):
    value = m.group(3).strip()
    important = ""
    if value.endswith("!important"):
        value, important = value[: -len("!important")].strip(), " !important"
    parts = value.split()
    if "(" in value or len(parts) != 4 or parts[1] == parts[3]:
        return m.group(0)
    top, right, bottom, left = parts
    block = top if top == bottom else f"{top} {bottom}"
    return (f"{m.group(1)}-block{m.group(2)}{block}{important}; "
            f"{m.group(1)}-inline{m.group(2)}{left} {right}{important}")


def convert_block(css):
    """One declaration block's text; positions are rewritten unless the block centres by left: 50%."""
    for pattern, repl in RULES:
        css = pattern.sub(repl, css)
    css = SHORTHAND.sub(shorthand, css)
    centring = re.search(r"translate(X)?\(\s*-50%", css)

    def position(m):
        if centring and m.group(3).strip().startswith("50%"):
            return m.group(0)
        return f"inset-{SIDE[m.group(1)]}{m.group(2)}{m.group(3)}"
    return POSITION.sub(position, css)


def convert(sheet):
    # Comments are prose ("looked about right: the least …"): kept aside and put back untouched.
    kept = []
    sheet = re.sub(r"/\*.*?\*/", lambda m: kept.append(m.group(0)) or f"\x02{len(kept) - 1}\x02", sheet, flags=re.S)
    return re.sub(r"\x02(\d+)\x02", lambda m: kept[int(m.group(1))], convert_code(sheet))


def convert_code(sheet):
    out, i = [], 0
    # Walk the sheet, leaving @keyframes blocks whole and rewriting the declarations of every other block.
    for m in re.finditer(r"@(-webkit-)?keyframes[^{]*\{(?:[^{}]*\{[^{}]*\})*[^{}]*\}", sheet):
        out.append(re.sub(r"\{([^{}]*)\}", lambda b: "{" + convert_block(b.group(1)) + "}", sheet[i:m.start()]))
        out.append(m.group(0))
        i = m.end()
    out.append(re.sub(r"\{([^{}]*)\}", lambda b: "{" + convert_block(b.group(1)) + "}", sheet[i:]))
    return "".join(out)


def files():
    for folder, dirs, names in os.walk(WWW):
        dirs[:] = [d for d in dirs if d not in ("locales", "symbols")]
        for name in names:
            if name in SKIP:
                continue
            if name.endswith(".css") or name.endswith(".html"):
                yield os.path.join(folder, name)


def run(check):
    changed = 0
    for path in files():
        with open(path, encoding="utf-8") as f:
            text = f.read()
        if path.endswith(".css"):
            new = convert(text)
        else:
            new = re.sub(r"(<style[^>]*>)(.*?)(</style>)", lambda m: m.group(1) + convert(m.group(2)) + m.group(3), text, flags=re.S)
        if new != text:
            changed += 1
            print(os.path.relpath(path, ROOT))
            if not check:
                with open(path, "w", encoding="utf-8", newline="") as f:
                    f.write(new)
    return changed


if __name__ == "__main__":
    check = "--check" in sys.argv
    n = run(check)
    sys.exit(1 if check and n else 0)
