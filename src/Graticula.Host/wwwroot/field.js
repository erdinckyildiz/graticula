/*
  Graticula Field in Studio — ADR-398 §5.5: the people a view lets the reader see, asked for again every ten seconds, one person's day
  as a track, and for administrators the views and the setting. Who is seen is decided by the server; nothing is hidden here.
*/
(function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const AGAIN = 10000, LOST = 5 * 60000, GAP = 15 * 60000;
  const state = { me: null, out: false, about: null, people: [], now: 0, view: "", text: "", who: null, date: "", track: null, asked: 0, at: 0, fitted: false, failed: 0, heardAt: 0 };
  const { hasToken, el, tl, said, say, went, reason, heard, exchangeSession, api, locale, clock, day, number, today, keep, dialog, closes, wrong, field, check, select, mapIn, ink, ask } = window.GraticulaPageKit(state, { signIn: "/studio/field.html" });

  const title = p => p.fullName || p.name;
  const time = ms => new Intl.DateTimeFormat(locale(), { timeStyle: "short" }).format(new Date(ms));
  const dayOf = ms => { const d = new Date(ms); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`; };
  /** A time of today by its hour, any other with its date. */
  const when = ms => (dayOf(ms) === today() ? time(ms) : clock(ms));
  /** Midnight of the reader's own day, and of the one after it, which is not always 24 hours on. */
  const bounds = iso => { const [y, m, d] = iso.split("-").map(Number); return [new Date(y, m - 1, d).getTime(), new Date(y, m - 1, d + 1).getTime()]; };
  const step = (iso, by) => { const [y, m, d] = iso.split("-").map(Number); return dayOf(new Date(y, m - 1, d + by).getTime()); };

  /** The oldest day anything can still be kept of. */
  const first = () => step(today(), -state.about.days);

  /** sharing, lost, stopped or never. */
  const isNow = p => (!p.heard ? "never" : !p.sharing ? "stopped" : state.now - p.heard > LOST ? "lost" : "sharing");
  function stateOf(p) {
    const is = isNow(p), low = p.last && p.last.battery !== null && p.last.battery <= 15 && is !== "stopped" ? ` · ${tl("Battery {0}%", number(p.last.battery))}` : "";
    if (is === "never") return tl("Has not shared a location yet");
    if (is === "stopped") return tl("Stopped sharing at {0}", when(p.since || p.heard));
    if (is === "lost") return tl("Not heard from since {0}", when(p.heard)) + low;
    return (p.last ? tl("Sharing. Position at {0}", when(p.last.at)) : tl("Sharing. No position yet")) + low;
  }

  // ------------------------------------------------------------------------------------------------------- the map

  let map = null, points = null, line = null, mark = null;
  const halo = () => new ol.style.Stroke({ color: ink("--surface"), width: 3 });
  function pin(feature) {
    const { is, name, chosen } = feature.getProperties(), color = ink(is === "sharing" ? "--accent" : is === "lost" ? "--warn" : "--muted"), r = chosen ? 9 : 7;
    const fill = new ol.style.Fill({ color: is === "lost" ? ink("--surface") : color }), stroke = new ol.style.Stroke({ color: is === "lost" ? color : ink("--surface"), width: is === "lost" ? 3 : 2 });
    return new ol.style.Style({
      zIndex: chosen ? 2 : 1,
      image: is === "stopped" ? new ol.style.RegularShape({ points: 4, radius: r + 1, angle: Math.PI / 4, fill, stroke }) : new ol.style.Circle({ radius: r, fill, stroke }),
      text: new ol.style.Text({ text: name, offsetY: 19, font: `${chosen ? 600 : 500} 12.5px ${getComputedStyle(document.body).fontFamily}`, fill: new ol.style.Fill({ color: ink("--ink") }), stroke: halo(), overflow: true }),
    });
  }
  function way(feature) {
    // Where the day began, with its hour: a line alone does not say which end came first.
    if (feature.get("began")) return new ol.style.Style({
      image: new ol.style.Circle({ radius: 6, fill: new ol.style.Fill({ color: ink("--surface") }), stroke: new ol.style.Stroke({ color: ink("--accent"), width: 3 }) }),
      text: new ol.style.Text({ text: time(feature.get("began")), offsetY: -15, font: `500 12.5px ${getComputedStyle(document.body).fontFamily}`, fill: new ol.style.Fill({ color: ink("--ink") }), stroke: halo(), overflow: true }),
    });
    const gap = feature.get("gap"), color = ink("--accent");
    return [new ol.style.Style({ stroke: new ol.style.Stroke({ color: ink("--surface"), width: gap ? 4 : 7 }) }), new ol.style.Style({ stroke: new ol.style.Stroke({ color, width: gap ? 2 : 4, lineDash: gap ? [3, 7] : undefined }) })];
  }
  const place = f => ol.proj.fromLonLat([f.x, f.y]);

  function drawMap() {
    points.clear();
    for (const p of shown()) {
      if (!p.last) continue;
      points.addFeature(new ol.Feature({ geometry: new ol.geom.Point(place(p.last)), id: p.id, is: isNow(p), name: title(p), chosen: p.id === state.who }));
    }
  }
  function drawTrack() {
    line.clear();
    const fixes = (state.track && state.track.fixes) || [];
    let run = [];
    const put = (coords, gap) => { if (coords.length > 1) line.addFeature(new ol.Feature({ geometry: new ol.geom.LineString(coords), gap })); };
    fixes.forEach((f, i) => {
      if (i && f.at - fixes[i - 1].at > GAP) { put(run, false); put([place(fixes[i - 1]), place(f)], true); run = []; }
      run.push(place(f));
    });
    put(run, false);
    if (fixes.length > 1) line.addFeature(new ol.Feature({ geometry: new ol.geom.Point(place(fixes[0])), began: fixes[0].at }));
    drawMark();
  }
  function drawMark() {
    mark.clear();
    const f = state.track && state.track.fixes[state.at];
    if (f) mark.addFeature(new ol.Feature(new ol.geom.Point(place(f))));
  }
  function see(source, most = 16) { if (!source.isEmpty()) map.getView().fit(source.getExtent(), { padding: [60, 60, 60, 60], maxZoom: most, duration: matchMedia("(prefers-reduced-motion: reduce)").matches ? 0 : 300 }); }

  // ------------------------------------------------------------------------------------------------------ the list

  const shown = () => state.people.filter(p => (!state.view || p.views.includes(state.view)) && (!state.text || `${title(p)} ${p.name}`.toLocaleLowerCase(locale()).includes(state.text.toLocaleLowerCase(locale()))));

  function counted(list, on) {
    if (state.failed) return said("span", "Last updated at {0}", time(state.failed));
    return said("span", list.length === 1 ? "1 person, {0} sharing now" : "{0} of {1} people sharing now", number(on), number(list.length));
  }
  function drawList() {
    const list = shown(), on = list.filter(p => isNow(p) === "sharing").length;
    $("fdCount").replaceChildren(counted(list, on));
    keep(() => $("fdPeople").replaceChildren(...list.map(p => el("li", {}, el("button.fdPerson", { type: "button", id: `fdP${p.id}`, "aria-pressed": String(p.id === state.who), onclick: () => choose(p.id === state.who ? null : p.id) },
      el("span.fdDot", { "data-is": isNow(p), "aria-hidden": "true" }), el("span.fdName", { translate: "no", dir: "auto" }, p.me ? tl("{0} (you)", title(p)) : title(p)), el("span.fdState", { translate: "no" }, stateOf(p)))))));
    $("fdNone").hidden = list.length > 0;
    $("fdNone").textContent = state.people.length ? "Nobody matches." : state.about.administers ? "No one in your views yet. Add people in Views." : "Nobody to see yet.";
  }

  function drawDay() {
    const box = $("fdDay"), p = state.people.find(x => x.id === state.who);
    box.hidden = !p;
    if (!p) return;
    $("fdDayName").textContent = title(p);
    $("fdDayState").textContent = stateOf(p);
    // Half a date is not written over while it is being written.
    if (document.activeElement !== $("fdDate")) $("fdDate").value = state.date;
    // Not disabled: what is disabled under somebody's finger drops the focus.
    $("fdNext").setAttribute("aria-disabled", String(state.date >= today()));
    $("fdBefore").setAttribute("aria-disabled", String(state.date <= first()));
    const t = state.track, fixes = (t && t.fixes) || [], range = $("fdWhen");
    range.hidden = fixes.length < 2;
    range.max = String(Math.max(0, fixes.length - 1));
    range.value = String(state.at);
    $("fdSum").textContent = !t ? "Reading the day…" : t.error ? t.error : !fixes.length ? tl("No positions on {0}.", day(state.date))
      : `${tl("{0} to {1}", time(fixes[0].at), time(fixes[fixes.length - 1].at))} · ${tl("about {0} km", new Intl.NumberFormat(locale(), { maximumFractionDigits: 1 }).format(length(fixes) / 1000))}${t.truncated ? ` · ${tl("only the first {0} positions are drawn", number(fixes.length))}` : ""}`;
    $("fdSum").classList.toggle("bad", !!(t && t.error));
    drawAt();
  }
  function drawAt() {
    const f = state.track && state.track.fixes && state.track.fixes[state.at];
    const words = !f ? "" : [tl("At {0}", time(f.at)), f.accuracy !== null ? tl("accurate to {0} m", number(Math.round(f.accuracy))) : null, f.speed !== null && f.speed >= 0.5 ? tl("{0} km/h", number(Math.round(f.speed * 3.6))) : null, f.battery !== null ? tl("battery {0}%", number(f.battery)) : null].filter(Boolean).join(" · ");
    $("fdAt").textContent = words;
    $("fdWhen").setAttribute("aria-valuetext", words);
  }
  function length(fixes) {
    let sum = 0;
    for (let i = 1; i < fixes.length; i++) sum += ol.sphere.getDistance([fixes[i - 1].x, fixes[i - 1].y], [fixes[i].x, fixes[i].y]);
    return sum;
  }

  async function choose(id) {
    state.who = id;
    state.track = null; state.at = 0;
    if (!id) { const back = document.activeElement && $("fdDay").contains(document.activeElement); drawAll(); drawTrack(); if (back) $("wfMain").focus(); return; }
    const p = state.people.find(x => x.id === id);
    state.date = p.last ? dayOf(p.last.at) : today();
    drawAll();
    // The day opens above a list that may be long: it is brought into sight, and the keyboard with it.
    if (matchMedia("(max-width: 760px)").matches) window.scrollTo({ top: 0 }); else $("fdSide").scrollTop = 0;
    $("fdDayName").focus({ preventScroll: true });
    await readDay();
  }
  async function readDay() {
    const mine = ++state.asked, who = state.who, [from, to] = bounds(state.date);
    state.track = null; state.at = 0;
    drawDay(); drawTrack();
    try {
      const got = await api(`/field/people/${who}/track?from=${from}&to=${to}`);
      if (mine !== state.asked || who !== state.who) return;
      state.track = got;
      state.at = Math.max(0, got.fixes.length - 1);
    } catch (e) { if (mine !== state.asked || who !== state.who) return; state.track = { fixes: [], error: reason(e) }; }
    drawDay(); drawTrack(); see(line.isEmpty() ? mark : line);
    heard(`${$("fdDayName").textContent}. ${$("fdSum").textContent}`);
  }

  function drawAll() { drawList(); drawDay(); drawMap(); }

  // ------------------------------------------------------------------------------------------------ asked again

  let timer = 0;
  async function again() {
    clearTimeout(timer);
    if (!document.hidden && map) {
      try {
        const got = await api("/field/people");
        state.people = got.people; state.now = got.now; state.heardAt = Date.now();
        if (state.failed) { state.failed = 0; say(""); }
        // Today's track grows with what arrives, without the day being read, and written to the audit log, again.
        const p = state.people.find(x => x.id === state.who), t = state.track;
        if (state.who && !p) { state.who = null; state.track = null; drawTrack(); }
        else if (p && p.last && t && t.fixes && !t.error && !t.truncated && state.date === dayOf(p.last.at) && !(t.fixes.length && t.fixes[t.fixes.length - 1].at >= p.last.at)) {
          const atEnd = state.at >= t.fixes.length - 1;
          t.fixes.push(p.last);
          if (atEnd) state.at = t.fixes.length - 1;
          drawTrack();
        }
        drawAll();
        if (!state.fitted && !points.isEmpty()) { state.fitted = true; see(points, 14); }
      } catch (e) {
        if (e.status === 403) { await open(); return; }
        // Time goes on though nothing is heard: who was sharing is soon not heard from, and is drawn so.
        const first = !state.failed;
        if (first) state.failed = state.heardAt || Date.now();
        state.now += Date.now() - state.heardAt; state.heardAt = Date.now();
        if (state.out) went(null, e); else if (first) say(tl("Not updated since {0}. Trying again every {1} seconds.", time(state.failed), number(AGAIN / 1000)), true);
        drawAll();
      }
    }
    timer = setTimeout(again, AGAIN);
  }
  document.addEventListener("visibilitychange", () => { if (!document.hidden && map) again(); });

  // ------------------------------------------------------------------------------------------------------- the page

  function none(head, text, button) {
    clearTimeout(timer);
    if (map) { map.setTarget(null); map = null; }
    say("");
    $("wfMain").replaceChildren(el("div.wfNoneAtAll", {}, el("h2", {}, head), el("p", {}, text), button ? el("p", {}, button) : null));
    heard(text);
  }

  async function open() {
    if (!hasToken()) await exchangeSession();
    try { state.me = await api("/rest/whoami"); } catch { state.me = null; }
    const known = !!(state.me && state.me.authenticated);
    $("wfSignIn").hidden = known;
    $("wfSignIn").href = `/rest/login?return=${encodeURIComponent(location.pathname)}`;
    if (!known) { none("Sign in first", "Where people are is shown to members their organization chose."); return; }
    let about;
    try { about = state.about = await api("/field/me"); } catch (e) { none("Graticula Field did not open", reason(e)); return; }
    $("fdViews").hidden = $("fdSettings").hidden = !about.administers;
    if (!about.enabled) {
      none("Location sharing is off", about.administers ? "Turn it on in the settings. Then make a view, which says whose location is shown and to whom." : "An administrator of your organization can turn it on.",
        about.administers ? el("button.primary", { type: "button", onclick: settings }, "Open the settings") : null);
      return;
    }
    if (!about.views.length && !about.mayShare) {
      none("No view names you", about.administers ? "A view says whose location is shown and to whom. Administrators too see only the people of the views that name them as viewers." : "You see people once an administrator adds you to a view.",
        about.administers ? el("button.primary", { type: "button", onclick: views }, "Open the views") : null);
      return;
    }
    page();
    say("");
    await again();
  }

  function page() {
    const about = state.about, was = map && map.getView();
    if (map) map.setTarget(null);
    const target = el("div", { id: "fdMap", role: "region", "aria-label": "Map of the people" });
    const many = about.views.length > 1;
    if (!about.views.some(v => v.id === state.view)) state.view = "";
    const find = el("input", { type: "search", id: "fdFind", placeholder: "Find a person", "aria-label": "Find a person", autocomplete: "off", value: state.text, oninput: () => { state.text = find.value.trim(); drawList(); drawMap(); clearTimeout(finding); finding = setTimeout(() => heard($("fdNone").hidden ? $("fdCount").textContent : $("fdNone").textContent), 500); } });
    let finding = 0;
    const date = el("input", { type: "date", id: "fdDate", "aria-label": "Day", max: today(), min: first(),
      onchange: () => { clearTimeout(typing); typing = setTimeout(written, 700); }, onblur: () => written(true), onkeydown: e => { if (e.key === "Enter") written(false, true); } });
    // A date typed changes with its every digit, and year 0002 is no day anybody meant.
    let typing = 0;
    function written(left, asked) {
      clearTimeout(typing);
      if (!state.who || date.value === state.date) return;
      if (date.value && date.value >= first() && date.value <= today()) { state.date = date.value; readDay(); }
      else if (left) { date.value = state.date; drawDay(); }
      else if (asked) { $("fdSum").textContent = tl("Choose a day from {0} to {1}.", day(first()), day(today())); $("fdSum").classList.add("bad"); heard($("fdSum").textContent); }
    }
    const turn = by => e => { if (e.currentTarget.getAttribute("aria-disabled") === "true") return; state.date = step(state.date, by); readDay(); };
    $("wfMain").replaceChildren(el("section", { id: "fdSide", "aria-label": "People" },
      el("div", { id: "fdDay", role: "group", "aria-labelledby": "fdDayName", hidden: true },
        el("div.fdDayHead", {}, el("h2", { id: "fdDayName", tabindex: "-1", translate: "no", dir: "auto" }), el("button.wfPlain", { type: "button", "aria-label": "Close this person", onclick: () => { const id = state.who; choose(null); $(`fdP${id}`)?.focus(); } }, "×")),
        el("p.fdState", { id: "fdDayState", translate: "no" }),
        el("div.fdDate", {}, el("button", { type: "button", id: "fdBefore", "aria-label": "The day before", onclick: turn(-1) }, "‹"), date, el("button", { type: "button", id: "fdNext", "aria-label": "The day after", onclick: turn(1) }, "›")),
        el("p", { id: "fdSum" }),
        el("input", { type: "range", id: "fdWhen", min: "0", step: "1", "aria-label": "Time of the day", hidden: true, oninput: e => { state.at = Number(e.target.value); drawAt(); drawMark(); } }),
        el("p", { id: "fdAt", translate: "no" })),
      el("div.fdTools", {},
        many ? select([["", "All views"], ...about.views.map(v => [v.id, v.name, true])], state.view, v => { state.view = v; drawList(); drawMap(); see(points, 14); }) : null, find),
      el("p", { id: "fdCount" }), el("ul.fdPeople", { id: "fdPeople" }), el("p.fdEmpty", { id: "fdNone", hidden: true }),
      about.mayShare ? el("div", { id: "fdMine" },
        said("p", about.seenBy.length ? "While you share, you are seen by: {0}" : "No one else sees your location yet.", about.seenBy.map(title).join(", ")),
        said("p", about.days === 1 ? "Your positions are deleted after 1 day. You share from the Graticula Field app on an Android phone." : "Your positions are deleted after {0} days. You share from the Graticula Field app on an Android phone.", number(about.days))) : null), target);
    if (many) $("fdSide").querySelector(".fdTools select").setAttribute("aria-label", "View");
    points = new ol.source.Vector(); line = new ol.source.Vector(); mark = new ol.source.Vector();
    map = mapIn(target, [new ol.layer.Vector({ source: line, style: way }), new ol.layer.Vector({ source: points, style: pin }),
      new ol.layer.Vector({ source: mark, style: () => new ol.style.Style({ image: new ol.style.Circle({ radius: 6, fill: new ol.style.Fill({ color: ink("--surface") }), stroke: new ol.style.Stroke({ color: ink("--ink"), width: 3 }) }) }) })]);
    map.on("singleclick", e => { const hit = map.forEachFeatureAtPixel(e.pixel, f => f.get("id"), { hitTolerance: 8 }); if (hit && hit !== state.who) choose(hit); });
    map.on("pointermove", e => { target.style.cursor = !e.dragging && map.forEachFeatureAtPixel(e.pixel, f => f.get("id"), { hitTolerance: 8 }) ? "pointer" : ""; });
    // Drawn anew after a change of the settings or a view, it stays where the reader was.
    if (was) map.setView(was); else { state.fitted = false; state.who = null; state.track = null; }
    drawAll(); drawTrack();
  }

  /** The page once more after a change, and the keyboard somewhere on it. */
  async function anew(words) {
    await open();
    if (!document.activeElement || document.activeElement === document.body) $("wfMain").focus({ preventScroll: true });
    heard(tl(words));
  }

  // ------------------------------------------------------------------------------------------------ administrators

  /** An act of a button: refused, it is said in its dialog and nothing written there is lost. */
  const doing = (box, act) => async e => {
    const button = e.currentTarget;
    if (button.getAttribute("aria-disabled") === "true") return;
    button.setAttribute("aria-disabled", "true");
    try { await act(); } catch (x) { box().says(reason(x), true); } finally { button.removeAttribute("aria-disabled"); }
  };

  async function settings() {
    let now;
    try { now = (await api("/admin/field")).settings; } catch (e) { went(null, e); return; }
    let box;
    const on = check("fdOn", "People in a view may share their location", now.enabled);
    const days = el("input", { type: "number", min: 1, max: 365, step: 1, value: now.days, inputmode: "numeric" }), seconds = el("input", { type: "number", min: 10, max: 600, step: 1, value: now.seconds, inputmode: "numeric" });
    const whole = (input, least, most, words) => { const n = Number(input.value); if (input.value.trim() && Number.isInteger(n) && n >= least && n <= most) return n; wrong(input, words); return null; };
    const who = el("input", { type: "text", list: "fdForgetNames", autocomplete: "off", spellcheck: "false", dir: "auto" }), names = el("datalist", { id: "fdForgetNames" });
    suggest(who, names);
    // Enter here is this field's own act, and not the dialog's Save.
    who.addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing) { e.preventDefault(); e.stopPropagation(); one.click(); } });
    const forget = (query, words) => async () => {
      if (!(await ask("Delete the positions?", words, "Delete", true))) return;
      const { deleted } = await api(`/admin/field/positions?${query}`, { method: "DELETE" });
      box.says(deleted === 1 ? tl("1 position was deleted.") : tl("{0} positions were deleted.", number(deleted)));
      who.value = "";
      if (map) again();
    };
    const one = el("button.wfRemove", { type: "button", onclick: doing(() => box, async () => {
      if (!who.value.trim()) { wrong(who, "Write the member's name or user name."); return; }
      // One whose account is disabled is not among the names offered, and is still looked for.
      const m = await member(who, true);
      if (m) await forget(`member=${encodeURIComponent(m.name)}`, [tl("Every position kept of {0} is deleted. This cannot be undone.", title(m))])();
    }) }, "Delete this member's positions");
    box = dialog("Location sharing settings", [
      el("p", {}, "Where somebody is at work is personal data. Tell people before you turn this on, and check what the law requires of your organization."),
      on,
      el("div.wfPair", {}, field("fdDays", "Days positions are kept", days, "1 to 365. Older ones are deleted every hour."), field("fdSeconds", "Seconds between positions", seconds, "10 to 600. More often uses more of the phone's battery.")),
      el("div.fdForget", {}, el("h3", {}, "Delete what is kept"), field("fdForgetWho", "Member's name or user name", who), names,
        el("p", {}, one), el("p", {}, el("button.wfRemove", { type: "button", onclick: doing(() => box, forget("all=true", ["Every position kept of every member is deleted. This cannot be undone."])) }, "Delete everyone's positions"))),
    ], [closes(), el("button.primary", { type: "button", onclick: doing(() => box, async () => {
      const d = whole(days, 1, 365, "Write a whole number from 1 to 365."); if (d === null) return;
      const s = whole(seconds, 10, 600, "Write a whole number from 10 to 600."); if (s === null) return;
      await api("/admin/field/settings", { method: "PUT", json: { enabled: $("fdOn").checked, days: d, seconds: s } });
      box.close();
      await anew("The settings are saved.");
    }) }, "Save")]);
  }

  /** Members' names offered under a field as it is written in. */
  function suggest(input, list) {
    let wait = 0;
    const look = async () => { try { const got = await api(`/admin/field/members?q=${encodeURIComponent(input.value.trim())}`); list.replaceChildren(...got.members.map(m => el("option", { value: m.name }, m.fullName && m.fullName !== m.name ? m.fullName : ""))); } catch { /* typed whole, it is still taken */ } };
    input.addEventListener("focus", look, { once: true });
    input.addEventListener("input", () => { clearTimeout(wait); wait = setTimeout(look, 250); });
  }

  /** The member a field names, by user name or by a full name only one of them has; otherwise why not is said under it. */
  async function member(input, unknown = false) {
    const text = input.value.trim(), same = x => (x || "").toLocaleLowerCase(locale()) === text.toLocaleLowerCase(locale());
    const got = (await api(`/admin/field/members?q=${encodeURIComponent(text)}`)).members;
    const byName = got.find(m => m.name.toLowerCase() === text.toLowerCase()), called = got.filter(m => same(m.fullName));
    if (byName || called.length === 1) return byName || called[0];
    if (unknown && !called.length) return { name: text };
    wrong(input, called.length ? "Several members have this name. Write the user name." : "No member has this name.");
    return null;
  }

  async function views() {
    let all;
    try { all = (await api("/admin/field")).views; } catch (e) { went(null, e); return; }
    const box = dialog("Views", [
      el("p", {}, "A view says whose location is shown and to whom. Nobody else sees them, administrators included. The people in it can read who sees them."),
      all.length ? el("ul.fdViews", {}, all.map(v => el("li", {},
        el("div", {}, el("strong", { translate: "no", dir: "auto" }, v.name), said("span.wfHint", "Shows {0}, seen by {1}", number(v.shown.length), number(v.viewers.length))),
        el("button", { type: "button", "aria-label": tl("Change {0}", v.name), onclick: () => { box.close(); edit(v); } }, "Change")))) : el("p.fdEmpty", {}, "There are no views yet."),
    ], [closes("Close"), el("button.primary", { type: "button", onclick: () => { box.close(); edit(null); } }, "New view")]);
  }

  /** A list of members, added one at a time by user name. */
  function people(id, label, hint, members) {
    const chosen = new Map(members.map(m => [m.name.toLowerCase(), m])), list = el("ul.fdChosen", { "aria-label": label }), names = el("datalist", { id: `${id}Names` });
    const input = el("input", { type: "text", list: `${id}Names`, autocomplete: "off", spellcheck: "false", dir: "auto" });
    suggest(input, names);
    const draw = () => { list.hidden = !chosen.size; list.replaceChildren(...[...chosen].map(([key, m]) => el("li", {}, el("span", { translate: "no", dir: "auto" }, title(m)), el("button.wfPlain", { type: "button", "aria-label": tl("Remove {0}", title(m)), onclick: () => { chosen.delete(key); draw(); input.focus(); } }, "×")))); };
    async function take() {
      const name = input.value.trim();
      if (!name) return true;
      if (!chosen.has(name.toLowerCase())) {
        // Somebody who is no member is said here, and not once the whole view is sent.
        const got = await member(input);
        if (!got) return false;
        chosen.set(got.name.toLowerCase(), got);
        draw();
        heard(tl("{0} is added.", title(got)));
      }
      input.value = "";
      return true;
    }
    input.addEventListener("keydown", e => { if (e.key === "Enter" && !e.isComposing && input.value.trim()) { e.preventDefault(); e.stopPropagation(); add.click(); } });
    const add = el("button", { type: "button", onclick: e => { const box = e.currentTarget.closest("dialog"); take().then(() => input.focus(), x => box.says(reason(x), true)); } }, "Add");
    draw();
    const made = field(id, label, input, hint);
    made.append(el("div.fdAdd", {}, input, add), names, list);
    return { box: made, take, input, names: () => [...chosen.values()].map(m => m.name) };
  }

  function edit(view) {
    let box;
    const mine = state.me && !view ? [{ name: state.me.name || state.me.username, fullName: state.me.displayName || state.me.fullName }].filter(m => m.name) : [];
    const name = el("input", { type: "text", maxlength: 100, dir: "auto", value: view ? view.name : "" });
    const whom = people("fdShown", "People it shows", "Their location is shown while they share it. Write a name or a user name.", view ? view.shown : []), eyes = people("fdViewers", "Who sees them", "They see the people above on the map, and where they were. Write a name or a user name.", view ? view.viewers : mine);
    const what = () => JSON.stringify([name.value, whom.names(), eyes.names(), $("fdShown")?.value, $("fdViewers")?.value]);
    box = dialog(view ? "Change the view" : "New view", [field("fdName", "Name", name), whom.box, eyes.box], [
      view ? el("button.wfRemove", { type: "button", style: "margin-inline-end:auto", onclick: doing(() => box, async () => {
        if (!(await ask("Delete this view?", [view.name, "Its viewers no longer see its people. Positions already kept stay until they are old enough to be deleted."], "Delete", true))) return;
        await api(`/admin/field/views/${view.id}`, { method: "DELETE" });
        box.close(); await anew("The view is deleted.");
      }) }, "Delete") : null,
      closes(),
      el("button.primary", { type: "button", onclick: doing(() => box, async () => {
        if (!name.value.trim()) { wrong(name, "Give the view a name."); return; }
        // A name still in the field was meant to be added.
        if (!(await whom.take()) || !(await eyes.take())) return;
        if (!whom.names().length) { wrong(whom.input, "Add at least one person to show."); return; }
        if (!eyes.names().length) { wrong(eyes.input, "Add at least one person who sees them."); return; }
        await api(view ? `/admin/field/views/${view.id}` : "/admin/field/views", { method: view ? "PUT" : "POST", json: { name: name.value.trim(), shown: whom.names(), viewers: eyes.names() } });
        box.close(); await anew("The view is saved.");
      }) }, "Save")], { written: () => what() !== was });
    const was = what();
  }

  $("fdViews").addEventListener("click", views);
  $("fdSettings").addEventListener("click", settings);
  open();
})();
