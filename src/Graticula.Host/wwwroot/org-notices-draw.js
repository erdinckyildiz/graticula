/*
  The organization's banner and access notices, drawn on every page of Studio — ADR-382.

  Served as part of org-notices.js, which carries what to draw after this code and is a comment when an organization shows
  neither. The banner takes a place above the page rather than over it: the document gets that much padding, and
  `--org-banner` says how much to a layout as tall as the window. A notice is a dialog nothing gets past until it is
  answered; the answer is kept for this browser tab, for these words, and forgotten when the member signs out.

  One global, GraticulaNotices. The part with no page in it is tested in Node (tests/studio-js/org-notices.test.js).
*/
(function (root) {
  "use strict";

  /** The text in pieces: plain, and web addresses to follow, without the punctuation that ends a sentence. */
  function pieces(text) {
    const said = [];
    let at = 0;
    for (const found of String(text).matchAll(/https?:\/\/[^\s<>"]+/gi)) {
      let url = found[0].replace(/[.,;:!?'»”]+$/, "");
      if (url.endsWith(")") && !url.includes("(")) url = url.slice(0, -1);
      if (found.index > at) said.push({ text: text.slice(at, found.index) });
      said.push({ text: url, url });
      at = found.index + url.length;
    }
    if (at < text.length) said.push({ text: text.slice(at) });
    return said;
  }

  /** What was answered, as a short mark of who and of the words: other words are asked about again. */
  function mark(who, notice) {
    const words = [notice.title, notice.text, notice.buttons].join("\u0000");
    let hash = 5381;
    for (let i = 0; i < words.length; i++) hash = (hash * 33 ^ words.charCodeAt(i)) >>> 0;
    return `${who}:${hash.toString(36)}:${words.length}`;
  }

  /** Which notice is due: for whoever is here, unless this tab has its answer. `who` is "anonymous" or "members". */
  function due(set, who, answered) {
    const notice = who && set[who];
    return notice && !answered.includes(mark(who, notice)) ? notice : null;
  }

  const api = { pieces, mark, due, show };
  if (typeof module === "object" && module.exports) { module.exports = api; return; }
  root.GraticulaNotices = api;

  const KEY = "graticula-notices-answered";
  const html = document.documentElement;
  const say = word => (root.GraticulaI18n && root.GraticulaI18n.t ? root.GraticulaI18n.t(word) : word);

  function show(set) {
    // A page inside another's says what that one says.
    let framed = true;
    try { framed = root.self !== root.top; } catch { /* another site's frame */ }
    if (framed) return;
    const style = document.createElement("style");
    style.textContent = `
      html.has-org-banner { box-sizing: border-box; padding-top: var(--org-banner, 0px); }
      #orgBanner { position: absolute; top: 0; inset-inline: 0; box-sizing: border-box; padding: 8px 16px; text-align: center;
        font: 500 14px/1.45 "IBM Plex Sans", "Segoe UI", system-ui, sans-serif; overflow-wrap: anywhere; }
      #orgBanner a { color: inherit; text-decoration: underline; text-underline-offset: 2px; display: inline-block; padding-block: 2px; }
      #orgBanner a:focus-visible { outline: 2px solid currentColor; outline-offset: 2px; }
      #orgNotice { box-sizing: border-box; width: min(560px, calc(100vw - 24px)); max-height: calc(100dvh - 24px); padding: 0; border: 1px solid var(--rule-strong, #cfd7e3);
        border-radius: 10px; background: var(--surface, #fff); color: var(--ink, #101826); font: 14px/1.5 "IBM Plex Sans", "Segoe UI", system-ui, sans-serif; }
      #orgNotice[open] { display: grid; grid-template-rows: auto minmax(0, 1fr) auto; }
      #orgNotice::backdrop { background: rgba(16, 24, 38, .72); }
      #orgNotice h2 { margin: 0; padding: 18px 20px 8px; font-size: 18px; line-height: 1.3; font-weight: 600; overflow-wrap: anywhere; outline: 0; }
      #orgNotice .orgText { margin: 0; padding: 0 20px 14px; overflow: auto; white-space: pre-line; overflow-wrap: anywhere; }
      #orgNotice .orgText a { color: var(--accent-ink, #1257c2); }
      #orgNotice .orgFoot { display: flex; flex-wrap: wrap; justify-content: flex-end; align-items: center; gap: 8px; padding: 12px 20px; border-top: 1px solid var(--rule, #e3e8ef); }
      #orgNotice .orgFoot p { flex: 1 1 200px; margin: 0; }
      #orgNotice button { box-sizing: border-box; min-height: 40px; min-width: 88px; padding: 6px 16px; border: 1px solid var(--control-edge, #7e889a); border-radius: 6px;
        background: var(--surface, #fff); color: var(--ink, #101826); font: 500 14px "IBM Plex Sans", "Segoe UI", system-ui, sans-serif; cursor: pointer; }
      #orgNotice button.orgYes { background: var(--accent, #1565d8); border-color: var(--accent, #1565d8); color: var(--on-accent, #fff); }
      #orgNotice h2:focus-visible { outline: 0; }
      #orgNotice button:focus-visible, #orgNotice a:focus-visible, #orgNotice .orgText:focus-visible { outline: 2px solid var(--accent, #1565d8); outline-offset: 2px; }`;
    document.head.append(style);
    if (set.banner) banner(set.banner);
    if (!set.anonymous && !set.members) return;
    const ask = () => access(set);
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", ask); else ask();
    // The console signs in and out without a new page and says so here (session.js).
    new MutationObserver(ask).observe(html, { attributes: true, attributeFilter: ["data-session"] });
  }

  /** Words somebody wrote, with their addresses to follow; never translated and never markup. */
  function write(into, text) {
    into.setAttribute("translate", "no");
    into.dir = "auto";
    for (const piece of pieces(text)) {
      if (!piece.url) { into.append(piece.text); continue; }
      const a = document.createElement("a");
      a.href = piece.url;
      a.target = "_blank";
      a.rel = "noopener noreferrer";
      a.textContent = piece.text;
      into.append(a);
    }
  }

  function banner(set) {
    const bar = document.createElement("div");
    bar.id = "orgBanner";
    bar.setAttribute("role", "region");
    bar.setAttribute("aria-label", say("Message from the organization"));
    bar.style.background = set.bgColor;
    bar.style.color = set.fontColor;
    write(bar, set.text);
    html.classList.add("has-org-banner");
    if (document.body) html.insertBefore(bar, document.body); else html.append(bar);
    const measure = () => html.style.setProperty("--org-banner", `${Math.ceil(bar.getBoundingClientRect().height)}px`);
    measure();
    new ResizeObserver(measure).observe(bar);
  }

  const answered = () => { try { return JSON.parse(sessionStorage.getItem(KEY)) || []; } catch { return []; } };
  const remember = list => { try { sessionStorage.setItem(KEY, JSON.stringify(list)); } catch { /* private mode: asked on the next page again */ } };
  const token = () => { try { return sessionStorage.getItem("gis-token"); } catch { return null; } };

  let open = null;      // { dialog, who }
  let asking = 0;

  /** "members", "anonymous", or null while it is not known: a password still to be changed is neither yet. */
  async function whoIsHere() {
    const session = html.dataset.session;
    if (session === "mustchange") return null;
    if (session === "none") return "anonymous";
    if (token()) return "members";
    // A tab opened on its own holds no token and may still have the browser's session.
    try {
      const me = await (await fetch("/rest/whoami", { headers: { Accept: "application/json" } })).json();
      return me.authenticated ? "members" : "anonymous";
    } catch { return "anonymous"; }
  }

  async function access(set) {
    const turn = ++asking, who = await whoIsHere();
    if (turn !== asking || !who) return;
    // Signed out: a member's answer was that member's, and the next to sign in here gives their own.
    if (who === "anonymous") remember(answered().filter(m => !m.startsWith("members")));
    const notice = due(set, who, answered());
    if (open && (open.who !== who || !notice)) { open.dialog.remove(); open = null; }
    if (notice && !open) draw(set, who, notice);
  }

  function draw(set, who, notice) {
    const dialog = document.createElement("dialog"), foot = document.createElement("div");
    const title = document.createElement("h2"), text = document.createElement("div");
    dialog.id = "orgNotice";
    title.id = "orgNoticeTitle";
    text.id = "orgNoticeText";
    text.className = "orgText";
    foot.className = "orgFoot";
    title.tabIndex = -1;
    dialog.setAttribute("aria-labelledby", title.id);
    dialog.setAttribute("aria-describedby", text.id);
    write(title, notice.title);
    write(text, notice.text);
    // Text longer than the window is scrolled with the keys too.
    text.tabIndex = 0;
    const before = document.activeElement;
    const button = (label, cls, act) => {
      const b = document.createElement("button");
      b.type = "button";
      b.textContent = say(label);
      b.className = cls;
      b.addEventListener("click", act);
      foot.append(b);
      return b;
    };
    const yes = () => {
      remember(answered().concat(mark(who, notice)));
      dialog.close();
      dialog.remove();
      open = null;
      if (before && before !== document.body && before.isConnected) before.focus();
    };
    const no = async event => {
      if (who === "members") {
        event.currentTarget.disabled = true;
        const held = token();
        try { await fetch("/rest/auth/logout", { method: "POST", headers: held ? { Authorization: `Bearer ${held}` } : {} }); } catch { /* the session may be gone already */ }
        try { sessionStorage.removeItem("gis-token"); sessionStorage.removeItem("gis-assistant"); } catch { /* private mode */ }
        location.replace("/studio/");
        return;
      }
      foot.textContent = "";
      const said = document.createElement("p");
      said.setAttribute("role", "status");
      foot.append(said);
      said.textContent = say("You declined, so this page is not opened. Accept the notice to go on, or close the page.");
      button("Accept", "orgYes", yes).focus();
    };
    if (notice.buttons === "okOnly") button("OK", "orgYes", yes);
    else { button("Decline", "", no); button("Accept", "orgYes", yes); }
    dialog.append(title, text, foot);
    dialog.addEventListener("cancel", event => event.preventDefault());
    // Chrome closes a dialog on a second Escape whatever is said to the first.
    dialog.addEventListener("close", () => { if (open && open.dialog === dialog && dialog.isConnected) dialog.showModal(); });
    document.body.append(dialog);
    open = { dialog, who };
    dialog.showModal();
    title.focus();
  }
})(typeof window !== "undefined" ? window : globalThis);
