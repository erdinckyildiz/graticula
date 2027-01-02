/* A member's notifications and what they choose — ADR-400 §5.5, with the elements and sentences of page-kit.js. */
(() => {
  "use strict";
  const state = { me: null, out: false, rows: [], unread: 0, now: 0, show: "unread", choice: null, following: [] };
  const { $, hasToken, el, add, theirs, tl, said, say, reason, went, heard, exchangeSession, api, clock, number, keep, check } =
    window.GraticulaPageKit(state, { signIn: "/studio/notifications.html" });
  const { sentence, KINDS } = window.GraticulaNotify;

  /** A time near now in the reader's words, and the whole of it on the element. */
  function when(ms) {
    const s = Math.round((ms - state.now) / 1000), words = new Intl.RelativeTimeFormat(document.documentElement.lang || undefined, { numeric: "auto" });
    const text = s > -60 ? words.format(0, "second") : s > -3600 ? words.format(Math.ceil(s / 60), "minute") : s > -86400 ? words.format(Math.ceil(s / 3600), "hour")
      : s > -604800 ? words.format(Math.ceil(s / 86400), "day") : clock(ms);
    return el("time", { datetime: new Date(ms).toISOString(), title: clock(ms), translate: "no" }, text);
  }

  const shown = () => (state.show === "unread" ? state.rows.filter(n => !n.read) : state.rows);

  async function load() {
    const got = await api("/notifications?num=500");
    [state.rows, state.unread, state.now] = [got.notifications, got.unread, got.now];
  }

  /** Marks some read, by id, or all there were when this page was last filled. The reader goes on from the next one. */
  async function read(what) {
    const unread = shown().filter(n => !n.read).map(n => n.id), at = what.ids ? unread.indexOf(what.ids[0]) : -1, near = at < 0 ? [] : [unread[at + 1], unread[at - 1]];
    try {
      const got = await api("/notifications/read", { json: what });
      for (const n of state.rows) if (!what.ids || what.ids.includes(n.id)) n.read = true;
      state.unread = got.unread;
    } catch (e) { went(null, e); return; }
    list();
    (near.map(id => id && $(`nfSeen-${id}`)).find(Boolean) || document.querySelector('.nfShow [aria-pressed="true"]')).focus();
    heard(state.unread ? tl("{0} unread", number(state.unread)) : tl("Nothing is unread."));
  }

  function row(n) {
    const text = sentence(n, tl, number);
    return el("li.nfRow", { "data-read": String(n.read) },
      el("a.nfGo", { href: n.link, onclick: () => { if (!n.read) api("/notifications/read", { json: { ids: [n.id] } }).catch(() => { /* it stays unread */ }); } },
        n.read ? null : el("span.vh", {}, "Unread"), el("span.nfText", { translate: "no", dir: "auto" }, text),
        el("span.nfUnder", {}, theirs(n.data?.item || ""), " · ", when(n.updated))),
      n.read ? null : el("button.wfLink.nfSeen", { type: "button", id: `nfSeen-${n.id}`, "aria-label": tl("Mark as read: {0}", text), onclick: () => read({ ids: [n.id] }) }, "Mark as read"));
  }

  function list() {
    const rows = shown(), box = $("nfList");
    $("nfAllRead").hidden = !state.unread;
    for (const b of document.querySelectorAll(".nfShow button")) b.setAttribute("aria-pressed", String(b.value === state.show));
    $("nfUnreadCount").textContent = state.unread ? number(state.unread) : "";
    box.replaceChildren(...(rows.length ? [el("ul.nfRows", { "aria-labelledby": "nfListHead" }, rows.map(row))] : [el("div.wfNone", {},
      el("p", {}, state.rows.length ? "You have read everything." : "Nothing yet. Work that waits for you, comments on your items and news of what you follow come here."))]));
  }

  // ------------------------------------------------------------------ what they are told about

  const chose = (text, bad = false) => { $("nfChose").textContent = text; $("nfChose").classList.toggle("bad", bad); };
  async function choose(change, box) {
    try { state.choice = await api("/notifications/settings", { method: "PUT", json: change }); chose(tl("Saved.")); }
    catch (e) { box.checked = !box.checked; chose(reason(e), true); }
    mail();
  }

  /** Whether a mail would arrive, and what to do where it would not. */
  function mail() {
    const c = state.choice, box = $("nfMailHow");
    $("nfMail").disabled = !c.mailReady || !c.email;
    const profile = words => el("a", { href: `/studio/user/${encodeURIComponent(state.me.name)}` }, words);
    box.replaceChildren(...[
      !c.mailReady ? el("span", {}, "This organization sends no e-mail.")
        : !c.email ? el("span", {}, el("span", {}, "Your account has no e-mail address."), " ", profile("Add one in your profile"))
        : c.verified ? said("span", "To {0}, at most once in 15 minutes.", `\u2068${c.email}\u2069`)
        : state.sentTo === c.email ? el("span", {}, el("span", { id: "nfVerifySays", role: "status", tabindex: "-1", translate: "no" }, sentTo(c.email)))
        : el("span", {}, said("span.nfWarn", "{0} is not confirmed, so nothing is sent there yet.", `\u2068${c.email}\u2069`), " ",
          el("button.wfLink", { type: "button", id: "nfVerify", onclick: verify }, "Send a confirmation link"), " ", el("span", { id: "nfVerifySays", role: "status", tabindex: "-1" })),
    ]);
  }

  const sentTo = email => tl("A link was sent to {0}. Open it to confirm the address.", `\u2068${email}\u2069`);

  /** Asks for a link. Where it does not go, the button stays and the reason is beside it. */
  async function verify(event) {
    const button = event.currentTarget, says = $("nfVerifySays");
    if (button.getAttribute("aria-busy")) return;
    button.setAttribute("aria-busy", "true"); says.textContent = "";
    try {
      const got = await api("/rest/auth/verify", { json: {} });
      says.classList.remove("bad");
      if (!got.verified) { state.sentTo = state.choice.email; mail(); $("nfVerifySays").focus(); return; }
      says.textContent = tl("Your address is confirmed.");
      says.focus(); button.previousElementSibling.remove(); button.remove();
    } catch (e) { button.removeAttribute("aria-busy"); says.textContent = reason(e); says.classList.add("bad"); }
  }

  function choices() {
    const c = state.choice, quiet = () => c.kinds.filter(k => !$(`nfKind-${k}`).checked);
    // What is said of the mail stands under its words, not under the box.
    const mailed = check("nfMail", "E-mail me what I have not read", c.mail, on => choose({ mail: on }, $("nfMail"))), words = el("div", {});
    mailed.append(words); words.append(mailed.querySelector("label"), el("p.wfHint", { id: "nfMailHow" }));
    const box = el("section.nfChoices", { "aria-labelledby": "nfChoicesHead" }, el("h2", { id: "nfChoicesHead" }, "Tell me about"),
      c.kinds.map(k => {
        const [name, hint] = KINDS[k] || [k, ""], line = check(`nfKind-${k}`, name, !c.quiet.includes(k), () => choose({ quiet: quiet() }, $(`nfKind-${k}`)));
        line.querySelector("label").append(el("span.wfHint", {}, hint));
        return line;
      }),
      el("h2", {}, "By e-mail too"), mailed,
      el("p.wfHint", { id: "nfChose", role: "status", "aria-live": "polite" }),
      el("h2", { id: "nfFollowHead", tabindex: "-1" }, "You follow"), el("div", { id: "nfFollow" }));
    box.querySelector("#nfMail").setAttribute("aria-describedby", "nfMailHow");
    return box;
  }

  function following() {
    $("nfFollow").replaceChildren(state.following.length ? el("ul.nfFollows", {}, state.following.map(f => el("li", {},
      el("a", { href: `/studio/item/${f.id}` }, theirs(f.title)),
      el("button.wfLink", { type: "button", "aria-label": tl("Stop following {0}", f.title), onclick: async () => {
        try { await api(`/notifications/follow/${f.id}`, { method: "DELETE" }); state.following = (await api("/notifications/follow")).following; }
        catch (e) { went(null, e); return; }
        following(); $("nfFollowHead").focus(); heard(tl("You no longer follow {0}.", f.title));
      } }, "Stop following"))))
      : el("p.wfHint", {}, "Nothing yet. Open an item, then choose Follow in its … menu."));
  }

  async function open(again = false) {
    if (!hasToken()) await exchangeSession();
    try { state.me = await api("/rest/whoami"); } catch { state.me = null; }
    if (!state.me?.authenticated) {
      $("wfSignIn").hidden = false;
      const to = $("wfSignIn").href = `/rest/login?return=${encodeURIComponent("/studio/notifications.html")}`;
      $("wfMain").replaceChildren(el("div.wfNoneAtAll", {}, el("h2", {}, "Sign in first"), el("p", {}, "Notifications are for members."), el("p", {}, el("a.nfButton", { href: to }, "Sign in"))));
      say("");
      return;
    }
    try {
      const all = await Promise.all([load(), api("/notifications/settings"), api("/notifications/follow")]);
      [state.choice, state.following] = [all[1], all[2].following];
    } catch (e) {
      if (state.out) went(null, e); else say(tl("The notifications could not be read: {0}", reason(e)), true, el("button", { type: "button", id: "nfAgain", onclick: () => { say("Loading…"); open(true); } }, "Try again"));
      if (again) $("nfAgain")?.focus();
      return;
    }
    if (!state.unread) state.show = "all";
    const show = (value, words, count) => el("button", { type: "button", value, onclick: () => { state.show = value; list(); } }, words, count ? el("span", { id: count }) : null);
    $("wfMain").replaceChildren(
      el("section.nfMain", { "aria-labelledby": "nfListHead" }, el("h2.vh", { id: "nfListHead", tabindex: "-1" }, "Notifications"),
        el("div.nfTools", {}, el("div.nfShow", { role: "group", "aria-label": "Which to show" }, show("unread", "Unread", "nfUnreadCount"), show("all", "All")),
          el("button", { type: "button", id: "nfAllRead", onclick: () => read({ until: state.now }) }, "Mark all as read")),
        el("div", { id: "nfList" })),
      choices());
    list(); mail(); following();
    say("");
    if (again) $("nfListHead").focus();
  }

  // What is new appears when the reader comes back, and once a minute while they look.
  async function again() {
    if (document.hidden || !state.choice || state.out) return;
    const before = state.rows.map(n => `${n.id}${n.updated}${n.read}`).join();
    try { await load(); } catch { return; }
    if (before !== state.rows.map(n => `${n.id}${n.updated}${n.read}`).join()) { const was = state.unread; keep(list, "nfListHead"); if (was) heard(tl("{0} unread", number(was))); }
  }
  setInterval(again, 60000);
  document.addEventListener("visibilitychange", again);
  document.addEventListener("DOMContentLoaded", () => open());
})();
