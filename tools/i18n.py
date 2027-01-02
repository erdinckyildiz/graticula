"""
The Studio's words, gathered and counted (ADR-349).

    python tools/i18n.py extract     write src/Graticula.Host/wwwroot/locales/catalog.json from the pages and scripts
    python tools/i18n.py coverage    say, for each language, how many of the catalog's words it has and which it lacks
    python tools/i18n.py missing tr  write the words Turkish lacks, with where each is used, as JSON on stdout
    python tools/i18n.py dropped [tr]  list translations that leave out a value (English grammar, mostly), for review

The key of a word is its English text with its white space made single, and a value written into it — `${...}` in a
template, or a string joined in with `+` — is `{0}`, `{1}` … in the order written. i18n.js translates a text node, or a
title, placeholder, aria-label or alt, whose text is a key or matches a key's pattern. Nothing here decides what a
reader sees: a word missing from a language is shown in English.
"""
import html
import json
import os
import re
import sys
from html.parser import HTMLParser

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
WWW = os.path.join(ROOT, "src", "Graticula.Host", "wwwroot")
LOCALES = os.path.join(WWW, "locales")
LANGUAGES = ["tr", "de", "es", "hi", "ar"]

# Scripts that are a library's, not ours, and say nothing a reader sees in our words.
# forms/api.js runs on another site's page, which loads no locale: its few words are for that site's developer.
SKIP_SCRIPTS = {"qrcode.js", "zxing.min.js", "ol.js", "i18n.js", "api.js"}
SKIP_DIRS = {"locales", "symbols", "lib", "vendor"}
# Names of the CIM's own, which a symbol's document carries and no reader sees (ADR-373).
CIM_NAMES = {"MySlope.py", "MySlope.rft.xml", "MySlope.rft.json", "{0}{1}px sans-serif", "JustBegin", "JustEnd", "LineBeginning", "LineEnd", "LineMiddle", "SegmentMidpoint", "WithFullGap", "WithHalfGap",
             "FaceNearPlane", "Scale+Transparency", "cimplay ol-unselectable ol-control",
             # Names of fields, tasks and a shader, sent or compared as they are (2026-12-29).
             "AcquisitionDate", "Aerial360Video", "AerialFrameVideo", "CreateImageCollection", "DeleteImageCollection",
             "GimbalPitchDegree", "GimbalRollDegree", "GimbalYawDegree", "GraticulaGlow", "ImageGeometry", "LabelSymbol3D",
             "OrientedImageryLayer", "PoseHeadingDegrees", "ProjectionType", "RelativeAltitude", "SequenceOrder",
             "Terrestrial360Video", "TerrestrialFrameVideo",
             # Names of a linear referencing system's own, and what its screen asks a layer for (ADR-378).
             "AddingEuclideanDistance", "AddingIncrement", "FeetUs", "HonorReferentLocation", "HonorRouteMeasure", "LeftAndRight",
             "MilesUs", "Retire", "Snap", "StayPut", "SteppingIncrement", "todate IS NULL", "({0}) AND locerror <> 'No Error'", "JobResult",
             "({0}) AND (routename = {1} OR routeid = {2} OR UPPER(routename) = {3} OR UPPER(routeid) = {4})"}
ATTRIBUTES = ("title", "placeholder", "aria-label", "alt", "aria-roledescription", "label")


def squash(text):
    return re.sub(r"\s+", " ", text).strip()


# A word is something a person reads: letters, and either a space or a capital first letter, and nothing that looks
# like code, a selector, a path, an identifier or a format.
CODEISH = re.compile(r"^[#.\[:@/]|=>|\bfunction\b\s*\w*\s*\(|\b(return|const|var)\b|\blet\s+[\[{\w][^=]*=|[{};]$|^[a-z]+[A-Z]\w*$|^[a-z0-9_\-]+$|^[A-Z0-9_]+$"
                     r"|^\w+://|\.(js|css|html|json|png|svg|glb|pbf)\b|^[\w\-]+(\s*,\s*[\w\-]+)+$|^\s*$|^[^A-Za-z]*$"
                     r"|^(GET|POST|PUT|DELETE|PATCH)\b|^(application|text|image)/|^--|^data-|^aria-|^on[a-z]+$"
                     # A run of HTML attributes, as a template's ' translate="no" dir="auto"' (2026-12-21).
                     r'|^([\w\-]+="[^"]*"\s*)+$'
                     # A condition or an order the page sends to a layer, as "esritask_status <> 3" (2027-01-02).
                     r"|^\(?[a-z]+(_[a-z]+)* ((=|<>|LIKE)( |$)|(IS NULL|DESC)\b)")


def is_word(text, markup=False):
    """Whether a text is something a reader is shown. Text between a page's tags is markup=True: it cannot be code,
    so the guards against JavaScript the reader mistook for words are not applied to it — they refused a page's
    "(UTC);" and its "). Only a member…" after a <span>, and left both in English (2026-12-13)."""
    t = squash(text)
    if len(t) < 2 or len(t) > 1500 or t in CIM_NAMES:
        return False
    # Judged without its values: "On, offering {0} tools.{1}" ends in a brace only because a value ends it, and was
    # refused as code until 2026-12-13.
    # A number beside a word in lower case — "{0} places" — is a count a reader sees, and was left in English.
    # So is the count as a sentence ("{0} categories.", "{0} saved."), 2026-12-27. A word between two values stays out
    # ("{0} by {1}"): as a pattern it would match titles people wrote, and translate the middle of them.
    counted = re.fullmatch(r"\{\d+\} [a-z]+²?(\{\d+\})?\.?", t) is not None
    # One word in brackets is a remark beside a label — "(optional)" — and was left in English everywhere until 2026-12-29.
    if re.fullmatch(r"\((optional|required|paused|none|empty|unknown|default|hidden|off|on)\)", t):
        return True
    # A state and its qualifier — "Started, failing" — is words, though a list of identifiers is written the same way;
    # the capital that begins it is what a list of keys or classes does not have (D-652).
    qualified = re.fullmatch(r"[A-Z][a-z]+(, [a-z]+( [a-z]+)*)+", t) is not None
    if not markup and not counted and not qualified and CODEISH.search(re.sub(r"\{\d+\}", "", re.sub(r"^\{\d+\}[.:] (?=\{|[A-Za-z])", "", t)).strip() or t):
        return False
    # Already another language's (the form app's Turkish words sit beside their English keys).
    if re.search(r"[ğışĞİŞ]|\b(ve|bir|için|değil|olarak|önce)\b", t):
        return False
    if not markup and "//" in t and not re.search(r"https?://", t):
        return False
    # Code the reader mistook for text, where a regular expression or a quote in a comment put it out of step.
    if not markup and re.search(r"\$\{|\)\s*;|;\s*else\b|\.push\(|\.has\(|^\W*[\)\];,]|\(UX sweep|^Handoff \d|\bADR-\d+\b.*\bfinding\b|^\"\]|\|\|$", t):
        return False
    # A field and a direction, as an orderByFields clause writes them ("N DESC", "COUNT_KIND ASC"): a query's, never read.
    if re.fullmatch(r"[A-Z_][A-Z0-9_]* (ASC|DESC)", t):
        return False
    # A constant of a format written in capitals with spaces ("CURRENT MAP EXTENT", a Print's extent type): a value the
    # page compares, never shown (2026-12-22).
    if re.fullmatch(r"[A-Z][A-Z0-9_]*( [A-Z][A-Z0-9_]*)+", t):
        return False
    # A drawing's path, a portal search, a CSS filter and a shader's line (2026-12-29).
    if not markup and re.search(r"^[Mm][\d. ]+[A-Za-z][\w ,.\-]*\d$|\btype:\"|\baccess:\w|^brightness\(|\bczm_|^\{\d\}(Path)?(Prefix|Suffix)$", t):
        return False
    letters = sum(ch.isalpha() for ch in t)
    # A unit symbol after its number ("{0} m", "{0} m²") is read, however short (ux review 6 of step 13, D8).
    if letters < 2 and not counted:
        return False
    plain = re.sub(r"\{\d+\}", "", t)
    if not counted and not re.search(r"[A-Za-z]{2}", plain):
        return False
    # A single word in lower case is almost always a value, a key or a class, not something read — unless it is
    # counted (above).
    if not counted and " " not in plain.strip() and not re.match(r"^[A-Z][a-z]", plain.strip()) and not plain.strip().endswith(("…", ":")):
        return False
    # SQL written around values (no lower-case letter beside its {0}s), an id of a kind and a value ("url:{0}"), and an
    # attribute as markup writes it: code, which a reader in step with the script finds too (2026-12-14).
    if re.search(r"\{\d+\}", t) and not re.search(r"[a-z]", t):
        return False
    if re.fullmatch(r"[a-z][a-z\-]*(:\{\d+\})+", t) or re.fullmatch(r'\w+="[^"]*"', t):
        return False
    # A link's rel words, and a list of CSS selectors with an attribute in it ("input, button, [tabindex]").
    if re.fullmatch(r"(noopener|noreferrer|nofollow)( (noopener|noreferrer|nofollow))*", t):
        return False
    if re.search(r"\[[\w\-]+\]", t) and re.fullmatch(r"[\w\-\s,\[\]=\"'.#:>()]+", t):
        return False
    # A list of CSS selectors with a class or an id in it ("a, input, .ddStrip"), and a class attribute's words led by
    # a camel-case class name ("ddTarget inline"): code, never read (2026-12-14).
    parts = [x.strip() for x in t.split(",")]
    if len(parts) > 1 and all(re.fullmatch(r"[.#]?[A-Za-z][\w\-]*", x) for x in parts) and any(x[0] in ".#" for x in parts):
        return False
    if re.fullmatch(r"[a-z]+[A-Z][A-Za-z0-9]*( [a-z][\w\-]*)*", t):
        return False
    # CSS, SQL and markup fragments.
    if re.search(r"^\s*[a-z\-]+\s*:\s*[^ ]+;|\bSELECT\b.*\bFROM\b|^<|^&\w+;$|^\w+\(.*\)$", t):
        return False
    return True


