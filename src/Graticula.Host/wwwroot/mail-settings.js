/*
  Organization › Settings › General › Mail, and everything mail and notifications add to the console — ADR-400. A classic
  script beside console.js, so every name here starts with "nf".
*/
(function (root) {
  "use strict";

  const NF_PORTS = { starttls: 587, tls: 465, none: 25 };

  /** What the form says, as the server reads it. `password` only when it was typed, or taken away. */
  function nfRequest(f) {
    const sent = { enabled: f.enabled, host: f.host.trim(), port: Number(f.port) || 0, security: f.security, user: f.user.trim(), from: f.from.trim(), fromName: f.fromName.trim(),
      address: f.address.trim(), reset: f.reset, outside: f.outside };
    if (!sent.user) sent.password = ""; else if (f.password) sent.password = f.password;
    return sent;
  }

  /** The number on the bell. */
  const nfBadge = n => (n > 99 ? "99+" : n > 0 ? String(n) : "");

  if (typeof module === "object" && module.exports) { module.exports = { nfRequest, nfBadge, NF_PORTS }; return; }

  const $ = id => document.getElementById(id);
  const tl = (s, ...a) => (typeof GraticulaI18n !== "undefined" && GraticulaI18n.t ? GraticulaI18n.t(s, ...a) : s.replace(/\{(\d+)\}/g, (m, i) => a[i] ?? m));
  const own = text => (typeof GraticulaI18n !== "undefined" && GraticulaI18n.say ? GraticulaI18n.say(text) : text);
  const send = (path, method, body) => api(path, { method, headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
  const put = (e, text, bad = false) => { e.translate = false; e.textContent = text; e.classList.toggle("bad-inline", bad); };

  // ------------------------------------------------------------------ the card

  let held = null;
  const form = () => ({ enabled: $("nfOn").checked, host: $("nfHost").value, port: $("nfPort").value, security: $("nfSecurity").value, user: $("nfUser").value, password: $("nfPassword").value,
    from: $("nfFrom").value, fromName: $("nfFromName").value, address: $("nfAddress").value, reset: $("nfReset").checked, outside: $("nfOutside").checked });

  function fill(s) {
    held = s;
    $("nfOn").checked = s.enabled;
    $("nfHost").value = s.host || ""; $("nfSecurity").value = s.security; $("nfPort").value = s.port || NF_PORTS[s.security];
    $("nfUser").value = s.user || ""; $("nfPassword").value = "";
    $("nfPassword").placeholder = s.hasPassword ? tl("Kept. Type a new one to replace it.") : "";
    $("nfFrom").value = s.from || ""; $("nfFromName").value = s.fromName || ""; $("nfAddress").value = s.address || location.origin; $("nfReset").checked = s.reset; $("nfOutside").checked = s.outside;
    if (!$("nfTestTo").value && whoNow?.email) $("nfTestTo").value = whoNow.email;
    draw();
  }

  function draw() {
    $("nfMore").hidden = $("nfTry").hidden = !$("nfOn").checked;
    $("nfPasswordRow").hidden = !$("nfUser").value.trim();
  }

  async function nfLoad(mayManage) {
    const card = $("orgMailCard");
    if (!card) return;
    card.hidden = true;
    put($("nfSays"), ""); put($("nfTestSays"), "");
    if (!mayManage) return;
    try { fill(await api("/admin/settings/mail")); card.hidden = false; } catch { return; /* not theirs to set */ }
    sentList();
  }

  const PURPOSE = { reset: "New password", invite: "Invitation", verify: "Address confirmation", notification: "Notifications", report: "Report" };
  const STATUS = { sent: "E-mail sent", pending: "Waiting", failed: "Not sent" };

  async function sentList() {
    const box = $("nfSent");
    let mails = [];
    try { mails = (await api("/admin/settings/mail/sent")).mails; } catch { /* the setting is there without its list */ }
    box.hidden = !mails.length;
    const at = new Intl.DateTimeFormat(document.documentElement.lang || undefined, { dateStyle: "medium", timeStyle: "short" });
    $("nfSentRows").replaceChildren(...mails.map(m => {
      const tr = document.createElement("tr"), cell = (text, mine) => { const td = document.createElement("td"); td.textContent = text; if (mine) td.translate = false; tr.append(td); return td; };
      cell(at.format(new Date(m.created)), true);
      const status = cell(STATUS[m.status] || m.status);
      if (m.error) { const why = document.createElement("span"); why.className = "hint"; put(why, own(m.error)); status.append(why); }
      if (m.member || m.purpose !== "report") cell(m.member || "", true); else cell("Outside address"); cell(PURPOSE[m.purpose] || m.purpose);
      return tr;
    }));
  }

  /** A press of a button whose answer is said beside it. True where it was done. */
  async function press(button, says, go, refused) {
    if (button.getAttribute("aria-busy")) return false;
    button.setAttribute("aria-busy", "true");
    put(says, "");
    try { put(says, await go()); return true; } catch (e) { put(says, own(e.message || String(e)), true); refused?.(e.message || ""); return false; } finally { button.removeAttribute("aria-busy"); }
  }

  /** Marks the box a refusal is about, until it is changed, and goes to it. */
  function fault(box, says) {
    if (!box) return;
    const was = box.getAttribute("aria-describedby");
    box.setAttribute("aria-invalid", "true"); box.setAttribute("aria-describedby", was ? `${says} ${was}` : says);
    box.addEventListener("input", () => { box.removeAttribute("aria-invalid"); if (was) box.setAttribute("aria-describedby", was); else box.removeAttribute("aria-describedby"); }, { once: true });
    box.focus();
  }

  // Which box the server's refusal is about: it names one thing at a time.
  const AT = [[/^(Enter t|T)he mail server's name/, "nfHost"], [/^The port is/, "nfPort"], [/^A password is not sent/, "nfSecurity"], [/^Enter the address that e-mail/, "nfFrom"], [/^The sender's name/, "nfFromName"],
    [/^Enter this site's/, "nfAddress"], [/^(Enter the password|The password was|The mail server did not accept)/, "nfPassword"], [/^The mail server asks for a user/, "nfUser"], [/^Enter the address that the test/, "nfTestTo"]];
  const faultOf = says => text => fault($(AT.find(([of]) => of.test(text))?.[1]), says);

  function wire() {
    if (!$("orgMailCard")) return;
    $("nfOn").addEventListener("change", draw);
    $("nfUser").addEventListener("input", draw);
    $("nfSecurity").addEventListener("change", () => { if (Object.values(NF_PORTS).includes(Number($("nfPort").value))) $("nfPort").value = NF_PORTS[$("nfSecurity").value]; });
    $("nfSave").addEventListener("click", () => press($("nfSave"), $("nfSays"), async () => {
      fill(await send("/admin/settings/mail", "PUT", $("nfOn").checked ? nfRequest(form()) : { enabled: false }));
      nfOffers();
      return tl(held.ready ? "Saved. E-mail is sent from now on." : "Saved. No e-mail is sent.");
    }, faultOf("nfSays")));
    $("nfTest").addEventListener("click", () => press($("nfTest"), $("nfTestSays"), async () => {
      await send("/admin/settings/mail/test", "POST", { to: $("nfTestTo").value.trim(), setting: nfRequest(form()) });
      return tl("The mail server took it. Look in the mailbox of {0}.", `\u2068${$("nfTestTo").value.trim()}\u2069`);
    }, faultOf("nfTestSays")));
  }

  // ------------------------------------------------------------------ the bell

  let timer = 0;
  async function count() {
    if (document.hidden) return;
    let n;
    try { n = (await api("/notifications?unread=true&num=0")).unread; } catch { return; /* asked again in a minute */ }
    nfCount(n);
  }

  function nfCount(n) {
    for (const id of ["nfBellCount", "barBellCount"]) { $(id).textContent = nfBadge(n); $(id).hidden = !n; }
    for (const id of ["nfBell", "barBell"]) $(id).setAttribute("aria-label", n ? tl("Notifications, {0} unread", n) : tl("Notifications"));
  }

  function nfSignedIn(name) {
    clearInterval(timer);
    $("nfBell").hidden = $("barBell").hidden = !name;
    if (!name) { nfCount(0); return; }
    count();
    timer = setInterval(count, 60000);
  }
  document.addEventListener("visibilitychange", () => { if (timer && !document.hidden) count(); });

  // ------------------------------------------------------------------ following an item

  const FOLLOWED = { service: "You will be told of new records and comments.", form: "You will be told of new answers and comments.", streamservice: "You will be told of its alerts and of comments." };

  /** Draws an item's Follow button: what pressing it does, once the server says whether they follow it. */
  async function nfFollow(button, id, kind) {
    if (!button) return;
    button.hidden = true;
    if (!id || !signedInAs) return;
    button.dataset.item = id;
    let follows;
    try { follows = (await api(`/notifications/follow/${encodeURIComponent(id)}`)).follows; } catch { return; }
    if (!button.isConnected || button.dataset.item !== id) return;
    const say = on => { button.textContent = on ? "Stop following" : "Follow"; button.dataset.follows = String(on); };
    say(follows);
    button.hidden = false;
    button.onclick = async () => {
      if (button.getAttribute("aria-busy")) return;
      const on = button.dataset.follows !== "true";
      button.setAttribute("aria-busy", "true");
      try {
        const r = await api(`/notifications/follow/${encodeURIComponent(id)}`, { method: on ? "PUT" : "DELETE" });
        say(on);
        // Whoever may not read a form's answers is told of its comments alone.
        toast(on ? (r.records && FOLLOWED[kind]) || "You will be told of comments." : "You no longer follow this.", true);
      } catch (e) { toast(e.message); } finally { button.removeAttribute("aria-busy"); }
    };
  }

  // ------------------------------------------------------------------ the sign-in page, members and the profile

  let offers = { mail: false, reset: false };
  async function nfOffers() {
    try { const r = await fetch("/rest/auth/mail"); if (r.ok) offers = await r.json(); } catch { /* no mail is offered */ }
    return offers;
  }

  /** Forgot password?: a field for the link where this organization mails one, and who to ask where it does not. */
  async function nfForgot() {
    await nfOffers();
    $("forgotMail").hidden = !offers.reset;
    $("forgotHint").hidden = offers.reset;
    if (offers.reset) { $("forgotName").value = $("forgotName").value || $("u").value; put($("forgotSays"), ""); $("forgotName").focus(); }
  }

  /** The line under a profile's address: whether it is confirmed, and the way to do it. Only for one's own. */
  async function nfProfile(name) {
    const line = $("pfEmailSays");
    if (!line || name !== signedInAs) return;
    let c;
    try { c = await api("/notifications/settings"); } catch { return; }
    if (!line.isConnected || !c.mailReady || !c.email) return;
    line.hidden = false;
    if (c.verified) { line.textContent = "Confirmed. E-mail from this organization comes here."; return; }
    const b = document.createElement("button"), words = document.createElement("span"), says = document.createElement("span");
    b.type = "button"; b.className = "linkbtn"; b.textContent = "Send a confirmation link";
    words.className = "nfwarn"; words.textContent = "Not confirmed, so no e-mail is sent here yet.";
    says.setAttribute("role", "status"); says.tabIndex = -1;
    // Where it does not go, the button stays and the reason is after it.
    b.onclick = async () => {
      if (!await press(b, says, async () => tl("A link was sent to {0}. Open it to confirm the address.", `\u2068${(await send("/rest/auth/verify", "POST", {})).email || c.email}\u2069`))) return;
      says.focus(); words.remove(); b.remove();
    };
    line.replaceChildren(words, " ", b, " ", says);
  }

  /** The new member's dialog: an invitation is offered where mail leaves and the account has a password here. */
  function nfInvites() {
    const may = offers.mail && !$("mVia")?.value;
    $("mInviteRow").hidden = !may;
    const on = may && $("mInvite").checked;
    $("mPasswordSays").hidden = on || !!$("mVia")?.value;
    $("mInviteSays").hidden = !on;
    $("mEmail").required = on;
    return on;
  }

  /** What was written in the dialog is enough to be sent: an invitation needs an address to go to. */
  function nfMemberFit() {
    const box = $("mEmail"), no = text => { dialogSay("mEmailSays", text); fault(box, "mEmailSays"); box.addEventListener("input", () => dialogSay("mEmailSays", ""), { once: true }); return false; };
    if (nfInvites() && !box.value.trim()) return no("Enter an e-mail address, or untick the invitation.");
    return box.validity.typeMismatch ? no("That is not an e-mail address.") : true;
  }

  /** What the one who made a member is told: the password to give them, and why no invitation went out. */
  const nfIssued = made => (made.notInvited ? { ...made, note: `${tl("The invitation was not sent: {0}", own(made.notInvited))} ${own("Give them this password instead.")} ${own(made.note)}` } : made);

  async function nfMemberDialog() {
    $("mEmail").value = ""; dialogSay("mEmailSays", "");
    await nfOffers();
    $("mInvite").checked = offers.mail;
    nfInvites();
  }

  function wireForms() {
    $("mInvite")?.addEventListener("change", () => { nfInvites(); dialogSay("mEmailSays", ""); $("mEmail").removeAttribute("aria-invalid"); });
    $("mVia")?.addEventListener("change", () => setTimeout(nfInvites));
    $("forgotSend")?.addEventListener("click", () => {
      if (!$("forgotName").value.trim()) { put($("forgotSays"), tl("Enter your user name or e-mail address."), true); fault($("forgotName"), "forgotSays"); return; }
      press($("forgotSend"), $("forgotSays"), async () => {
      await send("/rest/auth/forgotten", "POST", { name: $("forgotName").value.trim() });
      return tl("If there is such an account and its address is confirmed, a link is on its way. It works for one hour. No e-mail after a few minutes? Ask your administrator.");
      });
    });
    $("forgotName")?.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); $("forgotSend").click(); } });
  }

  async function nfInvite(name) {
    try { const r = await send(`/admin/members/${encodeURIComponent(name)}/invitation`, "POST", {}); toast(tl("A link to choose a password was sent to {0}.", r.email), true); } catch (e) { toast(own(e.message)); }
  }

  Object.assign(root, { nfLoad, nfSignedIn, nfFollow, nfForgot, nfProfile, nfMemberDialog, nfInvites, nfInvite, nfMemberFit, nfIssued, nfOffered: () => offers.mail });
  const start = () => { wire(); wireForms(); nfOffers(); };
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start); else start();
})(typeof window !== "undefined" ? window : globalThis);
