/*
  Studio's assistant — ADR-346. A panel at the side of every Studio screen where a member describes what they need and
  the assistant does it with their own rights, through the same tools an MCP client has (ADR-341, ADR-345). The
  conversation runs on the server with the organization's key; this file draws it and keeps it for the tab's session.

  ADR-348: the same panel is Map Viewer's, where the page sets data-asst-place="map" on <html> and provides
  root.asstContext() — the map's extent, layers, selection and the point or shape the user marked — and
  root.asstAfterTurn(), which adds a layer an analysis made to the map. Each turn sends the screen the user has open.

  Its own file, and every name in it starts with `asst`: Studio's classic scripts share one namespace. The panel is not
  modal: a person asks for a form and wants to see the form appear behind it. A change the assistant wants to make waits
  for Approve or Decline while the user has chosen to be asked (the default, ADR-346 §5.9 (a)); the choice is kept in
  this browser. Text from the model is drawn as text, never as HTML, and only http(s) addresses become links.
*/
(function (root) {
  "use strict";

  /** Where the conversation is kept for the tab's session; removed at sign-out. */
  const ASST_KEY = "gis-assistant";
  /** Where the user's choice of mode is kept in this browser. */
  const ASST_MODE_KEY = "gis-assistant-mode";
  /** What the server tells the model when a change is declined (AssistantLoop.Declined). */
  const ASST_DECLINED = "The user declined this change. It was not made.";

  /** A tool's name as a person reads it: search_items → search items, a toolbox's tool → toolbox › tool. */
  const asstToolWords = name => String(name || "").replace(/__/g, " › ").replace(/_/g, " ");

  /** A provider's name as the panel says it. */
  const asstProviderWords = provider =>
    provider === "anthropic" ? "Claude (Anthropic)" : provider === "openai" ? "OpenAI"
      : provider === "compatible" ? "your organization's model server" : String(provider || "");

  /** One argument's value, short: a string as it is, anything else as JSON, both cut at 160 characters. */
  function asstValueWords(value) {
    if (value === null || value === undefined) return "—";
    const text = typeof value === "string" ? value : JSON.stringify(value);
    return text.length > 160 ? `${text.slice(0, 159)}…` : text;
  }

  /** The names a person reads for the arguments the tools take most (ux review 2026-12-12: "where" is a filter). */
  const ASST_INPUT_WORDS = {
    service: "Service", layer: "Layer", where: "Filter", outFields: "Fields", geometry: "Area", geometryType: "Area type",
    inSR: "Area's coordinates", spatialRel: "Relation", returnGeometry: "With shapes", outSR: "Coordinates",
    returnCountOnly: "Count only", returnDistinctValues: "Distinct values", orderByFields: "Order", resultOffset: "Skip",
    resultRecordCount: "How many", outStatistics: "Statistics", groupByFieldsForStatistics: "Grouped by",
    itemId: "Item", title: "Title", tags: "Tags", snippet: "Summary", description: "Description", query: "Search",
    task: "Tool", parameters: "Inputs", adds: "Added", updates: "Changed", deletes: "Deleted",
  };

  /** A tool parameter's name as a person reads it: inputLayer → input layer. */
  const asstParamName = key => String(key || "").replace(/([a-z])([A-Z])/g, "$1 $2").replace(/_/g, " ").toLowerCase();

  /**
   * A tool parameter's value in words: a feature set as what it holds (one point says where), a layer by its address,
   * anything else as asstValueWords says it. Never raw JSON cut in the middle.
   */
  function asstParamWords(value) {
    if (value && typeof value === "object" && !Array.isArray(value)) {
      const set = value.featureSet && typeof value.featureSet === "object" ? value.featureSet : Array.isArray(value.features) ? value : null;
      if (set && Array.isArray(set.features)) {
        const features = set.features;
        const g = features.length === 1 && features[0] && features[0].geometry;
        if (g && Number.isFinite(g.x) && Number.isFinite(g.y)) {
          const wkid = (g.spatialReference || set.spatialReference || {}).wkid;
          return wkid === 4326 ? `the point at lat ${g.y.toFixed(5)}, lon ${g.x.toFixed(5)}` : "one point";
        }
        if (g && Array.isArray(g.rings)) return "one shape";
        return features.length === 1 ? "one feature" : `${features.length.toLocaleString("en-US")} features`;
      }
      if (typeof value.url === "string") return value.url.replace(/^https?:\/\/[^/]+/, "").replace(/^\/rest\/services\//, "");
      if (Number.isFinite(value.distance) && value.units) return `${value.distance} ${String(value.units).replace(/^esri/, "").toLowerCase()}`;
    }
    if (Array.isArray(value) && value.length <= 6 && value.every(v => typeof v !== "object")) return value.join(", ");
    return asstValueWords(value);
  }

  /**
   * The arguments of a waiting change as label and value pairs, at most twelve. An analysis's parameters are rows of
   * their own, so its distance is a row and not the middle of a JSON string.
   */
  function asstInputLines(input) {
    if (!input || typeof input !== "object") return [];
    const lines = [];
    for (const key of Object.keys(input)) {
      const value = input[key];
      if (key === "parameters" && value && typeof value === "object" && !Array.isArray(value)) {
        for (const [k, v] of Object.entries(value)) lines.push([asstParamName(k).replace(/^./, c => c.toUpperCase()), asstParamWords(v)]);
      } else {
        lines.push([ASST_INPUT_WORDS[key] || key.replace(/_/g, " "), asstValueWords(value)]);
      }
    }
    return lines.slice(0, 12);
  }

  /**
   * Text split into plain parts and links. Only http and https addresses are links, and the punctuation that ends a
   * sentence is not part of the address.
   */
  function asstLinkParts(text) {
    const parts = [];
    const source = String(text || "");
    const pattern = /https?:\/\/[^\s<>"']+/g;
    let at = 0;
    let match;
    while ((match = pattern.exec(source)) !== null) {
      let href = match[0];
      while (/[.,;:!?)\]]$/.test(href)) href = href.slice(0, -1);
      if (match.index > at) parts.push({ text: source.slice(at, match.index) });
      parts.push({ text: href, href });
      at = match.index + href.length;
      pattern.lastIndex = at;
    }
    if (at < source.length) parts.push({ text: source.slice(at) });
    return parts;
  }

  /**
   * The model's text split into parts the log draws as elements, never as HTML: **bold** and a heading line as strong,
   * `code` as code, [words](address) as a link named by its words, and bare addresses as links (asstLinkParts). A
   * person's own message is not read this way. Owner's first real-key test, 2026-12-13: the asterisks were shown.
   */
  /**
   * A model's id as people say it, for the panel's header: claude-haiku-5-5 → Haiku 5.5, claude-sonnet-4-6-20260101 →
   * Sonnet 4.6. Another provider's id is shown as it is, without a date at its end. Empty when there is none.
   */
  function asstModelLabel(model) {
    const id = String(model || "").trim();
    const claude = /^claude-([a-z]+)-(\d+)(?:-(\d{1,2}))?(?:-\d{8})?$/i.exec(id);
    if (claude) return `${claude[1][0].toUpperCase()}${claude[1].slice(1).toLowerCase()} ${claude[2]}${claude[3] ? "." + claude[3] : ""}`;
    return id.replace(/-\d{4}-?\d{2}-?\d{2}$/, "");
  }

  function asstMarkParts(text) {
    const source = String(text || "").replace(/^#{1,6}[ \t]+(.+)$/gm, "**$1**");
    const pattern = /\[([^\]\n]+)\]\((https?:\/\/[^\s)]+)\)|\*\*([^*\n]+)\*\*|`([^`\n]+)`/g;
    const parts = [];
    let at = 0;
    let match;
    while ((match = pattern.exec(source)) !== null) {
      if (match.index > at) parts.push(...asstLinkParts(source.slice(at, match.index)));
      if (match[2]) parts.push({ text: match[1], href: match[2] });
      else if (match[3]) parts.push(...asstLinkParts(match[3]).map(part => ({ ...part, strong: true })));
      else parts.push({ text: match[4], code: true });
      at = match.index + match[0].length;
    }
    if (at < source.length) parts.push(...asstLinkParts(source.slice(at)));
    return parts;
  }

  /**
   * What the log shows for a conversation: the person's messages, the model's words, and a line for each tool it used
   * or was declined. A tool entry's answers are read for the declined ones; their text is not shown.
   */
  function asstItems(conversation) {
    const items = [];
    const list = Array.isArray(conversation) ? conversation : [];
    for (let i = 0; i < list.length; i++) {
      const entry = list[i] || {};
      if (entry.role === "user") {
        // What asstWithNotes put before the message is the panel's, not the person's words: shown as notes of its own.
        const { notes, text } = asstSplitNotes(entry.text || "");
        for (const note of notes) items.push({ kind: "note", text: note });
        if (text) items.push({ kind: "user", text });
      } else if (entry.role === "assistant") {
        if (entry.text) items.push({ kind: "model", text: entry.text });
        const next = list[i + 1];
        const answers = next && next.role === "tool" && Array.isArray(next.results) ? next.results : [];
        for (const call of Array.isArray(entry.calls) ? entry.calls : []) {
          const answer = answers.find(r => r && r.id === call.id);
          if (!answer) continue;
          const declined = answer.isError && answer.text === ASST_DECLINED;
          items.push({ kind: declined ? "declined" : answer.isError ? "failed" : "used", name: call.name, tool: asstToolWords(call.name), input: call.input, id: call.id, result: answer.text });
        }
      }
    }
    return items;
  }

  /** What a tool did, as a person says it; a tool not named here is "Used <its name>". */
  const ASST_DONE = {
    search_items: "Searched your content", get_item: "Read an item", describe_service: "Read a service's layers",
    query_features: "Queried features", list_services: "Listed services", list_groups: "Listed groups",
    create_form: "Made a form", create_web_map: "Made a web map", create_dashboard: "Made a dashboard",
    describe_gp_task: "Read an analysis tool", run_gp_task: "Ran an analysis", gp_job_status: "Checked an analysis",
    find_address: "Found a place", reverse_geocode: "Found an address", solve_route: "Solved a route",
    export_map: "Exported a map image", apply_edits: "Edited features", add_attachment: "Added an attachment",
    update_item: "Changed an item's details", update_web_map: "Changed a web map", update_form: "Changed a form",
    update_dashboard: "Changed a dashboard", share_item: "Shared an item", delete_item: "Deleted an item",
  };

  /** What a change is called before it is made, for Declined and the pending card's title. */
  const ASST_CHANGE = {
    create_form: "Make a form", create_web_map: "Make a web map", create_dashboard: "Make a dashboard",
    run_gp_task: "Run an analysis", apply_edits: "Edit features", add_attachment: "Add an attachment",
    delete_attachments: "Delete attachments", update_item: "Change an item's details", update_web_map: "Change a web map",
    update_form: "Change a form", update_dashboard: "Change a dashboard", share_item: "Share an item", delete_item: "Delete an item",
  };

  /**
   * Whether a turn's conversation holds a change the one before it did not: something made, changed, shared or deleted,
   * or an analysis whose status brought its layer. The page then reads its own list again (Studio's Content).
   */
  function asstMadeChanges(before, after) {
    const count = conversation => asstItems(conversation || [])
      .filter(item => item.kind === "used" && (ASST_CHANGE[item.name] || item.name === "gp_job_status")).length;
    return count(after) > count(before);
  }

  /** Tells the page that what the member owns has changed: a turn's change, an undo or an attached file. */
  function asstContentChanged() {
    if (typeof root.asstContentChanged === "function") { try { root.asstContentChanged(); } catch { /* the page's own step */ } }
  }

  /** The words a used, declined or failed tool is shown with (ux review 2026-12-12: verbs, not tool names). */
  /**
   * Which of the log's items are new since the last draw, to be said once (NVDA run, 2026-12-26: the log was drawn afresh
   * each time and the screen reader read the whole conversation again after every turn). The person's own messages are
   * not said back, nor the panel's notes, which the status line says. spoken is how many sayable items were said before,
   * or null on the first draw, which says nothing: a conversation restored with the page is not read out.
   */
  function asstNewlySaid(items, spoken) {
    const sayable = [];
    (Array.isArray(items) ? items : []).forEach((item, i) => { if (item && item.kind !== "user" && item.kind !== "note") sayable.push(i); });
    if (spoken === null || spoken === undefined || spoken > sayable.length) return { fresh: [], spoken: sayable.length };
    return { fresh: sayable.slice(spoken), spoken: sayable.length };
  }

  function asstStepWords(item) {
    const change = ASST_CHANGE[item.name] || item.tool;
    // An analysis's status that brought its layer is the step that made something: said so, with the layer's name
    // (ux review 2026-12-12: Undo sat on "Checked an analysis").
    const made = item.kind === "used" && (item.name === "gp_job_status" || item.name === "run_gp_task") ? asstMadeName(item) : null;
    if (made) return `The analysis made ${made}`;
    if (item.kind === "declined") return `You declined: ${change}`;
    if (item.kind === "failed") return `Tried: ${change}. It did not work.`;
    return ASST_DONE[item.name] || `Used ${item.tool}`;
  }

  const asstCount = (n, one, many) => `${n} ${n === 1 ? one : many}`;

  /**
   * One sentence that says what a waiting change will do, so it can be approved without reading its arguments
   * (ux review 2026-12-12). The arguments stay under Details.
   */
  function asstChangeSummary(change) {
    const input = (change && change.input) || {};
    const title = typeof input.title === "string" && input.title ? `“${input.title}”` : "";
    switch (change && change.name) {
      case "create_form": {
        const parts = [`A private form${title ? ` ${title}` : ""}`];
        if (input.service) parts.push(`writing to ${input.service}, layer ${Number.isInteger(input.layer) ? input.layer : 0}`);
        const questions = Array.isArray(input.questions) ? input.questions : null;
        if (questions && questions.length) {
          const names = questions.slice(0, 4).map(q => (q && (q.label || q.name)) || "?").join(", ");
          parts.push(`with ${asstCount(questions.length, "question", "questions")} (${names}${questions.length > 4 ? ", …" : ""})`);
        } else if (input.service && !input.model) {
          parts.push("with a question for each of the layer's fields");
        }
        return `${parts.join(", ")}.${input.publish ? " It will be published to the layer." : ""}`;
      }
      case "create_web_map": {
        const layers = Array.isArray(input.layers) ? input.layers : [];
        return `A private web map${title ? ` ${title}` : ""}${layers.length ? ` with ${asstCount(layers.length, "layer", "layers")}: ${layers.slice(0, 4).join(", ")}${layers.length > 4 ? ", …" : ""}` : ""}, on an OpenStreetMap basemap.`;
      }
      // The changes said in words too: a rename's card on dev said only "Change an item's details" (2026-12-26).
      case "update_item": {
        const words = { snippet: "summary", description: "description", tags: "tags", accessInformation: "credits", licenseInfo: "terms of use" };
        const others = Object.keys(words).filter(k => input[k] !== undefined).map(k => words[k]);
        const renamed = typeof input.title === "string" && input.title ? input.title : "";
        const list = others.join(", ");
        if (renamed && list) return `The title becomes “${renamed}”, and the item's ${list} change.`;
        if (renamed) return `The title becomes “${renamed}”.`;
        return list ? `Changes the item's ${list}.` : "";
      }
      case "update_form": {
        const parts = [];
        if (Array.isArray(input.addQuestions) && input.addQuestions.length) parts.push(`adds ${asstCount(input.addQuestions.length, "question", "questions")}`);
        if (Array.isArray(input.removeQuestions) && input.removeQuestions.length) parts.push(`removes ${input.removeQuestions.slice(0, 4).join(", ")}`);
        if (Array.isArray(input.changeQuestions) && input.changeQuestions.length) parts.push(`changes ${input.changeQuestions.slice(0, 4).map(q => (q && q.name) || "?").join(", ")}`);
        if (input.model) parts.push("replaces the whole form");
        return parts.length ? `The form ${parts.join("; ")}. A published form changes only when it is published again.` : "";
      }
      case "update_web_map": {
        const parts = [];
        const add = Array.isArray(input.addLayers) ? input.addLayers : [];
        if (add.length) parts.push(`adds ${add.slice(0, 3).join(", ")}${add.length > 3 ? ", …" : ""}`);
        if (input.layer && input.remove) parts.push(`removes the layer “${input.layer}”`);
        else if (input.layer) {
          const words = { position: "position", visible: "visibility", opacity: "opacity", layerTitle: "title", filter: "filter",
            renderer: "style", popupInfo: "pop-up", labelingInfo: "labels" };
          const what = Object.keys(words).filter(k => input[k] !== undefined).map(k => words[k]);
          parts.push(what.length ? `changes the ${what.join(", ")} of the layer “${input.layer}”` : `changes the layer “${input.layer}”`);
        }
        if (input.basemap) parts.push(`sets the basemap to ${input.basemap}`);
        if (input.document) parts.push("replaces the whole map");
        return parts.length ? `The web map ${parts.join("; ")}.` : "";
      }
      case "create_dashboard":
        return `A private dashboard${title ? ` ${title}` : ""}${input.document ? "" : ", empty"}.`;
      case "run_gp_task": {
        const task = String(input.task || "").replace(/([a-z])([A-Z])/g, "$1 $2");
        const service = String(input.service || "");
        // A new layer only when the call names one: without outputName the server returns the result as a feature
        // collection, as ArcGIS's analysis does (ADR-222 condition 4), and the card said "saved" over a run that saved
        // nothing (real model on dev, 2026-12-26).
        const analysis = /SpatialAnalysisTools|RasterAnalysisTools/.test(service);
        const named = !!(input.parameters && typeof input.parameters === "object" && input.parameters.outputName);
        // What it runs on and with what values, in words: the card is where the person decides (ux review 2026-12-12:
        // "Create Buffers" said neither the distance nor the input).
        const params = input.parameters && typeof input.parameters === "object" ? Object.entries(input.parameters).slice(0, 6) : [];
        const said = params.map(([k, v]) => `${asstParamName(k)}: ${asstParamWords(v)}`);
        return `${task || "A task"}${service ? ` from ${service}` : ""}${said.length ? `, with ${said.join("; ")}` : ""}.`
          + `${analysis ? (named ? " Its result is saved as a new layer of yours." : " Its result comes back in the answer and is not saved.") : ""}`;
      }
      default:
        return "";
    }
  }

  /** The steps that can be undone (AssistantUndo.Undoable, ADR-348 §7). */
  const ASST_UNDOABLE = new Set(["update_item", "update_web_map", "update_form", "update_dashboard", "create_form", "create_web_map", "create_dashboard", "run_gp_task", "gp_job_status"]);

  /** Whether a step offers Undo: one that worked, of a tool that can be undone, not undone already. */
  const asstUndoable = (item, undone) =>
    !!item && item.kind === "used" && ASST_UNDOABLE.has(item.name) && !(undone || []).includes(item.id)
    && (item.name !== "run_gp_task" && item.name !== "gp_job_status" || /"itemId"/.test(String(item.result || "").replace(/\\"/g, "\"")));

  /** The name of what a step made: an analysis's layer from its address, or the title it was given. */
  function asstMadeName(item) {
    const text = String((item && item.result) || "").replace(/\\\//g, "/");
    const at = /\/rest\/services\/(?:[^/"\s]+\/)?([^/"\s]+)\/(?:FeatureServer|MapServer|ImageServer)/.exec(text);
    if (at) return at[1];
    const title = item && item.input && typeof item.input.title === "string" ? item.input.title : "";
    return title ? `“${title}”` : null;
  }

  /** What Undo's accessible name says it will do: name the thing (ux review 2026-12-12). */
  function asstUndoLabel(item) {
    const made = asstMadeName(item);
    if (/^update_/.test(item.name)) return `Undo: put back ${made || "what was changed"}`;
    return made ? `Undo: remove ${made}` : `Undo: ${asstStepWords(item)}`;
  }

  /** What an undone step says it became: a made thing went to the recycle bin (ADR-203), a changed one was put back. */
  const asstUndoneWords = item =>
    item && /^update_/.test(item.name) ? "Undone: put back as it was" : "Undone: in the recycle bin";

  /**
   * A message with what happened since the last one before it: what the user undid, so the model does not build on what
   * is gone, and what they attached (an object {said}), so it knows the layer is there to use.
   */
  const asstWithNotes = (message, notes) =>
    notes && notes.length ? `${notes.map(n => n && typeof n === "object" ? `(${n.said})` : `(Since your last answer I undid: ${n}.)`).join("\n")}\n${message}` : message;

  /** A note as the log shows it, in the second person: the model reads "I", the person reads "you". */
  function asstNoteWords(note) {
    if (note && typeof note === "object") {
      // The address is for the model; the person reads the layer's name (ux review 2026-12-12).
      return String(note.said || "").replace(/^I attached /, "You attached ").replace(/private to me/, "private to you")
        .replace(/ \(\/rest\/services\/[^)]*\)/, "");
    }
    return `You undid: ${note}. The assistant is told with your next message.`;
  }

  /** The lines asstWithNotes put before a message, taken off it and said as the log says them. */
  function asstSplitNotes(text) {
    const lines = String(text || "").split("\n");
    const notes = [];
    while (lines.length > 1) {
      const undid = /^\(Since your last answer I undid: (.*)\.\)$/.exec(lines[0]);
      const attached = /^\((I attached .*)\)$/.exec(lines[0]);
      if (undid) notes.push(`You undid: ${undid[1]}.`);
      else if (attached) notes.push(asstNoteWords({ said: attached[1] }));
      else break;
      lines.shift();
    }
    return { notes, text: lines.join("\n") };
  }

  /** The files the panel attaches and publishes (ADR-348 §5.9): the two the owner named. */
  const ASST_ATTACH = /\.(csv|geojson|json)$/i;

  /** A service name from a file's name, as the import takes one: lower case, letters, digits and underscores. */
  function asstAttachName(fileName) {
    let name = String(fileName || "").replace(/\.[^.]*$/, "").replace(/\u0131/g, "i").normalize("NFKD")
      .replace(/[\u0300-\u036f]/g, "").toLowerCase().replace(/[^a-z0-9_]+/g, "_").replace(/^_+|_+$/g, "").slice(0, 50);
    if (!/^[a-z]/.test(name)) name = `data_${name}`.replace(/_+$/, "");
    return name;
  }

  /** What the next message tells the model about a published file: the layer's address and that it is private. */
  function asstAttachNote(fileName, created, sharing) {
    const address = String((created && created.services && created.services.feature) || "");
    const at = /\/rest\/services\/(.+?)\/FeatureServer/.exec(address);
    const where = at ? `the hosted layer ${at[1]} (${address})` : "a hosted layer";
    const fields = Array.isArray(created && created.fields) ? created.fields.map(f => f && f.name).filter(Boolean).slice(0, 30) : [];
    return `I attached ${fileName}; it is published as ${where}, ${sharing === "private" ? "private to me" : `shared with ${sharing}`}`
      + `${fields.length ? `, with the fields ${fields.join(", ")}` : ""}.`;
  }

  /** What the status line says after a file is published: the layer's own name, which may carry _2. */
  function asstAttachedWords(fileName, created) {
    const at = /\/rest\/services\/(?:[^/]+\/)?([^/]+)\/FeatureServer/.exec(String((created && created.services && created.services.feature) || ""));
    return `${fileName} is published as ${at ? at[1] : "a layer"}, private to you. The assistant is told about it when you send your next message.`;
  }

  /** What the status line says after a turn. */
  function asstStatusWords(status, pendingCount) {
    switch (status) {
      case "waiting":
        return pendingCount === 1 ? "A change is waiting for your answer." : `${pendingCount} changes are waiting for your answer.`;
      case "limit": return "The assistant stopped after many steps. Write “go on” to let it continue.";
      case "length": return "The answer was cut off at its length limit.";
      case "refused": return "The assistant declined to answer.";
      case "empty": return "The model sent back an empty answer. Ask again, or choose another model in the assistant settings.";
      default: return "";
    }
  }

  /** A date the server gave as an instant, as a person reads it, in UTC because the budget resets in UTC. */
  function asstResetWords(instant) {
    const at = new Date(instant);
    if (Number.isNaN(at.getTime())) return "the first of next month (UTC)";
    return `${at.toLocaleDateString("en-GB", { timeZone: "UTC", day: "numeric", month: "long", year: "numeric" })} (UTC)`;
  }

  /**
   * What the panel says of the monthly token budget (ADR-348 §6): nothing until 80% of the tighter limit is used, then how
   * much and when it resets; at the limit, that it is paused. The words carry the state, never a colour alone.
   */
  function asstBudgetNotice(budget) {
    if (!budget || !(Number(budget.limit) > 0)) return null;
    const used = Number(budget.used) || 0;
    const limit = Number(budget.limit);
    const number = n => n.toLocaleString("en-US");
    const whose = budget.scope === "organization" ? "Your organization's monthly assistant budget" : "Your monthly assistant allowance";
    const resets = asstResetWords(budget.resets);
    if (used >= limit) {
      return { spent: true, text: `Paused: ${whose.charAt(0).toLowerCase()}${whose.slice(1)} is used up (${number(used)} of ${number(limit)} tokens). It resumes on ${resets}.` };
    }
    const percent = Math.floor((used / limit) * 100);
    return percent >= 80
      ? { spent: false, text: `${whose} is ${percent}% used (${number(used)} of ${number(limit)} tokens). It resets on ${resets}.` }
      : null;
  }

  /** Whether every waiting change has an answer, so the turn can go on. */
  const asstAllDecided = (pending, decisions) =>
    Array.isArray(pending) && pending.length > 0 && pending.every(p => Object.prototype.hasOwnProperty.call(decisions || {}, p.id));

  /** The body of a turn: the conversation, the new message or the answers, and the screen the user has open. */
  function asstTurnBody(state, message, decisions, confirm, context, place) {
    const body = { conversation: state.conversation || [], confirm: !!confirm };
    if (message) body.message = message;
    if (decisions) { body.decisions = decisions; body.partial = state.partial || []; }
    if (context && typeof context === "object" && Object.keys(context).length) body.context = context;
    if (place && place !== "chat") body.place = place;
    return body;
  }

  /**
   * Studio's screen as the assistant is told it: the page's title and what its address names — an item, a map, a
   * service, a group — so "this layer" means the one open (ADR-348 §2).
   */
  function asstStudioContext(hash, title) {
    const context = { screen: String(title || "").replace(/\s*[·|—-]\s*Graticula.*$/, "") || null };
    // The address is a path since 2026-10-17 (/studio/item/…); a hash (#/item/…) is what it was, and is still read.
    const route = String(hash || "").replace(/^\/(studio|server|system)\//, "#/").replace(/^\/(studio|server|system)\/?$/, "");
    const named = route.match(/^#\/(item|map|service|group|toolbox)\/(.+?)(\/design)?$/);
    if (named) {
      const value = named[2].split("/").map(part => { try { return decodeURIComponent(part); } catch { return part; } }).join("/");
      context[named[1]] = value;
      if (named[3]) context.designing = true;
    } else if (route) {
      context.page = route.replace(/^#\//, "") || "home";
    }
    return context;
  }

  /** What the empty panel offers to ask, for the place and what is open. */
  function asstSuggestions(place, context) {
    const c = context || {};
    if (place === "map") {
      const marked = c.marked ? (c.marked.type === "point" ? "the point I marked" : "the shape I drew") : null;
      return [
        marked ? `Buffer ${marked} by 500 meters` : "Mark a point on the map, then ask me to buffer it",
        "Which layers are on this map, and how many features are in view?",
        c.selection && c.selection.length ? "Summarize the features I selected" : "Show only the features that match a condition I describe",
        "Intersect two of these layers and add the result to the map",
      ];
    }
    if (c.item || c.service) {
      return [
        "Summarize what this is and what its fields hold",
        "Make a field form that writes to this layer",
        "Make a web map with this layer",
        "Suggest a better title, summary and tags",
      ];
    }
    // No layer named: a suggestion that names one the member does not have fails on its first word (ux review 2026-12-12).
    return [
      "Which of my layers were changed this week?",
      "List my layers and what each holds",
      "Make a field form for one of my layers",
      "Make a web map of my layers",
    ];
  }

  /** The tool answers that arrived in this turn: those after the conversation's length before it. */
  function asstNewResults(before, after) {
    const calls = new Map();
    const fresh = [];
    (after || []).forEach((entry, i) => {
      if (entry && entry.role === "assistant") for (const call of entry.calls || []) calls.set(call.id, call);
      if (i < (before || []).length || !entry || entry.role !== "tool") return;
      for (const result of entry.results || []) {
        if (result && !result.isError && calls.has(result.id)) fresh.push({ call: calls.get(result.id), text: result.text });
      }
    });
    return fresh;
  }

  // ------------------------------------------------------------------ results as a table or a chart (ADR-348 §5.9)

  /** The most rows and columns a step's table shows; the model has the whole answer, the table is for reading. */
  const ASST_TABLE_ROWS = 50;
  const ASST_TABLE_COLUMNS = 8;
  const ASST_CHART_BARS = 20;

  const ASST_NUMBER_TYPES = new Set(["esriFieldTypeInteger", "esriFieldTypeSmallInteger", "esriFieldTypeDouble",
    "esriFieldTypeSingle", "esriFieldTypeBigInteger", "esriFieldTypeOID"]);

  /** Columns that name a row rather than count something: their numbers are written without grouping. */
  const asstIsIdColumn = (name, type) =>
    type === "esriFieldTypeOID" || type === "esriFieldTypeGlobalID" || type === "esriFieldTypeGUID"
    || /^(objectid|oid|fid|globalid|gid|id)$/i.test(String(name || ""));

  /**
   * A cell as text: dates as days, numbers grouped from five digits on (1234 stays 1234, 12,345 is grouped), ids not
   * grouped, nothing as an empty cell.
   */
  function asstCell(value, type, name) {
    if (value === null || value === undefined) return "";
    if (typeof value === "number" && asstIsIdColumn(name, type)) return String(value);
    if (type === "esriFieldTypeDate" && typeof value === "number") {
      const d = new Date(value);
      return Number.isNaN(d.getTime()) ? String(value) : d.toISOString().slice(0, d.getUTCHours() || d.getUTCMinutes() ? 16 : 10).replace("T", " ");
    }
    if (typeof value === "number") return value.toLocaleString("en-US", { maximumFractionDigits: 6, useGrouping: "min2" });
    if (typeof value === "object") return JSON.stringify(value);
    return String(value);
  }

  /**
   * A step's answer as a table, when it is one: query_features with features. Columns are the answer's fields, without
   * the shape's own, at most eight; rows at most fifty. A chart is offered when the answer is a short list of groups —
   * one text column and a number beside it, which is what statistics grouped by a field answer — and never for rows that
   * are features (they have an object id), where a bar per feature says nothing a table does not.
   * Returns null when the answer is not a table (another tool, a failure, a count, an answer cut by the ceiling).
   */
  function asstResultTable(item) {
    if (!item || item.kind !== "used" || item.name !== "query_features" || typeof item.result !== "string") return null;
    let answer;
    // The conversation keeps an answer behind the server's label (McpServer.DataLabel): the JSON starts at its first brace.
    const at = item.result.indexOf("{");
    try { answer = JSON.parse(at < 0 ? item.result : item.result.slice(at)); } catch { return null; }
    const features = answer && Array.isArray(answer.features) ? answer.features : [];
    if (!features.length) return null;
    const declared = Array.isArray(answer.fields) ? answer.fields.filter(f => f && f.name) : [];
    const firstRow = (features[0] && features[0].attributes) || {};
    const fields = (declared.length ? declared : Object.keys(firstRow).map(name => ({ name })))
      .filter(f => !/^(shape|shape_(area|length)|shape__(area|length))$/i.test(f.name));
    if (!fields.length) return null;
    const numberOf = c => (c.type ? ASST_NUMBER_TYPES.has(c.type) && c.type !== "esriFieldTypeOID"
      : features.every(f => typeof ((f && f.attributes) || {})[c.name] === "number")) && !asstIsIdColumn(c.name, c.type);
    const columns = fields.slice(0, ASST_TABLE_COLUMNS).map(f => ({ name: f.name, label: f.alias || f.name, type: f.type || null }));
    for (const c of columns) c.numeric = numberOf(c);
    const service = item.input && typeof item.input === "object" && typeof item.input.service === "string" ? item.input.service : null;
    const table = {
      columns, rows: [], total: features.length, hiddenColumns: Math.max(0, fields.length - columns.length),
      more: !!answer.exceededTransferLimit, chart: null, service,
    };

    let ordered = features;
    const isFeatureRows = !!answer.objectIdFieldName && fields.some(f => f.name === answer.objectIdFieldName);
    if (!isFeatureRows && features.length >= 2 && features.length <= ASST_CHART_BARS) {
      const label = columns.find(c => !c.numeric);
      const value = columns.find(c => c.numeric);
      if (label && value) {
        const valueOf = f => Number(((f && f.attributes) || {})[value.name]);
        const usable = features.filter(f => Number.isFinite(valueOf(f)));
        if (usable.length >= 2 && usable.every(f => valueOf(f) >= 0)) {
          // The table is in the chart's order, largest first, so the two read the same way down (ux review 2026-12-12).
          ordered = [...features].sort((a, b) => (Number.isFinite(valueOf(b)) ? valueOf(b) : -1) - (Number.isFinite(valueOf(a)) ? valueOf(a) : -1));
          table.chart = {
            by: label.label, of: value.label,
            bars: ordered.filter(f => Number.isFinite(valueOf(f)))
              .map(f => ({ label: asstCell(f.attributes[label.name], label.type, label.name) || "(none)", value: valueOf(f) })),
          };
        }
      }
    }
    table.rows = ordered.slice(0, ASST_TABLE_ROWS).map(f => columns.map(c => asstCell(((f && f.attributes) || {})[c.name], c.type, c.name)));
    return table;
  }

  /** The words on a result's summary line. */
  function asstResultWords(table) {
    const n = table.total;
    const shown = Math.min(n, ASST_TABLE_ROWS);
    return `${n === 1 ? "1 result" : `${n.toLocaleString("en-US")} results`}${table.more ? " (more matched)" : ""}`
      + (shown < n ? `, first ${shown} shown` : "")
      + (table.chart ? " as a table and a chart" : " as a table");
  }

  const pure = {
    asstResultTable, asstResultWords, asstCell, asstSplitNotes, asstNoteWords, asstUndoneWords, asstMadeName, asstUndoLabel, asstParamWords,
    asstToolWords, asstProviderWords, asstValueWords, asstInputLines, asstLinkParts, asstItems, asstStepWords, asstChangeSummary,
    asstAttachName, asstAttachNote, asstAttachedWords, asstMadeChanges, asstMarkParts, asstModelLabel, asstStatusWords, asstNewlySaid, asstAllDecided, asstResetWords, asstBudgetNotice, asstTurnBody, asstStudioContext, asstSuggestions, asstNewResults, asstUndoable, asstWithNotes, ASST_DECLINED,
  };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  const $ = id => document.getElementById(id);
  /** Studio's panel or Map Viewer's: the page says which (ADR-348 §3). */
  const asstPlace = () => document.documentElement.dataset.asstPlace || "chat";
  /** Each place keeps its own conversation: a map's is about that map. */
  const asstKey = () => (asstPlace() === "chat" ? ASST_KEY : `${ASST_KEY}-${asstPlace()}`);
  /** The screen, from the page when it says (Map Viewer), or from Studio's address. */
  function asstContext() {
    try {
      if (typeof root.asstContext === "function") return root.asstContext() || {};
    } catch { /* a page whose account of itself fails sends none */ }
    return asstStudioContext(location.hash.startsWith("#/") ? location.hash : location.pathname, document.title);
  }
  let asstState = { conversation: [], pending: [], partial: [], undone: [], notes: [] };
  let asstDecisions = {};
  let asstBusy = false;
  let asstOpener = null;
  /** Whether this month's budget is used up, so that sending is off until it resets. */
  let asstSpent = false;

  /** Says the budget when 80% of it is used, and turns sending off when all of it is. */
  function asstDrawBudget(budget) {
    const notice = asstBudgetNotice(budget);
    const line = $("asstBudget");
    asstSpent = !!(notice && notice.spent);
    if (line) {
      line.hidden = !notice;
      // Written only when it changes: the line is a live region, and the same words again are said again.
      const words = notice ? notice.text : "";
      if (line.textContent !== words) line.textContent = words;
      line.classList.toggle("asstspent", asstSpent);
    }
    // Not `disabled` on the field: a disabled field cannot be reached, and the reason is in the line it is described by.
    $("asstInput")?.toggleAttribute("readonly", asstSpent);
    const send = $("asstSend");
    if (send) { send.disabled = asstSpent; }
  }

  /** Reads the budget again, after a turn has spent from it. */
  async function asstBudgetRefresh() {
    try {
      const answer = await root.api("/content/assistant");
      if (answer) asstDrawBudget(answer.budget);
    } catch { /* the next turn says it if it is spent */ }
  }

  function asstRead() {
    try {
      const kept = JSON.parse(sessionStorage.getItem(asstKey()) || "null");
      if (kept && Array.isArray(kept.conversation)) {
        asstState = { conversation: kept.conversation, pending: kept.pending || [], partial: kept.partial || [], undone: kept.undone || [], notes: kept.notes || [] };
      }
    } catch { /* a conversation that does not parse is not kept */ }
  }

  function asstKeep() {
    try { sessionStorage.setItem(asstKey(), JSON.stringify(asstState)); } catch { /* full: the conversation still works */ }
  }

  const asstConfirming = () => document.getElementById("asstAsk")?.checked !== false;

  /** A line in the live region, emptied first so the same sentence twice is said twice. */
  let asstSayTimer = 0;
  /** How many of the log's sayable items have been said (asstNewlySaid); null until the first draw. */
  let asstSpoken = null;
  let asstSaidTimer = 0;
  function asstSay(message, bad = false) {
    const line = $("asstStatus");
    if (!line) return;
    // A later sentence replaces an earlier one still waiting to be written, not the other way round.
    clearTimeout(asstSayTimer);
    line.textContent = "";
    line.classList.toggle("bad-inline", !!bad);
    if (message) asstSayTimer = setTimeout(() => { if ($("asstStatus") === line) line.textContent = message; }, 30);
  }

  function asstText(element, text, marked = false) {
    for (const part of marked ? asstMarkParts(text) : asstLinkParts(text)) {
      let node;
      if (part.href) {
        node = document.createElement("a");
        node.href = part.href;
        node.textContent = part.text;
        if (!part.href.startsWith(location.origin)) { node.target = "_blank"; node.rel = "noopener"; }
      } else if (part.code) {
        node = document.createElement("code");
        node.textContent = part.text;
      } else {
        node = document.createTextNode(part.text);
      }
      if (part.strong) { const strong = document.createElement("strong"); strong.append(node); node = strong; }
      element.append(node);
    }
  }

  /**
   * A query's answer drawn under its step: a closed <details> holding a table, and a bar chart above it when the answer
   * is a short list of groups. The bars are drawn in CSS with their numbers written beside them, and the table below
   * says the same numbers, so nothing is said by length alone. In Map Viewer, root.asstShowResult may also highlight
   * the rows on the map (it is the map's to define).
   */
  function asstResultElement(table, item, open) {
    const box = document.createElement("details");
    box.className = "asstresult";
    box.open = !!open;
    const summary = document.createElement("summary");
    summary.textContent = asstResultWords(table);
    box.append(summary);

    if (table.chart) {
      const chart = document.createElement("figure");
      chart.className = "asstchart";
      const caption = document.createElement("figcaption");
      caption.textContent = `${table.chart.of} by ${table.chart.by}`;
      chart.append(caption);
      const most = Math.max(...table.chart.bars.map(b => b.value)) || 1;
      const list = document.createElement("ul");
      list.className = "asstbars";
      for (const bar of table.chart.bars) {
        const li = document.createElement("li");
        const name = document.createElement("span");
        name.className = "asstbarname";
        name.textContent = bar.label;
        name.title = bar.label;
        const track = document.createElement("span");
        track.className = "asstbartrack";
        track.setAttribute("aria-hidden", "true");
        const fill = document.createElement("span");
        fill.className = "asstbarfill";
        fill.style.width = `${Math.max(1, Math.round((bar.value / most) * 100))}%`;
        track.append(fill);
        const value = document.createElement("span");
        value.className = "asstbarvalue";
        value.textContent = asstCell(bar.value);
        li.append(name, track, value);
        list.append(li);
      }
      chart.append(list);
      box.append(chart);
    }

    const scroll = document.createElement("div");
    scroll.className = "asstresulttable";
    scroll.tabIndex = 0;
    scroll.setAttribute("role", "region");
    scroll.setAttribute("aria-label", `Results of: ${asstStepWords(item)}${table.service ? ` in ${table.service}` : ""}`);
    const grid = document.createElement("table");
    const head = document.createElement("thead");
    const headRow = document.createElement("tr");
    for (const c of table.columns) {
      const th = document.createElement("th");
      th.scope = "col";
      th.textContent = c.label;
      if (c.numeric) th.className = "num";
      headRow.append(th);
    }
    head.append(headRow);
    const body = document.createElement("tbody");
    for (const row of table.rows) {
      const tr = document.createElement("tr");
      row.forEach((cell, i) => {
        const td = document.createElement("td");
        td.textContent = cell;
        if (table.columns[i] && table.columns[i].numeric) td.className = "num";
        tr.append(td);
      });
      body.append(tr);
    }
    grid.append(head, body);
    scroll.append(grid);
    box.append(scroll);
    if (table.hiddenColumns) {
      const note = document.createElement("p");
      note.className = "hint";
      note.textContent = `${table.hiddenColumns} more ${table.hiddenColumns === 1 ? "field is" : "fields are"} not shown. Ask for the fields you need.`;
      box.append(note);
    }
    // Offered only where the page can show this answer: a count has no features (ux review 2026-12-12).
    if (typeof root.asstShowResult === "function" && (typeof root.asstCanShow !== "function" || root.asstCanShow(item))) {
      const show = document.createElement("button");
      show.type = "button";
      show.className = "asstundo";
      show.textContent = "Show on the map";
      show.addEventListener("click", () => root.asstShowResult(item));
      box.append(show);
    }
    return box;
  }

  function asstDraw(extraUserText) {
    const log = $("asstLog");
    if (!log) return;
    log.replaceChildren();
    const items = asstItems(asstState.conversation);
    if (extraUserText) {
      // The message being sent: its notes are shown as notes now, not after the answer.
      const { notes, text } = asstSplitNotes(extraUserText);
      for (const note of notes) items.push({ kind: "note", text: note });
      if (text) items.push({ kind: "user", text });
    } else {
      // Notes not sent yet (an undo, an attached file) are in the log as soon as they happen.
      for (const note of asstState.notes || []) items.push({ kind: "note", text: asstNoteWords(note), waiting: true });
    }
    if (items.length === 0) {
      const empty = document.createElement("p");
      empty.className = "asstempty";
      // The panel's tools say what they do in their own names; the invitation says only what to ask (owner, 2026-12-13).
      empty.textContent = asstPlace() === "map"
        ? "Ask about this map, or for analysis on it. Mark a point or a shape below to say “here”."
        : "Ask for something to be made or found.";
      log.append(empty);
      const ideas = document.createElement("ul");
      ideas.className = "asstideas";
      ideas.setAttribute("aria-label", "Suggestions");
      for (const idea of asstSuggestions(asstPlace(), asstContext())) {
        const li = document.createElement("li");
        const button = document.createElement("button");
        button.type = "button";
        button.className = "asstidea";
        button.dataset.asstIdea = idea;
        button.textContent = idea;
        li.append(button);
        ideas.append(li);
      }
      log.append(ideas);
    }
    // A result is open when it is short, or when it is the last one: the answer just given is the one being read.
    let lastResult = -1;
    items.forEach((item, i) => { if (item.kind === "used" && item.name === "query_features") lastResult = i; });
    // A reply after a step that was undone says what is no longer true of it (ux review 2026-12-12).
    let undoneBefore = false;
    const nodes = [];
    items.forEach((item, i) => {
      if (item.kind === "used" && (asstState.undone || []).includes(item.id)) undoneBefore = true;
      if (item.kind === "user") undoneBefore = false;
      if (item.kind === "user" || item.kind === "model" || item.kind === "note") {
        const p = document.createElement("p");
        p.className = item.kind === "user" ? "asstmsg asstyou" : item.kind === "model" ? "asstmsg asstit" : "asstnoteitem";
        if (item.kind !== "note") {
          const who = document.createElement("span");
          who.className = "sr-only";
          who.textContent = item.kind === "user" ? "You: " : "Assistant: ";
          p.append(who);
        }
        asstText(p, item.text, item.kind === "model");
        if (item.kind === "model" && undoneBefore) {
          const later = document.createElement("span");
          later.className = "asstlater";
          later.textContent = "You have since undone what this says was done.";
          p.append(document.createElement("br"), later);
        }
        log.append(p);
        nodes[i] = p;
        return;
      }
      // A step is a row: what it did (with what it ran, for whoever wants to check), then Undo or what Undo did.
      const row = document.createElement("div");
      const undone = (asstState.undone || []).includes(item.id);
      row.className = `asststep asst-${item.kind}${undone ? " asst-undone" : ""}`;
      const what = document.createElement("div");
      what.className = "asststepwhat";
      const lines = asstInputLines(item.input);
      if (lines.length) {
        // ADR-348 §2, as Felt shows its SQL: the filter, the distance, the layers.
        const more = document.createElement("details");
        const label = document.createElement("summary");
        label.textContent = asstStepWords(item);
        more.append(label);
        const dl = document.createElement("dl");
        for (const [name, value] of lines) {
          const dt = document.createElement("dt");
          dt.textContent = name;
          const dd = document.createElement("dd");
          dd.textContent = value;
          dl.append(dt, dd);
        }
        more.append(dl);
        what.append(more);
      } else {
        const label = document.createElement("span");
        label.className = "asststeplabel";
        label.textContent = asstStepWords(item);
        what.append(label);
      }
      row.append(what);
      if (undone) {
        const mark = document.createElement("span");
        mark.className = "asstundone";
        mark.textContent = asstUndoneWords(item);
        row.append(mark);
      } else if (asstUndoable(item, asstState.undone)) {
        const undo = document.createElement("button");
        undo.type = "button";
        undo.className = "asstundo";
        undo.dataset.asstUndo = item.id;
        undo.textContent = "Undo";
        undo.setAttribute("aria-label", asstUndoLabel(item));
        row.append(undo);
      }
      log.append(row);
      nodes[i] = what.querySelector("summary") || what;
      const table = item.kind === "used" ? asstResultTable(item) : null;
      if (table) log.append(asstResultElement(table, item, i === lastResult || table.rows.length <= 10));
    });
    // An empty log stays at its top, where the suggestions begin.
    // The card first: hiding or showing it changes the log's height, and the end is measured after that (ux review
    // 2026-12-12: the outcome and its Undo were left below the fold).
    asstDrawPending();
    // The log itself is not live (aria-live="off"): what is new is said once, here, and the rest is not read again.
    const said = asstNewlySaid(items, asstSpoken);
    asstSpoken = said.spoken;
    const words = said.fresh.map(i => (nodes[i] ? nodes[i].textContent.replace(/\s+/g, " ").trim() : "")).filter(Boolean).join(" ");
    const line = $("asstSaid");
    if (line && words) {
      clearTimeout(asstSaidTimer);
      line.textContent = "";
      asstSaidTimer = setTimeout(() => { line.textContent = words; }, 30);
    }
    if (items.length) {
      log.scrollTop = log.scrollHeight;
      requestAnimationFrame(() => { log.scrollTop = log.scrollHeight; });
    }
  }

  function asstDrawPending() {
    const box = $("asstPending");
    if (!box) return;
    box.replaceChildren();
    const pending = asstState.pending || [];
    box.hidden = pending.length === 0;
    if (pending.length === 0) return;
    const head = document.createElement("h3");
    head.id = "asstPendingHead";
    head.textContent = pending.length === 1 ? "Make this change?" : "Make these changes?";
    box.append(head);
    for (const change of pending) {
      const card = document.createElement("div");
      card.className = "asstchange";
      const title = document.createElement("p");
      title.className = "asstchangetitle";
      title.textContent = ASST_CHANGE[change.name] || change.title || asstToolWords(change.name);
      card.append(title);
      const summary = asstChangeSummary(change);
      if (summary) {
        const said = document.createElement("p");
        said.className = "asstchangesays";
        said.textContent = summary;
        card.append(said);
      }
      const lines = asstInputLines(change.input);
      if (lines.length) {
        const more = document.createElement("details");
        const label = document.createElement("summary");
        label.textContent = "Details";
        more.append(label);
        const dl = document.createElement("dl");
        for (const [label, value] of lines) {
          const dt = document.createElement("dt");
          dt.textContent = label;
          const dd = document.createElement("dd");
          dd.textContent = value;
          dl.append(dt, dd);
        }
        more.append(dl);
        card.append(more);
      }
      const row = document.createElement("div");
      row.className = "asstchoices";
      const decided = asstDecisions[change.id];
      for (const [make, words] of [[true, "Approve"], [false, "Decline"]]) {
        const button = document.createElement("button");
        button.type = "button";
        button.textContent = words;
        button.className = make ? "primary" : "";
        button.dataset.asstDecide = change.id;
        button.dataset.asstMake = String(make);
        button.setAttribute("aria-pressed", String(decided === make));
        button.setAttribute("aria-label", `${words}: ${title.textContent}`);
        row.append(button);
      }
      card.append(row);
      box.append(card);
    }
  }

  async function asstTurn(message, decisions) {
    if (asstBusy) return;
    if (message && asstSpent) { asstSay($("asstBudget")?.textContent || "This month's assistant budget is used up.", true); return; }
    asstBusy = true;
    $("asstPanel")?.setAttribute("aria-busy", "true");
    $("asstSend")?.setAttribute("aria-disabled", "true");
    if (message) asstDraw(message);
    asstSay("Working…");
    try {
      const answer = await root.api("/content/assistant/turn", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(asstTurnBody(asstState, message ? asstWithNotes(message, asstState.notes) : message, decisions, asstConfirming(), asstContext(), asstPlace())),
      });
      const before = asstState.conversation;
      asstState = {
        conversation: answer.conversation || [], pending: answer.pending || [], partial: answer.partial || [],
        undone: asstState.undone || [], notes: message ? [] : asstState.notes || [],
      };
      if (typeof root.asstAfterTurn === "function") {
        try { root.asstAfterTurn(asstNewResults(before, asstState.conversation)); } catch { /* the page's own step; the turn stands */ }
      }
      asstDecisions = {};
      asstKeep();
      asstDraw();
      if (asstMadeChanges(before, asstState.conversation)) asstContentChanged();
      asstSay(asstStatusWords(answer.status, asstState.pending.length));
      if (asstState.pending.length) {
        document.querySelector("#asstPending button[data-asst-decide]")?.focus();
      } else {
        // The card or the Send that held the focus is gone or done; the message box is where the conversation goes on.
        $("asstInput")?.focus();
      }
    } catch (e) {
      asstDraw();
      if (message && $("asstInput") && !$("asstInput").value) $("asstInput").value = message;
      const own = e && Array.isArray(e.details) && e.details.length ? ` (${e.details[0]})` : "";
      asstSay(e && e.message ? e.message + own : "The assistant could not be reached. Try again.", true);
      if (e && e.status === 429) asstBudgetRefresh();
      // The redraw replaced the button that had the focus (ux re-check 2026-12-12): give it back to the decision, or to
      // the message box.
      const back = document.querySelector('#asstPending button[aria-pressed="true"]')
        || document.querySelector("#asstPending button[data-asst-decide]");
      (back || $("asstInput"))?.focus();
    } finally {
      asstBusy = false;
      $("asstPanel")?.removeAttribute("aria-busy");
      $("asstSend")?.removeAttribute("aria-disabled");
    }
    asstBudgetRefresh();
  }

  /** Undoes one step through the server, marks it, and keeps a note the next message carries to the model. */
  async function asstUndo(id) {
    const item = asstItems(asstState.conversation).find(i => i.id === id);
    if (!item || !asstUndoable(item, asstState.undone)) return;
    asstBusy = true;
    $("asstPanel")?.setAttribute("aria-busy", "true");
    asstSay("Undoing…");
    try {
      const answer = await root.api("/content/assistant/undo", {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ name: item.name, result: item.result }),
      });
      asstState.undone = [...(asstState.undone || []), id];
      asstState.notes = [...(asstState.notes || []), asstStepWords(item)];
      asstKeep();
      asstDraw();
      asstSay(`Undone: ${asstMadeName(item) || asstStepWords(item)}. ${answer && answer.said ? answer.said : ""}`.trim());
      if (typeof root.asstAfterUndo === "function") { try { root.asstAfterUndo(item); } catch { /* the page's own step */ } }
      asstContentChanged();
      $("asstInput")?.focus();
    } catch (e) {
      asstSay(e && e.message ? e.message : "It could not be undone. Try again.", true);
      document.querySelector(`button[data-asst-undo="${CSS.escape(id)}"]`)?.focus();
    } finally {
      asstBusy = false;
      $("asstPanel")?.removeAttribute("aria-busy");
    }
  }

  function asstOpen(opener) {
    const panel = $("asstPanel");
    if (!panel) return;
    asstOpener = opener || null;
    panel.hidden = false;
    document.documentElement.dataset.assistant = "open";
    for (const id of ["asstOpen", "barAssistant"]) $(id)?.setAttribute("aria-expanded", "true");
    asstDraw();
    // A page may say where the focus goes on opening: a phone's sheet would scroll and raise the keyboard for the box.
    const first = typeof root.asstOpenFocus === "function" ? root.asstOpenFocus() : null;
    (first || $("asstInput"))?.focus();
  }

  /** Closes the panel and, unless the page is closing it for something else (`keepFocus`), gives the focus back to what opened it. */
  function asstClose(keepFocus) {
    const panel = $("asstPanel");
    if (!panel || panel.hidden) return;
    panel.hidden = true;
    delete document.documentElement.dataset.assistant;
    for (const id of ["asstOpen", "barAssistant"]) $(id)?.setAttribute("aria-expanded", "false");
    if (keepFocus === true) return;
    (asstOpener && asstOpener.isConnected && !asstOpener.closest("[hidden]") ? asstOpener : $("asstOpen"))?.focus();
  }

  /** Asks the server whether this member has an assistant, and shows or hides the two buttons that open it. */
  async function asstLoad() {
    let answer = null;
    try { answer = await root.api("/content/assistant"); } catch { answer = null; }
    const available = !!(answer && (answer.places ? answer.places[asstPlace()] : answer.available));
    for (const id of ["asstOpen", "barAssistant"]) { const b = $(id); if (b) b.hidden = !available; }
    if (!available) { asstClose(); if ($("asstPanel")) $("asstPanel").hidden = true; return; }
    const here = (answer.who && answer.who[asstPlace()]) || { provider: answer.provider, model: answer.model };
    const provider = asstProviderWords(here.provider);
    if ($("asstWho")) {
      // The header says the model as people say it; the provider and the model's own id are its title and in the note.
      $("asstWho").textContent = asstModelLabel(here.model) || provider;
      $("asstWho").title = here.model ? `${provider} · ${here.model}` : provider;
    }
    if ($("asstNote")) {
      $("asstNote").textContent = `What you write, and what the assistant reads to answer you, is sent to ${provider} under your organization's account. It can do only what you can do.`;
    }
    // The note describes the box until the box is first left, so it is heard once and not again after every turn (NVDA
    // run, 2026-12-26: its thirty-odd words were read each time the focus came back). It stays under "What is sent".
    const box = $("asstInput");
    if (box && !box.dataset.asstNoteHeard) {
      box.dataset.asstNoteHeard = "1";
      box.addEventListener("blur", () => box.setAttribute("aria-describedby", "asstBudget"), { once: true });
    }
    let mode = "confirm";
    try { mode = localStorage.getItem(ASST_MODE_KEY) === "direct" ? "direct" : "confirm"; } catch { /* storage refused */ }
    if ($("asstAsk")) $("asstAsk").checked = mode !== "direct";
    asstDrawBudget(answer.budget);
    asstRead();
  }

  /**
   * Attach: the file is published through the import Studio's Add item uses, as the member and private to them, and the
   * next message says where it is. Nothing is sent to the provider but that sentence; the model reads the layer with
   * its tools, as it reads any other.
   */
  async function asstAttach(file) {
    if (!file || asstBusy) return;
    if (!ASST_ATTACH.test(file.name || "")) { asstSay("Attach a CSV or GeoJSON file.", true); return; }
    asstBusy = true;
    $("asstPanel")?.setAttribute("aria-busy", "true");
    asstSay(`Publishing ${file.name}…`);
    const base = asstAttachName(file.name);
    try {
      let created = null;
      for (let n = 1; n <= 3 && !created; n++) {
        const body = new FormData();
        body.append("name", n === 1 ? base : `${base}_${n}`);
        body.append("sharing", "private");
        body.append("file", file);
        try {
          created = await root.api("/admin/hosted/import", { method: "POST", body });
        } catch (e) {
          // A name taken is tried again with a number; anything else is the import's own refusal.
          if (!(e && e.status === 409) || n === 3) throw e;
        }
      }
      if (created && created.job) throw new Error("This file needs Add item, which reads it in a separate step.");
      asstState.notes = [...(asstState.notes || []), { said: asstAttachNote(file.name, created, "private") }];
      asstKeep();
      // The note waits for the next message, and is shown now as an undo's is (seen 2026-12-12: an empty conversation
      // kept its suggestions and the note appeared only after Send).
      asstDraw();
      asstContentChanged();
      asstSay(asstAttachedWords(file.name, created));
      $("asstInput")?.focus();
    } catch (e) {
      asstSay(e && e.message ? `Not attached: ${e.message}` : "Not attached. The server could not be reached. Try again.", true);
    } finally {
      asstBusy = false;
      $("asstPanel")?.removeAttribute("aria-busy");
      const input = $("asstAttachFile");
      if (input) input.value = "";
    }
  }

  document.addEventListener("change", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (target && target.id === "asstAttachFile") asstAttach(target.files && target.files[0]);
  });

  document.addEventListener("click", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (!target) return;
    if (target.closest("#asstAttach")) { $("asstAttachFile")?.click(); return; }
    const opener = target.closest("#asstOpen, #barAssistant");
    if (opener) {
      if ($("asstPanel")?.hidden) asstOpen(opener); else asstClose();
      return;
    }
    if (target.closest("#asstClose")) { asstClose(); return; }
    const undo = target.closest("button[data-asst-undo]");
    if (undo && !asstBusy) { asstUndo(undo.dataset.asstUndo); return; }
    const idea = target.closest("button[data-asst-idea]");
    if (idea) {
      // A page may act on a suggestion itself (Map Viewer's "mark a point" starts marking, not a turn).
      if (typeof root.asstIdea === "function" && root.asstIdea(idea.dataset.asstIdea)) return;
      // A suggestion is a start to edit, not a message sent (ux review 2026-12-12): it names no layer of yours yet.
      const input = $("asstInput");
      if (input) {
        input.value = idea.dataset.asstIdea;
        input.focus();
        input.setSelectionRange(input.value.length, input.value.length);
      }
      return;
    }
    if (target.closest("#asstNew")) {
      if (asstBusy) return;
      asstState = { conversation: [], pending: [], partial: [], undone: [], notes: [] };
      asstDecisions = {};
      asstKeep();
      asstDraw();
      asstSay("A new conversation.");
      // Said, then gone: left standing it was a line on its own between the log and the box (ux review 2026-12-13).
      // Cleared unless something was said since, judged by the timer and not by the text shown, which may be in
      // the reader's language (ADR-349).
      const saying = asstSayTimer;
      setTimeout(() => { if (asstSayTimer === saying && $("asstStatus")) $("asstStatus").textContent = ""; }, 3000);
      $("asstInput")?.focus();
      return;
    }
    const decide = target.closest("button[data-asst-decide]");
    if (decide && !asstBusy) {
      asstDecisions[decide.dataset.asstDecide] = decide.dataset.asstMake === "true";
      if (asstAllDecided(asstState.pending, asstDecisions)) {
        asstTurn(null, { ...asstDecisions });
      } else {
        asstDrawPending();
        document.querySelector(`#asstPending button[data-asst-decide]:not([aria-pressed="true"])`)?.focus();
      }
    }
  });

  document.addEventListener("submit", event => {
    if (!(event.target instanceof Element) || event.target.id !== "asstForm") return;
    event.preventDefault();
    if (asstBusy) return;
    if (asstSpent) { asstSay($("asstBudget")?.textContent || "This month's assistant budget is used up.", true); return; }
    const input = $("asstInput");
    const text = (input?.value || "").trim();
    if (!text) { asstSay("Write a message first.", true); input?.focus(); return; }
    if ((asstState.pending || []).length) { asstSay("Answer the waiting change first.", true); return; }
    input.value = "";
    asstTurn(text, null);
  });

  document.addEventListener("keydown", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (event.key === "Enter" && !event.shiftKey && !event.isComposing && target && target.id === "asstInput") {
      event.preventDefault();
      $("asstForm")?.requestSubmit();
    } else if (event.key === "Escape" && target && target.closest("#asstPanel")) {
      asstClose();
    }
  });

  document.addEventListener("change", event => {
    const target = event.target instanceof Element ? event.target : null;
    if (target && target.id === "asstAsk") {
      try { localStorage.setItem(ASST_MODE_KEY, target.checked ? "confirm" : "direct"); } catch { /* storage refused */ }
    }
  });

  root.asstLoad = asstLoad;
  // ADR-348 §3: what a page that shares the panel's place with other tools (Map Viewer) needs of it.
  root.asstShow = () => asstOpen(null);
  root.asstHide = keepFocus => asstClose(keepFocus === true);
  root.asstIsOpen = () => !!$("asstPanel") && !$("asstPanel").hidden;
  root.asstRedraw = () => { if (root.asstIsOpen()) asstDraw(); };
})(typeof globalThis !== "undefined" ? globalThis : this);