# ------------------------------------------------------------------------------------------------ JavaScript reading
def as_said(source, literals):
    """
    The texts a list of literals makes, as (line, parts): each literal, and each run of them that + joins around simple
    values, which is one sentence: 'Page ' + n + ' of ' + total. Pieces with only a + between them are never said alone.
    """
    out, k = [], 0
    while k < len(literals):
        line, parts, _, _ = literals[k]
        joined, alone, piece, j = list(parts), [], list(parts), k
        while j + 1 < len(literals):
            gap = source[literals[j][3]:literals[j + 1][2]]
            if re.fullmatch(r"\s*\+\s*", gap):
                joined.extend(literals[j + 1][1]); piece.extend(literals[j + 1][1]); j += 1; continue
            m = re.fullmatch(r"\s*\+\s*([^;,'\"`{}?:\n]{1,80}?)\s*\+\s*", gap)
            if m and m.group(1).count("(") == m.group(1).count(")") and not re.search(r"\b(return|var|let|const)\b|[=<>!]=?", m.group(1).replace("=>", "")):
                alone.append((line, piece)); piece = list(literals[j + 1][1])
                joined.append(None); joined.extend(literals[j + 1][1]); j += 1; continue
            break
        out.extend(alone + [(line, piece)])
        if alone:
            out.append((line, joined))
        k = j + 1
    return out


def js_literals(source):
    """
    Every string and template literal in a script, as (line, parts): a part is a str, or None where a value is written in.
    Comments and regular expressions are skipped. Strings joined with + are not joined here; as_said does that, and has done it for those inside a ${}.
    """
    out = []
    i, n, line = 0, len(source), 1
    last_sig = ""  # the last token that was not white space, to tell a regex from a division

    def regex_allowed():
        return last_sig == "" or last_sig in "(,=:[!&|?{};+-*%<>~^" or last_sig in ("return", "typeof", "case", "do", "else", "in", "of", "void", "new", "delete", "throw")

    def skip_regex(k):
        """From the / that opens a regular expression, the index just past it and its flags."""
        k += 1; in_class = False
        while k < n and source[k] != "\n":
            if source[k] == "\\": k += 2; continue
            if source[k] == "[": in_class = True
            elif source[k] == "]": in_class = False
            elif source[k] == "/" and not in_class: break
            k += 1
        k += 1
        while k < n and source[k].isalpha(): k += 1
        return k

    def read_template(start):
        nonlocal line
        j = start + 1
        parts, buf = [], []
        while j < n:
            ch = source[j]
            if ch == "\\":
                buf.append(source[j:j + 2]); j += 2; continue
            if ch == "`":
                parts.append("".join(buf)); return j + 1, parts
            if ch == "$" and j + 1 < n and source[j + 1] == "{":
                parts.append("".join(buf)); buf = []
                j, inner = read_expression(j + 2)
                parts.append(None)
                parts.extend(("\x00", inner))  # nested literals inside ${}, kept for the caller
                continue
            if ch == "\n":
                line += 1
            buf.append(ch); j += 1
        return j, parts

    def read_expression(j):
        """Reads to the } that closes a ${, returning nested literals found inside."""
        nonlocal line
        depth, inner, sig = 1, [], ""
        while j < n:
            ch = source[j]
            if ch == "\n":
                line += 1; j += 1; continue
            if ch in " \t\r":
                j += 1; continue
            if ch in "\"'":
                k, text = read_string(j); inner.append((line, [text], j, k)); j = k; sig = "str"; continue
            if ch == "`":
                start_line = line
                k, parts = read_template(j); inner.append((start_line, parts, j, k)); j = k; sig = "str"; continue
            if ch == "/" and j + 1 < n and source[j + 1] == "/":
                while j < n and source[j] != "\n": j += 1
                continue
            if ch == "/" and j + 1 < n and source[j + 1] == "*":
                k = source.find("*/", j + 2); k = n if k < 0 else k + 2
                line += source.count("\n", j, k); j = k; continue
            if ch == "/" and (sig == "" or sig in "(,=:[!&|?{};+-*%<>~^" or sig in ("return", "typeof", "case", "in", "of", "void", "new")):
                j = skip_regex(j); sig = "re"; continue
            if ch.isalnum() or ch in "_$":
                k = j
                while k < n and (source[k].isalnum() or source[k] in "_$"): k += 1
                sig = source[j:k]; j = k; continue
            if ch == "{": depth += 1
            elif ch == "}":
                depth -= 1
                if depth == 0: return j + 1, as_said(source, inner)
            sig = ch; j += 1
        return j, as_said(source, inner)

    def read_string(j):
        quote = source[j]; k = j + 1; buf = []
        while k < n and source[k] != quote:
            if source[k] == "\\" and k + 1 < n:
                nxt = source[k + 1]
                buf.append({"n": "\n", "t": "\t", "'": "'", '"': '"', "\\": "\\", "`": "`"}.get(nxt, nxt if nxt != "u" else source[k:k + 6]))
                k += 6 if nxt == "u" else 2
                continue
            if source[k] == "\n": break
            buf.append(source[k]); k += 1
        return k + 1, "".join(buf)

    while i < n:
        ch = source[i]
        if ch == "\n":
            line += 1; i += 1; continue
        if ch in " \t\r":
            i += 1; continue
        if ch == "/" and i + 1 < n and source[i + 1] == "/":
            while i < n and source[i] != "\n": i += 1
            continue
        if ch == "/" and i + 1 < n and source[i + 1] == "*":
            k = source.find("*/", i + 2); k = n if k < 0 else k + 2
            line += source.count("\n", i, k); i = k; continue
        if ch in "\"'":
            start_line = line
            k, text = read_string(i)
            out.append((start_line, [text], i, k)); i = k; last_sig = "str"; continue
        if ch == "`":
            start_line = line
            k, parts = read_template(i)
            out.append((start_line, parts, i, k)); i = k; last_sig = "str"; continue
        if ch == "/" and regex_allowed():
            i = skip_regex(i)
            last_sig = "re"; continue
        if ch.isalnum() or ch in "_$":
            k = i
            while k < n and (source[k].isalnum() or source[k] in "_$"): k += 1
            last_sig = source[i:k]; i = k; continue
        last_sig = ch; i += 1
    return out


def flatten(parts):
    """A template's parts, with the literals nested in its ${} returned beside it rather than inside it."""
    flat, nested, k = [], [], 0
    while k < len(parts):
        p = parts[k]
        if p == "\x00":
            nested.extend(parts[k + 1]); k += 2; continue
        flat.append(p); k += 1
    return flat, nested


