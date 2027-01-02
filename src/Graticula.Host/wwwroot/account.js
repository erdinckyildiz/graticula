/*
  The page a mail's link opens — ADR-400 §5.2. Nothing happens by opening it: programs that read mail open its links too.
  What a link is for is asked of the server, which knows; the word in the address is only for whoever reads the mail.
*/
(() => {
  "use strict";
  const $ = id => document.getElementById(id);
  const tl = (s, ...a) => (window.GraticulaI18n?.t ? window.GraticulaI18n.t(s, ...a) : s.replace(/\{(\d+)\}/g, (m, i) => a[i] ?? m));
  const own = text => window.GraticulaI18n?.say ? window.GraticulaI18n.say(text) : text;
  const [, named, token] = location.hash.match(/^#(\w+)=([0-9a-f]{64})$/) || [];
  // Out of the address bar, the history and whatever is copied from them.
  if (location.hash) history.replaceState(null, "", location.pathname);

  let held = null;
  const apart = text => `\u2068${text}\u2069`;
  const put = (e, text) => { e.translate = false; e.textContent = text; };

  async function ask(path, body) {
    let r;
    try {
      r = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json", Accept: "application/json" }, credentials: "same-origin", body: JSON.stringify(body) });
    } catch { throw new Error(tl("The server did not answer. Try again.")); }
    const got = await r.json().catch(() => null);
    if (!r.ok || got?.error) throw Object.assign(new Error(own(got?.error?.message || `${r.status}`)), { status: r.status });
    return got;
  }

  function stage(head, says, { form = false, next = null, to = "/studio/", again = false } = {}) {
    put($("acHead"), tl(head));
    put($("acSays"), says);
    document.title = `${tl(head)} · Graticula`;
    $("acForm").hidden = !form;
    $("acNext").hidden = !next;
    $("acRetry").hidden = !again;
    if (next) { put($("acSignIn"), tl(next)); $("acSignIn").href = to; }
  }

  /** A stage whose words are the news: read from its heading. */
  const arrive = (...what) => { stage(...what); $("acHead").focus(); };

  /** A link that is over, and who gives another: that depends on what it was for. */
  async function over() {
    const old = tl("It may be too old, already used, or replaced by a newer one."), head = "This link no longer works";
    if (named === "verify") { arrive(head, `${old} ${tl("Send a new one from your profile.")}`, { next: "Go to Studio" }); return; }
    if (named === "invite") { arrive(head, `${old} ${tl("Ask your administrator for a new invitation.")}`, { next: "Go to the sign-in page" }); return; }
    let offers = null;
    try { offers = await (await fetch("/rest/auth/mail")).json(); } catch { /* then the administrator */ }
    arrive(head, `${old} ${tl(offers?.reset ? "Ask for a new one on the sign-in page." : "Ask your administrator for a new password.")}`, { next: "Go to the sign-in page" });
  }

  async function open() {
    if (!token) { await over(); return; }
    try { held = await ask("/rest/auth/link", { token }); }
    catch (e) {
      if (e.status === 404) await over(); else arrive("Your account", e.message, { again: true });
      return;
    }
    if (held.purpose === "verify") {
      arrive("Confirm your e-mail address", tl("{0} is the address of the account {1}. Confirm it to get e-mail there.", apart(held.email), apart(held.name)), { form: true });
      // Nothing to type: the button alone.
      for (const e of $("acForm").children) if (e.id !== "acGo" && e.id !== "acBad") e.hidden = true;
      put($("acGo"), tl("Confirm the address"));
      return;
    }
    const invited = held.purpose === "invite";
    stage(invited ? "Choose a password" : "Choose a new password", invited ? tl("You sign in with this user name and the password you choose here.") : tl("You are signed out everywhere else when it is saved."), { form: true });
    $("acName").value = held.name; $("acWho").textContent = held.name;
    put($("acRule"), tl("At least {0} characters.", new Intl.NumberFormat(document.documentElement.lang || undefined).format(held.least)));
    $("acNew").focus();
  }

  $("acShow").addEventListener("click", event => {
    const shown = $("acNew").type === "password";
    $("acNew").type = shown ? "text" : "password";
    $("acShow").textContent = shown ? "Hide" : "Show";
    $("acShow").setAttribute("aria-pressed", String(shown));
    if (event.detail !== 0) $("acNew").focus();
  });
  $("acNew").addEventListener("input", () => { put($("acBad"), ""); $("acRule").hidden = false; $("acNew").removeAttribute("aria-invalid"); });

  $("acForm").addEventListener("submit", async event => {
    event.preventDefault();
    const button = $("acGo"), verify = held.purpose === "verify";
    if (button.getAttribute("aria-busy")) return;
    const no = text => { put($("acBad"), text); $("acRule").hidden = true; if (!verify) { $("acNew").setAttribute("aria-invalid", "true"); $("acNew").focus(); } };
    if (!verify && $("acNew").value.length < held.least) { no($("acRule").textContent); return; }
    button.setAttribute("aria-busy", "true");
    try {
      await ask("/rest/auth/link/use", { token, password: verify ? undefined : $("acNew").value });
      $("acNew").value = "";
      if (verify) stage("Your address is confirmed", tl("E-mail from this organization comes to {0} now.", apart(held.email)), { next: "Go to Studio" });
      else stage("Your password is saved", tl("Sign in with the user name {0} and your new password.", apart(held.name)), { next: "Sign in" });
      $("acHead").focus();
    } catch (e) {
      if (e.status === 404) await over(); else no(e.message);
    } finally { button.removeAttribute("aria-busy"); }
  });

  $("acAgain").addEventListener("click", async () => {
    const button = $("acAgain");
    if (button.getAttribute("aria-busy")) return;
    button.setAttribute("aria-busy", "true");
    await open();
    button.removeAttribute("aria-busy");
  });
  document.addEventListener("DOMContentLoaded", open);
})();
