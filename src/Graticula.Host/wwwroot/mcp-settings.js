/*
  Organization › Settings › AI assistants › AI clients (MCP) — ADR-341 §5.7. The administrator decides here whether the server answers
  MCP clients at /mcp, and which tiers of tools it offers them. The switch is the one GET/PUT /admin/settings/mcp
  stores; nothing here is a second way to keep it. ADR-342 adds three more to it: whether a remote connector (claude.ai's
  custom connector) may sign a member in through OAuth, and, under that, whether a client may register itself or be a web
  address whose document the server reads. All three are off until an administrator turns them on.

  Its own file, and every name in it starts with `mcpSet`: Studio's classic scripts share one namespace. Read tools
  come with the switch; edit and administration tools are offered only while it is on, which is why their two boxes
  are shown only then (the server forgets them when it is turned off). While a change is sent the boxes are
  `aria-disabled` with a busy guard, not `disabled`, so the focus stays on the box that was clicked. What happened is
  said in a region with aria-live that is on the page before the sentence arrives.
*/
(function (root) {
  "use strict";

  /** The body PUT sends, from the three boxes; edit and administration fall away when the switch is off. */
  function mcpSetBody(enabled, edit, admin) {
    const on = !!enabled;
    return { enabled: on, edit: on && !!edit, admin: on && !!admin };
  }

  /**
   * What PUT sends for the sign-in switches. Registration is meaningless without sign-in, and everything is meaningless
   * with the whole switch off, so a box left ticked under a closed one is not sent as wanted — as the server does.
   */
  function mcpSetSignInBody(enabled, signIn, dynamic, metadata) {
    const on = !!enabled && !!signIn;
    return { signIn: on, registerDynamic: on && !!dynamic, registerMetadata: on && !!metadata };
  }

  /** What the three sign-in boxes show for an answer, and whether the registration pair is offered. */
  function mcpSetSignInView(answer) {
    const on = !!answer?.enabled;
    const signIn = on && !!answer.signIn;
    return {
      signInHidden: !on,
      signIn,
      registerHidden: !signIn,
      dynamic: signIn && !!answer.registerDynamic,
      metadata: signIn && !!answer.registerMetadata,
    };
  }

  /** A sentence in the reader's language (ADR-349), or as it is without i18n.js. */
  const mcpSetT = key => (typeof GraticulaI18n !== "undefined" && GraticulaI18n.t ? GraticulaI18n.t(key) : key);

  /** Where the sign-in words are said, for the state line: nothing when it is off. */
  function mcpSetSignInWords(answer) {
    if (!answer || !answer.enabled || !answer.signIn) return "";
    // Each a whole sentence of its own (ux review 2026-12-27: the joined one was half English).
    return " " + (answer.registerDynamic && answer.registerMetadata
      ? mcpSetT("Remote connectors can sign in; connectors may register themselves and connectors may identify themselves by a web address.")
      : answer.registerDynamic ? mcpSetT("Remote connectors can sign in; connectors may register themselves.")
      : answer.registerMetadata ? mcpSetT("Remote connectors can sign in; connectors may identify themselves by a web address.")
      : mcpSetT("Remote connectors can sign in as apps registered here."));
  }

  /** How a row of the registered-apps list says where an app came from (kind: registered, dynamic or metadata). */
  function mcpSetAppOrigin(app, dayWords) {
    const day = typeof dayWords === "function" ? dayWords : x => String(x || "");
    if (app && app.builtin) return "Came registered with this server";
    if (app && app.kind === "dynamic") return `Registered itself ${day(app.createdAt)} — nobody here set it up`;
    if (app && app.kind === "metadata") return `Identifies itself by its web address, read ${day(app.fetchedAt || app.createdAt)} — nobody here set it up`;
    return `Registered ${day(app && app.createdAt)}`;
  }

  /** What the page says the state is, from the answer GET or PUT gave. */
  function mcpSetStateWords(answer) {
    if (!answer || !answer.enabled) return mcpSetT("Off. AI clients are refused at the endpoint.");
    // Each a whole sentence rather than a list joined in: a joined list is English grammar no catalog holds (ADR-349 §5).
    const offers = answer.edit && answer.admin ? mcpSetT("On, offering read, edit and administration tools.")
      : answer.edit ? mcpSetT("On, offering read and edit tools.")
      : answer.admin ? mcpSetT("On, offering read and administration tools.")
      : mcpSetT("On, offering read only tools.");
    return offers + mcpSetSignInWords(answer);
  }

  /** The sentence said after a change was saved. */
  const mcpSetSaved = answer => `${mcpSetT("Saved.")} ${mcpSetStateWords(answer)}`;

  /** How many tools of each tier the server lists in its answer, for the hint beside each box. */
  function mcpSetCounts(tools) {
    const counts = { read: 0, edit: 0, admin: 0 };
    for (const t of Array.isArray(tools) ? tools : []) {
      if (t && Object.prototype.hasOwnProperty.call(counts, t.tier)) counts[t.tier] += 1;
    }
    return counts;
  }

  const mcpSetToolsWord = n => (n === 1 ? "1 tool" : `${n} tools`);

  /**
   * What the boxes and the state line show for an answer. One function draws both, so the switch and "Now:" cannot
   * disagree (UX review 2026-12-11: an offline failure left the box unchecked beside "Now: On").
   */
  function mcpSetView(answer) {
    const on = !!answer?.enabled;
    return { on, edit: on && !!answer.edit, admin: on && !!answer.admin, tiersHidden: !on, state: mcpSetStateWords(answer) };
  }

  /** After a failed save: what the server says now if it could be read, else the last answer that was good. */
  const mcpSetAfterFailure = (now, last) => now || last || null;

  /**
   * The sentence for a failed save. A request that never reached the server (fetch throws without a status) is said
   * as such; an HTTP refusal keeps the server's own words.
   */
  function mcpSetFailure(error) {
    if (error && typeof error.status === "number") return `Not saved: ${error.message || "the server refused it."}`;
    return "Not saved. The server could not be reached; the switch is as it was. Try again.";
  }

  const pure = { mcpSetBody, mcpSetSignInBody, mcpSetSignInView, mcpSetSignInWords, mcpSetAppOrigin, mcpSetStateWords, mcpSetSaved, mcpSetCounts, mcpSetToolsWord, mcpSetView, mcpSetAfterFailure, mcpSetFailure };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  const $ = id => document.getElementById(id);
  const BOXES = ["mcpSetOn", "mcpSetEdit", "mcpSetAdmin", "mcpSetSignIn", "mcpSetDynamic", "mcpSetMetadata"];
  const BOX_SELECTOR = "#" + BOXES.join(", #");
  let mcpSetBusy = false;
  /** The last answer the server gave, GET or PUT: what is shown when a save fails and nothing can be read. */
  let mcpSetLast = null;

  /** A line in the live region, emptied first so the same sentence twice is said twice. */
  function mcpSetSay(message, bad = false) {
    const line = $("mcpSetSays");
    if (!line) return;
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) setTimeout(() => { if ($("mcpSetSays") === line) line.textContent = message; }, 30);
  }

  /** Draws the boxes and the state from an answer; the box with the focus keeps it, since nothing is re-rendered. */
  function mcpSetShow(answer) {
    const view = mcpSetView(answer);
    $("mcpSetOn").checked = view.on;
    $("mcpSetEdit").checked = view.edit;
    $("mcpSetAdmin").checked = view.admin;
    $("mcpSetTiers").hidden = view.tiersHidden;
    const sign = mcpSetSignInView(answer);
    $("mcpSetSign").hidden = sign.signInHidden;
    $("mcpSetSignIn").checked = sign.signIn;
    $("mcpSetRegister").hidden = sign.registerHidden;
    $("mcpSetDynamic").checked = sign.dynamic;
    $("mcpSetMetadata").checked = sign.metadata;
    $("mcpSetState").textContent = view.state;
  }

  /**
   * Reads the switch and shows the card; leaves it hidden for anyone without admin:manageServer (the caller says
   * whether they hold it) and when the read fails, which is what the Comments card beside it does too.
   */
  async function mcpSetLoad(allowed) {
    const card = $("mcpSetCard");
    if (!card) return;
    card.hidden = true;
    if (!allowed) return;
    let answer;
    try {
      answer = await root.api("/admin/settings/mcp");
    } catch {
      return;
    }
    if (!answer) return;
    mcpSetBusy = false;
    mcpSetLast = answer;
    mcpSetShow(answer);
    const counts = mcpSetCounts(answer.tools);
    $("mcpSetReadCount").textContent = mcpSetToolsWord(counts.read);
    $("mcpSetEditCount").textContent = mcpSetToolsWord(counts.edit);
    $("mcpSetAdminCount").textContent = mcpSetToolsWord(counts.admin);
    const endpoint = answer.endpoint || `${location.origin}/mcp`;
    $("mcpSetEndpoint").value = endpoint;
    $("mcpSetCopy").dataset.copy = endpoint;
    mcpSetSay("");
    card.hidden = false;
  }

  /** Sends what the three boxes say now, then shows what the server kept. */
  async function mcpSetSave() {
    const body = {
      ...mcpSetBody($("mcpSetOn").checked, $("mcpSetEdit").checked, $("mcpSetAdmin").checked),
      ...mcpSetSignInBody($("mcpSetOn").checked, $("mcpSetSignIn").checked, $("mcpSetDynamic").checked, $("mcpSetMetadata").checked),
    };
    mcpSetBusy = true;
    BOXES.forEach(id => $(id)?.setAttribute("aria-disabled", "true"));
    $("mcpSetCard")?.setAttribute("aria-busy", "true");
    mcpSetSay("Saving…");
    try {
      const answer = await root.api("/admin/settings/mcp", {
        method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body),
      });
      mcpSetLast = answer;
      mcpSetShow(answer);
      mcpSetSay(mcpSetSaved(answer));
    } catch (e) {
      // What the server has is unknown after a failure: read it again, and if that fails too show the last answer
      // that was good, so the box the click changed goes back to what the server holds.
      const now = await root.api("/admin/settings/mcp").catch(() => null);
      if (now) mcpSetLast = now;
      const shown = mcpSetAfterFailure(now, mcpSetLast);
      if (shown) mcpSetShow(shown);
      mcpSetSay(mcpSetFailure(e), true);
    } finally {
      mcpSetBusy = false;
      BOXES.forEach(id => $(id)?.removeAttribute("aria-disabled"));
      $("mcpSetCard")?.removeAttribute("aria-busy");
    }
  }

  // A click while a change is on its way is refused before the box changes: aria-disabled does not stop it by itself.
  document.addEventListener("click", event => {
    const box = event.target instanceof Element ? event.target.closest(BOX_SELECTOR) : null;
    if (box && mcpSetBusy) event.preventDefault();
  }, true);

  document.addEventListener("change", event => {
    const box = event.target instanceof Element ? event.target.closest(BOX_SELECTOR) : null;
    if (box && !mcpSetBusy) mcpSetSave();
  });

  root.mcpSetLoad = mcpSetLoad;
  root.mcpSetAppOrigin = mcpSetAppOrigin;
})(typeof globalThis !== "undefined" ? globalThis : this);