def runs_of(parts):
    """
    The text a template draws, as runs: markup splits a run (a tag is not text), a value is {n}. A run is what one text
    node will hold, so it is what i18n.js will be asked to translate.
    """
    joined, index = [], 0
    for p in parts:
        if p is None:
            joined.append("\x01%d\x01" % index); index += 1
        else:
            joined.append(p)
    text = "".join(joined)
    runs = []
    # A tag may hold a value (href="${...}"): it is cut whole, values and all. A value inside a tag is not words; a value
    # inside one of the attributes a person reads is, as it is in a text: aria-label="Select ${name}" is "Select {0}",
    # which i18n.js matches as a pattern. Until 2026-12-23 those were left out, and 133 labels across the console stayed
    # English in every language (D-652).
    for piece in re.split(r"(<[A-Za-z/!][^<>]*>)", text):
        if re.match(r"^<[A-Za-z/!][^<>]*>$", piece):
            runs.append("")
            for value in re.findall(r'\b(?:title|placeholder|aria-label|alt|label)="([^"]*)"', piece):
                runs.append(html.unescape(re.sub(r"\x01(\d+)\x01", r"{\1}", value)))
            continue
        runs.append(html.unescape(re.sub(r"\x01(\d+)\x01", r"{\1}", piece)))
    out = []
    expanded = []
    for r in runs:
        # A run that begins inside a tag opened in another literal: its attributes' words, then what follows the tag.
        if re.search(r'^[^<]*\b[a-z\-]+="[^"]*"[^<]*>', r) or re.search(r'\b(?:class|id|type|href|data-[a-z\-]+)="', r):
            for value in re.findall(r'\b(?:title|placeholder|aria-label|alt|label)="([^"]*)"', r):
                expanded.append(value)
            r = r.rsplit(">", 1)[1] if ">" in r else ""
        expanded.append(r)
    for r in expanded:
        r = squash(r)
        # A run that is only values, or whose text is only around values, keeps its numbers from 0.
        used = re.findall(r"\{(\d+)\}", r)
        for new, old in enumerate(dict.fromkeys(used)):
            r = r.replace("{%s}" % old, "{#%d}" % new)
        r = r.replace("{#", "{")
        # Leading or trailing values are not part of the words.
        r = re.sub(r"^(\{\d+\}\s*)+(?=[A-Za-z])", lambda m: m.group(0), r)
        out.append(r)
    return out


def from_scripts(catalog):
    for folder, dirs, files in os.walk(WWW):
        dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
        for name in files:
            if not name.endswith(".js") or name in SKIP_SCRIPTS or name.endswith(".min.js"):
                continue
            path = os.path.join(folder, name)
            rel = os.path.relpath(path, WWW).replace(os.sep, "/")
            with open(path, encoding="utf-8") as f:
                source = f.read()
            literals = js_literals(source)
            # A literal that holds a line starting a doc comment or a function is this reader lost, not a page. Until
            # 2026-12-18 the reader of ${...} knew no regular expressions, and `/'/g`, `/"/g` or `/\//g` inside a
            # template sent it into a string that never closed: the last 2,465 lines of console.js were read as one
            # template, and 127 sentences — folders, backups, reports, the Inbox — never reached the catalog; three
            # other files lost smaller runs. Stop rather than drop words quietly.
            for line, _, start, end in literals:
                if re.search(r"\n(/\*\*|function |async function )", source[start:end]):
                    raise SystemExit(f"{rel}:{line}: a literal here runs over a doc comment or a function, so this reader "
                                     "lost its place — usually a regular expression it took for something else.")
            queue = as_said(source, literals)
            while queue:
                line, parts = queue.pop()
                flat, nested = flatten(parts)
                queue.extend(nested)
                for run in runs_of(flat):
                    if is_word(run):
                        catalog.setdefault(run, set()).add(f"{rel}:{line}")


# ----------------------------------------------------------------------------------------------------- page reading
class Page(HTMLParser):
    VOID = {"area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"}

    def __init__(self, rel, catalog):
        super().__init__(convert_charrefs=True)
        self.rel, self.catalog, self.skip, self.stack = rel, catalog, 0, []

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        skipping = tag in ("script", "style", "code", "pre", "textarea", "svg") or a.get("translate") == "no"
        # A textarea's placeholder is read even though its text is not.
        reads = (not skipping or tag == "textarea") and not self.skip and a.get("translate") != "no"
        if tag not in self.VOID:
            self.stack.append((tag, skipping))
            if skipping:
                self.skip += 1
        if reads:
            for name in ATTRIBUTES:
                if a.get(name) and is_word(a[name]):
                    self.catalog.setdefault(squash(a[name]), set()).add(f"{self.rel}:{self.getpos()[0]}")

    def handle_endtag(self, tag):
        # Close back to the element this ends, as a browser does with one left open.
        if not any(t == tag for t, _ in self.stack):
            return
        while self.stack:
            t, skipping = self.stack.pop()
            if skipping:
                self.skip -= 1
            if t == tag:
                break

    def handle_data(self, data):
        if not self.skip and is_word(data, markup=True):
            self.catalog.setdefault(squash(data), set()).add(f"{self.rel}:{self.getpos()[0]}")


def from_pages(catalog):
    for folder, dirs, files in os.walk(WWW):
        dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
        for name in files:
            if name.endswith(".html"):
                path = os.path.join(folder, name)
                rel = os.path.relpath(path, WWW).replace(os.sep, "/")
                with open(path, encoding="utf-8") as f:
                    text = re.sub(r"<!--.*?-->", lambda m: "\n" * m.group(0).count("\n"), f.read(), flags=re.S)
                Page(rel, catalog).feed(text)


# --------------------------------------------------------------------------------------------------------- commands
def from_sheets(catalog):
    """Words a style sheet writes itself — content: "Select all" — which i18n.js writes again translated. Every one is
    text by construction, so the guards against code do not apply; a lone symbol ("→", "·") has no letters and is
    left out (ux review 2026-12-13: "Select all" and "Switch to" stayed English on every phone)."""
    for dirpath, dirnames, filenames in os.walk(WWW):
        dirnames[:] = [d for d in dirnames if d not in ("locales", "symbols")]
        for name in filenames:
            if name == "ol.css" or not name.endswith((".css", ".html")):
                continue
            path = os.path.join(dirpath, name)
            rel = os.path.relpath(path, WWW).replace(os.sep, "/")
            with open(path, encoding="utf-8") as f:
                text = f.read()
            if name.endswith(".html"):
                text = "\n".join(re.findall(r"<style[^>]*>([\s\S]*?)</style>", text))
            text = re.sub(r"/\*[\s\S]*?\*/", lambda m: "\n" * m.group(0).count("\n"), text)
            for m in re.finditer(r'content:\s*([^;}]*)', text):
                for literal in re.findall(r'"((?:[^"\\]|\\.)*)"', m.group(1)):
                    word = squash(literal)
                    # "\25BC" is a character written by its code, not a word.
                    if re.search(r"[A-Za-z]{2}", re.sub(r"\\[0-9A-Fa-f]{1,6}\s?", "", word)):
                        line = text.count("\n", 0, m.start()) + 1
                        catalog.setdefault(word, set()).add(f"{rel}:{line}")


def from_itself(catalog):
    """i18n.js is skipped as a script — most of its strings are its own machinery — but the few words it puts on the
    page itself, such as the picker's "Browser's language", are page words like any other. They are the literals it
    assigns to textContent, and only those."""
    path = os.path.join(WWW, "i18n.js")
    with open(path, encoding="utf-8") as f:
        source = f.read()
    for m in re.finditer(r"(?:\.textContent\s*=\s*|\bt\()\"([^\"\\]+)\"", source):
        line = source.count("\n", 0, m.start()) + 1
        before = source[source.rfind("\n", 0, m.start()) + 1:m.start()]
        if "//" in before or "/*" in before or before.lstrip().startswith("*"):
            continue  # an example in a comment, not a word on the page
        catalog.setdefault(m.group(1), set()).add(f"i18n.js:{line}")


def refusals():
    """The server's sentences a view's dialog shows (VIEW_REFUSALS in console.js): words whatever they look like. One
    that holds the word "function" was taken for code, and no language had it while coverage said nothing was missing
    (2026-12-27)."""
    with open(os.path.join(WWW, "console.js"), encoding="utf-8") as f:
        listed = re.search(r"const VIEW_REFUSALS = \[(.*?)\n\];", f.read(), re.S).group(1)
    return [json.loads(f'"{one}"') for one in re.findall(r'^  \["\w+", "((?:[^"\\]|\\.)*)"\],$', listed, re.M)]


