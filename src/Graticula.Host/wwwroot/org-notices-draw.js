/*
  The organization's banner and access notices, drawn on every page of Studio — ADR-382.

  Served as part of org-notices.js, which carries what to draw after this code and is a comment when an organization shows
  neither. The banner takes a place above the page rather than over it: the document gets that much padding, and
  `--org-banner` says how much to a layout as tall as the window, and `--org-banner-seen` how much of it is still in the
  window. A notice is a dialog nothing gets past until it is answered. The answer is kept for these words: in this browser
  tab for somebody not signed in, and in this browser until they sign out for a member.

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

  /** What was answered, as a short mark of who and of the words: other words, and another member, are asked again. */
  function mark(who, notice, person = "") {
    const words = [notice.title, notice.text, notice.buttons, person].join("\u0000");
    let hash = 5381;
    for (let i = 0; i < words.length; i++) hash = (hash * 33 ^ words.charCodeAt(i)) >>> 0;
    return `${who}:${hash.toString(36)}:${words.length}`;
  }

  /** Which notice is due: for whoever is here, unless there is an answer. `who` is "anonymous" or "members". */
  function due(set, who, answered, person = "") {
    const notice = who && set[who];
    return notice && !answered.includes(mark(who, notice, person)) ? notice : null;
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
      @media (max-height: 400px) { #orgNotice[open] { display: block; overflow: auto; } #orgNotice .orgText { overflow: visible; } }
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
    let high = 0, seen = -1;
    // What is fixed under the header follows it: the header goes up with the banner and then stays at the top.
    const scrolled = () => {
      const now = Math.max(0, Math.round(high - root.scrollY));
      if (now !== seen) html.style.setProperty("--org-banner-seen", `${seen = now}px`);
    };
    const measure = () => {
      high = Math.ceil(bar.getBoundingClientRect().height);
      html.style.setProperty("--org-banner", `${high}px`);
      scrolled();
    };
    measure();
    root.addEventListener("scroll", scrolled, { passive: true });
    new ResizeObserver(measure).observe(bar);
  }

  const store = who => (who === "members" ? localStorage : sessionStorage);
  const answered = who => { try { return JSON.parse(store(who).getItem(KEY)) || []; } catch { return []; } };
  const remember = (who, list) => { try { store(who).setItem(KEY, JSON.stringify(list)); } catch { /* private mode: asked on the next page again */ } };
  const forget = () => { try { localStorage.removeItem(KEY); } catch { /* private mode */ } };
  const token = () => { try { return sessionStorage.getItem("gis-token"); } catch { return null; } };

  let open = null;      // { dialog, who, person }
  let asking = 0;

  /** Who is here, and a member's name; no `who` while it is not known: a password still to be changed is neither yet. */
  async function whoIsHere() {
    const session = html.dataset.session, held = token();
    if (session === "mustchange") return {};
    if (session === "none") return { who: "anonymous" };
    // A tab opened on its own holds no token and may still have the browser's session.
    try {
      const me = await (await fetch("/rest/whoami", { headers: { Accept: "application/json", ...(held ? { Authorization: `Bearer ${held}` } : {}) } })).json();
      return me.authenticated ? { who: "members", person: String(me.name || "") } : { who: "anonymous" };
    } catch { return { who: held ? "members" : "anonymous" }; }
  }

  async function access(set) {
    const turn = ++asking, { who, person = "" } = await whoIsHere();
    if (turn !== asking || !who) return;
    // Signed out: the next time somebody signs in here, they are asked.
    if (who === "anonymous") forget();
    const notice = due(set, who, answered(who), person);
    if (open && (open.who !== who || open.person !== person || !notice)) { open.dialog.remove(); open = null; }
    if (notice && !open) draw(who, notice, person);
  }

  function draw(who, notice, person) {
    const dialog = document.createElement("dialog"), foot = document.createElement("div");
    const title = document.createElement("h2"), text = document.createElement("div");
    dialog.id = "orgNotice";
    title.id = "orgNoticeTitle";
    text.id = "orgNoticeText";
    text.className = "orgText";
    foot.className = "orgFoot";
    title.tabIndex = -1;
    dialog.setAttribute("aria-labelledby", title.id);
    // A long text read out as one description cannot be moved through; it is read in its own place, a stop with a name.
    if (notice.text.length <= 300) dialog.setAttribute("aria-describedby", text.id);
    text.setAttribute("role", "group");
    text.setAttribute("aria-labelledby", title.id);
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
      remember(who, answered(who).concat(mark(who, notice, person)));
      dialog.close();
      dialog.remove();
      open = null;
      if (before && before !== document.body && before.isConnected) before.focus();
    };
    const no = async event => {
      if (who === "members") {
        event.currentTarget.setAttribute("aria-disabled", "true");
        const held = token();
        try { await fetch("/rest/auth/logout", { method: "POST", headers: held ? { Authorization: `Bearer ${held}` } : {} }); } catch { /* the session may be gone already */ }
        try { sessionStorage.removeItem("gis-token"); sessionStorage.removeItem("gis-assistant");
          // Said by the sign-in page this lands on, as console.js's leaveWith has it.
          sessionStorage.setItem("gis-carried", JSON.stringify({ message: say("You declined the notice, so you were signed out."), path: "/studio/", at: Date.now() }));
        } catch { /* private mode */ }
        forget();
        location.replace("/studio/");
        return;
      }
      foot.textContent = "";
      const said = document.createElement("p");
      said.id = "orgNoticeDeclined";
      said.textContent = say("You declined, so this page is not opened. Accept the notice to go on, or close the page.");
      foot.append(said);
      const accept = button("Accept", "orgYes", yes);
      accept.setAttribute("aria-describedby", said.id);
      accept.focus();
    };
    if (notice.buttons === "okOnly") button("OK", "orgYes", yes);
    else { button("Decline", "", no); button("Accept", "orgYes", yes); }
    dialog.append(title, text, foot);
    dialog.addEventListener("cancel", event => event.preventDefault());
    // Chrome closes a dialog on a second Escape whatever is said to the first.
    dialog.addEventListener("close", () => { if (open && open.dialog === dialog && dialog.isConnected) dialog.showModal(); });
    document.body.append(dialog);
    open = { dialog, who, person };
    dialog.showModal();
    title.focus();
  }
})(typeof window !== "undefined" ? window : globalThis);
