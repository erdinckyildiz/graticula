/*
  Distributed collaborations — ADR-372: this organization's shared workspaces with organizations on other Graticula servers.
  Organization › Settings › Collaborations draws it into #clbHome: the list, and one collaboration at `?c={id}`. Every form
  is drawn into the one dialog, #clbDialog. It reads and writes the ArcGIS-shaped `portals/self/collaborations`.

  Its own file, and every name in it starts with `clb`: Studio's classic scripts share one namespace. It uses console.js's
  `$`, `h`, `api`, `num`, `toast`, `navigateTo`, `hashQuery` and `askServerConfirm`.
*/
(function (root) {
  "use strict";

  const clbList = v => (Array.isArray(v) ? v : []);

  // ------------------------------------------------------------------------------------------------------- the pure half

  const CLB_ACCESS = { sendAndReceive: "Sends and receives", send: "Sends", receive: "Receives" };

  /** Where one collaboration stands: a pill's class, its words, and whether somebody has to do something. */
  function clbStanding(c) {
    if (c.ended) return { cls: "p-private", say: "Ended by the host", act: false };
    if (c.role === "guest" && c.state === "pending") return { cls: "p-private", say: "Waiting for the host", act: true };
    if (c.problem) return { cls: "p-stopped", say: "Cannot reach the host", act: true };
    if (c.lastSyncFailureCount > 0) return { cls: "p-stopped", say: "Synchronization has problems", act: true };
    if (c.role === "host" && c.participantsCount === 1) return { cls: "p-private", say: "Nobody has joined yet", act: true };
    return { cls: "p-active", say: "Active", act: false };
  }

  /** The links of a workspace by organization, whether a group is linked or not. */
  const clbLinks = w => [...clbList(w.participantGroupLinks).map(l => ({ ...l, linked: true })), ...clbList(w.participantsWithoutGroupLinks).map(l => ({ ...l, linked: false }))];

  /** What is shown of one linked side: how it sends. */
  function clbSends(link) {
    if (!link || link.accessMode === "receive") return "";
    const c = link.config || {};
    return !c.copyFeatureServiceData ? "Feature layers as references"
      : c.enableFeatureServiceBidirectionalSync ? "Feature layers as copies, edits both ways" : "Feature layers as copies";
  }

  /** The answer of the group form, checked: the control that is wrong and the sentence, or null. */
  function clbWrongLink(f) {
    if (!f.portalGroupId) return { at: "clbGroup", say: "Choose the group to link to this workspace." };
    if (f.when === "schedule" && !(f.startTime > 0)) return { at: "clbStart", say: "Say when the first synchronization is." };
    return null;
  }

  /**
   * `https://maps.example.com/studio` and the like, or null where it is no address. A name of one word is taken only with its
   * scheme typed: alone it is more likely an organization's name than the name of a host.
   */
  function clbAddress(text) {
    const typed = text.trim();
    if (!typed) return null;
    try {
      const whole = /^[a-z][a-z0-9+.-]*:\/\//i.test(typed), url = new URL(whole ? typed : `https://${typed}`);
      return url.protocol === "https:" && (whole || url.hostname.includes(".")) ? url.origin : null;
    } catch { return null; }
  }

  /** What became of an item, as one phrase for its action and its form. */
  const CLB_DID = {
    added: { copy: "Added as a copy", reference: "Added as a reference", item: "Item added" },
    updated: { copy: "Copy updated", reference: "Reference updated", item: "Item updated" },
    removed: { copy: "Copy removed", reference: "Reference removed", item: "Item removed" },
    edits: { copy: "Edits exchanged", reference: "Edits exchanged", item: "Edits exchanged" },
    failed: { copy: "Could not be copied", reference: "Could not be made a reference", item: "Could not be synchronized" },
    skipped: { copy: "Left for the next synchronization", reference: "Left for the next synchronization", item: "Left for the next synchronization" },
  };
  const clbDid = r => CLB_DID[r.action]?.[r.sentAs] || CLB_DID[r.action]?.item || r.action;

  /**
   * A refusal in the parts a reader needs apart: what happened, and what a program or another server said of the reason. The
   * first has its translation; the second is shown as it came.
   */
  function clbParts(message) {
    const at = /^(The host at \S+ could not be reached): (.+)$/s.exec(message);
    if (at) return [`${at[1]}.`, at[2]];
    const rows = /^(.+ rows were refused here\.) The first: (.*)$/s.exec(message);
    return rows ? [rows[1], rows[2]] : [message, ""];
  }

  /** The server's sentences this page shows, so that each has its translation. */
  const CLB_SAID = [
    "This invitation was made by your own organization. Send it to the organization it is for.",
    "This invitation has expired. Ask the host to download it again, which renews it.",
    "The invitation file is not complete. Ask the host to send it again.",
    "This invitation is for {0}, and you are signed in at {1}. Sign in at the address it is for, or ask the host for one with this address.",
    "Your organization already takes part in '{0}'.",
    "This is a response file. The organization that made the invitation imports it.",
    "This is an invitation file. The organization that was invited accepts it.",
    "This is not a collaboration's invitation file.", "This is not a collaboration's response file.",
    "This file was made by another kind of server or another version. A collaboration is between Graticula servers; ArcGIS's own invitations use a protocol that is not published.",
    "The host is an organization of this same server. Two organizations of one server work together through a partnered collaboration, which copies nothing.",
    "No invitation of this collaboration matches this response. It may have been removed, or made by another collaboration.",
    "This response was already imported.", "That organization already takes part in this collaboration.",
    "The invitation expired before the response was imported. Download the invitation again and ask the guest to accept it.",
    "This response does not match the invitation. If the invitation was downloaded again, the guest must accept the new one.",
    "The response file is not complete. Ask the guest to download it again.",
    "The host has not imported your organization's response yet, or no longer knows your organization.",
    "The host has not imported this organization's response yet, so there is nothing to synchronize with.",
    "Your organization no longer takes part in this collaboration.",
    "This group is already linked to another workspace. A group belongs to one workspace at a time.",
    "Link a group to this workspace first.", "This collaboration already has a workspace called '{0}'.",
    "Choose a member of this organization. What they may see is what the other organizations see without signing in.",
    "Choose a member who is not an administrator: a viewer who may see only what is shared with the group.",
    "The contact's email address is not an address.",
    "Completed sync with failures.", "Completed sync. Nothing had changed.", "Completed sync successfully.", "Synchronizing.",
    // What the other parts of the server refuse with.
    "This is your own organization's address. Give the address of the organization you are inviting.", "{0} already takes part in this collaboration.",
    "Give the address as https and a host name, such as https://maps.example.com.",
    "A collaboration is between HTTPS addresses; the address must start with https://.",
    "This invitation was already used or removed.", "There is no such invitation.", "There is already a collaboration called '{0}'.",
    "The file's key cannot be read, so it is not an invitation or a response this server can use.", "The file is too large to be a collaboration's.",
    "The host at {0} could not be reached.", "The host refused the request.", "The host answered without the item's package.",
    "The host's answer is longer than this server reads.",
    "The host answered {0} without a collaboration's answer. Its address may lead to another server.",
    "'{0}' does not resolve, so it cannot be reached.", "'{0}' does not resolve to any address.",
    "'{0}' resolves to {1}, which is a private, loopback or link-local address. A collaboration connects from inside this server's network, so an address there is refused unless the deployment sets {2}.",
    "A collaboration connects over HTTPS; the URL must start with https://.",
    "this server does not trust its certificate. Install the certificate's authority on this machine, or name its file in Graticula:CollaborationCertificateAuthority.",
    "The file in Graticula:CollaborationCertificateAuthority cannot be read as a PEM certificate: {0}",
    "The server is starting.", "There is no such collaboration.", "There is no such workspace in this collaboration.",
    "There is no such participant in this collaboration.", "There is no such group in this organization.",
    "There is no such synchronization, or it is older than the last 200.",
    "The host has not given your organization access to this workspace.", "Only the collaboration's host can do this.",
    "The host does not leave its own collaboration. Delete it to end it for everybody.",
    "This collaboration has no host.", "This organization is not in the collaboration.", "'{0}' has no key in this collaboration.",
    "Choose the group to link to this workspace.", "No group is linked to this workspace here.", "No other organization has linked a group to this workspace yet.",
    "Edits go both ways only between copies: send feature layers as copies as well.",
    "'{0}', who linked the group to this workspace, is gone or disabled. An administrator links the group again.",
    "'{0}', who linked the group to this workspace, is no longer an administrator. An administrator links the group again.",
    "A synchronization of this workspace is already running.", "A synchronization of this workspace was already running.", "This workspace has no schedule.",
    "The synchronization stopped with an error. The server's log says what it was.",
    // What an item could not be sent or taken in for.
    "'{0}' has no content to send.", "'{0}' has shapes a hosted layer does not hold ({1}).",
    "It is larger than the {0} MB this workspace sends.", "Its edits are larger than the {0} MB this workspace sends.", "The item is larger than this workspace sends.",
    "This synchronization reached the workspace's {0} MB, so the item waits for the next one.",
    "Layer {0} has no object id this server can read its rows in order by.", "{0} of {1} rows were refused here.",
    "The copy has no item.", "The copy here is no longer a hosted feature service.", "The item was added without an id.",
    "The layer '{0}' here has no GlobalIDs, so its rows cannot be matched.", "The layer '{0}' is not in the copy here.", "The layer '{0}' was made without a number.",
    "The layer these edits belong to is no longer here.", "The other server did not say what the item became there.",
    "The other server sent a package this one does not read. Bring both to the same version.", "The other server sent something that is not a package.",
    "The other server's package is missing rows it lists.", "This item has no edits to send back.", "This item is no longer shared with the workspace.",
    "This layer does not take edits from the other server.", "This workspace does not take edits from your organization.",
    "This workspace does not take items from your organization.",
    "{0} answered {1}.", "{0} answered more than {1} MB at once.", "{0} did not answer with JSON.",
    "The server stopped while this ran.", "The synchronization failed.",
  ];

  const pure = { clbDid, clbParts, CLB_SAID, clbStanding, clbLinks, clbSends, clbWrongLink, clbAddress };
  if (typeof module !== "undefined" && module.exports) { module.exports = pure; return; }

  // --------------------------------------------------------------------------------------------------- words and requests

  const $ = id => document.getElementById(id);
  const CLB_AT = "/sharing/rest/portals/self/collaborations";
  const CLB_INTERVALS = [[1, "Every hour"], [6, "Every 6 hours"], [12, "Every 12 hours"], [24, "Once a day"], [168, "Every week"]];
  const CLB_EXPIRES = [[24, "24 hours"], [72, "3 days"], [168, "7 days"], [720, "30 days"]];
  const CLB_RUN = { completed: ["p-active", "Completed"], completed_with_failures: ["p-stopped", "Completed with failures"], failed: ["p-stopped", "Failed"], in_progress: ["p-private", "Running"] };


  async function clbAsk(path, form) {
    let answer;
    try {
      answer = await api(form ? path : `${path}${path.includes("?") ? "&" : "?"}f=json`, form && (form instanceof FormData
        ? { method: "POST", body: form }
        : { method: "POST", headers: { "Content-Type": "application/x-www-form-urlencoded" }, body: new URLSearchParams({ ...form, f: "json" }) }));
    } catch (e) {
      if (!e.status && e instanceof TypeError) throw new Error("The server could not be reached. Try again.");
      throw e;
    }
    if (answer?.error) throw Object.assign(new Error(answer.error.message || "The server refused it."), { status: answer.error.code || 400 });
    return answer;
  }

  /** Asks what is about one field: a refusal is said at that field. A server that could not be reached is about none. */
  async function clbAskFor(field, path, form) {
    try { return await clbAsk(path, form); } catch (e) { throw e.status >= 400 && e.status < 500 ? Object.assign(e, { at: field }) : e; }
  }

  /** A sentence of the server's as markup: its first part, and beneath it what another program said, in its own direction. */
  const clbSaid = message => {
    const [say, why] = clbParts(String(message));
    return `<span dir="auto">${h(say)}</span>${why ? ` <span class="clbwhy" dir="auto">${h(why)}</span>` : ""}`;
  };

  const clbWord = say => (typeof root.GraticulaI18n?.translate === "function" && root.GraticulaI18n.translate(say)) || say;
  /** A sentence about one workspace. It is translated by itself: behind a name it would be read as another. */
  const clbOf = (w, say) => `${w.name}: ${clbWord(say)}`;
  const clbTime = ms => (ms > 0 ? new Date(ms).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" }) : "—");
  const clbDay = ms => new Date(ms).toLocaleDateString(undefined, { dateStyle: "medium" });
  /** A moment for an input of the kind datetime-local, on this reader's clock. */
  const clbLocal = ms => { const d = new Date(ms); return new Date(ms - d.getTimezoneOffset() * 60000).toISOString().slice(0, 16); };
  const clbFields = (...ids) => Object.fromEntries(ids.map(([name, id]) => [name, ($(id)?.value || "").trim()]));

  function clbSave(text, name) {
    const link = document.createElement("a"), url = URL.createObjectURL(new Blob([text], { type: "application/octet-stream" }));
    link.href = url;
    link.download = name;
    document.body.append(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 10_000);
  }

  // ----------------------------------------------------------------------------------------------------------- the page

  /** What is drawn: the list, or one collaboration with its workspaces, organizations and invitations. */
  let clb = null;
  let clbTurn = 0;
  let clbWatching = 0;

  let clbPageSaying = 0;
  function clbPageSay(message, bad = false) {
    const line = $("clbPageSays");
    if (!line) return;
    clearTimeout(clbPageSaying);
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) clbPageSaying = setTimeout(() => { line.innerHTML = clbSaid(message); }, 30);
  }

  /** Puts the focus on the first of these controls that is there, after what held it was drawn again. */
  function clbFocus(...selectors) {
    for (const one of selectors.filter(Boolean)) {
      const el = document.querySelector(one);
      if (el && !el.disabled) { el.focus(); el.scrollIntoView({ block: "nearest" }); return; }
    }
    $("clbTitle")?.focus();
  }

  async function clbLoad() {
    const box = $("clbHome"), id = hashQuery.get("c"), turn = ++clbTurn;
    if (!box) return;
    clearTimeout(clbWatching);
    $("pcHome").hidden = !!id || !(typeof isOrgAdministrator === "function" && isOrgAdministrator());
    if (!clb || (clb.one?.id || null) !== (id || null)) {
      box.setAttribute("aria-busy", "true");
      box.innerHTML = `<p class="hint">Reading the collaborations…</p>`;
      clbPageSay("");
    }
    try {
      const next = id ? await clbReadOne(id) : await clbAsk(`${CLB_AT}?num=100`).then(a => ({ all: [...clbList(a.collaborations), ...clbList(a.endedCollaborations)] }));
      if (turn !== clbTurn) return;
      clb = next;
      if (id) clbDrawOne(); else clbDrawList();
    } catch (e) {
      if (turn !== clbTurn) return;
      clb = null;
      const gone = id && /no such/i.test(e.message || "");
      box.innerHTML = `${id ? clbBack() : ""}<div class="panel pad settingcard">${gone
        ? `<p>Its host may have ended it, or your organization may have left it.</p>`
        : `<p>${clbSaid(e.message || String(e))}</p><p><button type="button" id="clbAgain">Try again</button></p>`}</div>`;
      clbPageSay(gone ? "This collaboration is not here." : "The collaborations could not be read. Try again.", true);
    }
    box.removeAttribute("aria-busy");
  }

  async function clbReadOne(id) {
    const at = `${CLB_AT}/${encodeURIComponent(id)}`;
    const one = await clbAsk(at);
    if (one.ended) return { one, at, spaces: [], people: [], self: null, invitations: [] };
    const [spaces, people, self, invitations] = await Promise.all([
      clbAsk(`${at}/workspaces?num=100`), clbAsk(`${at}/participants?num=100`), clbAsk(`${at}/participants/self`),
      one.role === "host" ? clbAsk(`${at}/invitations`) : null,
    ]);
    return { one, at, spaces: clbList(spaces.workspaces), people: clbList(people.participants), self,
      invitations: clbList(invitations?.collaborationInvitations).filter(i => i.status === "host_created") };
  }

  const clbPill = s => `<span class="pill ${s.cls}">${h(s.say)}</span>`;
  const clbBack = () => `<p class="clbback"><a href="#/collaborations">All collaborations</a></p>`;
  const clbButton = (act, label, aria = "", cls = "", more = "") =>
    `<button type="button" class="tiny${cls ? ` ${cls}` : ""}" data-clb="${act}"${more}${aria ? ` aria-label="${h(aria)}"` : ""}>${label}</button>`;

  function clbDrawList() {
    const all = clb.all;
    $("clbHome").innerHTML = `
      <div class="pagehead sub">
        <div><h2 id="clbTitle" tabindex="-1">Distributed collaborations</h2>
          <p>Share items with an organization on another Graticula server. Each side links a group to a shared workspace, and what is
            shared with the group is copied or referenced on the other side and kept up to date.</p></div>
        <div class="right clbacts"><button type="button" data-clb="accept">Accept an invitation</button>
          <button type="button" class="primary" data-clb="create">Create collaboration</button></div>
      </div>
      ${all.length === 0 ? `<div class="panel pad pcempty"><h3>No distributed collaborations yet</h3>
        <p>To start one, create a collaboration and send its invitation file to the other organization. If you were sent an
          invitation file, accept it here.</p></div>`
        : `${all.length > 8 ? `<div class="clbfind"><label for="clbFind">Find a collaboration</label><input id="clbFind" type="search" autocomplete="off"></div>` : ""}
        <div class="panel widetable"><table class="rowblocks clbtable">
          <caption class="sr-only">Distributed collaborations</caption>
          <thead><tr><th scope="col">Name</th><th scope="col">Your role</th><th scope="col">Your access</th><th scope="col">Other organizations</th><th scope="col">Status</th><th scope="col">Last success</th></tr></thead>
          <tbody>${all.map(clbRow).join("")}</tbody></table></div><p class="hint" id="clbNone" role="status"></p>`}`;
  }

  function clbRow(c) {
    const host = c.role === "host", others = clbList(c.organizationNames), modes = clbList(c.accessModes);
    return `<tr data-clb-name="${h([c.name, c.description, c.hostOrganizationName, ...others].join(" ").toLowerCase())}">
      <td class="name"><a href="#/collaborations?c=${h(c.id)}" translate="no">${h(c.name)}</a>${c.description ? `<div class="rowmeta" translate="no">${h(c.description)}</div>` : ""}</td>
      <td data-l="Your role"><span>${host ? "Host organization" : `Guest<div class="rowmeta">Host: <span translate="no">${h(c.hostOrganizationName)}</span></div>`}</span></td>
      <td data-l="Your access"><span>${modes.length && !c.ended ? modes.map(m => `<div>${h(CLB_ACCESS[m] || m)}</div>`).join("") : "—"}</span></td>
      <td data-l="Other organizations"><span>${others.length ? `${others.slice(0, 3).map(n => `<div translate="no">${h(n)}</div>`).join("")}${others.length > 3 ? `<div class="rowmeta">and ${num(others.length - 3)} more</div>` : ""}` : "—"}</span></td>
      <td data-l="Status"><span>${clbPill(clbStanding(c))}${c.ended ? ` <span class="rowmeta">${h(clbDay(c.modified))}</span>` : ""}${c.invitationsPendingCount ? ` <span class="rowmeta">Invitations waiting: ${num(c.invitationsPendingCount)}</span>` : ""}</span></td>
      <td data-l="Last success"><span class="clbwhen">${c.lastSyncSuccess > 0 ? h(clbTime(c.lastSyncSuccess)) : c.ended ? "—" : "Never"}</span></td></tr>`;
  }

  // ------------------------------------------------------------------------------------------------- one collaboration

  const clbSelf = () => clb.self.portalInfo.id;
  const clbMine = w => clbLinks(w).find(l => l.portalId === clbSelf());
  const clbSpace = id => clb.spaces.find(w => w.id === id);
  const clbPerson = id => clb.people.find(p => p.portalInfo.id === id);

  /** A collaboration its host ended: what happened, and to what came from it. */
  function clbDrawEnded() {
    const { one } = clb, when = h(clbDay(one.modified));
    $("clbHome").innerHTML = `${clbBack()}
      <div class="pagehead sub"><div><h2 id="clbTitle" tabindex="-1"><span translate="no">${h(one.name)}</span> ${clbPill(clbStanding(one))}</h2>
        ${one.description ? `<p translate="no">${h(one.description)}</p>` : ""}
        <p class="rowmeta">Host: <span translate="no">${h(one.hostOrganizationName)}</span> <code>${h(one.hostUrl)}</code></p></div></div>
      <div class="panel pad clbnext"><p>${one.ended === "removed" ? `The host removed your organization from this collaboration on ${when}.` : `The host deleted this collaboration on ${when}.`}</p>
        <p>${one.receivedItemsDeleted ? "The items you received were deleted here." : "The items you received stayed here as your own. They are no longer updated."}</p>
        <p>To take part again, your organization needs a new invitation from the host.</p>
        <p class="hint">This note goes away by itself after 30 days.</p>
        <p><button type="button" data-clb="forget">Remove from this list</button></p></div>`;
  }

  function clbDrawOne() {
    if (clb.one.ended) { clearTimeout(clbWatching); clbDrawEnded(); return; }
    const { one, self, people, invitations } = clb;
    const host = one.role === "host", waits = !host && one.state === "pending";
    $("clbHome").innerHTML = `${clbBack()}
      <div class="pagehead sub">
        <div><h2 id="clbTitle" tabindex="-1"><span translate="no">${h(one.name)}</span> ${clbPill(clbStanding(one))}</h2>
          ${one.description ? `<p translate="no">${h(one.description)}</p>` : ""}
          <p class="rowmeta">${host ? "Your organization is the host." : `Host: <span translate="no">${h(one.hostOrganizationName)}</span> <code>${h(one.hostUrl)}</code>`}</p></div>
        <div class="right clbacts">${host ? `<button type="button" data-clb="edit">Edit</button><button type="button" class="danger" data-clb="delete">Delete collaboration</button>`
          : `<button type="button" class="danger" data-clb="leave">Leave collaboration</button>`}</div>
      </div>
      ${waits ? `<div class="panel pad clbnext"><h3>Send your response to the host</h3>
        <p>You accepted the invitation. Download the response file and send it to the host. The collaboration starts when the host imports it.</p><p><button type="button" class="primary" data-clb="response">Download response</button></p></div>` : ""}
      ${one.problem && !waits ? `<div class="panel pad clbnext"><p class="bad-inline">${clbSaid(one.problem)}</p><p class="hint">The server tries again by itself.</p>
        <p><button type="button" data-clb="refresh">Try now</button></p></div>` : ""}
      <section aria-labelledby="clbSpacesTitle" class="clbpart"><div class="clbhead"><h3 id="clbSpacesTitle">Workspaces</h3>
        ${host ? `<button type="button" class="tiny" data-clb="space">Add workspace</button>` : ""}</div>
        ${clb.spaces.length ? clb.spaces.map(clbCard).join("") : `<p class="hint">${host ? "There is no workspace. Add one to share items." : "The host has not given your organization a workspace yet."}</p>`}</section>
      <section aria-labelledby="clbPeopleTitle" class="clbpart"><div class="clbhead"><h3 id="clbPeopleTitle">Organizations</h3>
        ${host ? `<span class="clbacts"><button type="button" class="tiny" data-clb="import">Import response</button><button type="button" class="tiny primary" data-clb="invite">Invite organization</button></span>` : ""}</div>
        <div class="panel widetable"><table class="rowblocks clbtable"><caption class="sr-only">Organizations of this collaboration</caption>
          <thead><tr><th scope="col">Organization</th><th scope="col">Access</th><th scope="col">Contact</th><th scope="col">Last contact</th><th scope="col"><span class="sr-only">Actions</span></th></tr></thead>
          <tbody>${people.map(p => clbPersonRow(p, host)).join("")}</tbody></table></div></section>
      ${host && invitations.length ? `<section aria-labelledby="clbInvitesTitle" class="clbpart"><div class="clbhead"><h3 id="clbInvitesTitle">Invitations waiting</h3></div>
        <p class="hint">Send the file to the organization it is for. After it accepts, it sends you a response file to import.</p>
        <div class="panel widetable"><table class="rowblocks clbtable"><caption class="sr-only">Invitations waiting</caption>
          <thead><tr><th scope="col">For</th><th scope="col">Created</th><th scope="col">Expires</th><th scope="col"><span class="sr-only">Actions</span></th></tr></thead>
          <tbody>${invitations.map(clbInviteRow).join("")}</tbody></table></div></section>` : ""}
      <section aria-labelledby="clbEndTitle" class="clbpart"><div class="clbhead"><h3 id="clbEndTitle">When the collaboration ends</h3>
        <button type="button" class="tiny" data-clb="keep">Change</button></div>
        <ul class="clbkeep"><li>${self.config.deleteContributedItems ? "Items you sent are removed from the other organizations." : "The other organizations decide whether they keep the items you sent."}</li>
          <li>${self.config.deleteReceivedItems ? "Items you received are deleted here." : "Items you received stay here, and are no longer updated."}</li></ul></section>`;
    clbWatch();
  }

  function clbCard(w) {
    const mine = clbMine(w), host = clb.one.role === "host", waits = clb.one.state === "pending", s = mine?.schedule;
    const when = !mine?.linked ? "" : mine.config.enableRealtimeSync ? "As changes are made"
      : host ? "When the guests synchronize"
        : s ? `${h(CLB_INTERVALS.find(i => i[0] === s.interval)?.[1] || `Every ${num(s.interval)} hours`)}${s.paused ? " <span>(paused)</span>" : ""}` : "Only when you press Synchronize";
    const facts = [
      ["Your access", h(CLB_ACCESS[mine?.accessMode] || "None")],
      ["Your group", mine?.linked ? (mine.portalGroupName ? `<span translate="no">${h(mine.portalGroupName)}</span>` : "The group was deleted. Link another.") : "Not linked"],
      ...(mine?.linked && clbSends(mine) ? [["You send", clbSends(mine)]] : []),
      ...(when ? [["Synchronized", when]] : []),
      ...(s?.nextRunTime ? [["Next synchronization", h(clbTime(s.nextRunTime))]] : []),
      ["Last success", w.lastSyncSuccess > 0 ? h(clbTime(w.lastSyncSuccess)) : "Never"],
      ["Items sent", num(w.itemsSent)], ["Items received", num(w.itemsReceived)],
    ];
    const n = w.name, alone = host && !clbLinks(w).some(l => l.linked && l.portalId !== clbSelf());
    const late = !w.syncing && w.syncAsked && Date.now() - w.syncAsked > CLB_PATIENCE;
    return `<article class="panel pad clbspace" data-clb-space="${h(w.id)}" aria-labelledby="clbW${h(w.id)}">
      <div class="clbhead"><h4 id="clbW${h(w.id)}" translate="no">${h(n)}</h4>
        ${w.syncing || w.syncAsked ? `<span class="pill p-private">${w.syncing ? "Synchronizing" : late ? `Waiting for the guest, asked at ${h(clbTime(w.syncAsked))}` : "Asked for, starts within a minute"}</span>`
          : w.lastSyncFailureCount ? `<span class="pill p-stopped">Last synchronization had problems</span>` : ""}</div>
      ${w.description ? `<p translate="no">${h(w.description)}</p>` : ""}
      <dl class="clbfacts">${facts.map(([k, v]) => `<div><dt>${k}</dt><dd>${v}</dd></div>`).join("")}</dl>
      ${alone && mine?.linked ? `<p class="hint">No other organization has linked a group to this workspace yet. Synchronizing starts when one does.</p>` : ""}
      <div class="clbacts">
        ${mine ? clbButton("link", mine.linked ? "Change group and settings" : "Link a group", mine.linked ? `Change group and settings: ${n}` : `Link a group: ${n}`, mine.linked ? "" : "primary") : ""}
        ${mine?.linked && !waits && !alone ? clbButton("sync", "Synchronize", `Synchronize: ${n}`) : ""}
        ${mine?.linked ? clbButton("runs", "History", `History: ${n}`) : ""}
        ${mine?.linked && s ? clbButton(s.paused ? "resume" : "pause", s.paused ? "Resume schedule" : "Pause schedule", s.paused ? `Resume schedule: ${n}` : `Pause schedule: ${n}`) : ""}
        ${mine?.linked ? clbButton("unlink", "Unlink group", `Unlink group: ${n}`) : ""}
        ${host ? clbButton("spaceEdit", "Edit", `Edit: ${n}`) + clbButton("spaceDelete", "Delete", `Delete: ${n}`, "danger") : ""}
      </div></article>`;
  }

  function clbPersonRow(p, host) {
    const i = p.portalInfo, me = i.id === clbSelf(), c = p.config, waits = clb.one.state === "pending", name = [c.contactFirstname, c.contactLastname].filter(Boolean).join(" ");
    const access = clb.spaces.map(w => ({ w, l: clbLinks(w).find(l => l.portalId === i.id) })).filter(x => x.l);
    return `<tr><td class="name"><b translate="no">${h(i.name)}</b>${me ? " <span>(your organization)</span>" : ""} <span class="rowmeta">${p.collaborationRole === "Host" ? "Host organization" : "Guest"}</span>
        <div class="rowmeta"><code>${h(i.url)}</code></div></td>
      <td data-l="Access"><span>${access.length ? access.map(x => `<div><span translate="no">${h(x.w.name)}</span>: <span>${h(CLB_ACCESS[x.l.accessMode] || "")}</span>${x.l.linked ? "" : " <span>(no group linked)</span>"}</div>`).join("") : waits && !me ? "—" : "None"}</span></td>
      <td data-l="Contact"><span translate="no">${name || c.contactEmailAddress ? `${h(name)}${c.contactEmailAddress ? `${name ? "<br>" : ""}<a href="mailto:${h(c.contactEmailAddress)}">${h(c.contactEmailAddress)}</a>` : ""}` : "—"}</span></td>
      <td data-l="Last contact"><span class="clbwhen">${me ? "—" : h(clbTime(c.lastConfigSync))}</span></td>
      <td class="act pcacts">${me ? clbButton("contact", "Edit contact", "Edit your organization's contact") : ""}
        ${host ? clbButton("access", "Edit access", `Edit access: ${i.name}`, "", ` data-id="${h(i.id)}"`) : ""}
        ${host && !me ? clbButton("remove", "Remove", `Remove: ${i.name}`, "danger", ` data-id="${h(i.id)}"`) : ""}</td></tr>`;
  }

  function clbInviteRow(i) {
    const late = i.expiration < Date.now();
    return `<tr><td class="name"><code>${h(i.guestPortalUrl)}</code></td><td data-l="Created"><span>${h(clbTime(i.created))}</span></td>
      <td data-l="Expires"><span>${late ? `<span class="pill p-stopped">Expired</span>` : h(clbTime(i.expiration))}</span></td>
      <td class="act pcacts">${late ? "" : clbButton("inviteFile", "Download", `Download the invitation for ${i.guestPortalUrl}`, "", ` data-id="${h(i.id)}"`)}
        ${clbButton("inviteAgain", "Renew", `Renew the invitation for ${i.guestPortalUrl}`, "", ` data-id="${h(i.id)}"`)}
        ${clbButton("inviteDelete", "Remove", `Remove the invitation for ${i.guestPortalUrl}`, "danger", ` data-id="${h(i.id)}"`)}</td></tr>`;
  }

  /** How long a synchronization is expected to start or end soon: after it the page says so and is read again less often. */
  const CLB_PATIENCE = 120_000;
  let clbSince = 0, clbMissed = 0;

  /** While something runs, the page is read again; what somebody is doing on it keeps its focus. */
  function clbWatch() {
    clearTimeout(clbWatching);
    const waits = clb?.one?.role === "guest" && clb.one.state === "pending";
    if (!clb?.one || (!waits && !clb.spaces.some(w => w.syncing || w.syncAsked))) { clbSince = clbMissed = 0; return; }
    clbSince ||= Math.min(Date.now(), ...clb.spaces.map(w => w.syncAsked || Infinity));
    const { id } = clb.one, turn = clbTurn;
    clbWatching = setTimeout(async () => {
      const still = () => clb?.one?.id === id && turn === clbTurn && $("view-collaborations")?.classList.contains("on");
      if (!still()) return;
      if (waits) {
        // The server asks the host less and less often; somebody who has the page open is told when the host has answered.
        try { await clbAsk(`${clb.at}/configSync`); } catch { if (still()) clbWatch(); return; }
        if (!still()) return;
        await clbLoad();
        if (clb?.one?.ended) return;
        clbPageSay("The host imported your response. The collaboration has started.");
        clbFocus('[data-clb="link"]');
        return;
      }
      try {
        const next = await clbReadOne(id);
        if (!still()) return;
        clbMissed = 0;
        if (next.one.ended) {
          clb = next;
          clbDrawOne();
          clbPageSay("Your organization no longer takes part in this collaboration.", true);
          $("clbTitle").focus();
          return;
        }
        const ended = clb.spaces.filter(w => w.syncing || w.syncAsked).filter(w => { const n = next.spaces.find(x => x.id === w.id); return n && !n.syncing && !n.syncAsked; });
        clb = next;
        clbRedraw();
        for (const w of ended) {
          const n = clbSpace(w.id);
          clbPageSay(clbOf(w, n.lastSyncFailureCount ? "The synchronization had problems. Open History for the reasons." : "The synchronization is done."), !!n.lastSyncFailureCount);
        }
      } catch (e) {
        if (!still()) return;
        if (/no such|no longer/i.test(e.message || "")) { await clbLoad(); $("clbTitle")?.focus(); return; }
        if (++clbMissed < 5) { clbWatch(); return; }
        // It is not read again by itself: the page would go on saying that something runs.
        clbMissed = 0;
        clbPageSay("This page could not be brought up to date. Open it again to see where the synchronization stands.", true);
      }
    }, waits ? 8000 : Date.now() - clbSince > CLB_PATIENCE ? 30_000 : 3000);
  }

  /** Draws the page again under the reader, whose focus stays on the control it was on. */
  function clbRedraw() {
    const held = document.activeElement?.closest?.("#clbHome :is([data-clb], a[href], #clbTitle)");
    const at = held?.dataset.clb ? held : null, link = !at && held?.getAttribute("href");
    const nth = link ? [...$("clbHome").querySelectorAll(`a[href="${CSS.escape(link)}"]`)].indexOf(held) : 0;
    const space = at?.closest("[data-clb-space]")?.dataset.clbSpace;
    clbDrawOne();
    if (at) clbFocus(`#clbHome ${space ? `[data-clb-space="${space}"] ` : ""}[data-clb="${at.dataset.clb}"]${at.dataset.id ? `[data-id="${CSS.escape(at.dataset.id)}"]` : ""}`);
    else if (link) ($("clbHome").querySelectorAll(`a[href="${CSS.escape(link)}"]`)[nth] || $("clbTitle")).focus({ preventScroll: true });
    else if (held) $("clbTitle").focus({ preventScroll: true });
  }

  // --------------------------------------------------------------------------------------------------------- the dialog

  let clbForm = null;

  let clbSaying = 0;
  function clbSay(message, bad = false) {
    const line = $("clbSays");
    clearTimeout(clbSaying);
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) clbSaying = setTimeout(() => { line.innerHTML = clbSaid(message); }, 30);
  }

  /**
   * Opens the dialog: `send` runs on the action, and answers what to say on the page when it is done — or false to leave the
   * dialog as it is. Without `send` the dialog only shows.
   */
  function clbOpen({ title, body, action, busy, send, focus, back, wide }) {
    clbForm = { send, busy, back: back || clbForm?.back || null, working: false };
    $("clbDialogTitle").textContent = title;
    $("clbBody").innerHTML = body;
    $("clbActions").innerHTML = send ? `<button type="button" class="ghost" data-clb-close>Cancel</button><button type="button" class="primary" id="clbGo">${h(action)}</button>`
      : `<button type="button" data-clb-close>Close</button>`;
    $("clbDialog").classList.toggle("clbwide", !!wide);
    clbSay("");
    if (!$("clbDialog").open) $("clbDialog").showModal();
    $("clbBody").scrollTop = 0;
    ($(focus) || $("clbDialogTitle")).focus();
  }

  const clbWrong = (at, say) => Object.assign(new Error(say), { at });

  /** A field that was wrong is not any more; its own hint describes it again. */
  function clbRight(field) {
    field.removeAttribute("aria-invalid");
    if ($(field.id + "Hint")) field.setAttribute("aria-describedby", field.id + "Hint"); else field.removeAttribute("aria-describedby");
  }

  async function clbGo() {
    const form = clbForm;
    if (!form?.send || form.working) return;
    $("clbBody").querySelectorAll("[aria-invalid]").forEach(clbRight);
    form.working = true;
    $("clbGo").setAttribute("aria-disabled", "true");
    if (form.busy) clbSay(form.busy);
    try {
      const done = await form.send();
      if (clbForm !== form || done === false) return;
      clbClose(false);
      await clbLoad();
      clbPageSay(done || "");
      clbFocus(form.back);
    } catch (e) {
      if (clbForm !== form) return;
      clbSay(e.message || String(e), true);
      const at = $(e.at);
      if (at) {
        at.setAttribute("aria-invalid", "true");
        at.setAttribute("aria-describedby", [$(at.id + "Hint") && at.id + "Hint", "clbSays"].filter(Boolean).join(" "));
        at.focus();
      }
    } finally {
      form.working = false;
      if (clbForm === form) $("clbGo")?.removeAttribute("aria-disabled");
    }
  }

  function clbClose(refocus = true) {
    const back = clbForm?.back;
    clbForm = null;
    if ($("clbDialog").open) $("clbDialog").close();
    if (refocus) clbFocus(back);
  }

  const clbText = (id, label, value = "", { most = 250, kind = "text", hint = "", more = "" } = {}) =>
    `<div class="stacked"><label for="${id}">${label}</label><input id="${id}" type="${kind}" maxlength="${most}" value="${h(value)}" autocomplete="off"${hint ? ` aria-describedby="${id}Hint"` : ""}${more}>
      ${hint ? `<p class="hint" id="${id}Hint">${hint}</p>` : ""}</div>`;
  const clbSelect = (id, label, options, value, more = "") =>
    `<div class="stacked"><label for="${id}"${more}>${label}</label><select id="${id}">${options.map(([v, say]) => `<option value="${h(v)}"${String(v) === String(value) ? " selected" : ""}>${h(say)}</option>`).join("")}</select></div>`;
  const clbTick = (id, label, on, hint = "") =>
    `<label class="check"><input type="checkbox" id="${id}"${on ? " checked" : ""}><span>${label}${hint ? `<span class="hint clbunder">${hint}</span>` : ""}</span></label>`;
  const clbAccessOptions = [["sendAndReceive", "Send and receive"], ["send", "Send only"], ["receive", "Receive only"]];
  const clbContactBody = (c = {}) => `<fieldset><legend>Your contact for the other organizations</legend>
    <div class="clbtwo">${clbText("clbFirst", "First name", c.contactFirstname, { most: 100 })}${clbText("clbLast", "Last name", c.contactLastname, { most: 100 })}</div>
    ${clbText("clbMail", "Email", c.contactEmailAddress, { most: 200, kind: "email" })}</fieldset>`;
  /** The contact as typed, under the names an operation gives its three parts. */
  const clbContactRead = (first, last, mail) => {
    if (!$("clbMail").checkValidity()) throw clbWrong("clbMail", "The contact's email address is not an address.");
    return clbFields([first, "clbFirst"], [last, "clbLast"], [mail, "clbMail"]);
  };
  const clbSendBody = (c, host) => `<fieldset id="clbSending"><legend>How you send feature layers</legend>
      <label class="check"><input type="radio" name="clbHow" value="copy"${c.copyFeatureServiceData ? " checked" : ""}><span>As copies
        <span class="hint clbunder">The other side keeps its own copy, which follows your changes. It works without a connection to this server.</span></span></label>
      <label class="check"><input type="radio" name="clbHow" value="reference"${c.copyFeatureServiceData ? "" : " checked"}><span>As references
        <span class="hint clbunder">The other side opens the layer from this server, which its readers have to reach.</span></span></label>
      ${clbTick("clbBoth", "Take edits back from copies", c.copyFeatureServiceData && c.enableFeatureServiceBidirectionalSync, "Where both organizations send and receive. If the same feature was changed on both sides, the guest’s change stays.")}
      ${host ? clbTick("clbRef", "Send a reference when a layer cannot be copied", host.copyByRefIfCopyFail) : ""}</fieldset>`;
  const clbSendRead = () => {
    const copy = document.querySelector('input[name="clbHow"]:checked')?.value === "copy";
    return { copyFeatureServiceData: String(copy), enableFeatureServiceBidirectionalSync: String(copy && $("clbBoth").checked) };
  };

  /** The groups a workspace may take, by title. A group somebody else owns is there too: this is the administrator's page. */
  async function clbGroups() {
    const all = [];
    for (let start = 1; start > 0;) {
      const page = await clbAsk(`/sharing/rest/community/groups?q=*&num=100&start=${start}`);
      all.push(...clbList(page.results));
      start = page.nextStart > start ? page.nextStart : 0;
    }
    return all.map(g => [g.id, g.title]).sort((a, b) => a[1].localeCompare(b[1]));
  }

  const clbLoading = (title, back) => clbOpen({ title, body: `<p class="hint">Loading…</p>`, back });

  // ------------------------------------------------------------------------------------------------- what the forms do

  const clbActs = {
    async create(b) {
      clbLoading("Create collaboration", '[data-clb="create"]');
      const groups = await clbGroups(), form = clbForm;
      if (!form) return;
      clbOpen({ title: "Create collaboration", action: "Create", busy: "Creating the collaboration…", focus: "clbName", body: `
        ${clbText("clbName", "Name", "", { most: 100 })}${clbText("clbDesc", "Description")}
        <h4>First workspace</h4>
        <p class="hint">A workspace is what the organizations share. Each side links one of its groups to it.</p>
        ${clbText("clbSpaceName", "Workspace name", "", { most: 100 })}
        ${clbSelect("clbGroup", "Your group", [["", "Link a group later"], ...groups], "")}
        ${clbSelect("clbAccess", "Your organization's access", clbAccessOptions, "sendAndReceive")}
        ${clbSendBody({ copyFeatureServiceData: true }, { copyByRefIfCopyFail: false })}${clbContactBody()}`,
      send: async () => {
        const f = clbFields(["name", "clbName"], ["description", "clbDesc"], ["workspaceName", "clbSpaceName"], ["portalGroupId", "clbGroup"], ["accessMode", "clbAccess"]);
        if (!f.name) throw clbWrong("clbName", "Give the collaboration a name.");
        if (!f.workspaceName) throw clbWrong("clbSpaceName", "Give the workspace a name.");
        const contact = clbContactRead("hostContactFirstname", "hostContactLastname", "hostContactEmailAddress");
        const made = await clbAskFor("clbName", "/sharing/rest/portals/self/createCollaboration", { ...f, ...contact, ...clbSendRead(), copyByRefIfCopyFail: String($("clbRef").checked) });
        clbClose(false);
        navigateTo(`#/collaborations?c=${made.collaboration.id}`);
        clbLater('[data-clb="invite"]', "The collaboration is made. Next, invite the other organization.");
        return false;
      } });
    },

    accept() {
      clbOpen({ title: "Accept an invitation", action: "Continue", busy: "Reading the invitation…", back: '[data-clb="accept"]', focus: "clbFile", body: `
        <p>Choose the invitation file that the other organization sent you. Nothing is accepted yet.</p>
        <div class="stacked"><label for="clbFile">Invitation file</label><input id="clbFile" type="file"></div>`,
      send: async () => {
        const file = $("clbFile").files[0];
        if (!file) throw clbWrong("clbFile", "Choose the invitation file.");
        const form = new FormData();
        form.set("f", "json");
        form.set("invitationFile", file);
        clbAcceptShow(file, (await clbAskFor("clbFile", "/sharing/rest/portals/self/validateCollaborationInvitation", form)).invitation);
        return false;
      } });
    },

    import() { clbImport(null); },

    async response() {
      try {
        const answer = await clbAsk(`${clb.at}/exportInvitationResponse`);
        clbSave(JSON.stringify(answer, null, 2), `collaboration-${location.hostname}.response`);
        clbPageSay("The response file is downloaded. Send it to the host.");
      } catch (e) { clbPageSay(e.message, true); }
    },

    async refresh(b) {
      b.setAttribute("aria-disabled", "true");
      clbPageSay("Asking the host…");
      let why = "";
      try { await clbAsk(`${clb.at}/configSync`); } catch (e) { why = e.message; }
      await clbLoad();
      clbPageSay(why || "The host answered.", !!why);
      clbFocus('[data-clb="refresh"]');
    },

    edit() {
      const { one, at } = clb;
      clbOpen({ title: "Edit collaboration", action: "Save", busy: "Saving…", back: '[data-clb="edit"]', focus: "clbName",
        body: clbText("clbName", "Name", one.name, { most: 100 }) + clbText("clbDesc", "Description", one.description),
        send: async () => {
          const f = clbFields(["name", "clbName"], ["description", "clbDesc"]);
          if (!f.name) throw clbWrong("clbName", "Give the collaboration a name.");
          await clbAskFor("clbName", `${at}/updateInfo`, f);
          return "The collaboration is saved.";
        } });
    },

    async delete(b) {
      const { one, at } = clb;
      if (!await askServerConfirm({ title: `Delete the collaboration ${one.name}?`, action: "Delete collaboration",
        body: `It ends for every organization in it, and cannot be brought back. ${clbKeepSays()}` })) return;
      await clbEnd(b, `${at}/delete`, "Deleting the collaboration…", "The collaboration is deleted.");
    },

    async forget(b) { await clbEnd(b, `${clb.at}/removeParticipation`, "Removing it from the list…", "The collaboration is removed from the list."); },

    async leave(b) {
      const { one, at } = clb;
      if (!await askServerConfirm({ title: `Leave the collaboration ${one.name}?`, action: "Leave collaboration",
        body: `Nothing more is sent or received. To take part again, you need a new invitation. ${clbKeepSays()}` })) return;
      await clbEnd(b, `${at}/removeParticipation`, "Leaving the collaboration…", "Your organization left the collaboration.");
    },

    invite() {
      const { at, spaces } = clb;
      clbOpen({ title: "Invite organization", action: "Create invitation", busy: "Creating the invitation…", back: '[data-clb="invite"]', focus: "clbUrl", body: `
        ${clbText("clbUrl", "Address of the other organization", "", { most: 500, kind: "url", hint: "The https address its members sign in at, such as https://maps.example.com. The invitation works only there.", more: ' placeholder="https://"' })}
        <fieldset><legend>What it may do</legend>${spaces.map(w => clbSelect(`clbA${w.id}`, `<span translate="no">${h(w.name)}</span>`, [...clbAccessOptions, ["", "No access"]], "sendAndReceive")).join("")}</fieldset>
        ${clbSelect("clbExpires", "The invitation is good for", CLB_EXPIRES, 72)}`,
      send: async () => {
        const guest = clbAddress($("clbUrl").value);
        if (!guest) throw clbWrong("clbUrl", "Give the address as https and a host name, such as https://maps.example.com.");
        const access = spaces.map(w => ({ [w.id]: $(`clbA${w.id}`).value })).filter(a => Object.values(a)[0]);
        if (!access.length) throw clbWrong(spaces.length ? `clbA${spaces[0].id}` : "", spaces.length ? "Give it access to at least one workspace." : "Add a workspace first.");
        const answer = await clbAskFor("clbUrl", `${at}/inviteParticipant`, { guestPortalUrl: guest, expiration: $("clbExpires").value, collaborationWorkspacesParticipantConfigJSON: JSON.stringify(access) });
        clbSave(JSON.stringify(answer, null, 2), clbInviteName(guest));
        return "The invitation file is downloaded. Send it to the other organization, and import the response it sends back.";
      } });
    },

    inviteFile(b) {
      const i = clb.invitations.find(x => x.id === b.dataset.id);
      clbSave(JSON.stringify(JSON.parse(i.invitationString), null, 2), i.config.invitationRequestFilename);
      clbPageSay("The invitation file is downloaded.");
    },

    async inviteAgain(b) {
      const i = clb.invitations.find(x => x.id === b.dataset.id), { at } = clb;
      if (!await askServerConfirm({ title: "Renew the invitation?", body: "A new file is made with a new expiry. The file you sent before stops working.", action: "Renew", danger: false })) return;
      try {
        clbSave(JSON.stringify(await clbAsk(`${at}/invitations/${i.id}/refresh`, {}), null, 2), i.config.invitationRequestFilename);
        await clbLoad();
        clbPageSay("The new invitation file is downloaded. Send it to the other organization.");
        clbFocus(`[data-clb="inviteAgain"][data-id="${i.id}"]`);
      } catch (e) { clbPageSay(e.message, true); }
    },

    async inviteDelete(b) {
      const i = clb.invitations.find(x => x.id === b.dataset.id), { at } = clb;
      if (!await askServerConfirm({ title: "Remove the invitation?", body: `The file made for ${i.guestPortalUrl} stops working.`, action: "Remove" })) return;
      try {
        await clbAsk(`${at}/invitations/${i.id}/invalidate`, {});
        await clbLoad();
        clbPageSay("The invitation is removed.");
        clbFocus('[data-clb="invite"]');
      } catch (e) { clbPageSay(e.message, true); }
    },

    access(b) {
      const p = clbPerson(b.dataset.id), { at, spaces } = clb;
      clbOpen({ title: "Edit access", action: "Save", busy: "Saving…", back: `[data-clb="access"][data-id="${CSS.escape(b.dataset.id)}"]`, focus: spaces[0] ? `clbA${spaces[0].id}` : "", body: `
        <p><b translate="no">${h(p.portalInfo.name)}</b>${p.portalInfo.id === clbSelf() ? " <span>(your organization)</span>" : ""}</p><p>What this organization may do in each workspace:</p>
        ${spaces.map(w => { const l = clbLinks(w).find(x => x.portalId === p.portalInfo.id);
          return clbSelect(`clbA${w.id}`, `<span translate="no">${h(w.name)}</span>`, l ? clbAccessOptions : [["", "No access"], ...clbAccessOptions], l?.accessMode || ""); }).join("")}`,
      send: async () => {
        const access = spaces.map(w => ({ [w.id]: $(`clbA${w.id}`).value })).filter(a => Object.values(a)[0]);
        if (access.length) await clbAsk(`${at}/participants/${encodeURIComponent(p.portalInfo.id)}/updateParticipantAccessModes`, { collaborationWorkspacesAccessJSON: JSON.stringify(access) });
        return "The access is saved.";
      } });
    },

    async remove(b) {
      const p = clbPerson(b.dataset.id), { at } = clb;
      if (!await askServerConfirm({ title: `Remove ${p.portalInfo.name}?`, action: "Remove",
        body: `It no longer takes part in this collaboration. To take part again, it needs a new invitation. ${clbKeepSays()}` })) return;
      b.setAttribute("aria-disabled", "true");
      clbPageSay("Removing the organization…");
      try {
        const left = clbLeft(await clbAsk(`${at}/participants/${encodeURIComponent(p.portalInfo.id)}/remove`, {}));
        await clbLoad();
        clbPageSay(left || "The organization is removed.", !!left);
        clbFocus('[data-clb="invite"]');
      } catch (e) { b.removeAttribute("aria-disabled"); clbPageSay(e.message, true); }
    },

    contact() {
      const { at, self } = clb;
      clbOpen({ title: "Edit contact", action: "Save", busy: "Saving…", back: '[data-clb="contact"]', focus: "clbFirst", body: clbContactBody(self.config),
        send: async () => {
          await clbAsk(`${at}/participants/self/updateInfo`, clbContactRead("contactFirstname", "contactLastname", "contactEmailAddress"));
          return "The contact is saved.";
        } });
    },

    keep() {
      const { at, self } = clb;
      clbOpen({ title: "When the collaboration ends", action: "Save", busy: "Saving…", back: '[data-clb="keep"]', focus: "clbSent", body: `
        <p>This applies when the collaboration is deleted, when an organization leaves it or is removed, and when a workspace is deleted.</p>
        ${clbTick("clbSent", "Remove the items you sent from the other organizations", self.config.deleteContributedItems, "Otherwise each of them decides for itself.")}
        ${clbTick("clbGot", "Delete the items you received", self.config.deleteReceivedItems, "Otherwise they stay here as your own, and are no longer updated.")}`,
      send: async () => {
        await clbAsk(`${at}/participants/self/updateItemDeletePolicy`, { deleteContributedItems: String($("clbSent").checked), deleteReceivedItems: String($("clbGot").checked) });
        return "The choice is saved.";
      } });
    },

    space() { clbSpaceForm(null); },
    spaceEdit(b, w) { clbSpaceForm(w); },

    async spaceDelete(b, w) {
      const { at } = clb;
      if (!await askServerConfirm({ title: `Delete the workspace ${w.name}?`, action: "Delete", body: `Nothing more is shared through it, for any organization. ${clbKeepSays()}` })) return;
      b.setAttribute("aria-disabled", "true");
      clbPageSay("Deleting the workspace…");
      try {
        const left = clbLeft(await clbAsk(`${at}/workspaces/${w.id}/delete`, {}));
        await clbLoad();
        clbPageSay(left || "The workspace is deleted.", !!left);
        clbFocus('[data-clb="space"]');
      } catch (e) { b.removeAttribute("aria-disabled"); clbPageSay(e.message, true); }
    },

    link(b, w) { return clbLinkForm(w); },

    async unlink(b, w) {
      const { at } = clb;
      if (!await askServerConfirm({ title: `Unlink the group from ${w.name}?`, action: "Unlink", danger: false,
        body: "Nothing more is sent or received through this workspace until a group is linked again. Items already here stay." })) return;
      try {
        await clbAsk(`${at}/workspaces/${w.id}/removePortalGroupLink`, {});
        await clbLoad();
        clbPageSay("The group is unlinked.");
        clbFocus(`[data-clb-space="${w.id}"] [data-clb="link"]`);
      } catch (e) { clbPageSay(e.message, true); }
    },

    async sync(b, w) {
      if (w.syncing) { clbPageSay("This workspace is being synchronized already."); return; }
      const { at, one } = clb;
      b.setAttribute("aria-disabled", "true");
      try {
        await clbAsk(`${at}/workspaces/${w.id}/sync`, { async: "true" });
        await clbLoad();
        clbPageSay(clbOf(w, one.role === "host" ? "The guests are asked to synchronize. They start within a minute." : "Synchronizing…"));
        clbFocus(`[data-clb-space="${w.id}"] [data-clb="sync"]`);
      } catch (e) { b.removeAttribute("aria-disabled"); clbPageSay(e.message, true); }
    },

    pause(b, w) { return clbSchedule(w, "pause", "The schedule is paused."); },
    resume(b, w) { return clbSchedule(w, "resume", "The schedule runs again."); },
    runs(b, w) { return clbRuns(w); },
  };

  async function clbSchedule(w, act, say) {
    try {
      await clbAsk(`${clb.at}/workspaces/${w.id}/schedule/${act}`, {});
      await clbLoad();
      clbPageSay(say);
      clbFocus(`[data-clb-space="${w.id}"] [data-clb="${act === "pause" ? "resume" : "pause"}"]`);
    } catch (e) { clbPageSay(e.message, true); }
  }

  const clbInviteName = guest => `collaboration-${new URL(guest).hostname}.invite`;

  /** What a page that is about to be drawn says and focuses once it is there. */
  function clbLater(selector, say) {
    let tries = 0;
    const look = () => {
      if (document.querySelector(`#clbHome ${selector}`)) { clbPageSay(say); clbFocus(selector); }
      else if (++tries < 100) setTimeout(look, 50);
    };
    setTimeout(look, 50);
  }

  /** What becomes of the items when it ends, in the words of the choice that was made. */
  const clbKeepSays = () => [clb.self.config.deleteContributedItems ? "Items you sent are removed from the other organizations." : "The other organizations decide whether they keep the items you sent.",
    clb.self.config.deleteReceivedItems ? "Items you received are deleted here." : "Items you received stay here, and are no longer updated."].map(clbWord).join(" ");

  const clbLeft = answer => {
    const left = clbList(answer?.notRemoved);
    return left.length ? `It is done, but these items could not be deleted: ${left.join(", ")}.` : "";
  };

  async function clbEnd(button, url, busy, done) {
    button.setAttribute("aria-disabled", "true");
    clbPageSay(busy);
    try {
      const left = clbLeft(await clbAsk(url, {}));
      clb = null;
      navigateTo("#/collaborations");
      clbLater('[data-clb="create"]', left || done);
    } catch (e) { button.removeAttribute("aria-disabled"); clbPageSay(e.message, true); }
  }

  function clbAcceptShow(file, i) {
    const c = i.hostContact || {}, name = [c.contactFirstname, c.contactLastname].filter(Boolean).join(" ");
    clbOpen({ title: "Accept the invitation", action: "Accept", busy: "Accepting…", body: `
      <dl class="clbfacts"><div><dt>Collaboration</dt><dd translate="no">${h(i.collaborationName)}</dd></div>
        ${i.collaborationDescription ? `<div><dt>Description</dt><dd translate="no">${h(i.collaborationDescription)}</dd></div>` : ""}
        <div><dt>Host organization</dt><dd translate="no">${h(i.hostPortalName)}<br><code>${h(i.hostPortalUrl)}</code></dd></div>
        ${name || c.contactEmailAddress ? `<div><dt>Contact</dt><dd translate="no">${h([name, c.contactEmailAddress].filter(Boolean).join(", "))}</dd></div>` : ""}
        <div><dt>Your access</dt><dd>${clbList(i.workspaces).map(w => `<div><span translate="no">${h(w.name)}</span>: <span>${h(CLB_ACCESS[w.accessMode] || "")}</span></div>`).join("")}</dd></div>
        <div><dt>Expires</dt><dd>${h(clbTime(i.expiration))}</dd></div></dl>
      <p class="hint">Accept it only if you know this organization and expected the file from it.</p>${clbContactBody()}`,
    send: async () => {
      const form = new FormData();
      form.set("f", "json");
      form.set("invitationFile", file);
      for (const [k, v] of Object.entries(clbContactRead("guestContactFirstname", "guestContactLastname", "guestContactEmailAddress"))) form.set(k, v);
      const made = await clbAsk("/sharing/rest/portals/self/acceptCollaborationInvitation", form);
      clbClose(false);
      navigateTo(`#/collaborations?c=${made.collaborationId}`);
      clbLater('[data-clb="response"]', "The invitation is accepted. Next, send the response file to the host.");
      return false;
    } });
  }

  function clbImport() {
    const { at } = clb;
    clbOpen({ title: "Import response", action: "Import", busy: "Reading the response…", back: '[data-clb="import"]', focus: "clbFile", body: `
      <p>Choose the response file that the invited organization sent you. The collaboration with it starts at once.</p>
      <div class="stacked"><label for="clbFile">Response file</label><input id="clbFile" type="file"></div>`,
    send: async () => {
      const file = $("clbFile").files[0];
      if (!file) throw clbWrong("clbFile", "Choose the response file.");
      const form = new FormData();
      form.set("f", "json");
      form.set("invitationResponseFile", file);
      await clbAskFor("clbFile", `${at}/importInvitationResponse`, form);
      return "The organization now takes part in the collaboration.";
    } });
  }

  function clbSpaceForm(w) {
    const { at } = clb, c = w?.config || { maxItemSizeInMB: 1024, maxReplicationPackageSizeInMB: 5120, copyByRefIfCopyFail: false };
    clbOpen({ title: w ? "Edit workspace" : "Add workspace", action: w ? "Save" : "Add", busy: "Saving…", focus: "clbName",
      back: w ? `[data-clb-space="${w.id}"] [data-clb="spaceEdit"]` : '[data-clb="space"]', body: `
      ${clbText("clbName", "Workspace name", w?.name, { most: 100 })}${clbText("clbDesc", "Description", w?.description)}
      ${w ? "" : clbSelect("clbAccess", "Your organization's access", clbAccessOptions, "sendAndReceive")}
      <details><summary>Limits</summary><div class="clbtwo">
        ${clbText("clbMost", "Largest item, in MB", c.maxItemSizeInMB, { kind: "number", more: ' min="1" max="1048576"' })}
        ${clbText("clbAll", "Most sent in one synchronization, in MB", c.maxReplicationPackageSizeInMB, { kind: "number", more: ' min="1" max="1048576"' })}</div></details>
      ${clbTick("clbRef", "Send a reference when a layer cannot be copied", c.copyByRefIfCopyFail)}`,
    send: async () => {
      const f = clbFields(["name", "clbName"], ["description", "clbDesc"], ["maxItemSizeInMB", "clbMost"], ["maxReplicationPackageSizeInMB", "clbAll"]);
      if (!f.name) throw clbWrong("clbName", "Give the workspace a name.");
      for (const id of ["clbMost", "clbAll"]) if (!$(id).checkValidity() || !$(id).value) { $(id).closest("details").open = true; throw clbWrong(id, "Give a whole number from 1 to 1,048,576."); }
      f.copyByRefIfCopyFail = String($("clbRef").checked);
      if (w) await clbAskFor("clbName", `${at}/workspaces/${w.id}/updateInfo`, f);
      else await clbAskFor("clbName", `${at}/addWorkspace`, { collaborationWorkspaceName: f.name, collaborationWorkspaceDescription: f.description, accessMode: $("clbAccess").value,
        maxItemSizeInMB: f.maxItemSizeInMB, maxReplicationPackageSizeInMB: f.maxReplicationPackageSizeInMB, copyByRefIfCopyFail: f.copyByRefIfCopyFail, copyFeatureServiceData: "true" });
      return w ? "The workspace is saved." : "The workspace is added. Give the other organizations access to it with Edit access.";
    } });
  }

  async function clbLinkForm(w) {
    const { at, one } = clb, host = one.role === "host", mine = clbMine(w), c = mine.config || {}, s = mine.schedule, back = `[data-clb-space="${w.id}"] [data-clb="link"]`;
    clbLoading(mine.linked ? "Change group and settings" : "Link a group", back);
    const [groups, members] = await Promise.all([clbGroups(), api("/admin/members?num=500&status=active").then(a => clbList(a?.members).map(m => m.name)).catch(() => [])]);
    if (!clbForm) return;
    const sends = mine.accessMode !== "receive", when = c.enableRealtimeSync ? "now" : s ? "schedule" : "hand";
    const fresh = !mine.linked && !c.copyFeatureServiceData && !(w.lastSyncSuccess > 0);
    clbOpen({ title: mine.linked ? "Change group and settings" : "Link a group", action: "Save", busy: "Saving…", focus: "clbGroup", back, body: `
      <p>${mine.accessMode === "sendAndReceive" ? "Items shared with the group go to the other organizations, and what they send is put into it."
        : sends ? "Items shared with the group go to the other organizations." : "What the other organizations send is put into the group."}</p>
      ${clbSelect("clbGroup", "Group", [["", "Choose a group"], ...groups], mine.portalGroupId || "")}
      ${sends ? clbSendBody(fresh ? { copyFeatureServiceData: true } : c, host ? w.config : null) : ""}
      <fieldset><legend>When it is synchronized</legend>
        <label class="check"><input type="radio" name="clbWhen" value="now"${when === "now" ? " checked" : ""}><span>As changes are made<span class="hint clbunder">Changes reach the other side within about a minute.</span></span></label>
        ${host ? "" : `<label class="check"><input type="radio" name="clbWhen" value="schedule"${when === "schedule" ? " checked" : ""}><span>On a schedule</span></label>
          <div class="clbtwo clbsched" id="clbSched">${clbSelect("clbEvery", "How often", s && !CLB_INTERVALS.some(i => i[0] === s.interval) ? [[s.interval, `Every ${num(s.interval)} hours`], ...CLB_INTERVALS] : CLB_INTERVALS, s?.interval || 24)}
          ${clbText("clbStart", "First time", clbLocal(s?.startTime || Date.now()), { kind: "datetime-local" })}</div>`}
        <label class="check"><input type="radio" name="clbWhen" value="hand"${when === "hand" ? " checked" : ""}><span>${host ? "When the guests synchronize" : "Only when somebody presses Synchronize"}</span></label></fieldset>
      ${sends ? `<fieldset><legend>Layers sent as references that are not public</legend>
        <p class="hint" id="clbProxyHint">Readers on the other side see such a layer without signing in here if you name a member to read it for them. Choose a viewer who can open only what this group holds.</p>
        <div class="stacked"><label for="clbProxy">Read as this member</label><input id="clbProxy" list="clbMembers" type="text" autocomplete="off" value="${h(mine.serviceProxyUsername || "")}" aria-describedby="clbProxyHint">
        <datalist id="clbMembers">${members.map(m => `<option value="${h(m)}"></option>`).join("")}</datalist></div></fieldset>` : ""}`,
    send: async () => {
      const f = { portalGroupId: $("clbGroup").value, when: document.querySelector('input[name="clbWhen"]:checked')?.value, startTime: $("clbStart") ? new Date($("clbStart").value).getTime() : 0 };
      const wrong = clbWrongLink(f);
      if (wrong) throw clbWrong(wrong.at, wrong.say);
      const shelf = `${at}/workspaces/${w.id}`, proxy = $("clbProxy")?.value.trim() || "";
      // The member first: it is the one part the server may refuse for its own reasons, and nothing else has been changed by then.
      if (sends && proxy && proxy !== (mine.serviceProxyUsername || "")) {
        try { await clbAsk(`${shelf}/updateServiceProxyConfig`, { username: proxy }); } catch (e) { throw clbWrong("clbProxy", e.message); }
      } else if (sends && !proxy && mine.serviceProxyUsername) await clbAsk(`${shelf}/deleteServiceProxyConfig`, {});
      await clbAskFor("clbGroup", `${shelf}/updatePortalGroupLink`, { portalGroupId: f.portalGroupId, enableRealtimeSync: String(f.when === "now"), ...(sends ? clbSendRead() : {}),
        ...(sends && host ? { copyByRefIfCopyFail: String($("clbRef").checked) } : {}) });
      if (!host && f.when === "schedule") await clbAsk(`${shelf}/schedule/update`, { startTime: String(f.startTime), interval: $("clbEvery").value, repeatCount: "-1" });
      else if (!host && s) await clbAsk(`${shelf}/schedule/delete`, {});
      return "The group and the settings are saved.";
    } });
    clbFollow();
  }

  /** What depends on another choice of the form is there only when it has a meaning. */
  function clbFollow() {
    const both = $("clbBoth");
    if (both) {
      const copy = document.querySelector('input[name="clbHow"]:checked')?.value === "copy";
      both.closest("label").hidden = !copy;
      if ($("clbRef")?.closest("#clbSending")) $("clbRef").closest("label").hidden = !copy;
    }
    if ($("clbSched")) $("clbSched").hidden = document.querySelector('input[name="clbWhen"]:checked')?.value !== "schedule";
  }

  async function clbRuns(w, focus = null) {
    const title = "Synchronization history", back = `[data-clb-space="${w.id}"] [data-clb="runs"]`, { at } = clb;
    clbLoading(title, back);
    const form = clbForm;
    try {
      const runs = clbList((await clbAsk(`${at}/workspaces/${w.id}/syncStatus`)).status);
      if (clbForm !== form) return;
      clbOpen({ title, back, wide: true, body: runs.length ? `<p translate="no"><b translate="no">${h(w.name)}</b></p><div class="clbruns">${runs.map(r => {
        const [cls, say] = CLB_RUN[r.status] || ["p-private", r.status];
        const other = clbPerson(r.participantIds?.[0])?.portalInfo.name;
        return `<details data-clb-run="${h(r.syncId)}"><summary><span class="pill ${cls}">${h(say)}</span> <span>${h(clbTime(r.startTime))}</span>
          <span class="rowmeta">${r.syncExecType === "realtime" ? "As changes were made" : ""}${other ? `${r.syncExecType === "realtime" ? ", " : ""}<span translate="no">${h(other)}</span>` : ""}</span>
          <span class="rowmeta">Items changed: ${num(r.succeededCount)}</span>${r.failedCount ? `<span class="rowmeta">Items failed: ${num(r.failedCount)}</span>` : ""}</summary><div><p class="hint">Loading…</p></div></details>`;
      }).join("")}</div>` : `<p><b translate="no">${h(w.name)}</b></p><p>This workspace has not been synchronized yet.</p>` });
      for (const d of $("clbBody").querySelectorAll("[data-clb-run]")) d.addEventListener("toggle", () => { if (d.open && !d.dataset.read) clbRun(d, at, w); });
    } catch (e) { if (clbForm === form) { $("clbBody").innerHTML = ""; clbSay(e.message, true); } }
  }

  async function clbRun(box, at, w) {
    box.dataset.read = "1";
    const into = box.lastElementChild;
    try {
      const run = await clbAsk(`${at}/workspaces/${w.id}/syncStatus/${box.dataset.clbRun}`);
      const tasks = clbList(run.participants).flatMap(p => clbList(p.taskStatus));
      into.innerHTML = `<p>${clbSaid(run.summary)}</p>${tasks.map(t => `<table><caption>${t.direction === "sent" ? "Items sent" : "Items received"}</caption>
        <thead><tr><th scope="col">Item</th><th scope="col">Type</th><th scope="col">Result</th></tr></thead>
        <tbody>${t.results.map(r => `<tr><th scope="row" translate="no">${h(r.title)}</th><td data-l="Type">${h(r.type)}</td>
          <td data-l="Result">${r.success ? "" : `<b class="bad-inline">`}${h(clbDid(r))}${r.success ? "" : "</b>"}${r.message ? `<div class="rowmeta">${clbSaid(r.message)}</div>` : ""}</td></tr>`).join("")}</tbody></table>`).join("")}`;
    } catch (e) {
      delete box.dataset.read;
      into.innerHTML = `<p class="bad-inline">${clbSaid(e.message)}</p>`;
    }
  }

  // ------------------------------------------------------------------------------------------------------------ the wiring

  document.addEventListener("click", event => {
    const t = event.target.closest?.("#view-collaborations [data-clb], #clbAgain, #clbDialog button");
    if (!t) return;
    if (t.id === "clbAgain") { clbLoad().then(() => ($("clbAgain") || $("clbTitle"))?.focus()); return; }
    if (t.id === "clbGo") { clbGo(); return; }
    if (t.id === "clbDialogClose" || t.hasAttribute("data-clb-close")) { clbClose(); return; }
    if (!t.dataset.clb || t.getAttribute("aria-disabled") === "true") return;
    const space = t.closest("[data-clb-space]")?.dataset.clbSpace;
    Promise.resolve(clbActs[t.dataset.clb]?.(t, space && clbSpace(space))).catch(e => {
      if ($("clbDialog").open) { $("clbBody").innerHTML = ""; clbSay(e.message || String(e), true); } else clbPageSay(e.message || String(e), true);
    });
  });
  document.addEventListener("change", event => { if (event.target.closest?.("#clbDialog") && ["clbHow", "clbWhen"].includes(event.target.name)) clbFollow(); });
  document.addEventListener("input", event => {
    // What was wrong is being put right: the field and the line under the form stop saying so.
    if (event.target.matches?.("#clbDialog [aria-invalid]")) {
      clbRight(event.target);
      clbSay("");
    }
    if (event.target.id !== "clbFind") return;
    const term = event.target.value.trim().toLowerCase();
    let shown = 0;
    for (const row of document.querySelectorAll("[data-clb-name]")) { row.hidden = !row.dataset.clbName.includes(term); if (!row.hidden) shown++; }
    $("clbNone").textContent = shown ? "" : "No collaboration matches.";
  });
  document.addEventListener("keydown", event => {
    if (event.key === "Enter" && event.target.matches?.("#clbDialog input:not([type=checkbox]):not([type=radio]):not([type=file])")) { event.preventDefault(); clbGo(); }
  });
  // Escape closes the dialog without its buttons: what opened it gets the focus all the same.
  document.addEventListener("DOMContentLoaded", () => $("clbDialog")?.addEventListener("close", () => { if (clbForm && !$("clbDialog").open) clbClose(); }));

  // ------------------------------------------------------------------------------- what came from another organization

  /** The items here that a collaboration brought, by id; read once for a page, and again after a collaboration changed. */
  let clbItems = null;
  let clbItemsAsked = 0;

  /** Its source and its collaboration, for the content list's search; nothing for an item of our own. */
  const clbFrom = id => { const i = clbItems?.get(id); return i ? [i.source, i.collaboration] : []; };

  const clbMarkSays = i => `<span class="sep" aria-hidden="true">·</span><span title="${h(i.form === "copy" ? "A copy that is kept up to date" : i.form === "reference" ? "Read from its owner's server" : "Kept up to date by its owner")}">Source: <b translate="no">${h(i.source)}</b></span> <span class="sep" aria-hidden="true">·</span><span>Collaboration: <span translate="no">${h(i.collaboration)}</span></span>`;

  /** The place on a row or a page where the source of an item is said, filled at once or as soon as it is known. */
  function clbMark(id) {
    if (!id) return "";
    if (Date.now() - clbItemsAsked > 60_000) {
      clbItemsAsked = Date.now();
      clbAsk("/sharing/rest/portals/self/collaborationItems").then(answer => {
        clbItems = new Map(clbList(answer.items).map(i => [i.id, i]));
        for (const at of document.querySelectorAll("[data-clb-from]")) { const i = clbItems.get(at.dataset.clbFrom); at.innerHTML = i ? clbMarkSays(i) : ""; }
        for (const at of document.querySelectorAll("[data-clb-fact]")) {
          const i = clbItems.get(at.dataset.clbFact);
          at.hidden = !i;
          if (i && at.tagName === "DD") at.innerHTML = clbFactSays(i);
        }
      }).catch(() => { /* A list without the note is still the list. */ });
    }
    const i = clbItems?.get(id);
    return `<span data-clb-from="${h(id)}">${i ? clbMarkSays(i) : ""}</span>`;
  }

  /** The same as a row of an item page's facts, which is there only for an item that came from another organization. */
  function clbFacts(id) {
    if (!id) return "";
    clbMark(id);
    const i = clbItems?.get(id);
    return `<dt data-clb-fact="${h(id)}"${i ? "" : " hidden"}>Source organization</dt><dd data-clb-fact="${h(id)}"${i ? "" : " hidden"}>${i ? clbFactSays(i) : ""}</dd>`;
  }
  const clbFactSays = i => `<span translate="no">${h(i.source)}</span> <span class="val">Collaboration: <span translate="no">${h(i.collaboration)}</span></span>
    <span class="hint clbunder">${i.form === "copy" ? "A copy that is kept up to date" : i.form === "reference" ? "Read from its owner's server" : "Kept up to date by its owner"}</span>`;

  root.clbFacts = clbFacts;
  root.clbLoad = clbLoad;
  root.clbMark = clbMark;
  root.clbFrom = clbFrom;
})(typeof window !== "undefined" ? window : globalThis);
