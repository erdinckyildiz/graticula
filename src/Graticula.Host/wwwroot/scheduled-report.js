/*
  Studio's scheduled report page — ADR-404 §5.6: the reports that were made, each opened or downloaded, and when and to whom it is sent.
  What it is made of is scheduled-report-parts.js, over the same helpers.
*/
(function () {
  "use strict";

  const R = window.GraticulaReport;
  const ITEM_ID = (new URLSearchParams(location.search).get("id") || "").trim();
  const HERE = `/content/reports/${encodeURIComponent(ITEM_ID)}`;

  const state = { me: null, about: null, out: false, runs: null, reach: null };
  const kit = window.GraticulaPageKit(state, { signIn: "/studio/reports" });
  const its = window.GraticulaItemKit(kit, { saved: () => drawPart() });
  const { $, hasToken, el, apart, tl, say, went, reason, heard, exchangeSession, api, clock, number, size, keep, dialog, closes, wrong, field, check, ask } = kit;

  const chip = (words, kind) => el("span.wfChip", { "data-is": kind }, words);
  const said1 = why => (window.GraticulaI18n && window.GraticulaI18n.say ? window.GraticulaI18n.say(why || "") : why || "");
  const report = () => state.about.report;
  const going = run => !!run && ["waiting", "running"].includes(run.state);
  const last = () => (state.runs || [])[0] || null;
  const to = () => ({ members: [], groups: [], addresses: [], ...(report().to || {}) });
  /** The report as it is asked to be shown: its dates are those of whoever writes it, until somebody says otherwise. */
  const zoned = r => ({ ...r, zone: r.zone || Intl.DateTimeFormat().resolvedOptions().timeZone || "UTC" });
  const personOf = name => { const of = (state.about.people || []).find(p => p.name.toLowerCase() === name.toLowerCase()); return of && of.title !== of.name ? `${of.title} (${of.name})` : name; };
  const sentTo = t => t.members.length + t.groups.length + t.addresses.length;

  /** Changes the report as it is kept now, not as it was when the page was opened: what somebody else wrote meanwhile stays. */
  async function change(how) {
    const now = await api(HERE), r = R.copy(now.report);
    r.parts = R.list(r.parts);
    how(r);
    await api(`/sharing/rest/content/users/${encodeURIComponent(now.owner)}/items/${ITEM_ID}/update`, { form: { text: JSON.stringify(zoned(r)) } });
    state.about = await api(HERE);
    state.reach = null;
    say("");
    drawHead();
  }

  // --------------------------------------------------------------------------------------------- the reports that were made

  const partName = p => p.name || tl((R.of(p.kind) || {}).name || "Part");
  function runItem(r) {
    const failed = R.list(r.parts).filter(p => p.state === "failed"), less = R.list(r.parts).filter(p => p.state !== "failed" && p.why), done = r.state === "done" && !r.heldBack;
    const how = r.by ? tl("Asked for by {0}", r.by) : tl("By the schedule");
    const sent = r.heldBack ? tl("Not sent: there was nothing to show.") : r.state !== "done" ? null : r.sent === null ? tl("Not sent") : r.sent === 0 ? tl("Sent to nobody") : tl(r.sent === 1 ? "Sent to 1" : "Sent to {0}", number(r.sent));
    const when = clock(r.created);
    return el("li", { id: `run=${r.id}`, "data-here": location.hash === `#run=${r.id}` },
      el("div", {}, el("h3", { id: `srRun${r.id}`, tabindex: -1 }, el("span", { translate: "no" }, when), r.state === "failed" ? chip("Failed", "failed") : going(r) ? chip(r.state === "waiting" ? "Waiting" : "Running", "open") : failed.length ? chip(tl(failed.length === 1 ? "1 part could not be made" : "{0} parts could not be made", number(failed.length)), "failed") : null),
        el("p.wfHint", { translate: "no" }, [how, r.pages ? tl(r.pages === 1 ? "1 page" : "{0} pages", number(r.pages)) : null, r.size ? size(r.size) : null, sent].filter(Boolean).map(apart).join(" · ")), r.why ? el("p.bad", { translate: "no" }, said1(r.why)) : null),
      r.size ? el("div.wfRow", {}, el(`button${r === last() && done ? ".primary" : ""}`, { type: "button", id: `srOpen${r.id}`, "aria-label": tl("Open the report of {0}", when), onclick: () => openFile(r) }, "Open"), el("button", { type: "button", id: `srDown${r.id}`, "aria-label": tl("Download the report of {0}", when), onclick: () => download(r) }, "Download")) : null,
      failed.length || less.length ? el("details.srWhy", { id: `srWhy${r.id}`, open: failed.length > 0 && r === last() }, el("summary", { id: `srWhyHead${r.id}` }, failed.length ? "What could not be made" : "What was left out"), el("ul", {}, [...failed, ...less].map(p => el("li", { translate: "no" }, `${apart(partName(p))}: ${said1(p.why)}`)))) : null);
  }
  function drawMade() {
    const box = $("srMade");
    if (!box || !state.runs) return;
    const open = new Map([...box.querySelectorAll("details")].map(d => [d.id, d.open])), none = !state.runs.length, parts = R.list(report().parts).length, may = state.about.edits;
    keep(() => {
      box.replaceChildren(!none ? el("ul.srMade", {}, state.runs.map(runItem)) : el("div.wfNoneAtAll", {}, el("h2", {}, parts ? "No report yet" : "The report is empty"),
        el("p", {}, parts ? "Make it once to see it. Each report made is kept here as a PDF." : "Choose what it shows: numbers, charts, tables and maps of your layers, and words of your own."),
        !may ? el("p.wfHint", {}, "Whoever may change the report makes it.") : parts ? el("p", {}, el("button.primary", { type: "button", id: "srFirst", onclick: () => make(false) }, "Make it now")) : el("p", {}, el("a", { href: "#contents", id: "srFirst" }, "Choose what it shows"))));
      if (may && parts && !report().schedule) box.append(el("p.srNext", {}, "It is made only by hand.", " ", el("a", { href: "#sending", id: "srClock" }, "Choose when it is sent")));
      for (const d of box.querySelectorAll("details")) if (open.has(d.id)) d.open = open.get(d.id);
    }, "srMadeHead");
  }

  const file = (r, more = "") => api(`${HERE}/runs/${r.id}/file${more}`, { blob: true });
  /** The window is opened with the click: one opened when the file has come is stopped as a pop-up. */
  async function openFile(r) {
    const w = window.open("", "_blank");
    if (w) { w.document.title = state.about.title; w.document.body.textContent = tl("Loading…"); }
    try {
      const url = URL.createObjectURL(await file(r));
      if (w) w.location.replace(url); else location.assign(url);
      setTimeout(() => URL.revokeObjectURL(url), 600000);
    } catch (e) { if (w) w.close(); went("The report could not be opened: {0}", e); }
  }
  async function download(r) {
    try {
      const url = URL.createObjectURL(await file(r, "?download")), day = new Date(r.created), two = n => String(n).padStart(2, "0");
      const a = el("a", { href: url, download: `${state.about.title.replace(/[\\/:*?"<>|\u0000-\u001f]+/g, " ").trim() || "report"} ${day.getFullYear()}-${two(day.getMonth() + 1)}-${two(day.getDate())}.pdf` });
      document.body.append(a); a.click(); a.remove();
      setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch (e) { went("The report could not be downloaded: {0}", e); }
  }

  // --------------------------------------------------------------------------------------------- making it

  async function make(send) {
    if (going(last())) return;
    if (!R.list(report().parts).length) { location.hash = "#contents"; say("The report is empty. Add a part first.", true); return; }
    if (send) {
      if (!sentTo(to())) { location.hash = "#sending"; say("It is sent to nobody yet. Choose to whom first.", true); return; }
      let r;
      try { r = await api(`${HERE}/reach`); } catch (e) { went("The report was not sent: {0}", e); return; }
      const n = r.all - r.unreached.length;
      if (!n) { location.hash = "#sending"; say("It would reach nobody. See why under “To whom”.", true); return; }
      const sure = await ask("Send the report now?", [tl(n === 1 ? "It is made anew and sent to 1 receiver." : "It is made anew and sent to {0} receivers.", number(n)), ...(r.unreached.length ? [tl(r.unreached.length === 1 ? "1 receiver is not reached." : "{0} receivers are not reached.", number(r.unreached.length))] : []), ...(report().onlyWithData ? ["It is not sent when there is nothing to show."] : [])], "Send it");
      if (!sure) return;
    }
    for (const id of ["srMake", "srSend"]) $(id).setAttribute("aria-disabled", "true");
    try {
      const { run } = await api(`${HERE}/run${send ? "?send=true" : ""}`, { json: {} });
      say("");
      heard(tl("The report is being made."));
      if (location.hash && !location.hash.startsWith("#run=")) location.hash = "";
      state.mine = run;
      await follow();
    } catch (e) { went(send ? "The report was not sent: {0}" : "The report was not made: {0}", e); }
    drawHead();
  }
  /** The runs as they are now; what shows them is drawn again. */
  async function follow() {
    const was = JSON.stringify(state.runs), before = last();
    state.runs = (await api(`${HERE}/runs`)).runs;
    if (JSON.stringify(state.runs) === was) return;
    drawMade(); drawHead();
    const now = last();
    if (now && going(before) && now.id === before.id && !going(now)) {
      heard(now.state !== "done" ? tl("The report could not be made.") : now.heldBack ? tl("Not sent: there was nothing to show.") : tl("The report is ready."));
      if (now.by === null || now.id === state.mine) state.about.next = (await api(HERE)).next;
      if (now.id === state.mine && document.activeElement === document.body) ($(`srOpen${now.id}`) || $("srMadeHead"))?.focus();
    }
  }
  function drawHead() {
    const may = state.about.edits, some = R.list(report().parts).length > 0, busy = going(last());
    $("srSend").hidden = !may || !some;
    // While nothing was made yet, the page itself has the button, in the middle of it.
    $("srMake").hidden = !may || !some || (partOf() === "made" && !R.list(state.runs).length);
    for (const id of ["srMake", "srSend"]) if (busy) $(id).setAttribute("aria-disabled", "true"); else $(id).removeAttribute("aria-disabled");
    $("srMake").textContent = tl(!busy ? "Make it now" : last().state === "waiting" ? "Waiting…" : "Being made…");
  }

  // --------------------------------------------------------------------------------------------- when, and to whom

  function sending() {
    const r = report(), t = to(), { runsAs, next, mail } = state.about;
    const panel = (id, title, ...kids) => el("section.wfPanel", { "aria-labelledby": id }, el("h3", { id }, title), kids);
    const names = [...t.members.map(personOf), ...t.groups.map(g => state.groups.get(g) || tl("a group")), ...t.addresses];
    return [el("div.qcHead", {}, el("h2", { id: "srSendHead", tabindex: -1 }, "Sending")), el("div.qcSets", {},
      panel("srWhenHead", "When it is sent", el("p", { translate: "no" }, r.schedule ? its.whenSaid(r.schedule) : tl("Only when somebody sends it.")), next ? el("p.wfHint", { translate: "no" }, tl("Next report {0}.", clock(next))) : null,
        el("p.wfHint", { translate: "no" }, runsAs ? tl("It is made with the rights of {0}, who saved it last. Whoever receives it sees what {0} may see.", runsAs) : tl("It is not known with whose rights it is made. Save it again.")), el("button", { type: "button", id: "srWhen", onclick: () => its.schedule(r.schedule, { title: "When it is sent", ask: "It is made and sent", never: "Only when somebody sends it" }, s => change(x => { if (s) { x.schedule = s; x.zone = s.zone; } else delete x.schedule; }), "srWhen") }, "Change…")),
      panel("srWhomHead", "To whom", !names.length && r.schedule ? el("p.bad", {}, "It is made by the clock and sent to nobody. Choose who receives it.") : names.length ? el("p", { translate: "no" }, names.slice(0, 8).map(apart).join(", "), names.length > 8 ? ` ${tl("and {0} more", number(names.length - 8))}` : null) : el("p", {}, "To nobody yet."),
        names.length ? el("div", { id: "srReach", role: "status" }) : null, !mail.ready ? el("p.wfHint", {}, "This site sends no e-mail yet: only members who may open the report are told, in Studio. An administrator sets up e-mail under Organization › Settings › General.") : null, el(names.length || !r.schedule ? "button" : "button.primary", { type: "button", id: "srWhom", onclick: whom }, names.length ? "Change…" : "Choose who receives it…")),
      panel("srWordsHead", "What the e-mail says", r.to && r.to.message ? el("p.wfWords", { translate: "no", dir: "auto" }, r.to.message) : el("p", {}, "No words of your own."), el("p.wfHint", {}, "The report is attached as a PDF."), r.onlyWithData ? el("p", {}, "It is not sent when there is nothing to show.") : null, el("button", { type: "button", id: "srWords", onclick: words }, "Change…")))];
  }
  /** Whom it would reach as it is now, said under their names. */
  async function drawReach() {
    const box = $("srReach");
    if (!box) return;
    let r;
    try { r = state.reach || (state.reach = await api(`${HERE}/reach`)); } catch { return; }
    if (!box.isConnected) return;
    const n = r.all - r.unreached.length, out = new Set(to().addresses), names = r.unreached.filter(x => !out.has(x)), addresses = r.unreached.filter(x => out.has(x));
    box.replaceChildren(el("p", { translate: "no", class: n ? null : "bad" }, !n ? tl("It reaches nobody as it is.") : [tl(n === 1 ? "It reaches 1 receiver." : "It reaches {0} receivers.", number(n)), tl("By e-mail: {0}.", number(r.mailed)), tl("In Studio: {0}.", number(r.told)), r.mailed + r.told > n ? tl("In both ways: {0}.", number(r.mailed + r.told - n)) : null].filter(Boolean).join(" ")),
      ...(names.length ? [el("p.bad", { translate: "no" }, tl("Not reached, with no e-mail address here and no right to open the report: {0}.", names.map(personOf).map(apart).join(", ")))] : []),
      ...(addresses.length ? [el("p.bad", { translate: "no" }, tl(state.about.mail.ready ? "Not reached, because this site sends no e-mail to addresses outside it: {0}." : "Not reached, because this site sends no e-mail yet: {0}.", addresses.map(apart).join(", ")))] : []));
  }

  /** Members, groups and addresses, each added by its name. */
  function whom() {
    const t = R.copy(to()), groups = new Map(state.groups), titles = new Map(), found = new Map();
    let dirty = false, wait = 0;
    const listed = el("ul.wfFiles", { id: "srPeople" }), names = el("datalist", { id: "srNames" });
    const who = el("input", { type: "text", list: "srNames", autocomplete: "off", spellcheck: "false", dir: "auto", placeholder: tl("Member's user name") }), address = el("input", { type: "email", autocomplete: "off", spellcheck: "false", dir: "ltr", placeholder: "name@example.com" });
    const group = el("select", { onchange: () => { if (!group.value) return; if (!t.groups.includes(group.value)) { t.groups.push(group.value); dirty = true; } box.says(tl("{0} receives it.", groups.get(group.value))); drawAll(); group.focus(); } });
    const look = async () => {
      try {
        const got = await api(`${HERE}/people?q=${encodeURIComponent(who.value.trim())}`);
        for (const m of got.members) { found.set(m.name.toLowerCase(), m); titles.set(m.name, m.title || m.name); }
        for (const g of got.groups) { groups.set(g.id, g.title); state.groups.set(g.id, g.title); }
        names.replaceChildren(...got.members.map(m => el("option", { value: m.name }, m.title && m.title !== m.name ? m.title : "")));
        drawGroups();
      } catch { /* typed whole, it is asked for again */ }
    };
    who.addEventListener("input", () => { clearTimeout(wait); wait = setTimeout(look, 250); });
    const enter = (input, go) => input.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); e.stopPropagation(); go(); } });
    async function putMember() {
      const name = who.value.trim().toLowerCase();
      if (!name) { wrong(who, "Write the member's user name."); return false; }
      if (!found.has(name)) await look();
      const m = found.get(name);
      if (!m) { wrong(who, "There is no member with this user name."); return false; }
      if (!t.members.some(x => x.toLowerCase() === name)) { t.members.push(m.name); dirty = true; }
      who.value = ""; drawAll(); who.focus(); box.says(tl("{0} receives it.", m.title && m.title !== m.name ? `${m.title} (${m.name})` : m.name));
      return true;
    }
    function putAddress() {
      const a = address.value.trim();
      if (!a || !address.checkValidity() || !/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(a)) { wrong(address, "Write an e-mail address, for example name@example.com."); return false; }
      if (!t.addresses.some(x => x.toLowerCase() === a.toLowerCase())) { t.addresses.push(a); dirty = true; }
      address.value = ""; drawAll(); address.focus(); box.says(tl("{0} receives it.", a));
      return true;
    }
    enter(who, putMember); enter(address, putAddress);
    const row = (words, kind, key, value, from) => el("li", {}, el("span", { translate: "no", dir: "auto" }, words), kind ? el("span.wfHint", {}, kind) : null, el("button.wfPlain.wfRemove", { type: "button", "aria-label": tl("Take {0} out", words), onclick: () => { t[key] = t[key].filter(x => x !== value); dirty = true; drawAll(); from.focus(); } }, "×"));
    function drawGroups() { group.replaceChildren(el("option", { value: "" }, tl("Choose a group")), ...[...groups].filter(([id]) => !t.groups.includes(id)).map(([id, title]) => el("option", { value: id, translate: "no" }, title))); groupField.hidden = !groups.size; }
    function drawAll() {
      const all = [...t.members.map(m => row(titles.get(m) && titles.get(m) !== m ? `${titles.get(m)} (${m})` : personOf(m), null, "members", m, who)), ...t.groups.map(g => row(groups.get(g) || tl("A group you do not see"), "Group", "groups", g, group)), ...t.addresses.map(a => row(a, "Outside address", "addresses", a, address))];
      listed.replaceChildren(...(all.length ? all : [el("li.wfHint", {}, "Nobody yet.")]));
      drawGroups();
    }
    const groupField = field("srGroup", "A group", group, "Everybody who is in it on the day it is sent.");
    const box = dialog("To whom", [el("fieldset", {}, el("legend", {}, "They receive it"), listed),
      el("div.wfField", {}, el("label", { for: "srWho" }, "A member"), el("div.wfRow.srAsk", {}, Object.assign(who, { id: "srWho" }), names, el("button", { type: "button", onclick: putMember, "aria-label": "Add the member" }, "Add"))), groupField,
      el("div.wfField", {}, el("label", { for: "srAddress" }, "An address outside"), el("p.wfHint", { id: "srAddressHint" }, state.about.mail.outside ? "For somebody who is no member here. Whoever has the address sees the whole report." : "This site does not send to addresses outside it. An administrator may allow it under Organization › Settings › General."), el("div.wfRow.srAsk", {}, Object.assign(address, { id: "srAddress" }), el("button", { type: "button", onclick: putAddress, "aria-label": "Add the address" }, "Add")))],
    [closes(), its.saves(async () => {
      // A name written and not yet added is meant to be added.
      if (who.value.trim() && !(await putMember())) return false;
      if (address.value.trim() && !putAddress()) return false;
      await change(x => { x.to = { ...(x.to || {}), members: t.members, groups: t.groups, addresses: t.addresses }; });
      dirty = false;
      return true;
    }, () => box, "srWhom")], { written: () => dirty || !!who.value.trim() || !!address.value.trim() });
    drawAll(); look();
  }

  function words() {
    const r = report(), message = el("textarea", { rows: 5, maxlength: 2000, dir: "auto" }, (r.to && r.to.message) || ""), only = check("srOnly", "Do not send it when there is nothing to show", r.onlyWithData);
    const box = dialog("What the e-mail says", [field("srMessage", "Words above the report", message, "They may be left empty."), only], [closes(), its.saves(async () => {
      await change(x => { x.to = { ...(x.to || {}) }; if (message.value.trim()) x.to.message = message.value.trim(); else delete x.to.message; if (only.querySelector("input").checked) x.onlyWithData = true; else delete x.onlyWithData; });
      return true;
    }, () => box, "srWords")], { written: () => message.value !== ((r.to && r.to.message) || "") || only.querySelector("input").checked !== !!r.onlyWithData });
  }

  // --------------------------------------------------------------------------------------------- the page

  const partOf = () => (!state.about.edits ? "made" : location.hash.startsWith("#contents") ? "contents" : location.hash.startsWith("#sending") ? "sending" : "made");
  /** Draws the part of the page that is open. */
  function drawPart() {
    const box = $("srWide"), part = box && box.dataset.part;
    if (part === "contents") window.GraticulaReportParts.draw();
    else if (part === "sending") { box.replaceChildren(...sending()); drawReach(); }
    else drawMade();
  }
  async function route() {
    if (!state.about) return;
    const part = partOf(), tab = { made: "srToMade", contents: "srToContents", sending: "srToSending" };
    drawHead();
    for (const [k, id] of Object.entries(tab)) if (k === part) $(id).setAttribute("aria-current", "page"); else $(id).removeAttribute("aria-current");
    if ($("srWide")?.dataset.part !== part) {
      const box = el("div", { id: "srWide", "data-part": part });
      if (part === "made") box.append(el("div.qcHead", {}, el("h2", { id: "srMadeHead", tabindex: -1 }, "Reports made")), el("div", { id: "srMade" }, el("p.wfHint", {}, "Loading…")));
      $("wfMain").replaceChildren(box);
      if (part === "made") { try { await follow(); } catch (e) { went("The reports could not be read: {0}", e); } }
      drawPart();
    }
    const m = /^#run=([0-9a-f-]{32,36})$/i.exec(location.hash);
    if (m && part === "made") {
      for (const li of document.querySelectorAll(".srMade > li")) li.toggleAttribute("data-here", li.id === `run=${m[1]}`);
      const h = [...document.querySelectorAll(".srMade h3")].find(x => x.id.slice(5).replace(/-/g, "") === m[1].replace(/-/g, "").toLowerCase());
      if (h) { h.closest("li").setAttribute("data-here", ""); h.focus(); h.scrollIntoView({ block: "center" }); } else say("This report is no longer kept. Only the last ones are.");
    }
  }

  let read = 0;
  setInterval(() => {
    if (!state.about || !state.runs || document.hidden || document.querySelector("dialog[open]") || Date.now() - read < (going(last()) ? 1200 : 30000)) return;
    read = Date.now();
    follow().catch(() => { /* said when something is done */ });
  }, 400);

  async function open() {
    if (!hasToken()) await exchangeSession();
    const none = (title, text) => { say(""); $("wfTitle").textContent = ""; $("wfTitle").hidden = true; $("wfMain").replaceChildren(el("div.wfNoneAtAll", {}, el("h1", {}, title), el("p", {}, text), el("p", {}, el("a", { href: "/studio/reports" }, "Go to your reports")))); heard(text); };
    try { state.me = await api("/rest/whoami"); } catch { state.me = null; }
    const known = !!(state.me && state.me.authenticated);
    $("wfSignIn").hidden = known;
    $("wfSignIn").href = `/rest/login?return=${encodeURIComponent(location.pathname + location.search + location.hash)}`;
    if (!known) { none("Sign in first", "A report shows what its author may see, so it is for signed-in members only."); return; }
    if (!/^[A-Za-z0-9_-]{1,64}$/.test(ITEM_ID)) { none("No report is open", "This address names no report."); return; }
    $("wfItem").href = `/studio/item/${encodeURIComponent(ITEM_ID)}`;
    state.groups = new Map();
    try { state.about = await api(HERE); state.runs = (await api(`${HERE}/runs`)).runs; }
    catch (e) { state.about = null; none("No report is open", e.status === 404 ? "There is no report here that you may open. Ask its owner to share it." : reason(e)); return; }
    $("wfTitle").textContent = state.about.title;
    $("wfTitle").translate = false;
    document.title = `${state.about.title} · Graticula`;
    $("wfItem").hidden = false;
    $("wfTabs").hidden = !state.about.edits;
    if (state.about.edits && to().groups.length) await api(`${HERE}/people?q=`).then(p => { for (const g of p.groups) state.groups.set(g.id, g.title); }, () => null);
    say("");
    drawHead();
    await route();
  }

  $("srMake").addEventListener("click", () => make(false));
  $("srSend").addEventListener("click", () => make(true));
  window.addEventListener("hashchange", route);

  window.GraticulaReportPage = { ...kit, ...its, R, ITEM_ID, HERE, state, report, zoned, change, said1, chip, drawHead };
  document.addEventListener("DOMContentLoaded", open);
})();
