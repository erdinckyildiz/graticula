/*
  Organization › General › AI clients (MCP) — ADR-341 §5.7. The administrator decides here whether the server answers
  MCP clients at /mcp, and which tiers of tools it offers them. The switch is the one GET/PUT /admin/settings/mcp
  stores; nothing here is a second way to keep it.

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

  /** What the page says the state is, from the answer GET or PUT gave. */
  function mcpSetStateWords(answer) {
    if (!answer || !answer.enabled) return "Off. AI clients are refused at the endpoint.";
    const tiers = ["read"];
    if (answer.edit) tiers.push("edit");
    if (answer.admin) tiers.push("administration");
    const list = tiers.length === 1 ? tiers[0]
      : `${tiers.slice(0, -1).join(", ")} and ${tiers[tiers.length - 1]}`;
    return `On, offering ${list} tools.`;
  }

  /** The sentence said after a change was saved. */
  const mcpSetSaved = answer => `Saved. ${mcpSetStateWords(answer)}`;

  /** How many tools of each tier the server lists in its answer, for the hint beside each box. */
  function mcpSetCounts(tools) {
    const counts = { read: 0, edit: 0, admin: 0 };
    for (const t of Array.isArray(tools) ? tools : []) {
      if (t && Object.prototype.hasOwnProperty.call(counts, t.tier)) counts[t.tier] += 1;
    }
    return counts;
  }

  const mcpSetToolsWord = n => (n === 1 ? "1 tool" : `${n} tools`);

  const pure = { mcpSetBody, mcpSetStateWords, mcpSetSaved, mcpSetCounts, mcpSetToolsWord };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  const $ = id => document.getElementById(id);
  const BOXES = ["mcpSetOn", "mcpSetEdit", "mcpSetAdmin"];
  let mcpSetBusy = false;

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
    const on = !!answer?.enabled;
    $("mcpSetOn").checked = on;
    $("mcpSetEdit").checked = on && !!answer.edit;
    $("mcpSetAdmin").checked = on && !!answer.admin;
    $("mcpSetTiers").hidden = !on;
    $("mcpSetState").textContent = mcpSetStateWords(answer);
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
    mcpSetShow(answer);
    const counts = mcpSetCounts(answer.tools);
    $("mcpSetReadCount").textContent = mcpSetToolsWord(counts.read);
    $("mcpSetEditCount").textContent = mcpSetToolsWord(counts.edit);
    $("mcpSetAdminCount").textContent = mcpSetToolsWord(counts.admin);
    $("mcpSetEndpoint").textContent = answer.endpoint || "/mcp";
    mcpSetSay("");
    card.hidden = false;
  }

  /** Sends what the three boxes say now, then shows what the server kept. */
  async function mcpSetSave() {
    const body = mcpSetBody($("mcpSetOn").checked, $("mcpSetEdit").checked, $("mcpSetAdmin").checked);
    mcpSetBusy = true;
    BOXES.forEach(id => $(id)?.setAttribute("aria-disabled", "true"));
    mcpSetSay("Saving…");
    try {
      const answer = await root.api("/admin/settings/mcp", {
        method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body),
      });
      mcpSetShow(answer);
      mcpSetSay(mcpSetSaved(answer));
    } catch (e) {
      // What the server has is unknown after a failure; read it again rather than guess.
      const now = await root.api("/admin/settings/mcp").catch(() => null);
      if (now) mcpSetShow(now);
      mcpSetSay(`Not saved: ${e.message || e}`, true);
    } finally {
      mcpSetBusy = false;
      BOXES.forEach(id => $(id)?.removeAttribute("aria-disabled"));
    }
  }

  // A click while a change is on its way is refused before the box changes: aria-disabled does not stop it by itself.
  document.addEventListener("click", event => {
    const box = event.target instanceof Element ? event.target.closest("#mcpSetOn, #mcpSetEdit, #mcpSetAdmin") : null;
    if (box && mcpSetBusy) event.preventDefault();
  }, true);

  document.addEventListener("change", event => {
    const box = event.target instanceof Element ? event.target.closest("#mcpSetOn, #mcpSetEdit, #mcpSetAdmin") : null;
    if (box && !mcpSetBusy) mcpSetSave();
  });

  root.mcpSetLoad = mcpSetLoad;
})(typeof globalThis !== "undefined" ? globalThis : this);
