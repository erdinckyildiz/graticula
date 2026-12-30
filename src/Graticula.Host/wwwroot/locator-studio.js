/*
  New item › Locator — ADR-326 §5.7, ADR-380 §5.6. Make a locator from a layer of address points, from a layer of street
  lines with their house-number ranges, or from both, by saying which field holds what, then try it: a search box answers candidates with their scores, as the
  locator's own findAddressCandidates scores them. A locator's item page (console.js `showDocumentItem`) calls `lcItem`
  for its source, its fields, its index, Rebuild and the same try box.

  Its own file, and every name in it starts with `lc`: Studio's classic scripts share one namespace, and a second
  function of the same name silently replaces the first. Only the parts that change are redrawn — the role table when a
  layer is chosen, the hit list when a search answers — so the control the reader is in keeps its focus, and every
  sentence that arrives later is said in a region with aria-live that was on the page before it.
*/
(function (root) {
  "use strict";

  /** The roles a field can have, in the order the form asks for them — ADR-326 §5.1. */
  const lcRoles = [
    { role: "houseNumber", label: "House number", hint: "12, 12/A" },
    { role: "street", label: "Street", hint: "Lale Sokak" },
    { role: "unit", label: "Apartment or unit", hint: "Daire 4" },
    { role: "neighborhood", label: "Neighborhood", hint: "Kavaklıdere Mah." },
    { role: "district", label: "District", hint: "Çankaya" },
    { role: "city", label: "City", hint: "Ankara" },
    { role: "postal", label: "Postal code", hint: "06690" },
    { role: "fullAddress", label: "Full address", hint: "Lale Sk. No:12, Çankaya — only for points with no street" },
  ];

  /** Field names that usually mean a role, Turkish and English, matched after folding. */
  const lcGuesses = {
    houseNumber: /^(kapi(_?no)?|kapino|bina_?no|no|nr|num(ber)?|house_?(no|num(ber)?)?|addnum|add_?number|hno|street_?number|st_?num)$/,
    street: /^(sokak|cadde|yol|street|st_?name|street_?name|road|stname|sokak_?adi|cadde_?sokak|address_?street)$/,
    unit: /^(bagimsiz(_?bolum)?|daire|unit|unit_?name|apt|apartment|subaddr|suite)$/,
    neighborhood: /^(mahalle|mah|neighbou?rhood|nbrhd|quarter)$/,
    district: /^(ilce|district|borough|county|town)$/,
    city: /^(il|sehir|city|locality|province)$/,
    postal: /^(posta(_?kodu)?|postal(_?code)?|post_?code|zip(_?code)?|postcode)$/,
    fullAddress: /^(adres|address|full_?address|tam_?adres|single_?line)$/,
  };

  /** The roles a street line's field can have; the ones marked `more` are asked for behind a disclosure — ADR-380 §5.1. */
  const lcStreetRoles = [
    { role: "street", label: "Street", hint: "Lale Sokak" },
    { role: "fromLeft", label: "From number, left", hint: "1 — or the street's only range" },
    { role: "toLeft", label: "To number, left", hint: "49" },
    { role: "fromRight", label: "From number, right", hint: "2" },
    { role: "toRight", label: "To number, right", hint: "50" },
    { role: "neighborhood", label: "Neighborhood", hint: "Kavaklıdere Mah." },
    { role: "district", label: "District", hint: "Çankaya" },
    { role: "city", label: "City", hint: "Ankara" },
    { role: "postal", label: "Postal code", hint: "06690" },
    { role: "parityLeft", label: "Parity (odd or even), left", hint: "O, E or B; from the range when not given", more: true },
    { role: "parityRight", label: "Parity (odd or even), right", hint: "O, E or B", more: true },
    { role: "neighborhoodRight", label: "Neighborhood, right side", hint: "", more: true },
    { role: "districtRight", label: "District, right side", hint: "", more: true },
    { role: "cityRight", label: "City, right side", hint: "", more: true },
    { role: "postalRight", label: "Postal code, right side", hint: "", more: true },
  ];

  /** Names of a field about one side: Turkish (sol_bas), Esri's and TIGER's (L_F_ADD, LFROMADD), NENA's (FromAddr_L). */
  const lcSided = (side, words) => {
    const [short, long, tr] = side === "left" ? ["l", "left", "sol"] : ["r", "right", "sag"];
    const [en, turkish] = words;
    return new RegExp(`^(${tr}_?(taraf_?)?(${turkish})|(${short}|${long})_?(${en})|(${en})_?(${short}|${long}))$`);
  };
  const lcNumbered = word => `(${word})_?(no|num(ber)?|add(r|ress)?|hn|house_?(no|num(ber)?)?)?`;
  const lcFrom = [`${lcNumbered("from|fr|f|low|start")}|refaddr`, "(bas(langic)?|ilk)(_?(no|kapi|kapi_?no))?"];
  const lcTo = [`${lcNumbered("to|t|high|end")}|nrefaddr`, "(son|bitis)(_?(no|kapi|kapi_?no))?"];
  const lcPlaceRight = (en, tr) => lcSided("right", [en, tr]);

  /** Field names that usually mean a street line's role. */
  const lcStreetGuesses = {
    street: /^(sokak|cadde|yol|bulvar|ad|adi|name|full_?name|st_?name|street|street_?name|full_?street_?name|road|road_?name|stname|(sokak|cadde|yol)_?adi|cadde_?sokak)$/,
    fromLeft: lcSided("left", lcFrom), toLeft: lcSided("left", lcTo),
    fromRight: lcSided("right", lcFrom), toRight: lcSided("right", lcTo),
    parityLeft: lcSided("left", ["parity|addrsch", "tek_?cift|parite"]), parityRight: lcSided("right", ["parity|addrsch", "tek_?cift|parite"]),
    neighborhood: new RegExp(`${lcGuesses.neighborhood.source}|${lcSided("left", ["nbrhd|neighbou?rhood", "mahalle|mah"]).source}`),
    district: new RegExp(`${lcGuesses.district.source}|${lcSided("left", ["district|county", "ilce"]).source}`),
    city: new RegExp(`${lcGuesses.city.source}|${lcSided("left", ["city|place|post_?comm", "il|sehir"]).source}`),
    postal: new RegExp(`${lcGuesses.postal.source}|${lcSided("left", ["zip(_?code)?|post_?code|postal(_?code)?", "posta(_?kodu)?"]).source}`),
    neighborhoodRight: lcPlaceRight("nbrhd|neighbou?rhood", "mahalle|mah"),
    districtRight: lcPlaceRight("district|county", "ilce"),
    cityRight: lcPlaceRight("city|place|post_?comm", "il|sehir"),
    postalRight: lcPlaceRight("zip(_?code)?|post_?code|postal(_?code)?", "posta(_?kodu)?"),
  };

  /** What each kind of candidate is called on screen, for the codes the service answers in Addr_type. */
  const lcTypeWords = {
    PointAddress: "Address point", Subaddress: "Apartment or unit", StreetName: "Street",
    StreetAddress: "Number on the street", StreetAddressExt: "Just past the street's numbers", StreetInt: "Intersection",
    PointAddressInt: "Between two address points", Locality: "Place", Postal: "Postal code",
  };

  function lcFold(text) {
    return String(text || "").toLocaleLowerCase("tr").normalize("NFD").replace(/[̀-ͯ]/g, "")
      .replace(/ı/g, "i").replace(/[^a-z0-9_]/g, "_");
  }

  /** The field each role most likely is, from the field names alone; a field is given to one role at most. */
  function lcGuessRoles(fields, streets = false) {
    const [roles, guesses] = streets ? [lcStreetRoles, lcStreetGuesses] : [lcRoles, lcGuesses];
    const taken = new Set();
    const chosen = {};
    for (const { role } of roles) {
      const field = (fields || []).find(f => !taken.has(f.name) && guesses[role].test(lcFold(f.name)));
      if (field) { chosen[role] = field.name; taken.add(field.name); }
    }
    // Half a range, or a right side without its own numbers, is refused: a guess never starts with one.
    if (streets) {
      for (const [from, to] of [["fromLeft", "toLeft"], ["fromRight", "toRight"]]) {
        if (!chosen[from] || !chosen[to]) { delete chosen[from]; delete chosen[to]; }
      }
      if (!chosen.fromRight) for (const role of Object.keys(chosen)) if (role.endsWith("Right")) delete chosen[role];
    }
    return chosen;
  }

  /** The fields a role can be read from: text and whole numbers. */
  function lcUsableFields(fields) {
    const usable = new Set(["esriFieldTypeString", "esriFieldTypeInteger", "esriFieldTypeSmallInteger", "esriFieldTypeBigInteger"]);
    return (fields || []).filter(f => usable.has(f.type));
  }

  /** Whether a layer document is one a locator can be built from. */
  const lcIsPointLayer = doc => !!doc && (doc.geometryType === "esriGeometryPoint" || doc.geometryType === "esriGeometryMultipoint");

  /** Whether a layer document is one of street lines. */
  const lcIsLineLayer = doc => !!doc && doc.geometryType === "esriGeometryPolyline";

  /** Why a street lines' mapping cannot be sent, or null — the server's own rule (ADR-380 §5.1). */
  function lcStreetProblem(chosen) {
    if (!chosen.street) return { role: "street", text: "Choose the field that holds the street's name." };
    for (const [from, to, says] of [
      ["fromLeft", "toLeft", "Choose both ends of the left side's house numbers, or neither."],
      ["fromRight", "toRight", "Choose both ends of the right side's house numbers, or neither."],
    ]) {
      if (!chosen[from] !== !chosen[to]) return { role: chosen[from] ? to : from, text: says };
    }
    if (chosen.fromLeft && !chosen.fromRight) {
      const right = lcStreetRoles.find(r => r.role.endsWith("Right") && chosen[r.role]);
      if (right) return { role: right.role, text: "This is of the right side alone, and the left side's range is used for both sides. Choose the right side's house numbers too, or leave this out." };
    }
    return lcTwice(chosen);
  }

  /** The role whose field another role already has, or null. */
  function lcTwice(chosen) {
    const roles = Object.keys(chosen);
    for (let i = 0; i < roles.length; i++) {
      const earlier = roles.slice(0, i).find(r => chosen[r] === chosen[roles[i]]);
      if (earlier) return { role: roles[i], text: `'${chosen[roles[i]]}' is chosen for two roles; a field fills one.` };
    }
    return null;
  }

  /**
   * Why a mapping cannot be sent, and the role whose control the reader is sent to, or null when it can — the same rule
   * the server applies (ADR-326 §5.1).
   */
  function lcMappingProblem(chosen) {
    if (!chosen.street && !chosen.fullAddress) return { role: "street", text: "Choose the field that holds the street, or one that holds the full address." };
    if (!chosen.houseNumber && !chosen.fullAddress) return { role: "houseNumber", text: "Choose the field that holds the house number, or one that holds the full address." };
    return lcTwice(chosen);
  }

  /** A score as the try box shows it: one decimal, out of 100. */
  const lcScore = value => (Math.round(Number(value) * 10) / 10).toFixed(1);

  /** The rows the hit list draws, from a findAddressCandidates answer. */
  function lcHitRows(answer) {
    return ((answer && answer.candidates) || []).map(c => {
      const code = (c.attributes && c.attributes.Addr_type) || "";
      return {
        address: c.address,
        score: lcScore(c.score),
        type: lcTypeWords[code] || code,
        status: (c.attributes && c.attributes.Status) || "",
      };
    });
  }

  /** What the try box says once a search has answered. */
  function lcHitSentence(rows, text) {
    if (!rows.length) return `Nothing was found for “${text}”.`;
    // Whole sentences, one for each case, so a language can order and inflect them its own way.
    const { score, status } = rows[0];
    if (rows.length === 1) {
      return status === "T" ? `1 candidate for “${text}”; the best scores ${score} of 100, tied with another.`
        : `1 candidate for “${text}”; the best scores ${score} of 100.`;
    }
    return status === "T" ? `${rows.length} candidates for “${text}”; the best scores ${score} of 100, tied with another.`
      : `${rows.length} candidates for “${text}”; the best scores ${score} of 100.`;
  }

  /** Who a locator is shared with, in the words Content uses. */
  function lcSharingLabel(sharing) {
    return { public: "Everyone (public)", org: "Organization", shared: "Groups", private: "Owner only" }[sharing] || "Owner only";
  }

  /** The sentence for a layer read that has not come to a choice, or null when it has. */
  function lcLayerSentence(state, failure) {
    if (state === "reading") return "Still reading your layers…";
    if (state === "failed") return `Your layers could not be read: ${failure}. Close this and try again.`;
    if (state === "none") return "None of your layers holds points or lines. Publish a layer of address points, or one of street lines, first.";
    return null;
  }

  /** How widely a scope reaches, for comparing a locator's with its layer's; a group scope adds only its groups. */
  const lcRank = scope => ({ public: 3, allorganizations: 2, organization: 1, org: 1 }[scope] || 0);

  /**
   * Who may use the locator and may not open its source layer — D-529. `locator` and `layer` are `{ sharing, groups }`,
   * sharing in the words of Studio's MAP_SCOPES and groups by name; `layer.groupsUnnamed` counts groups the reader is not
   * told the names of. Answers the reader classes in order, widest first: `anonymous`, `otherorgs`, `org`, and
   * `{ group, sure }` for a locator group the layer is not shared with (`sure` false when the layer has unnamed groups).
   */
  function lcBeyond(locator, layer, multiTenant = true) {
    const mine = lcRank(locator.sharing);
    const theirs = lcRank(layer.sharing);
    const beyond = [];
    if (mine >= 3 && theirs < 3) beyond.push("anonymous");
    // Only where there are other organizations to reach (console.js `isMultiTenant`).
    if (mine >= 2 && theirs < 2 && multiTenant) beyond.push("otherorgs");
    if (mine >= 1 && theirs < 1) beyond.push("org");
    // A group adds readers only where the scope does not already reach them: the organization's members read anything
    // shared with the organization, whichever groups they are in.
    if (mine < 1 && theirs < 1) {
      const held = new Set(layer.groups || []);
      const unnamed = Number(layer.groupsUnnamed || 0) > 0;
      for (const group of locator.groups || []) {
        if (!held.has(group)) beyond.push({ group, sure: !unnamed });
      }
    }
    return beyond;
  }

  /**
   * Of a locator's source layers, the one most readers reach only through the locator: `{ beyond, layer, sharing, points }`,
   * or null when nobody does. `sources` are `{ layer, sharing, points }`.
   */
  function lcWorst(choice, sources, multiTenant = true) {
    const weigh = beyond => (beyond.includes("anonymous") ? 1000 : 0) + (beyond.includes("otherorgs") ? 500 : 0)
      + (beyond.includes("org") ? 250 : 0) + beyond.filter(b => typeof b === "object").length;
    return (sources || []).filter(s => s && s.sharing).map(s => ({ ...s, beyond: lcBeyond(choice, s.sharing, multiTenant) }))
      .filter(s => s.beyond.length).sort((a, b) => weigh(b.beyond) - weigh(a.beyond))[0] || null;
  }

  /** Who a layer is shared with, in the words its Sharing pill uses. */
  function lcLevelLabel(sharing) {
    return { public: "Everyone (public)", allorganizations: "All organizations", organization: "Organization", org: "Organization",
      group: "Groups", shared: "Groups", private: "Owner only" }[sharing] || "Owner only";
  }

  /**
   * The notice for those readers, or null when there are none (design review 2026-12-09, L2): a bold first line that says
   * what is exposed, then the consequence and the layer's real sharing level, a sentence each. `layer` is the source's
   * `{ sharing, mayManage }`; `mayManage` says whether "only you" is true of a private layer. `title` is the locator's, where
   * the page is another item's. Every sentence is whole for its case, so a language can say it its own way.
   */
  function lcBeyondNotice(beyond, layerName, layer = {}, title = "") {
    if (!beyond.length) return null;
    const groups = beyond.filter(b => typeof b === "object");
    const names = groups.map(g => `“${g.group}”`).join(", ");
    const sure = groups.some(g => g.sure);
    const shared = layer.sharing || "private";
    const anyone = beyond.includes("anonymous");
    const mine = layer.mayManage !== false;
    const lead = anyone
      ? title ? `Anyone on the internet can get the addresses in ${layerName} from ${title}.` : `Anyone on the internet can get the addresses in ${layerName} from this locator.`
      : shared !== "private"
        ? title ? `${title} shows the addresses in a layer fewer people can open.` : "This locator shows the addresses in a layer fewer people can open."
        : mine
          ? title ? `${title} shows the addresses in a layer only you can open.` : "This locator shows the addresses in a layer only you can open."
          : title ? `${title} shows the addresses in a layer only its owner can open.` : "This locator shows the addresses in a layer only its owner can open.";
    const who = anyone ? `They can't open ${layerName}, but they can search the locator and get each address and its location back.`
      : beyond.includes("org") && beyond.includes("otherorgs")
        ? `Members of this organization and of the others on this server can't open ${layerName}, but they can search the locator and get each address and its location back.`
        : beyond.includes("org") ? `Members of this organization can't open ${layerName}, but they can search the locator and get each address and its location back.`
          : beyond.includes("otherorgs") ? `Members of other organizations on this server can't open ${layerName}, but they can search the locator and get each address and its location back.`
            : groups.length > 1
              ? sure ? `Members of the groups ${names} can't open ${layerName}, but they can search the locator and get each address and its location back.`
                : `Members of the groups ${names} may not be able to open ${layerName}, but they can search the locator and get each address and its location back.`
              : sure ? `Members of the group ${names} can't open ${layerName}, but they can search the locator and get each address and its location back.`
                : `Members of the group ${names} may not be able to open ${layerName}, but they can search the locator and get each address and its location back.`;
    const level = shared === "organization" || shared === "org" ? "The layer is shared with this organization."
      : shared === "allorganizations" ? "The layer is shared with every organization on this server."
        : shared === "group" || shared === "shared" ? "The layer is shared with groups only."
          : anyone ? mine ? "Only you can open the layer." : "Only its owner can open the layer." : "";
    return { lead, body: [who, level].filter(Boolean) };
  }

  /** The notice's sentences one after the other; "" when there is nothing to say. */
  function lcBeyondSentence(beyond, layerName, layer = {}) {
    const notice = lcBeyondNotice(beyond, layerName, layer);
    return notice ? [notice.lead, ...notice.body].join(" ") : "";
  }

  /** L3: what the confirmation before making these addresses public says: every layer strangers cannot open, not only the narrowest. */
  function lcPublicQuestion(locatorTitle, sources) {
    const layers = [...new Set(sources.map(s => s.layer))];
    if (layers.length > 1) {
      return `Anyone on the internet will be able to search ${locatorTitle} and get the addresses in ${layers[0]} and ${layers[1]} back, with their locations, though they cannot open the layers themselves.`;
    }
    const points = sources.length === 1 ? Number(sources[0].points) : 0;
    return points > 0
      ? `Anyone on the internet will be able to search ${locatorTitle} and get the ${points.toLocaleString("en-US")} addresses in ${layers[0]} back, with their locations, though they cannot open the layer itself.`
      : `Anyone on the internet will be able to search ${locatorTitle} and get every address in ${layers[0]} back, with its location, though they cannot open the layer itself.`;
  }

  /** L6: whether the Edit fields form holds a different layer, mapping or title than it opened with. */
  const lcChanged = (start, now) => !!start && !!now && JSON.stringify(start) !== JSON.stringify(now);

  /** The layer list's index of the layer a locator is built from, or -1 (D-528). */
  function lcLayerIndexOf(layers, source) {
    if (!source) return -1;
    return (layers || []).findIndex(l => l.service === source.service && (l.folder || null) === (source.folder || null)
      && Number(l.layerIndex) === Number(source.layer));
  }

  /** A date and time as the item page writes them. */
  const lcWhen = value => {
    const at = new Date(value);
    return Number.isNaN(at.getTime()) ? "" : `${at.toLocaleDateString(undefined, { year: "numeric", month: "short", day: "numeric" })}, ${
      at.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" })}`;
  };

  /** What a locator's index holds, or why it holds nothing yet. */
  function lcIndexLine(state) {
    if (!state || state.state === "none") return "Not built on this server yet; the first search builds it.";
    if (state.state === "building" || state.rebuilding) return "Building…";
    if (state.state === "failed") return `The last build failed: ${state.error || "the server did not say why"}.`;
    const n = value => Number(value || 0).toLocaleString("en-US");
    const took = state.buildMilliseconds >= 100 ? (state.buildMilliseconds / 1000).toFixed(1) : "< 0.1";
    if (!Number(state.segments)) return `${n(state.points)} address points, ${n(state.streets)} streets; built ${lcWhen(state.builtAt)} (${took} s).`;
    if (!Number(state.points)) return `${n(state.streets)} streets, ${n(state.segments)} street lines, ${n(state.intersections)} intersections; built ${lcWhen(state.builtAt)} (${took} s).`;
    return `${n(state.points)} address points, ${n(state.streets)} streets, ${n(state.segments)} street lines, ${n(state.intersections)} intersections; built ${lcWhen(state.builtAt)} (${took} s).`;
  }

  const api = {
    lcBeyond, lcBeyondSentence, lcBeyondNotice, lcLevelLabel, lcPublicQuestion, lcChanged, lcRank, lcLayerIndexOf,
    lcLayerSentence, lcSharingLabel, lcRoles, lcStreetRoles, lcGuessRoles, lcUsableFields, lcIsPointLayer, lcIsLineLayer, lcMappingProblem, lcStreetProblem, lcWorst, lcIndexLine, lcHitRows, lcHitSentence, lcFold, lcScore,
  };
  if (typeof module === "object" && module.exports) { module.exports = api; return; }
  root.GraticulaLocatorStudio = api;

  // ---------- shared by the dialog and the item page ----------

  const $ = id => document.getElementById(id);
  const lcEscape = value => String(value ?? "").replace(/[&<>"']/g,
    c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));

  /** The form's two halves: address points and street lines, either of which may be left out (ADR-380 §5.6). */
  const lcParts = {
    points: { select: "lcLayer", box: "lcRoles", role: "lcRole-", roles: lcRoles, holds: lcIsPointLayer, problem: lcMappingProblem, layers: [], fields: [] },
    streets: { select: "lcStreetLayer", box: "lcStreetRoles", role: "lcStreetRole-", roles: lcStreetRoles, holds: lcIsLineLayer, problem: lcStreetProblem, layers: [], fields: [] },
  };
  let lcTrying = null;
  let lcBusy = false;

  function lcHeaders(json) {
    const headers = { Accept: "application/json" };
    try { const t = sessionStorage.getItem("gis-token"); if (t) headers.Authorization = "Bearer " + t; } catch { /* no storage */ }
    if (json) headers["Content-Type"] = "application/json";
    return headers;
  }

  async function lcJson(url, init) {
    // A locator's or layer's address can be another server's: the session token stays on this one.
    let own = false;
    try { own = new URL(url, location.href).origin === location.origin; } catch { /* not an address */ }
    if (!own) {
      const headers = { ...((init && init.headers) || { Accept: "application/json" }) };
      delete headers.Authorization;
      init = { ...(init || {}), headers, credentials: "omit" };
    }
    const response = await fetch(url, init || { headers: lcHeaders() });
    const answer = await response.json().catch(() => null);
    if (!response.ok || !answer || answer.error) {
      const said = (answer && ((answer.error && (answer.error.message || answer.error)) || answer.message || answer.title)) || `${response.status}`;
      throw new Error(String(said).replace(/\.+$/, ""));
    }
    return answer;
  }

  function lcStyle() {
    if ($("lcStyle")) return;
    const style = document.createElement("style");
    style.id = "lcStyle";
    style.textContent = `
      .lc-roles { display: grid; grid-template-columns: minmax(9rem, max-content) minmax(0, 1fr); gap: 6px 12px; align-items: center; margin: 8px 0; }
      .lc-roles label { font-weight: 600; }
      .lc-roles label span { display: block; font-weight: 400; color: var(--muted); font-size: var(--t-small); }
      .lc-roles select, #lcLayer, #lcStreetLayer, #lcTitle, .lc-search input { width: 100%; min-width: 0; min-height: 36px; }
      .lc-fieldset { margin-bottom: 12px; }
      #addItemBody:has(#lcSays) { padding-bottom: 0; scroll-padding-block: 72px var(--lc-says, 56px); }
      #addItemBody #lcList { margin-bottom: var(--gap-5); }
      #addItemBody #lcSays { position: sticky; bottom: 0; z-index: 1; max-width: none; margin: 0 calc(-1 * var(--gap-5)); padding: 8px var(--gap-5) 12px;
        background: var(--surface); border-top: 1px solid var(--rule); }
      #addItemBody #lcSays:empty { display: none; }
      .lc-more > summary { cursor: pointer; min-height: 24px; padding: 4px 0; }
      .lc-list { list-style: none; margin: 0 0 12px; padding: 0; }
      .lc-list li { display: flex; gap: 8px; align-items: center; justify-content: space-between; padding: 6px 0; border-bottom: 1px solid var(--rule); }
      .lc-list li > span { min-width: 0; overflow-wrap: anywhere; }
      .lc-search { display: flex; gap: 8px; }
      .lc-search input { flex: 1 1 auto; }
      .lc-hits { margin: 8px 0 0; padding-left: 1.5em; }
      .lc-hits li { padding: 6px 0; border-bottom: 1px solid var(--rule); overflow-wrap: anywhere; }
      .lc-hits .lc-score { font-variant-numeric: tabular-nums; font-weight: 600; margin-right: 6px; }
      .lc-hits .lc-type, .lc-list .lc-type { color: var(--muted); font-size: var(--t-small); }
      .lc-address code, .lc-facts code { overflow-wrap: anywhere; }
      .lc-facts code.lc-url { display: block; margin-bottom: 4px; overflow-wrap: anywhere; word-break: normal; }
      .lc-address code { word-break: break-all; }
      .lc-facts { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: 4px 12px; margin: 8px 0 12px; }
      .lc-facts dt { font-weight: 600; }
      .lc-facts dd { margin: 0; min-width: 0; }
      .lc-wider { display: block; margin: 4px 0 12px; overflow-wrap: anywhere; }
      .lc-wider:empty { display: none; }
      .lc-notice { max-width: 65ch; align-items: flex-start; margin: 4px 0 12px; }
      .lc-notice > .ico { margin-top: 2px; }
      .lc-notice > .lc-notice-body { flex: 1 1 16rem; min-width: 0; }
      .lc-notice .lc-notice-body > p { margin: 0 0 6px; overflow-wrap: anywhere; }
      .lc-notice .lc-notice-acts { display: flex; flex-wrap: wrap; gap: 6px; margin: 0; }
      .lc-error { color: var(--alert); font-size: var(--t-small); margin: 2px 0 6px; }
      .lc-error[hidden] { display: none; }
      .lc-roles > .lc-error { grid-column: 2; margin-top: -4px; }
      @media (max-width: 480px) { .lc-roles > .lc-error { grid-column: 1; } }
      #addItemBody select[aria-invalid="true"], #addItemBody input[aria-invalid="true"] { border-color: var(--alert); }
      #docLocator > h2 { font-size: var(--t-h3, 1.125rem); margin: 0 0 8px; }
      #lcUsedByHost { margin-top: 16px; }
      #docLocator > h3 { font-size: var(--t-body, 1rem); margin: 16px 0 8px; }
      #lcPublicAsk { max-width: min(32rem, calc(100vw - 32px)); padding: 20px; border: 1px solid var(--rule); border-radius: var(--round); }
      #lcPublicAsk h2 { font-size: var(--t-h3, 1.125rem); margin: 0 0 8px; }
      #lcPublicAsk p { margin: 0 0 16px; overflow-wrap: anywhere; }
      #lcPublicAsk .lc-ask-acts { display: flex; flex-wrap: wrap; justify-content: flex-end; gap: 8px; }
      .lc-used { list-style: none; margin: 0 0 8px; padding: 0; }
      .lc-used > li { padding: 4px 0; overflow-wrap: anywhere; }
      button[aria-disabled="true"] { opacity: .6; cursor: progress; }
      @media (max-width: 480px) {
        .lc-roles { grid-template-columns: minmax(0, 1fr); gap: 2px; }
        .lc-roles select { margin-bottom: 8px; }
        .lc-search { flex-direction: column; }
        .lc-facts { grid-template-columns: minmax(0, 1fr); }
        .lc-facts dd { margin-bottom: 6px; }
      }`;
    document.head.appendChild(style);
  }

  /** The try box's markup; `p` prefixes its ids, so the dialog's and the item page's never share one. */
  function lcTryMarkup(p) {
    return `
      <form class="lc-search" id="${p}Search" role="search" data-lc-try="${p}">
        <label for="${p}Query" class="sr-only">Address</label>
        <input type="search" id="${p}Query" autocomplete="off" placeholder="Lale Sk. No:12 Çankaya" aria-describedby="${p}TrySays">
        <button type="submit" class="primary" id="${p}Find">Find</button>
      </form>
      <p class="hint" id="${p}TrySays" role="status" aria-live="polite"></p>
      <ol class="lc-hits" id="${p}Hits"></ol>`;
  }

  async function lcFind(p, url) {
    const text = $(`${p}Query`).value.trim();
    const says = $(`${p}TrySays`);
    if (!text) { says.textContent = "Type an address to find."; return; }
    says.textContent = "Finding…";
    try {
      const answer = await lcJson(`${url}/findAddressCandidates?f=json&outFields=Addr_type,Status&maxLocations=10&SingleLine=${encodeURIComponent(text)}`);
      const rows = lcHitRows(answer);
      $(`${p}Hits`).innerHTML = rows.map(r => `<li><span class="lc-score"><span class="sr-only">Score </span>${r.score}<span class="sr-only"> of 100</span></span>${lcEscape(r.address)}
        <span class="lc-type">${lcEscape(r.type)}</span></li>`).join("");
      says.textContent = lcHitSentence(rows, text);
    } catch (e) {
      $(`${p}Hits`).innerHTML = "";
      says.textContent = `The locator did not answer: ${e.message}.`;
    }
  }

  // ---------- the New item dialog ----------

  /**
   * The locator being changed (D-528): `{ id, title, source, fields, streets }` while the form edits one, null while it makes one.
   * The same form for both, so a field is chosen the same way whichever it is.
   */
  let lcEditing = null;

  /** What the item page says once it is drawn again after an edit, or null. */
  let lcAfterEdit = null;

  function lcDraw(editing) {
    lcStyle();
    lcTrying = null;
    lcBusy = false;
    lcEditing = editing || null;
    lcEditStart = null;
    lcTouched = false;
    lcNamed = false;
    $("addItemTitle").textContent = lcEditing ? `Edit ${lcEditing.title}` : "New locator";
    // The form first and the list of locators after it: the list arrives later, and above the form it pushed the focused
    // select under the dialog's footer on a phone (design review 2026-12-08, WCAG 2.4.11).
    $("addItemBody").innerHTML = `
      <p class="hint">${lcEditing ? `Saving keeps the locator's address, its sharing and its place in the portal's order, and
        builds its index again from the layers and fields chosen here.` : `A locator finds addresses in your own layers: address points, street lines with their
        house-number ranges, or both. Addresses are matched in Turkish or English, misspelled or abbreviated, and scored
        out of 100. Maps, the Search widget and ArcGIS clients
        find it through this organization's portal.`}</p>
      <div class="stacked"><label for="lcLayer">Address points</label>
        <select id="lcLayer" aria-describedby="lcLayerHint"><option value="">Reading your layers…</option></select>
        <p class="hint" id="lcLayerHint">Each point is one address, found exactly where it stands.</p></div>
      <div id="lcRoles"></div>
      <div class="stacked"><label for="lcStreetLayer">Street lines</label>
        <select id="lcStreetLayer" aria-describedby="lcStreetHint"><option value="">Reading your layers…</option></select>
        <p class="hint" id="lcStreetHint">A house number with no point of its own is placed along its street, on its side, and two crossing streets are found by their names.</p></div>
      <div id="lcStreetRoles"></div>
      <div class="stacked"><label for="lcTitle">Title</label>
        <input type="text" id="lcTitle" maxlength="250" autocomplete="off"></div>
      <p class="hint" id="lcSays" role="status" aria-live="polite">Reading your layers…</p>
      ${lcEditing ? "" : `<h3 class="lc-head">Your locators</h3>
      <ul class="lc-list" id="lcList"><li><span>Reading…</span></li></ul>`}`;
    $("addItemFoot").innerHTML = lcEditing ? `
      <span class="fill"></span>
      <button type="button" class="ghost" id="lcCancel">Cancel</button>
      <button type="button" class="primary" id="lcSaveEdit" aria-describedby="lcSays">Save changes</button>` : `
      <button type="button" class="ghost" id="lcBack">Back</button>
      <span class="fill"></span>
      <button type="button" class="ghost" id="lcCancel">Cancel</button>
      <button type="button" class="primary" id="lcCreate" aria-describedby="lcSays">Create locator</button>`;
    if (lcEditing) $("lcTitle").value = lcEditing.title || "";
    // The status line stays in sight at the foot of the form, so a control is scrolled clear of it, however tall it is.
    if (typeof ResizeObserver === "function") {
      new ResizeObserver(([line]) => $("addItemBody").style.setProperty("--lc-says", `${Math.ceil(line.target.offsetHeight) + 12}px`)).observe($("lcSays"));
    }
    $("lcLayer").focus();
    if (!lcEditing) lcReadList();
    lcReadLayers();
  }


  async function lcReadList() {
    const list = $("lcList");
    try {
      const answer = await lcJson("/content/locators");
      if (!$("lcList")) return;
      list.innerHTML = answer.locators.length
        ? answer.locators.map(l => `<li><span><a href="#/item/${encodeURIComponent(l.id)}" class="lc-open" translate="no">${lcEscape(l.title)}</a>
            <span class="lc-type">· <span>${lcEscape(lcSharingLabel(l.sharing))}</span></span></span>
            <button type="button" class="ghost lc-try" data-lc="${lcEscape(l.id)}">Try<span class="sr-only" translate="no"> ${lcEscape(l.title)}</span></button></li>`).join("")
        : "<li><span>None yet.</span></li>";
      list.lcLocators = answer.locators;
    } catch (e) {
      list.innerHTML = `<li><span class="bad-inline">The locators could not be read: ${lcEscape(e.message)}.</span></li>`;
    }
  }

  /** Says a sentence in the form's status line; only a refusal is red, and a neutral sentence takes the red off. */
  function lcSay(text, bad) {
    const says = $("lcSays");
    if (!says) return;
    if (Array.isArray(text)) says.innerHTML = text.map(t => `<span>${lcEscape(t)}</span>`).join(" ");
    else says.textContent = text;
    says.classList.toggle("bad-inline", !!bad);
  }

  /** What the layer read has come to: `reading`, `failed`, `none` or `ready` (design review 2026-12-08). */
  let lcLayerState = "reading";
  let lcLayerFailure = "";

  /** Each layer's fields, read once when it is chosen. */
  const lcFieldsRead = new Map();

  async function lcReadLayers() {
    const parts = Object.values(lcParts);
    lcLayerState = "reading";
    lcLayerFailure = "";
    lcSay("Reading your layers…");
    try {
      // One read: the listing names each layer's geometry type, so no layer's own document is fetched to choose (ADR-326).
      const answer = await lcJson("/admin/layers");
      const served = (answer.layers || answer || []).filter(l => l.arcGisServable && l.url && l.service);
      for (const part of parts) part.layers = served.filter(part.holds);
      if (!$("lcLayer")) return;
      for (const part of parts) {
        $(part.select).innerHTML = part.layers.length
          ? `<option value="">None</option>` + part.layers.map((l, i) =>
            `<option value="${i}">${lcEscape(l.title || l.name)} (${lcEscape(l.folder ? l.folder + "/" : "")}${lcEscape(l.service)})</option>`).join("")
          : `<option value="">${part === lcParts.points ? "No point layers" : "No line layers"}</option>`;
      }
      if (parts.every(part => !part.layers.length)) {
        lcLayerState = "none";
        $("lcCreate")?.setAttribute("aria-disabled", "true");
        lcSay(lcLayerSentence("none"));
        return;
      }
      lcLayerState = "ready";
      lcSay(lcEditing ? "" : "Choose a layer of address points, a layer of street lines, or both.");
      if (lcEditing) {
        // The layers it is built from, chosen, and their fields as they are mapped now (D-528).
        for (const [part, source, fields] of [[lcParts.points, lcEditing.source, lcEditing.fields],
          [lcParts.streets, lcEditing.streets, lcEditing.streets && lcEditing.streets.fields]]) {
          if (!source) continue;
          const at = lcLayerIndexOf(part.layers, source);
          if (at < 0) {
            // Kept in the form by name, and refused until something else, or None, is chosen: a source is never dropped unseen.
            const gone = `${lcServiceOf(source)}, layer ${source.layer} (not available)`;
            $(part.select).insertAdjacentHTML("afterbegin", `<option value="lost">${lcEscape(gone)}</option>`);
            $(part.select).value = "lost";
            lcMark($(part.select), LC_LOST);
            continue;
          }
          $(part.select).value = String(at);
          await lcChooseLayer(part, fields || {});
        }
        const lost = document.querySelector('#addItemBody select[aria-invalid="true"]');
        lcSay(lost ? "A layer this locator is built from is not among your layers." : "The form shows the layers and fields the locator has now.", !!lost);
        lcEditStart = lcFormNow();
      }
    } catch (e) {
      lcLayerState = "failed";
      lcLayerFailure = e.message;
      if (!$("lcLayer")) return;
      for (const part of parts) $(part.select).innerHTML = `<option value="">No layers</option>`;
      lcSay(lcLayerSentence("failed", e.message), true);
    }
  }

  /** The layer chosen in a half of the form, or null. */
  const lcLayerOf = part => ($(part.select) && !["", "lost"].includes($(part.select).value) ? part.layers[Number($(part.select).value)] || null : null);

  /** Draws the roles of the layer chosen in `part`: as `preset` has them, or guessed from the field names. */
  async function lcChooseLayer(part, preset) {
    const box = $(part.box);
    box.innerHTML = "";
    part.fields = [];
    const layer = lcLayerOf(part);
    if (!layer) { lcSay(""); lcNameIt(); return; }
    let fields = lcFieldsRead.get(layer.url);
    if (!fields) lcSay("Reading the layer's fields…");
    try {
      if (!fields) {
        fields = (await lcJson(`${layer.url}?f=json`)).fields || [];
        lcFieldsRead.set(layer.url, fields);
      }
      if (!$(part.select) || lcLayerOf(part) !== layer) return;
      part.fields = lcUsableFields(fields);
      const chosen = preset ? { ...preset } : lcGuessRoles(part.fields, part === lcParts.streets);
      const options = selected => `<option value="">Not in this layer</option>` + part.fields.map(f =>
        `<option value="${lcEscape(f.name)}"${f.name === selected ? " selected" : ""}>${lcEscape(f.alias && f.alias !== f.name ? `${f.alias} (${f.name})` : f.name)}</option>`).join("");
      const rows = list => `<div class="lc-roles">${list.map(r => `<label for="${part.role}${r.role}">${r.label}${r.hint ? `<span${/^[\d ,/A]+$/.test(r.hint) ? ` dir="ltr"` : ""}>${lcEscape(r.hint)}</span>` : ""}</label>
          <select id="${part.role}${r.role}" data-role="${r.role}">${options(chosen[r.role])}</select>`).join("")}</div>`;
      const more = part.roles.filter(r => r.more);
      box.innerHTML = `<fieldset class="lc-fieldset"><legend>${part === lcParts.points
        ? "Which field holds each part of the address" : "Which field holds each part of the street"}</legend>${rows(part.roles.filter(r => !r.more))}${
        more.length ? `<details class="lc-more"${more.some(r => chosen[r.role]) ? " open" : ""}><summary><span>Odd or even numbers, and places on the right side</span> <span id="lcMoreCount"></span></summary>${rows(more)}</details>` : ""}</fieldset>`;
      lcCountMore();
      lcNameIt();
      lcRecheckForm();
      const guessed = Object.keys(chosen).length;
      if (!preset) {
        lcSay([part === lcParts.points ? `Address points: ${guessed} of ${part.roles.length} roles matched by field name.`
          : `Street lines: ${guessed} of ${part.roles.length} roles matched by field name.`, "Check them."]);
      }
    } catch (e) {
      lcSay(`The layer could not be read: ${e.message}.`, true);
    }
  }

  function lcChosen(part) {
    const chosen = {};
    for (const select of document.querySelectorAll(`#${part.box} select[data-role]`)) {
      if (select.value) chosen[select.dataset.role] = select.value;
    }
    return chosen;
  }

  /** How many of the choices behind the disclosure are made, said on it while it is closed or open. */
  function lcCountMore() {
    const count = $("lcMoreCount");
    if (!count) return;
    const made = [...count.closest("details").querySelectorAll("select")].filter(s => s.value).length;
    count.textContent = made ? `(${made} chosen)` : "";
  }

  /** The title follows the layers chosen until the reader writes one, in the language they read. */
  function lcNameIt() {
    if (lcEditing || lcNamed || !$("lcTitle")) return;
    const [one, two] = Object.values(lcParts).map(lcLayerOf).filter(Boolean).map(l => l.title || l.name);
    const say = (key, ...values) => (typeof GraticulaI18n !== "undefined" && GraticulaI18n.t // eslint-disable-line no-undef
      ? GraticulaI18n.t(key, ...values) : key.replace(/\{(\d)\}/g, (_, i) => values[i])); // eslint-disable-line no-undef
    $("lcTitle").value = !one ? "" : two && two !== one ? say("Addresses in {0} and {1}", one, two) : say("Addresses in {0}", one);
  }

  /**
   * The form as it is: `{ asked }`, what the server is sent; or `{ text, control }`, why it cannot be sent and the control
   * that is about.
   */
  function lcCheck() {
    const from = {};
    for (const [name, part] of Object.entries(lcParts)) {
      if ($(part.select).value === "lost") return { text: LC_LOST, control: $(part.select) };
      const layer = lcLayerOf(part);
      if (!layer) continue;
      if (!part.fields.length) return { text: "Choose a layer whose fields can be read.", control: $(part.select) };
      const fields = lcChosen(part);
      const problem = part.problem(fields);
      if (problem) return { text: problem.text, control: $(part.role + problem.role) || $(part.select) };
      from[name] = { folder: layer.folder || null, service: layer.service, layer: layer.layerIndex, fields };
    }
    if (!from.points && !from.streets) {
      return { text: "Choose a layer of address points, a layer of street lines, or both.", control: $(lcParts.points.layers.length ? "lcLayer" : "lcStreetLayer") };
    }
    const title = $("lcTitle").value.trim();
    if (!title) return { text: "Give the locator a title.", control: $("lcTitle") };
    return { asked: { title, ...(from.points || {}), ...(from.streets ? { streets: from.streets } : {}) } };
  }

  /** What the form asks the server for, or null when it refused and said why (ADR-380 §5.6). */
  function lcAsked() {
    // The layer read says where it is: still reading, failed with its cause, or found nothing to build from.
    const waiting = lcLayerSentence(lcLayerState, lcLayerFailure);
    if (waiting) {
      if (lcLayerState === "reading") lcSay(waiting); else lcRefuse(waiting);
      return null;
    }
    const { asked, text, control } = lcCheck();
    if (asked) return asked;
    const closed = control.closest("details:not([open])");
    if (closed) closed.open = true;
    lcRefuse(text, control);
    return null;
  }

  /**
   * After any change, whether what was refused is still so: a rule about two fields is as often mended in the other one. The
   * focus and the fields not marked are left alone.
   */
  function lcRecheckForm() {
    const marked = [...document.querySelectorAll('#addItemBody [aria-invalid="true"]')];
    if (!marked.length || !$("lcTitle")) return;
    const now = lcCheck();
    let left = 0;
    for (const field of marked) {
      const still = field.value === "lost" || (now.control === field && now.text === ($(`${field.id}-error`) || {}).textContent);
      if (still) left++; else lcClearErrors(field);
    }
    if (!left && $("lcSays").classList.contains("bad-inline")) lcSay("");
  }

  /**
   * A refusal (L6): about a field, it is said under that field — aria-invalid, aria-describedby and the danger border —
   * and the status line only sums it up; about anything else (the server's answer), it is the status line's.
   */
  function lcRefuse(text, control) {
    lcClearErrors();
    const field = control && control.matches && control.matches("#addItemBody select, #addItemBody input") ? control : null;
    if (field) {
      lcMark(field, text);
      lcSay(lcEditing ? "Not saved: one field needs attention." : "Not made: one field needs attention.", true);
    } else {
      lcSay(text, true);
    }
    if (control) control.focus();
    (field ? $(`${field.id}-error`) : $("lcSays"))?.scrollIntoView({ block: "nearest" });
  }

  /** Marks a field with what is wrong with it, said under it. */
  function lcMark(field, text) {
    const id = `${field.id}-error`;
    let error = $(id);
    if (!error) {
      error = document.createElement("p");
      error.id = id;
      error.className = "lc-error";
      field.after(error);
    }
    error.textContent = text;
    error.hidden = false;
    field.setAttribute("aria-invalid", "true");
    const was = (field.getAttribute("aria-describedby") || "").split(/\s+/).filter(x => x && x !== id);
    field.setAttribute("aria-describedby", [...was, id].join(" "));
  }

  /** Takes every field's error away, or one field's; called before a new refusal and when what it says is no longer so. */
  function lcClearErrors(only) {
    for (const field of document.querySelectorAll("#addItemBody [aria-invalid=\"true\"]")) {
      if (only && field !== only) continue;
      field.removeAttribute("aria-invalid");
      const id = `${field.id}-error`;
      const rest = (field.getAttribute("aria-describedby") || "").split(/\s+/).filter(x => x && x !== id);
      if (rest.length) field.setAttribute("aria-describedby", rest.join(" ")); else field.removeAttribute("aria-describedby");
      const error = $(id);
      if (error) { error.hidden = true; error.textContent = ""; }
    }
  }

  /** What a source that is not in the editor's list is marked with. */
  const LC_LOST = "This layer is not among your layers. Choose another, or None to leave it out of the locator.";

  /** The Edit fields form as it opened, to tell a change from none (L6). */
  let lcEditStart = null;

  /** Whether the reader has chosen a field or written a title in the New locator form; a layer and what it filled in are not that. */
  let lcTouched = false;

  /** Whether the title is the reader's own. */
  let lcNamed = false;

  function lcFormNow() {
    return { layer: $("lcLayer") ? $("lcLayer").value : "", fields: lcChosen(lcParts.points),
      streetLayer: $("lcStreetLayer") ? $("lcStreetLayer").value : "", streets: lcChosen(lcParts.streets), title: $("lcTitle") ? $("lcTitle").value.trim() : "" };
  }

  /** True to leave the form: it is not on screen, nothing was changed, or the reader agreed to lose it. */
  function lcMayDiscard() {
    if (!$("lcTitle") || lcBusy) return true;
    if (!lcEditing) return !lcTouched || confirm("Discard the new locator?");
    if ( !lcChanged(lcEditStart, lcFormNow())) return true;
    return confirm(`Discard your changes to ${lcEditing.title || "this locator"}?`);
  }

  async function lcCreate(button) {
    // Busy is aria-disabled, not disabled: a disabled button drops the focus to the page (design review 2026-12-08).
    if (lcBusy) return;
    const asked = lcAsked();
    if (!asked) return;
    lcBusy = true;
    button.setAttribute("aria-disabled", "true");
    lcSay("Building the locator's index…");
    try {
      const answer = await lcJson("/content/locators", {
        method: "POST", headers: lcHeaders(true), body: JSON.stringify(asked),
      });
      lcBusy = false;
      lcTry(answer.locator, answer.warning, "Created. Try an address.");
    } catch (e) {
      lcBusy = false;
      button.removeAttribute("aria-disabled");
      lcRefuse(`The locator was not made: ${e.message}.`, button);
    }
  }

  /** Sends the changed definition (D-528), then shows the item page again with what the rebuild found. */
  async function lcSaveEdit(button) {
    if (lcBusy || !lcEditing) return;
    const asked = lcAsked();
    if (!asked) return;
    lcBusy = true;
    button.setAttribute("aria-disabled", "true");
    lcSay("Saving and building the locator's index again…");
    const id = lcEditing.id;
    try {
      const answer = await lcJson(`/content/locators/${encodeURIComponent(id)}`, {
        method: "POST", headers: lcHeaders(true), body: JSON.stringify(asked),
      });
      lcBusy = false;
      lcEditing = null;
      $("addItem").close();
      // The item page drawn again from the server; once its locator section is there, the cursor goes back to Edit fields
      // and the sentence is said in its status line (lcItem reads lcAfterEdit).
      lcAfterEdit = answer.warning ? ["Saved, but the index was not built:", answer.warning] : ["Saved.", lcIndexLine(answer.locator.index)];
      // eslint-disable-next-line no-undef
      if (typeof showDocumentItem === "function") await showDocumentItem(id);
      // The same item drawn again keeps its locator section (console.js), so the section is drawn here, from the server.
      // eslint-disable-next-line no-undef
      const doc = typeof docOpen !== "undefined" && docOpen && docOpen.id === id ? docOpen : { id, kind: "locator", sharing: "private", groups: [] };
      await lcItem(doc, $("docLocator"));
    } catch (e) {
      lcBusy = false;
      button.removeAttribute("aria-disabled");
      lcRefuse(`Not saved: ${e.message}.`, button);
    }
  }

  /** Opens the locator form on a locator's item page to change its layer, fields or title (D-528). */
  function lcEdit(button) {
    const box = button.closest("[data-lc-id]");
    const locator = box && box.lcLocator;
    if (!locator) return;
    // eslint-disable-next-line no-undef
    if (typeof addItemOpener !== "undefined") addItemOpener = button;
    lcDraw({ id: box.dataset.lcId, title: box.dataset.lcTitle || locator.title, source: locator.source, fields: locator.fields, streets: locator.streets });
    $("addItem").showModal();
    $("lcLayer").focus();
  }

  function lcTry(locator, warning, said) {
    lcStyle();
    lcTrying = locator;
    $("addItemTitle").textContent = `Try ${locator.title}`;
    const index = locator.index || {};
    const points = index.points ? `${Number(index.points).toLocaleString("en-US")} address points. ` : "";
    const lines = index.segments ? `${Number(index.segments).toLocaleString("en-US")} street lines. ` : "";
    $("addItemBody").innerHTML = `
      <p class="hint"><span>${lcEscape(points)}</span> <span>${lcEscape(lines)}</span> Type an address the way people write it — misspelled, abbreviated, Turkish or
        English. Each candidate shows the score out of 100 the locator gives it. <span>${lcEscape(warning || "")}</span></p>
      <p class="hint lc-address">Its address: <code>${lcEscape(locator.url)}</code>. <span>Shared with</span>:
        <span>${lcEscape(lcSharingLabel(locator.sharing))}</span> — <a href="#/item/${encodeURIComponent(locator.id)}" id="lcItemLink">open its page</a>
        to share it, rebuild it or delete it.</p>
      ${lcTryMarkup("lc")}`;
    $("addItemFoot").innerHTML = `
      <button type="button" class="ghost" id="lcToList">All locators</button>
      <span class="fill"></span>
      <button type="button" class="primary" id="lcDone">Done</button>`;
    $("lcQuery").focus();
    // The status region is on the page before its sentence, so a screen reader says it.
    if (said) setTimeout(() => { if ($("lcTrySays")) $("lcTrySays").textContent = said; }, 150);
  }

  // ---------- the wider-sharing notice (design review 2026-12-09, L1) ----------

  const lcNoticeIcon = `<svg class="ico" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"
    stroke-linejoin="round" aria-hidden="true" focusable="false"><path d="M12 3 2 21h20L12 3z"/><path d="M12 10v5M12 18v.01"/></svg>`;

  /**
   * The notice, in the product's notice band (the two-step sign-in one): an icon, the tinted surface, a full border, a
   * bold first line and its two actions. `p` prefixes its ids. "Share the layer…" is offered to whoever may share the
   * layer (console.js opens the service's Share for `data-share`); "Change who can use this locator…" opens this item's
   * Share when `onPage` (console.js `data-doc-share-pill`), or goes to the locator's page from elsewhere.
   */
  function lcNoticeHtml(notice, p, opts) {
    if (!notice) return "";
    const share = opts.mayShareLayer ? `<button type="button" class="tiny" data-share="${lcEscape(opts.service)}">Share the layer…</button>` : "";
    const mine = opts.onPage
      ? `<button type="button" class="tiny" data-doc-share-pill>Change who can use this locator…</button>`
      : `<a class="tiny" href="#/item/${encodeURIComponent(opts.locatorId)}">Change who can use ${lcEscape(opts.locatorTitle || "this locator")}…</a>`;
    return `<div class="factornotice lc-notice" id="${p}" role="note" aria-labelledby="${p}Lead">${lcNoticeIcon}
      <div class="lc-notice-body"><p><b id="${p}Lead">${lcEscape(notice.lead)}</b> ${notice.body.map(t => `<span>${lcEscape(t)}</span>`).join(" ")}</p>
      <p class="lc-notice-acts">${share}${mine}</p></div></div>`;
  }

  // ---------- the item page ----------

  /** Fills a locator's item page section: what it is built from, its index, Rebuild, and a try box. */
  async function lcItem(doc, box) {
    if (!box) return;
    box.hidden = true;
    box.innerHTML = "";
    if (!doc || doc.kind !== "locator") return;
    lcStyle();
    let locator;
    try {
      locator = await lcJson(`/content/locators/${encodeURIComponent(doc.id)}`);
    } catch (e) {
      box.innerHTML = `<h2>Locator</h2><p class="bad-inline">Its definition could not be read: ${lcEscape(e.message)}.</p>`;
      box.hidden = false;
      return;
    }
    // D-529: who may use the locator and may not open its layer — said to whoever manages it, who chose its sharing.
    lcSource = { id: doc.id, layers: lcSourcesOf(locator) };
    lcItemDoc = doc;
    const wider = lcItemNotice(doc);
    const from = (heading, held, source, roles, fields, shared) => !source ? "" : `
        <dt>${heading}</dt><dd>${shared && shared.name ? `<span translate="no">${lcEscape(shared.name)}</span> · ` : ""}<a href="#/service/${lcEscape(lcServiceOf(source))}" translate="no">${lcEscape(lcServiceOf(source))}</a> (<span>Layer ${lcEscape(String(source.layer ?? ""))}</span>)</dd>
        <dt>${held}</dt><dd>${roles.filter(r => fields && fields[r.role])
          .map(r => `<span>${lcEscape(r.label)}</span>: <code translate="no">${lcEscape(fields[r.role])}</code>`).join("<br>") || "—"}</dd>`;
    box.innerHTML = `
      <h2>Locator</h2>
      ${wider}
      <dl class="lc-facts">
        <dt>Service URL</dt><dd><code class="lc-url">${lcEscape(locator.url).replace(/\//g, "/<wbr>")}</code>
          <button type="button" class="tiny" data-copy="${lcEscape(locator.url)}" data-copied="The locator's URL is on the clipboard."
            aria-label="Copy the locator's URL">Copy</button></dd>
${from("Address points", "Point fields", locator.source, lcRoles, locator.fields, locator.sourceSharing)}${
          from("Street lines", "Street fields", locator.streets, lcStreetRoles, locator.streets && locator.streets.fields, locator.streetsSharing)}
        <dt>Index</dt><dd id="lcItemIndex">${lcEscape(lcIndexLine(locator.index))}</dd>
      </dl>
      ${locator.mayManage ? `<button type="button" id="lcEdit">Edit fields</button>
        <button type="button" id="lcRebuild" aria-describedby="lcItemSays">Rebuild</button>
        <span class="hint">Reads its layers again now. A locator of hosted layers is rebuilt on its own when one of them changes.</span>` : ""}
      <p class="hint" id="lcItemSays" role="status" aria-live="polite"></p>
      <h3 id="lcItemTryHead" tabindex="-1">Try an address</h3>
      ${lcTryMarkup("lcItem")}`;
    box.dataset.lcUrl = locator.url;
    box.dataset.lcId = doc.id;
    box.dataset.lcTitle = doc.title || locator.title;
    box.lcLocator = locator;
    box.hidden = false;
    if (lcOpening === doc.id) {
      // Come from the Try step: the page is announced by its title, not left at the top of the document.
      lcOpening = null;
      $("docTitle")?.focus();
    }
    if (lcAfterEdit && $("lcEdit")) {
      const said = lcAfterEdit;
      lcAfterEdit = null;
      $("lcEdit").focus();
      setTimeout(() => { lcSayBoth($("lcItemSays"), ...said); }, 150);
    }
  }

  /** The locator whose page the dialog's link is opening, or null. */
  let lcOpening = null;

  /** Says two sentences in one status line, each its own text, so that each is found in the reader's language. */
  function lcSayBoth(says, first, second) {
    if (says) says.innerHTML = `<span>${lcEscape(first)}</span> <span>${lcEscape(second)}</span>`;
  }

  async function lcRebuild(button) {
    if (button.getAttribute("aria-disabled") === "true") return;
    const box = button.closest("[data-lc-id]");
    const says = $("lcItemSays");
    button.setAttribute("aria-disabled", "true");
    says.textContent = "Rebuilding…";
    try {
      const locator = await lcJson(`/content/locators/${encodeURIComponent(box.dataset.lcId)}/rebuild`, { method: "POST", headers: lcHeaders() });
      $("lcItemIndex").textContent = lcIndexLine(locator.index);
      lcSayBoth(says, "Rebuilt.", lcIndexLine(locator.index));
    } catch (e) {
      says.textContent = `Not rebuilt: ${e.message}.`;
    }
    button.removeAttribute("aria-disabled");
  }

  /** Whether the server holds several organizations, as console.js knows it; true when it cannot say. */
  // eslint-disable-next-line no-undef
  const lcMultiTenant = () => (typeof isMultiTenant === "function" ? !!isMultiTenant() : true);

  /** The locator item page's source layers and their sharing, which the share dialog compares its choice with: `{ id, layers }`. */
  let lcSource = null;

  /** A source's service, with its folder. */
  const lcServiceOf = source => `${source.folder ? source.folder + "/" : ""}${source.service || ""}`;

  /** A locator's source layers whose sharing the reader is told, as `lcWorst` reads them. */
  function lcSourcesOf(locator) {
    return [
      locator.source && locator.sourceSharing && { layer: lcServiceOf(locator.source), sharing: locator.sourceSharing, points: locator.index && locator.index.points },
      locator.streets && locator.streetsSharing && { layer: lcServiceOf(locator.streets), sharing: locator.streetsSharing },
    ].filter(Boolean);
  }

  /** The document the share dialog is open for. */
  let lcShareDoc = null;

  /** The share dialog's choice, in the words lcBeyond reads. */
  function lcShareChoice() {
    return {
      sharing: (document.querySelector('input[name="docShareScope"]:checked') || {}).value || "private",
      // Until the dialog's group list has arrived, the groups it is saved with are the ones it has.
      groups: document.querySelector("[data-doc-group]")
        ? [...document.querySelectorAll("[data-doc-group]:checked")].map(b => b.dataset.docGroup)
        : (lcShareDoc && lcShareDoc.groups) || [],
    };
  }

  function lcShareSay() {
    const warn = $("lcShareWarn");
    if (!warn || !lcSource) return;
    const worst = lcWorst(lcShareChoice(), lcSource.layers, lcMultiTenant());
    const sentence = worst ? lcBeyondSentence(worst.beyond, worst.layer, worst.sharing) : "";
    // Said again only when it changed, since the region is read out; the words on screen may be another language's.
    if (warn.dataset.said === sentence) return;
    warn.dataset.said = sentence;
    const notice = worst && lcBeyondNotice(worst.beyond, worst.layer, worst.sharing);
    warn.innerHTML = notice ? [notice.lead, ...notice.body].map(t => `<span>${lcEscape(t)}</span>`).join(" ") : "";
  }

  /** The scope chosen before the one now, so Cancel in the public question puts it back. */
  let lcLastScope = null;

  /**
   * L3: choosing Everyone, when the layer is narrower, asks first. A dialog of its own over the share dialog: its first
   * button is Cancel, which puts the earlier choice back.
   */
  function lcAskPublic(radio, narrower) {
    let ask = $("lcPublicAsk");
    if (!ask) {
      ask = document.createElement("dialog");
      ask.id = "lcPublicAsk";
      ask.setAttribute("aria-labelledby", "lcPublicAskTitle");
      ask.setAttribute("aria-describedby", "lcPublicAskText");
      ask.innerHTML = `<h2 id="lcPublicAskTitle">Make these addresses public?</h2>
        <p id="lcPublicAskText"></p>
        <div class="lc-ask-acts">
          <button type="button" class="ghost" id="lcPublicNo" autofocus>Cancel</button>
          <button type="button" class="danger" id="lcPublicYes">Make public</button></div>`;
      document.body.appendChild(ask);
      ask.addEventListener("click", event => {
        if (event.target.id === "lcPublicNo") ask.close("no");
        else if (event.target.id === "lcPublicYes") ask.close("yes");
      });
    }
    $("lcPublicAskText").textContent = lcPublicQuestion((lcShareDoc && lcShareDoc.title) || "this locator", narrower);
    ask.returnValue = "";
    ask.onclose = () => {
      if (ask.returnValue === "yes") { radio.focus(); lcLastScope = "public"; return; }
      const back = document.querySelector(`input[name="docShareScope"][value="${CSS.escape(lcLastScope || "private")}"]`);
      if (back) { back.checked = true; back.dispatchEvent(new Event("change", { bubbles: true })); back.focus(); }
    };
    ask.showModal();
    $("lcPublicNo").focus();
  }

  function lcShareChange(event) {
    const t = event.target;
    if (t instanceof Element && t.matches('input[name="docShareScope"]') && t.checked) {
      const worst = t.value === "public" && lcLastScope !== "public" && lcSource
        ? lcWorst({ sharing: "public", groups: [] }, lcSource.layers, lcMultiTenant()) : null;
      if (worst && worst.beyond.includes("anonymous")) {
        lcShareSay();
        lcAskPublic(t, lcSource.layers.filter(s => lcBeyond({ sharing: "public", groups: [] }, s.sharing, lcMultiTenant()).includes("anonymous")));
        return;
      }
      lcLastScope = t.value;
    }
    lcShareSay();
  }

  /**
   * Called by console.js once the share dialog is open for a locator: a line, in a region with aria-live that is in the
   * dialog before it speaks, saying who the choice on screen would let use the locator without opening its layer.
   */
  function lcShareWarning(doc) {
    const body = $("docShareBody");
    if (!body || !doc || doc.kind !== "locator" || !lcSource || lcSource.id !== doc.id || $("lcShareWarn")) return;
    lcShareDoc = doc;
    const warn = document.createElement("p");
    warn.id = "lcShareWarn";
    warn.className = "warn-inline lc-wider";
    warn.setAttribute("aria-live", "polite");
    body.insertBefore(warn, $("docShareSays"));
    lcLastScope = (document.querySelector('input[name="docShareScope"]:checked') || {}).value || doc.sharing || "private";
    // L5: the choices are described by the warning, which also speaks when it changes.
    const choices = document.querySelector('input[name="docShareScope"]')?.closest("fieldset, [role=radiogroup]");
    if (choices) {
      const was = (choices.getAttribute("aria-describedby") || "").split(/\s+/).filter(x => x && x !== "lcShareWarn");
      choices.setAttribute("aria-describedby", [...was, "lcShareWarn"].join(" "));
    }
    // The dialog's groups arrive later; a change to any choice says the line again.
    if (!body.dataset.lcListens) { body.dataset.lcListens = "1"; body.addEventListener("change", lcShareChange); }
    setTimeout(lcShareSay, 150);
  }

  root.GraticulaLocatorStudio.lcItem = lcItem;
  root.GraticulaLocatorStudio.lcShareWarning = lcShareWarning;

  /** The item page's warning again, for the sharing the document has now — after a share is saved (D-529). */
  function lcRefresh(doc) {
    const box = $("docLocator");
    if (!box || !doc || doc.kind !== "locator" || !lcSource || lcSource.id !== doc.id || box.dataset.lcId !== doc.id) return;
    lcItemDoc = doc;
    const html = lcItemNotice(doc);
    const line = $("lcItemWider");
    // The control that had the focus inside the notice keeps it when the notice is redrawn the same.
    const held = line && line.contains(document.activeElement) ? document.activeElement.getAttribute("data-share") !== null ? "[data-share]" : "[data-doc-share-pill]" : null;
    if (line) line.remove();
    if (html) {
      box.querySelector("h2")?.insertAdjacentHTML("afterend", html);
      if (held) $("lcItemWider")?.querySelector(held)?.focus();
    } else if (held) {
      // Nothing left to warn about: the cursor goes to the card's own line, which says so.
      const says = $("lcItemSays");
      if (says) says.textContent = "Its layers are now shared at least as widely as this locator.";
      ($("lcEdit") || box.querySelector("h2"))?.focus();
    }
  }

  /** The locator item page's notice for the sharing the document has now, or "". */
  function lcItemNotice(doc) {
    if (!lcSource) return "";
    const worst = lcWorst({ sharing: doc.sharing, groups: doc.groups || [] }, lcSource.layers, lcMultiTenant());
    if (!worst) return "";
    return lcNoticeHtml(lcBeyondNotice(worst.beyond, worst.layer, worst.sharing), "lcItemWider",
      { mayShareLayer: !!worst.sharing.mayManage, service: worst.layer, onPage: true });
  }

  /** The document the item page's locator section was drawn for. */
  let lcItemDoc = null;

  /** After the layer's Share closes, its sharing is read again and the notice follows it. */
  async function lcRecheck() {
    if (!lcItemDoc || !lcSource) return;
    try {
      const locator = await lcJson(`/content/locators/${encodeURIComponent(lcItemDoc.id)}`);
      const layers = lcSourcesOf(locator);
      if (!layers.length || !lcSource || lcSource.id !== lcItemDoc.id) return;
      lcSource.layers = layers;
      lcRefresh(lcItemDoc);
    } catch { /* the notice stays as it was */ }
  }

  root.GraticulaLocatorStudio.lcRefresh = lcRefresh;

  /** What the last Used by read found, by service, so a redraw of the layer's page draws it at once. */
  const lcUsedSeen = new Map();
  const lcUsedAt = new Map();

  function lcUsedHtml(service, rows) {
    if (!rows.length) return "";
    const items = rows.map(r => `<li><a href="#/item/${encodeURIComponent(r.locator.id)}" translate="no">${lcEscape(r.locator.title)}</a>
      <span class="lc-type">· <span>${lcEscape(lcSharingLabel(r.locator.sharing))}</span></span></li>`).join("");
    const notices = rows.filter(r => r.notice).map((r, i) => lcNoticeHtml(r.notice, `lcUsedWider${i}`, {
      mayShareLayer: r.mayShareLayer, service, onPage: false, locatorId: r.locator.id, locatorTitle: r.locator.title,
    })).join("");
    // A heading at the level of the card's own (Description), since the list is a part of that card.
    return `<h4>Used by</h4><ul class="lc-used">${items}</ul>${notices}`;
  }

  /**
   * L4: a layer's page lists the locators built from it that the reader can see, and warns, as the locator's own page
   * does, when one is shared more widely than the layer. Called by console.js each time the page's head card is drawn;
   * `focused` is the id or attribute of the control that had the focus in the old card.
   */
  async function lcUsedBy(item, host, focused) {
    if (!host || !item || !item.name) return;
    lcStyle();
    const service = item.name;
    const put = rows => {
      const now = $("lcUsedByHost");
      if (!now || now.dataset.lcService !== service) return;
      const html = lcUsedHtml(service, rows);
      if (now.innerHTML === html) return;
      now.innerHTML = html;
      now.hidden = !html;
      if (focused) now.querySelector(focused)?.focus();
    };
    host.dataset.lcService = service;
    host.hidden = true;
    if (lcUsedSeen.has(service)) put(lcUsedSeen.get(service));
    // The head card is drawn several times as the page loads; one read in a few seconds is enough.
    if (Date.now() - (lcUsedAt.get(service) || 0) < 5000) return;
    lcUsedAt.set(service, Date.now());
    try {
      const listed = await lcJson(`/content/locators?source=${encodeURIComponent(service)}`);
      const rows = [];
      for (const locator of listed.locators || []) {
        let notice = null;
        let mayShareLayer = false;
        if (locator.mayManage) {
          const full = await lcJson(`/content/locators/${encodeURIComponent(locator.id)}`).catch(() => null);
          // This page's own layers alone: the locator's other layer is another service's matter.
          const worst = full && lcWorst({ sharing: locator.sharing, groups: [] }, lcSourcesOf(full).filter(s => s.layer === service), lcMultiTenant());
          if (worst) {
            mayShareLayer = !!worst.sharing.mayManage;
            // On the layer's page the notice names the locator it is about.
            notice = lcBeyondNotice(worst.beyond, service, worst.sharing, locator.title);
          }
        }
        rows.push({ locator, notice, mayShareLayer });
      }
      lcUsedSeen.set(service, rows);
      put(rows);
    } catch { /* the page has nothing to add */ }
  }

  root.GraticulaLocatorStudio.lcUsedBy = lcUsedBy;

  document.addEventListener("change", event => {
    if (!(event.target instanceof Element)) return;
    if (!$("lcTitle") || !event.target.closest("#addItemBody")) return;
    if (event.target.matches("select[data-role]")) { lcTouched = true; lcCountMore(); }
    if (event.target.id === "lcLayer") lcChooseLayer(lcParts.points);
    if (event.target.id === "lcStreetLayer") lcChooseLayer(lcParts.streets);
    lcRecheckForm();
  });

  document.addEventListener("input", event => {
    if (!(event.target instanceof Element) || event.target.id !== "lcTitle") return;
    lcTouched = lcNamed = !!event.target.value.trim();
    lcRecheckForm();
  });

  // Esc and the X ask, as Cancel does, before a changed layer or mapping is thrown away (L6, and the review of 2026-12-29).
  document.addEventListener("cancel", event => {
    if (event.target instanceof Element && event.target.id === "addItem" && !lcMayDiscard()) event.preventDefault();
  }, true);
  document.addEventListener("click", event => {
    if (event.target instanceof Element && event.target.closest("#addItemClose") && !lcMayDiscard()) { event.preventDefault(); event.stopPropagation(); }
  }, true);

  // The layer's Share closed: its sharing may have moved, and the locator page's notice follows (L1).
  document.addEventListener("close", event => {
    if (event.target instanceof Element && event.target.id === "share" && lcItemDoc && $("docLocator")?.dataset.lcId === lcItemDoc.id) lcRecheck();
  }, true);

  document.addEventListener("submit", event => {
    const form = event.target instanceof Element ? event.target.closest("form[data-lc-try]") : null;
    if (!form) return;
    event.preventDefault();
    const p = form.dataset.lcTry;
    const url = p === "lc" ? lcTrying && lcTrying.url : form.closest("[data-lc-url]") && form.closest("[data-lc-url]").dataset.lcUrl;
    if (url) lcFind(p, url);
  });

  document.addEventListener("click", event => {
    const t = event.target instanceof Element ? event.target.closest("#kindLocator, #lcBack, #lcCancel, #lcCreate, #lcSaveEdit, #lcEdit, #lcToList, #lcDone, .lc-try, #lcRebuild, #lcItemTryGo, #lcItemLink, .lc-open") : null;
    if (!t) return;
    // Each of these leaves the form for something else.
    if ((t.id === "lcBack" || t.matches(".lc-try, .lc-open")) && !lcMayDiscard()) { event.preventDefault(); return; }
    if (t.id === "kindLocator" || t.id === "lcToList") lcDraw(null);
    else if (t.id === "lcBack") {
      // The New item dialog's first screen, which console.js draws.
      if (typeof drawAddItem === "function") { itemStep = "item"; drawAddItem(); } // eslint-disable-line no-undef
    } else if (t.id === "lcCancel" || t.id === "lcDone") { if (t.id === "lcDone" || lcMayDiscard()) $("addItem").close(); }
    else if (t.id === "lcCreate") lcCreate(t);
    else if (t.id === "lcSaveEdit") lcSaveEdit(t);
    else if (t.id === "lcEdit") lcEdit(t);
    else if (t.id === "lcRebuild") lcRebuild(t);
    else if (t.id === "lcItemTryGo") {
      // The page's main task: the try box, in view, with the cursor in it.
      const query = $("lcItemQuery");
      if (query) { query.scrollIntoView({ block: "center" }); query.focus(); }
    }
    else if (t.id === "lcItemLink" || t.classList.contains("lc-open")) {
      lcOpening = decodeURIComponent((t.getAttribute("href") || "").split("/").pop());
      $("addItem").close();
    }
    else if (t.classList.contains("lc-try")) {
      const found = ($("lcList").lcLocators || []).find(l => l.id === t.dataset.lc);
      if (found) lcTry(found);
    }
  });
})(typeof globalThis !== "undefined" ? globalThis : this);