# What the server answers wherever a name is chosen (ErrorResponse.cs, 23505): said on many screens, written on none.
SERVER_SAYS = [
    # ADR-400: mail and the links in it.
    "A new password is not sent by e-mail here. Ask your administrator for one.",
    "A password is not sent over a connection that is not encrypted. Choose STARTTLS or TLS, or leave the user name empty.",
    "Enter the address that e-mail comes from.",
    "Enter the address that the test e-mail goes to.",
    "Enter the mail server's name.",
    "Enter the password again: it is not sent to another mail server than the one it was entered for.",
    "Enter this site's address, such as https://maps.example.com. Links in an e-mail begin with it.",
    "Enter your user name or your e-mail address.",
    "Five of these were sent to this member in the last hour. Try again later.",
    "Mail was turned off before this was sent.",
    "That is not an e-mail address.",
    "An invitation needs the member's e-mail address.",
    "The connection could not be encrypted: the mail server's certificate is not trusted, or the port expects another kind of connection.",
    "The mail server asks for a user name and password.",
    "The mail server did not accept the user name and password.",
    "The mail server did not finish in {0} seconds.",
    "The mail server does not offer STARTTLS on this port.",
    "The mail server is on this server's own network. An organization may use one there only where the deployment sets Graticula:MailAllowPrivate.",
    "The mail server refused it: {0}",
    "The mail server's name does not resolve.",
    "The mail server's name is not a host name or an address.",
    "The password was sealed with a key this server does not hold. Enter it again.",
    "The port is 1 to 65535.",
    "The sender's name is at most 100 characters.",
    "There is no item here by that id that you may open.",
    "This mail was sealed with a key this server does not hold.",
    "This member has no e-mail address that mail can be sent to.",
    "This organization sends no e-mail. Its administrator sets a mail server on Organization > Settings > General.",
    "Too many links were asked for from your address. Try again in an hour.",
    "What answered is not a mail server, or the port expects another kind of connection.",
    "An invitation was sent to {0}. Its link works once, for 7 days.",
    # What the dashboard designer says after an edit: they begin with values, so the reader of scripts takes them for code.
    "Drafts, {0} drafts",
    "A Word document (.docx) of at most 10 MB, whose text holds placeholders such as ${question}, ${#repeat} … ${/} and ${if …} … ${/}. It is checked against the form's questions; a placeholder that cannot be filled is listed with its paragraph. A template with the same name is replaced.",
    "A SQL",
    "{0}: {1}. Not saved yet.",
    # A filter's operator and its fields' names, read as code for the same reason.
    "contains",
    "Period, condition {0}",
    "Unit, condition {0}",
    "Value, condition {0}",
    "Field, condition {0}",
    "Operator, condition {0}",
    "{0}: {1}. Fewer than two series are drawn as bars, so they are no longer stacked. Not saved yet.",
    "backups",
    "Who · From",
    "version {0}",
    "schema {0}",
    "The pixel type's full range ({0})",
    "Settings: Member roles",
    # Phrases that were left half English, found by reading every text once more (2026-12-31).
    "project news",
    "collaborations",
    "installation report",
    "offline map file clean-up",
    "offline map refresh",
    "scheduled notebooks",
    "scene package clean-up",
    "scene layer updates",
    "stream feeds and rules",
    "workflow jobs",
    "scheduled backup",
    "log clean-up",
    "history clean-up",
    "attachment clean-up",
    "recycle bin expiry",
    "image overviews",
    "Pausing it stops every hosted layer until it resumes, as a schema change or a restore needs.",
    "Pausing it stops every organization's hosted layers until it resumes, as a schema change or a restore needs.",
    ", then {0}",
    "{0}, {1}, as CSV",
    "Read at {0}",
    "Updated {0} · published {1}",
    "Last used {0} · {1} request{2} in 30 days",
    "{0} × {1} degrees",
    "{0} assignee chosen.",
    "{0} assignees chosen.",
    "id {0}",
    "feature layer · id {0}",
    "Point layer · id {0}",
    "MultiPoint layer · id {0}",
    "LineString layer · id {0}",
    "MultiLineString layer · id {0}",
    "Polygon layer · id {0}",
    "MultiPolygon layer · id {0}",
    "table · id {0}",
    "layer",
    "layers",
    "image service",
    "WMS and WFS",
    "WMS and WCS",
    "FeatureServer and MapServer",
    ", set in",
    "OpenAI-compatible server at the address {0}",
    "{0} (OpenAI-compatible server)",
    "Open app (opens in a new tab)",
    "Open link (opens in a new tab)",
    "Open form (opens in a new tab)",
    "Preview form (opens in a new tab)",
    "{0} role{1}, {2} privilege{3}",
    "Z and M ordinates",
    "Z and M ordinates, served flat",
    "last heard",
    "Outbox, {0} records waiting",
    "Outbox, 1 record waiting",
    "The ground is flat. Only the scene's owner can change it.",
    "Close data attribution",
    "{0} to {1}",
    "No group '{0}'.",
    "; MotherDuck: set",
    "under",
    "optional",
    "pairs",
    "edits",
    "editable",
    "carries",
    "current",
    "content",
    "sharing",
    "groups",
    "features",
    "none",
    # The form app's own sentences inside a question (2026-12-31).
    "1 point.",
    "Point {0} added on the map.",
    "Remove point {0}",
    "Point {0}",
    "{0} points; the area is closed.",
    "The form could not be saved on this device: {0}",
    # Seen on the screens and in no catalog, 2026-12-31 (ADR-349 condition 4): a role's privileges and a surface's rule as
    # the server says them, and the halves of a sentence around a name drawn as code, which the reader of templates joins.
    "{0} group{1} you are in",
    "{0} group{1} you can join",
    "; any other group is joined when its owner or a manager adds you.",
    ", and cannot be changed later.",
    "Counted from the day this server began counting. Every request counts, and one map view asks for many tiles.",
    "and",
    "or",
    "with",
    "Copy the return address",
    "Tile address, with {level}, {col} and {row}",
    "Failed to fetch",
    "your organization's model server · {0}",
    "In the app, choose to enter a setup key; it is time-based. The app lists it as",
    "in the folder {0}",
    ", and how it is drawn is set by its owner under Studio's Display. Sharing and status are where every service's are.",
    ". A greyed operation is one the service does not offer; a client asking for it is refused with the reason.",
    ": not an INSPIRE service.",
    ". Hosted data belongs to the service that holds it, so it waits with the service in the recycle bin for {0} days, and is restored with it.",
    ", {0}, and no service's can be larger than {1}, this server's ceiling",
    ": the name of the layer its answers go to. Empty names it after the item's title.",
    ". A Turkish form's buttons are in Turkish.",
    ": an expression naming each record in the outbox, such as",
    "The organization used {0} tokens this month. Calls: {1}. No organization limit is set.",
    "The return address is on the clipboard.",
    "The MCP address is on the clipboard.",
    "The item ID is on the clipboard.",
    "gives each person the records they sent;",
    "{0} — Your locator",
    "Create one with its payload URL and the events it is for.",
    "Read items shared with them. Reading is governed by sharing, not by privilege.",
    "Held by {0} member{1}: saving changes what they can do, at their next request.",
    "Create items and own them. Everything else about content starts here.",
    "Publish a hosted feature layer — upload data and turn it into a service this server stores and serves. Needs Create content.",
    "Publish a hosted tile layer, which is the same upload served as pre-cut tiles instead of features. Needs Create content.",
    "Publish a Python toolbox as a geoprocessing service — code this server runs, in a fenced process with no network, for everybody it is shared with. Needs Create content.",
    "Edit features in layers shared with you, subject to whatever the layer itself allows.",
    "Edit and delete any feature in those layers, including ones somebody else created. Wider than it sounds: it is the difference between correcting your own work and correcting everybody's. Includes Edit features.",
    "Use the assistant and its helpers where the organization has turned them on. It acts with this member's own privileges, so this decides who spends the organization's AI provider account, not what can be done.",
    "Share an item with everybody signed in to this organization.",
    "Share an item with the members of every organization on this server. Anybody signed in to any of them reads it; somebody who has not signed in does not.",
    "Share an item with anybody at all. This is the one that puts data on the internet, and it is deliberately separate from sharing to the organization.",
    "Create a group. Whoever creates one owns it.",
    "Delete a group you own. Owning one is not the same as being allowed to remove it, which is why this is its own privilege. Needs Create groups.",
    "Add and remove a group's members — for groups you own or manage, not for every group on the server.",
    "Share an item you own with a group you belong to, making it readable by that group and by nobody else. Needs Create content.",
    "Register a database this server does not own. The credential is stored here and every layer published over it reaches whatever that credential reaches. Needs Create content.",
    "Create members, disable them, and reassign what they own. Not enough on its own to change what anybody is allowed to do.",
    "Grant and revoke roles and user types, and change what a role confers. Somebody with this decides what everybody else may do.",
    "Read every item regardless of who it is shared with. Using it is recorded in the audit log, because an administrator reading private content is legitimate and has to leave a trace.",
    "Update, delete and reassign any item on the server, including ones shared with nobody. Includes View all content.",
    "Change how people sign in and stay signed in: certificates, session lifetime, password rules and the authentication settings. It does not read content, and it can decide who reaches it.",
    "Operate the server itself — migrations, connection pools, background workers, cache pinning and the operational screens that show what it is doing.",
    "Not available on this server: GeoParquet on the web or in S3: put DuckDB's httpfs extension in",
    ". Every table in its",
    ": DuckDB does not keep one in a database file, so this is the one place the file's coordinates are said to be in EPSG:4326, 3857 or another code — and a table whose coordinates cannot be in it is refused when it is published.",
    ": every",
    ". Leave the keys empty for a public bucket.",
    "s3://bucket/prefix/ or https://example.org/data/roads.parquet",
    "Usable",
    "Connected. PostGIS {0}, {1} publishable table{2} with geometry and {3} without, which publish as tables, visible to this credential.",
    "Services published into it answer at {0}.",
    "None listed: no website may frame a scene, and Studio does not offer the embed code. List sites with",
    "and a restart.",
    ": people who cannot see it get the ground without it.",
    "is what the map viewer reported from a browser, which is where a failure that never reached the server shows up. What the server itself reported is in",
    ", each for {0} s",
    "{0} table{1} · {2} of attachments",
    "every origin",
    "Every origin may read this server's services; this console's sign-in never counts across origins. A page on another origin reads what an anonymous caller reads, or what a token it holds reads: credentialed requests are allowed, as ArcGIS's own portal allows them, but this console's session cookie never counts on a request from another origin. The administrative surfaces answer no origin at all. Set Graticula__CorsOrigins to 'none' or to a comma-separated list of origins to narrow this.",
    "listed only what the caller may see",
    "the service's sharing scope",
    "public by design",
    "the owner of the folder or item, or an administrator",
    "the system service's sharing scope",
    "an administrative privilege, whatever the service's sharing",
    ", above, for the coordinate system everything is served in.",
    ", fixed when it was made.",
    "Capabilities",
    "{0} services are kept warm on this server, which keeps at most {1}.",
    "What the server knows about each {0}, all owned by {1}. Its fields, style, time column and visible range are the publisher's, set in",
    "What the server knows about each {0}. Its fields, style, time column and visible range are the publisher's, set in",
    ". The service's own addresses are on General.",
    "{0} UTC ({1} your time)",
    "{0} machine{1} · {2} serving · directories not shared",
    "are not responding, probably being restarted on the new build. Upgrade one machine at a time: put it under Maintenance here, install the new build and restart its server, then press Start on its row.",
    "On the chart ({0})",
    "Location permission was refused. You can type the coordinates instead.",
    "You can type the coordinates instead.",
    "Saved for offline use. This browser may still clear it if the device runs short of space.",
    "Data provided by:",
    # A data source's platform and authentication.
    "MySQL or MariaDB",
    "GeoParquet folder",
    "GeoParquet on the web or in S3",
    "DuckDB file",
    "PostgreSQL with PostGIS",
    "None (files on this server)",
    "Access token",
    "Database authentication",
    # What an enterprise geodatabase's class is to a listing and a publish (GeodatabaseClasses.cs, GeodatabaseSources.cs,
    # Postgres/Oracle/SqlServerGeodatabase.cs; ADR-389).
    "Branch versioned: the default version is read",
    "Archived: the current rows are read",
    "Versioned: the default version is read",
    "Esri ST_GEOMETRY",
    "'{0}' is branch versioned in an enterprise geodatabase, and this account cannot see all of the columns its default "
    "version is told from: the object id, GDB_FROM_DATE and GDB_IS_DELETE. Grant select on the whole table (ADR-389).",
    "'{0}' is versioned in an enterprise geodatabase (registration {1}): its edits are kept in delta tables beside it, and it "
    "is read through its versioned view, '{2}', which is not there or which this account may not read. Make the view with "
    "ArcGIS Pro's Create Versioned View tool, or grant select on it (ADR-389).",
    "'{0}' is a column the geodatabase numbers its own history with, and a feature's number in it changes with every edit. "
    "Name the class's object id, '{1}' instead.",
    "Its column {0} holds no shape yet, and a geodatabase's reference is read from one.",
    "Its shapes are in the geodatabase's spatial reference {0}, which names no EPSG code this server could look up.",
    "It has no whole-number object id column, which ArcGIS needs.",
    "The geodatabase's labels, domains and subtypes could not be read, so the layer has its column names.",
    "The edits of '{0}' are not tracked: {1}.",
    "Layer '{0}' cannot be edited: {1}.",
    "it is read from an enterprise geodatabase whose table keeps more than the rows a reader sees, or a shape type only "
    "ArcGIS writes, so it is served read only (ADR-389). Edit it with ArcGIS, or import it to have a copy that can be edited here",
    "An attachment is an edit of its feature, and this layer has none: {0}.",
    "A history is a trigger and a table beside the layer's, and this layer's table is a geodatabase's: {0}.",
    # What a knowledge graph answers (Knowledge/*.cs, Cypher*.cs, PostgresKnowledgeStore.cs; ADR-388).
    "You may read this graph and not change it.",
    "There is no entity “{0}” for the relationship.",
    "The graph's types cannot be read: {0}",
    "At most {0} things are changed at once.",
    "The graph has no type “{0}”.",
    "Nothing in the graph has a property “{0}”.",
    "“{0}” is one value.",
    "“{0}” is a whole number.",
    "“{0}” is a number.",
    "“{0}” is yes or no.",
    "“{0}” is a day, such as {1}.",
    "“{0}” is a day and a time, such as {1}.",
    "“{0}” is one of {1}.",
    "“{0}” is an address that begins with http or https.",
    "“{0}” has at most {1} characters.",
    "“{0}” is a GeoJSON point, line or area in longitude and latitude.",
    "“{0}” has too many points.",
    "“{0}” has to be filled in.",
    "“{0}” begins at {1}, not at “{2}”.",
    "“{0}” ends at {1}, not at “{2}”.",
    "“{0}” still has {1} in the graph. Remove them first, or keep the type.",
    "“{0}” of “{1}” has values already, and they would not be of its new type. Add another property instead.",
    "“{0}” has relationships with “{1}”. Remove them first, or let it be between them.",
    "Some of “{0}” have the same “{1}”, so it cannot tell them apart.",
    "There is no property “{0}”.",
    "There is no type of entity “{0}”.",
    "There is no type of relationship “{0}”.",
    "There is no “{0}” with the key “{1}”.",
    "There is a “{0}” with the “{1}” “{2}” already.",
    "One of them has the same key as an entity that is here already.",
    "A relationship to be changed is not here any more.",
    "An entity one of the relationships is at was taken away meanwhile.",
    "An entity to be changed is not here any more.",
    "Somebody else changed it after you opened it.",
    "Too many questions are being answered at this moment. Ask again shortly.",
    "The question takes longer than {0} seconds. Say more of what is looked for, or follow fewer relationships.",
    "What is returned beside a count, a sum or a list has to be returned by itself too.",
    "With DISTINCT, only what is returned can order the answer.",
    "The pattern after =~ is not a regular expression.",
    "The question needs more room than there is. Say more of what is looked for.",
    "The question is too long.",
    "The question reckons with a value that it cannot be reckoned with.",
    "The answer is too large. Return less, or fewer rows with LIMIT.",
    "The two are among too many relationships for a way to be looked for between them.",
    "A query only reads, so {0} is not answered here. Entities and relationships are changed in the graph's page.",
    "{0} is not answered here. The shortest way between two entities is found in the graph's page.",
    "A list made from another one is not answered here.",
    "A pattern has at most 20 relationships.",
    "An entity has one type here. For either of two, put a vertical bar between them.",
    "CALL is not answered here.",
    "UNION is not answered here: ask the two queries one after the other.",
    "Only count has a * in its brackets.",
    "The fewest relationships are more than the most.",
    "The query has too many parts.",
    "The query is nested too deeply.",
    "The query is too long. Give a long list as a parameter.",
    "The query is too long. Reckon a part of it first, in a WITH.",
    "The query is too long.",
    "The query reckons too much in one place. Reckon a part of it first, in a WITH.",
    "There is nothing to return.",
    "Write a query, such as MATCH (n) RETURN n LIMIT 10.",
    "${0} has no value: give it one beside the query.",
    "Give “{0}” a name with AS: what goes on has to have one.",
    "Say how far to go, at most {0}: *1..{1}.",
    "Two things are called “{0}”.",
    "{0} cannot stand around another count, sum or list.",
    "{0} does not take DISTINCT.",
    "{0} takes one thing in its brackets.",
    "{0} takes {1} things in its brackets.",
    "{0}(…) is not a function that is answered here.",
    "{0}(…) is not answered here.",
    "{0} takes a whole number.",
    "“{0}” is not an entity.",
    "“{0}” is the name of something already.",
    "A comment is not closed, at character {0}.",
    "A name in ` is not closed, at character {0}.",
    "A parameter has no name, at character {0}.",
    "A text is not closed, at character {0}.",
    "A whole number should be here, at character {0}.",
    "That number is too large, at character {0}.",
    "“{0}” has no meaning here, at character {1}.",
    "“{0}” is where a name should be, at character {1}.",
    "“{0}” is where a property should be, at character {1}.",
    "“{0}” is where a type should be, at character {1}.",
    "“{0}” is where a value should be, at character {1}.",
    "“{0}” is where the end should be, at character {1}.",
    "“{0}” is where {1} should be, at character {2}.",
    "The query ends where a name should be.",
    "The query ends where a property should be.",
    "The query ends where a type should be.",
    "The query ends where a value should be.",
    "The query ends where {0} should be.",
    "Two types are called “{0}”.",
    "Two properties of “{0}” are called “{1}”.",
    "“{0}” has more than {1} properties.",
    "“{0}” of “{1}” cannot tell its entities apart: choose a property with a short value.",
    "Reopen the job first.",
    "{0} cannot open this workflow. Share the item with them first.",
    "The members of {0} cannot open this workflow. Share the item with the group first.",
    "That is for whoever edits the workflow.",
    # What location sharing answers (Field/*.cs; ADR-398).
    "Sign in to see where people are.",
    "Locations are shared inside one organization only, and you are a member of another.",
    "Location sharing is turned off in this organization.",
    "No view shows your location, so it is not collected.",
    "There is nobody here by that id whose location you may see.",
    "Positions are kept for 1 to 365 days.",
    "The time between two positions is 10 to 600 seconds.",
    "Give the view a name of at most 100 characters.",
    "A view shows at most 1,000 people, to at most 1,000.",
    "There is no such view.",
    "There is already a view named '{0}'.",
    "'{0}' is not a member of this organization.",
    # What a scheduled report answers and why a part of it could not be made (Reports/*.cs, GroundTiles.cs; ADR-404).
    "The map could not be drawn.",
    "'{0}' was not drawn: its address is not one of this server's services.",
    "'{0}' was not drawn: it names no service. A feature collection or graphics in the web map are not printed by this server.",
    "The map could not be read.",
    "The server answered {0}.",
    "The server is starting.",
    "There is no data quality check here that the report may open.",
    "There is no web map here that the report may open.",
    "'{0}' is not the name of a field.",
    "'{0}' saved this report and may no longer sign in. Somebody else has to save it.",
    # Authorize.NotVisible, which a report's or a check's part shows as its reason.
    "No service '{0}' is visible to you. It may not exist, or it may not be shared with you — this response is "
    "deliberately the same for both, so that service names cannot be discovered by guessing.",
    "The layer '{0}' is gone or is not shared with you.",
    "It is not known with whose rights to make this report. Open it and save it.",
    "None of what the report shows could be read.",
    "The report has no content.",
    "The report has no parts yet.",
    "The report is no longer there.",
    "The report is {0} MB, and at most {1} MB is kept. Show fewer rows or fewer maps.",
    "The server failed at this report. Its log says more.",
    "The ground was not drawn: OpenStreetMap's tiles are in Web Mercator, and this map is not.",
    "The ground was not drawn: OpenStreetMap's tiles could not be read a while ago.",
    "The ground was not drawn: OpenStreetMap's tiles could not be read.",
    "The ground was not drawn: the picture is too large for it.",
    "Only whoever may change this report may choose whom it is sent to.",
    "Only whoever may change this report may look at it before it is saved.",
    "Only whoever may change this report may make it.",
    "Only whoever may change this report may see whom it is sent to.",
    "Sign in to see a scheduled report.",
    "The report is too long.",
    "There is no scheduled report here that you may open.",
    "This report is no longer kept. Only the last ones are.",
    "This report was sent {0} times in the last day, which is the most. Make it without sending it, or send it tomorrow.",
    "A report runs every day, on a day of the week from 1 to 7, or on a day of the month from 1 to 28.",
    "The time a report runs at is written as 02:00.",
    "'{0}' is not an e-mail address.",
    "A number of '{0}' is a count, sum, avg, min or max.",
    "A number of '{0}' names no field.",
    "A page is a4, a3 or letter.",
    "A part has an id of at most 60 characters.",
    "A report has at most {0} parts.",
    "A report is JSON.",
    "A report is a JSON object.",
    "A report is sent to at most {0} members, {1} groups and {2} other addresses.",
    "Something in the report is not of the kind it should be.",
    "The chart '{0}' is a bar, column, line or pie.",
    "The time '{0}' is about is a day, week, month or year.",
    "Two parts have the id '{0}'.",
    # What a data quality check answers and why a rule could not be checked (Quality/*.cs; ADR-403).
    "Sign in to see what a data quality check found.",
    "There is no data quality check here that you may open.",
    "Only whoever may change this check may run it.",
    "Only whoever may change this check may try its rules.",
    "Only whoever may change this check may choose whom its findings are given to.",
    "A rule is JSON.",
    "A data quality check is a JSON object.",
    "A data quality check is JSON.",
    "A check has at most {0} rules.",
    "Two rules have the id '{0}'.",
    "Something in the check is not of the kind it should be.",
    "A check runs every day, on a day of the week from 1 to 7, or on a day of the month from 1 to 28.",
    "The time a check runs at is written as 02:00.",
    "There is no time zone '{0}'.",
    "A rule has an id of at most 60 characters.",
    "'{0}' is of a kind that is not known: '{1}'.",
    "'{0}' names no layer.",
    "'{0}' needs '{1}'.",
    "'{0}' needs a smallest or a largest value.",
    "The smallest and the largest value of '{0}' are numbers.",
    "'{0}' compares with =, !=, <, <=, > or >=.",
    "The pattern of '{0}' cannot be read: {1}",
    "Whoever saved this check sees no layer {0} in a service '{1}'.",
    "The rows of '{0}' are not given out.",
    "'{0}' has no whole-number id, by which its features could be told apart.",
    "Whoever saved this check may not edit '{0}', where its findings are kept.",
    "The condition cannot be read: {0}",
    "This layer has no field named '{0}'.",
    "'{0}' has no field '{1}'.",
    "'{0}' has more than {1} different values in '{2}'.",
    "'{0}' is a table: its rows are nowhere.",
    "'{0}' holds no lines, and only a line has ends.",
    "'{0}' holds points, which have no size.",
    "'{0}' holds no areas that anything could be inside.",
    "'{0}' has more than {1} features to compare. Say which ones the rule is about.",
    "The shapes could not be compared: {0}",
    "The field '{0}' has no list of values, and the rule gives none.",
    "'{0}' is not a date as 2027-01-31, and '{1}' holds dates.",
    "'{0}' is not a number, and '{1}' is compared with one.",
    "'{0}' saved this check and may no longer sign in. Somebody else has to save it.",
    "The check has no content.",
    "It is not known with whose rights to run this check. Open it and save it.",
    "The check has no rules yet.",
    "The server failed at this check. Its log says more.",
    "The server failed at this rule. Its log says more.",
    "'{0}' is not a layer that findings are kept in: it has no field '{1}'. Set up the findings again.",
    "Some findings could not be written: {0}",
    # What a workflow's jobs answer and how their steps fail (Workflows/*.cs; ADR-387).
    "There is no workflow here that you may open.",
    "Changing this job is for those who work on it and for the workflow's managers.",
    "That is for the workflow's managers.",
    "That is for whoever created the job or has it, and for the workflow's managers.",
    "The job is no longer at that step: somebody may have finished it.",
    "The job is on hold: resume it first.",
    "The job is over: reopen it to change it.",
    "Trying a step again is for whoever has the job and for the workflow's managers.",
    "{0} has taken this step.",
    "This step is not yours to do.",
    "{0} is a number.",
    "{0} is at most 1,000 characters.",
    "{0} is needed to create the job.",
    "{0} may not be left empty.",
    "There is no member '{0}' who may sign in.",
    "A job has at most {0} files.",
    "Only the groups the workflow names create jobs in it.",
    "No path from this step fits the job.",
    "It is not known with whose rights to do this. Open the workflow's design and save it, then create the job again.",
    "'{0}' saved this workflow and may no longer sign in, so nothing is done for them. Somebody else has to save it.",
    "{0} answered {1}.",
    "{0} could not be reached: {1}",
    "The address answered something that is not JSON, or more than 1 MB of it, so nothing of it could be kept in the job's fields.",
    "The cell was stopped.",
    # What a notebook answers (Notebooks/*.cs, PortalEndpoints.Tasks.cs; ADR-385).
    "A cell did not stop when it was asked to, so its Python was ended. Start it again to go on.",
    "A cell failed, and the ones after it were not run.",
    "Nothing was run for {0} minutes. Start it again to go on.",
    "Python did not start within two minutes.",
    "Python ended while a cell ran, and what the cells had named went with it. Start it again to go on.",
    "Sign in to run a notebook.",
    "A cell here cannot ask for input. Write the value in the cell, or in a cell whose values a run may set.",
    # ADR-396: what a site says of the machines its notebooks run on.
    "The packages added for notebooks were installed for another version of this server. An administrator installs them again with “graticula notebook-packages install”.",
    "The server's own packages have changed since packages were added for notebooks; install them again with “graticula notebook-packages install”.",
    "No machine that runs notebooks is up. An administrator sees the site's machines under Machines.",
    "The server's Python, '{0}', does not answer.",
    # ADR-397: what is said of a machine that joins by address.
    "The connection to the machine for notebooks was lost.",
    "The notebook's Python is out of reach",
    "The notebook wrote more at once than the server takes, so its Python was ended.",
    "The connection to the machine for notebooks was lost. Start it again to go on.",
    "The connection to the machine for notebooks was lost. What the cells had named went with it. Start it again to go on.",
    "A machine's name is letters, digits, '.', '_' and '-', up to 64 characters.",
    "'{0}' is a machine of this site that is up. Choose another name, or stop that one first.",
    "There is no such machine for notebooks in this site.",
    "Running a notebook takes the privilege “Publish geoprocessing tools”, which lets a member run Python on this server. Ask an administrator for it.",
    "The cell did not stop when it was asked to, so its Python was ended.",
    "The cell needed more memory than the {0} MB a notebook is given.",
    "The notebook could not be run; the server's log has the reason.",
    "The notebook has just stopped running. Start it again to run its cells.",
    "The notebook has no code to run.",
    "The notebook was removed while it ran, so its outputs are kept with this run alone.",
    "The outputs were not written into the notebook: whoever runs it may not change it.",
    "The server it ran on stopped. Start it again to run its cells.",
    "It was stopped before it began.",
    "It was stopped.",
    "The task has run {0} times, which is as many as it may. Raise 'maxOccurrences' to turn it on again.",
    "The task is running already.",
    "A task runs at most every {0} minutes.",
    "There is no time to come at which this schedule runs.",
    "You have {0} notebooks running, which is as many as one member may. Stop one of them first.",
    "A member has at most {0} tasks. Remove one first.",
    # What a site the administrator allows is refused with (StyleOrigins.cs; ADR-094, ADR-384 §5.4).
    "'{0}' starts with http, and what it sends could be changed on its way to a reader. Write it as https://host.",
    "'{0}' is not a site address. Write it as https://host.",
    "'{0}' has more than a site in it. Leave out what comes after the host: https://host.",
    "'{0}' cannot be used: it names no host.",
    "'{0}' cannot be used: its port is not a number between 1 and 65535.",
    "'{0}' cannot be used: a wildcard is allowed only as the whole first label, as in https://*.example.com.",
    "'{0}' cannot be used: a wildcard needs at least two labels after it, as in https://*.example.com.",
    "'{0}' cannot be used: a wildcard cannot stand in front of an IP address.",
    "'{0}' cannot be used: its host is not a valid host name.",
    "'{0}' cannot be used: its host has an empty label.",
    "'{0}' cannot be used: its host contains '{1}', which is not part of a host name.",
    "'{0}' cannot be used: localhost is every viewer's own machine.",
    "The list may hold at most {0} origins; every one of them is written into the security policy of every console page.",
    # What a group's package is refused with (ADR-383).
    "'{0}' is not an export package.",
    "'{0}', who asked for this, is gone or disabled.",
    # The summaries items are made with: written once by the server, read in every reader's language.
    "A locator built from layers of this organization's addresses.",
    "A stream of observations, fed over HTTP.",
    "Addresses in {0}",
    "Addresses in {0} and {1}",
    # What a stream's feed and rules are answered with (ADR-381; StreamFeedReader.cs, StreamFeedFormat.cs, StreamRules.cs).
    "The answer is empty.",
    "'{0}' resolves to {1}, which is a private, loopback or link-local address. A feed is read from inside this server's network, so an address there is refused unless the deployment sets Graticula:FeedsAllowPrivate.",
    "The answer is a web page and not data.",
    "The answer is not JSON: {0}",
    "The answer is not RSS or Atom: {0}",
    "The answer has nothing at '{0}'.",
    "The address answered an error: {0}",
    "The answer has no 'features'.",
    "The answer is not a list.",
    "The answer's first line does not name columns.",
    "The answer has no lines.",
    "The answer is XML and not RSS or Atom; its root is '{0}'.",
    "The answer is larger than {0} MB.",
    "The address answered {0} and points to {1}. Enter that address.",
    "The address answered {0} and points elsewhere, and does not say where.",
    "The address answered {0}: it wants a key, or does not take this one. Enter it under Key or password.",
    "'{0}' is not a field of this stream. Its fields are: {1}.",
    # Whole, because a sentence inside another's place is not translated.
    "The expression for '{0}': '{1}' cannot be read: '{2}' is not a field of this stream. Its fields are: {3}.",
    "The expression for '{0}': '{1}' cannot be read: {2}",
    "The alert '{0}': The where clause cannot be read: '{1}' is not a field of this stream. Its fields are: {2}.",
    "Which observations to keep: The where clause cannot be read: '{0}' is not a field of this stream. Its fields are: {1}.",
    "Which observations to keep: {0}",
    "The feed: {0}",
    # The units of a time, alone in a list: words the scripts also use as values, so not taken from them.
    "seconds",
    "minutes",
    "hours",
    "The address answered {0}.",
    "The address did not answer in {0} seconds.",
    "The server there has a certificate this server does not trust.",
    "Nothing takes connections at that address and port.",
    "The server's name does not resolve.",
    "The server did not take the connection in time.",
    "There is no way from this server's network to that one.",
    "The server closed the connection before it answered.",
    "The connection was lost: {0}",
    "The socket sent a message larger than 1 MB.",
    "The socket opened, and sent nothing in 10 seconds.",
    "An entry's position is not a longitude and a latitude; name the reference of its x and y.",
    "An entry has no position: name the values that hold its longitude and latitude.",
    "An entry has no position.",
    "An entry's shape is a {0} and the stream's is {1}.",
    "An entry has no '{0}', which the stream needs.",
    "Enter the feed's secret: its header, or {secret} in its address or message, has nothing to send.",
    "The feed's address is on another server now, and its secret is not sent there unless you enter it again.",
    "'{0}' does not resolve, so it cannot be reached.",
    "Somebody saved this stream's rules since you opened them.",
    "This server is trying as many feeds as it does at once. Try again in a moment.",
    "'{0}' is not a header a feed may send.",
    "The stream has no field '{0}'.",
    "'{0}' names the track, so no rule writes to it.",
    "'{0}' holds the observation's time, so no rule writes to it.",
    "'{0}' does not hold numbers.",
    "Two alerts are called '{0}'.",
    "The expression for '{0}': {1}",
    "The alert '{0}': {1}",
    "Something with that name or location is already registered here. The database is healthy; it refused a duplicate. Pick another name, or look at what is already published at that address.",
    "Something with that name or location is already registered here. Pick another name, or look at what is already published at that address.",
    # ADR-383: a group's content in one file; the reasons and notes GroupPackage.cs answers with.
    "A 3D object layer is not carried. Its scene layer is, when that is in the group.",
    "A view shows another layer's features. Export that layer, and make the view again where it is imported.",
    "Its data is in a database of its own, which this server only reads. Only hosted layers are carried.",
    "A utility network or a parcel fabric is not carried: its rules and its topology belong to this server.",
    "Its owner does not let others export its data.",
    "An export package is not put inside another.",
    "This kind of item is not carried in an export package.",
    "It is not in this group.",
    "Its content could not be read, or is larger than 256 MB.",
    "It is larger than 1 GB, the most a package holds of one item.",
    "The package would be larger than {0} MB. Export the items in more than one package.",
    "The server's disk is nearly full, so nothing more was written. Free some space and try again.",
    "This package was made by a newer version of Graticula. Upgrade this server to import it.",
    "This file is not an export package made by Graticula. A package made by ArcGIS Enterprise is written in a form Esri does not publish, so it cannot be read here.",
    "It is not in this package.",
    "It is in your content and is not shared with the group. Your role does not allow you to share with groups.",
    "Its id was already used here, so it has a new one. Items of this package that name it were changed to match.",
    "The package lists it but does not hold it.",
    "It is already here, and replacing what is here was not asked for.",
    "The item with this id here is of another kind ({0}), so it was not replaced.",
    "It is here and belongs to somebody else, so it was not replaced.",
    "The layer here is not a hosted one, so its features were not replaced.",
    "The server failed at this; its log has the reason.",
    "The export package does not exist or is not shared with you.",
    "You have several exports or imports going. Wait for one to end.",
    "A group's content is exported and imported by the group's owner or an administrator.",
    "You declined the notice, so you were signed out.",
    # Registering a raster function, and what one answers (ADR-395).
    "The file is not a zip.",
    "The zip has no Python file (.py).",
    "The zip is larger than {0} MB.",
    "A raster function named '{0}' is registered already.",
    "This server has a raster function '{0}' of its own. Give the template another name.",
    "'{0}' cannot name a raster function: it is letters, digits, spaces, '_', '-' and '.', up to 100, and starts with a letter.",
    "The raster function '{0}' could not answer: {1}",
    "The raster function '{0}' ended without an answer, as when it needs more memory or processor time than a tool may use here.",
    "The raster function '{0}' took longer than {1} seconds over one window and was stopped.",
    "The zip has {0} Python files and no function template: the function is the Python file whose name one template has, as Slope.py and Slope.rft.xml.",
    "The zip has {0} Python files and more than one function template: the function is the Python file whose name one template has, as Slope.py and Slope.rft.xml.",
    "'{0}.py' cannot be a Python module: its name is letters, digits and _, and does not start with a digit.",
    "'{0}' is not a raster function template: it does not read as {1}.",
    "The zip holds more than {0} files.",
    "The zip's files are more than {0} MB together.",
    "The zip holds '{0}'. Its files lie beside each other, not in a folder, each with a name of its own of letters, digits, '_', '-' and '.'; and none is run.json.",
    "The description is longer than 2000 characters.",
    "'{0}' was changed by somebody else meanwhile. Read the list again.",
    "'{0}' is not yours to change.",
    "There is no such raster function.",
    "The raster function '{0}' ended without an answer: {1}.",
    "Sign in to see the raster functions.",
    "Sign in to change raster functions.",
    "The raster function '{0}' cannot run on this server. {1}",
    "Too many windows are waiting for raster functions on this server. Ask again in a moment.",
    "The raster function '{0}' was changed or removed while it was asked. Ask again.",
    "The raster function '{0}' could not be run: {1}",
    "The raster function '{0}' answers {1} bands for one window and {2} for another.",
    "The template gives '{0}' the value {1}; it is a number.",
    "The template gives '{0}' the value {1}; it is true or false.",
    "The template gives '{0}' the value {1}; it is one of {2}.",
    "The class has no getParameterInfo method.",
    "getParameterInfo does not return a list.",
    "getParameterInfo has no parameter of the dataType raster or rasters.",
    "There is no class named {0} with an updatePixels method in {1}.py.",
    "Of an XML template only the name and the description are read. The arguments' values are the function's own; to give others, save the template as .rft.json in ArcGIS Pro.",
]


def from_tools(catalog):
    """The analysis tools' words (ADR-376): the server's catalogue names them and Studio's forms draw them, so no page
    holds them as text."""
    with open(os.path.join(WWW, "..", "hosted-tasks.json"), encoding="utf-8") as f:
        tools = json.load(f)
    for tool in tools:
        asked = [p for p in tool["parameters"] if not p.get("hidden")]
        said = [tool["label"], tool["description"], *(r.get("label") for r in tool["results"])]
        said += [w for p in asked for w in (p["label"], p.get("hint"), *(o["label"] for o in p.get("offers", [])))]
        for text in said:
            # A sensor's or a file format's own name is written the same everywhere.
            if text and is_word(text) and not re.fullmatch(r"[A-Z0-9 -]+", text):
                catalog.setdefault(text, set()).add("hosted-tasks.json")
        # What else people call it: searched, never shown, and a list of small words is a word here.
        catalog.setdefault(tool["keywords"], set()).add("hosted-tasks.json")


def extract():
    catalog = {}
    from_tools(catalog)
    from_pages(catalog)
    from_scripts(catalog)
    from_sheets(catalog)
    from_itself(catalog)
    for text in refusals():
        catalog.setdefault(text, {"console.js"})
    for name in sorted(os.listdir(WWW)):  # said through t() and never matched against a page's text (i18n.js, compile)
        if name.endswith(".js") and name != "i18n.js":
            with open(os.path.join(WWW, name), encoding="utf-8") as f:
                for text in re.findall(r'(?:\b[Tt]\(|\btl\(|[:?] ?\[)"(\{\d\} [a-z]+ \{\d\})"', f.read()):
                    catalog.setdefault(text, set()).add(name)
                f.seek(0)
                # What a script says through tl() is words whatever they look like — "{0} KB", "contains the text {0}" —
                # save one word in lower case: as an exact key it would match a field's name on every page (2026-12-29).
                for text in re.findall(r'\btl\("((?:[^"\\\n]|\\.)+)"', f.read()):
                    text = json.loads(f'"{text}"')
                    if re.search(r"[A-Za-z]{2}", text) and not re.fullmatch(r"[a-z]+", text):
                        catalog.setdefault(text, set()).add(name)
    for text in SERVER_SAYS:
        catalog.setdefault(text, {"ErrorResponse.cs"})
    os.makedirs(LOCALES, exist_ok=True)
    words = {k: sorted(v) for k, v in sorted(catalog.items())}
    with open(os.path.join(LOCALES, "catalog.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump({k: v[:3] for k, v in words.items()}, f, ensure_ascii=False, indent=0, sort_keys=True)
        f.write("\n")
    print(f"{len(words)} words, {sum(len(k.split()) for k in words)} running words")


def load(name):
    path = os.path.join(LOCALES, f"{name}.json")
    if not os.path.exists(path):
        return {}
    with open(path, encoding="utf-8") as f:
        return json.load(f)


def coverage():
    catalog = load("catalog")
    lacking = 0
    for lang in LANGUAGES:
        words = load(lang)
        have = sum(1 for k in catalog if k in words)
        print(f"{lang}: {have} of {len(catalog)}")
        lacking += len(catalog) - have
    return lacking


def problems(lang):
    """A translation that invents a value, or is empty, is wrong whatever its words."""
    out = []
    for key, value in load(lang).items():
        if not isinstance(value, str) or not value.strip():
            out.append(f"{lang}: empty for {key!r}"); continue
        want = set(re.findall(r"\{(\d+)\}", key))
        have = set(re.findall(r"\{(\d+)[#}]", value))
        if not have <= want:
            out.append(f"{lang}: {key!r} has values {sorted(have - want)} its key does not")
    return out


def dropped(lang):
    """Values a translation leaves out. Not an error: many of the page's values are English grammar rather than
    content — the "s" of a plural, "is"/"are", "a"/"an", "it"/"them" — and a language with its own agreement has
    no place for them. A dropped value that carried a name or a number would be a fault, so these are listed for a
    reader to look at, not passed silently (ADR-349 §5)."""
    out = []
    for key, value in load(lang).items():
        if not isinstance(value, str):
            continue
        lost = set(re.findall(r"\{(\d+)\}", key)) - set(re.findall(r"\{(\d+)[#}]", value))
        if lost:
            out.append(f"{lang}: {key!r} leaves out {sorted(lost)}")
    return out


def build():
    """locales/<lang>.js, what i18n.js loads, from locales/<lang>.json, keeping only words the catalog still has."""
    catalog = load("catalog")
    for lang in LANGUAGES:
        lacking = [text for text in refusals() if text not in load(lang) or text not in catalog]
        if lacking:
            sys.exit(f"{lang} lacks what a view's dialog says of a refusal: {lacking}")
        words = {k: v for k, v in sorted(load(lang).items()) if k in catalog and isinstance(v, str) and v.strip()}
        with open(os.path.join(LOCALES, f"{lang}.js"), "w", encoding="utf-8", newline="\n") as f:
            f.write("// Generated by tools/i18n.py build from locales/%s.json — ADR-349. Edit the .json, not this.\n" % lang)
            f.write("(self.GRATICULA_I18N = self.GRATICULA_I18N || {})[%s] = " % json.dumps(lang))
            json.dump(words, f, ensure_ascii=False, indent=0, sort_keys=True)
            f.write(";\n")
        print(f"{lang}.js: {len(words)} words")


def missing(lang):
    catalog, words = load("catalog"), load(lang)
    json.dump({k: v for k, v in catalog.items() if k not in words}, sys.stdout, ensure_ascii=False, indent=1)


if __name__ == "__main__":
    command = sys.argv[1] if len(sys.argv) > 1 else "coverage"
    if command == "extract":
        extract()
    elif command == "coverage":
        sys.exit(1 if coverage() else 0)
    elif command == "missing":
        missing(sys.argv[2])
    elif command == "build":
        build()
    elif command == "check":
        found = [p for lang in LANGUAGES for p in problems(lang)]
        for p in found[:200]:
            print(p)
        lacking = coverage()
        sys.exit(1 if found or lacking else 0)
    elif command == "dropped":
        for lang in ([sys.argv[2]] if len(sys.argv) > 2 else LANGUAGES):
            for p in dropped(lang):
                print(p)
    else:
        sys.exit(__doc__)
