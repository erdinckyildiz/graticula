/*
  Studio's Forms and Dashboards apps: a gallery of the reader's own and of those shared with them, as Survey123's website
  and ArcGIS Dashboards' home keep them — owner, 2026-12-13, after the app launcher: *"Hayır arcgis in survey123 ü gibi
  bir yapıdan bahsetmiştim"*, and asked whether dashboards should have the same, *"Evet, Forms ile birlikte"*.
  ADR-353.

  /studio/forms, /studio/dashboards and /studio/experiences (ADR-361). A card opens the item's own page, where a form shows Survey123's tabs (Overview,
  Design, Analyze, Data, Collaborate — console.js's drawDocTabs) and a dashboard its Open and Edit; nothing a card offers
  is a second copy of those pages. New form is Survey123's New survey page cut to what this server makes: a blank form
  in the designer, an XLSForm workbook, or the assistant. New dashboard is New item's dashboard step.

  Its own file, every name in it starts with `ag`: console.js's classic scripts share one namespace. It reads the
  helpers console.js declares (api, h, day, pill, num, pathOf, showView, navigateTo) when it is called, never before.
*/
"use strict";

/** What differs between the two apps; the rest is one gallery. */
const AG_APPS = {
  forms: {
    kind: "form", title: "Forms", one: "form", many: "forms",
    mine: "My forms", shared: "Shared with me", organization: "My organization", favorites: "Favorites",
    about: "Forms people fill in, online or offline, and the answers they send.",
    make: "New form",
    none: "You have no forms yet.", noneShared: "No form is shared with you.",
    noneOrganization: "Nobody else in the organization has a form.",
    noneFavorite: "No form is among your favorites. Add one with the star on its card.",
    glyph: '<rect x="5" y="3" width="14" height="18" rx="2"/><path d="M9 8h6M9 12h6M9 16h3"/>',
  },
  dashboards: {
    kind: "dashboard", title: "Dashboards", one: "dashboard", many: "dashboards",
    mine: "My dashboards", shared: "Shared with me", organization: "My organization", favorites: "Favorites",
    about: "Indicators, charts, lists and maps that filter one another.",
    make: "New dashboard",
    none: "You have no dashboards yet.", noneShared: "No dashboard is shared with you.",
    noneOrganization: "Nobody else in the organization has a dashboard.",
    noneFavorite: "No dashboard is among your favorites. Add one from a card's menu.",
    glyph: '<rect x="3" y="3" width="18" height="18" rx="2"/><path d="M7 16v-3M12 16V8M17 16v-5"/>',
  },
  // ADR-361 §5.9: Experience Builder's home, the experiences this server builds and runs.
  experiences: {
    kind: "webexperience", title: "Experience Builder", one: "experience", many: "experiences",
    mine: "My experiences", shared: "Shared with me", organization: "My organization", favorites: "Favorites",
    about: "Pages of text, pictures, maps, tables and charts, built by placing widgets.",
    make: "New experience",
    none: "You have no experiences yet.", noneShared: "No experience is shared with you.",
    noneOrganization: "Nobody else in the organization has an experience.",
    noneFavorite: "No experience is among your favorites. Add one from a card's menu.",
    glyph: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M3 9h18M9 9v11"/>',
  },
  // ADR-384 §5.7: StoryMaps' home — stories, briefings and collections — and Instant Apps'.
  stories: {
    kind: "storymap", title: "Stories", one: "story", many: "stories",
    mine: "My stories", shared: "Shared with me", organization: "My organization", favorites: "Favorites",
    about: "Words, pictures, maps and charts told in order: stories, briefings and collections.",
    make: "New story",
    none: "You have no stories yet.", noneShared: "No story is shared with you.",
    noneOrganization: "Nobody else in the organization has a story.",
    noneFavorite: "No story is among your favorites. Add one from a card's menu.",
    glyph: '<path d="M4 5a2 2 0 0 1 2-2h13v15H6a2 2 0 0 0-2 2z"/><path d="M4 20a2 2 0 0 0 2 2h13v-4M8 8h7M8 12h5"/>',
    page: "/studio/story.html", tile: "kindStory",
  },
  instantapps: {
    kind: "webmappingapplication", variant: "instantapp", title: "Instant apps", one: "app", many: "apps",
    mine: "My apps", shared: "Shared with me", organization: "My organization", favorites: "Favorites",
    about: "A map or a scene with the tools you choose around it, made by answering a few questions.",
    make: "New app",
    none: "You have no instant apps yet.", noneShared: "No instant app is shared with you.",
    noneOrganization: "Nobody else in the organization has an instant app.",
    noneFavorite: "No instant app is among your favorites. Add one from a card's menu.",
    glyph: '<path d="M13 2L5 13h6l-1 9 8-12h-6z"/>',
    page: "/studio/experience.html", tile: "kindInstantApp",
  },
  // ADR-386 §5.8: sites, of ArcGIS Enterprise's kind and of ArcGIS Hub's; a site's pages are found in its builder.
  sites: {
    kind: "site", variant: "site", anyKind: true, title: "Sites", one: "site", many: "sites",
    mine: "My sites", shared: "Shared with me", organization: "My organization", favorites: "Favorites",
    about: "Web sites of your maps, apps and data, each with its pages, its search and its downloads.",
    make: "New site",
    none: "You have no sites yet.", noneShared: "No site is shared with you.",
    noneOrganization: "Nobody else in the organization has a site.",
    noneFavorite: "No site is among your favorites. Add one from a card's menu.",
    glyph: '<circle cx="12" cy="12" r="9"/><ellipse cx="12" cy="12" rx="4" ry="9"/><path d="M3 12h18"/>',
    page: "/studio/site.html", tile: "kindSite",
  },
  // ADR-385 §5.7: notebooks, opened on the page that runs them; there is no second door for editing.
  notebooks: {
    kind: "notebook", title: "Notebooks", one: "notebook", many: "notebooks",
    mine: "My notebooks", shared: "Shared with me", organization: "My organization", favorites: "Favorites",
    about: "Python run on the server, cell by cell, over your layers and images.",
    make: "New notebook",
    none: "You have no notebooks yet.", noneShared: "No notebook is shared with you.",
    noneOrganization: "Nobody else in the organization has a notebook.",
    noneFavorite: "No notebook is among your favorites. Add one from a card's menu.",
    glyph: '<rect x="5" y="3" width="15" height="18" rx="2"/><path d="M9 3v18M3 7h4M3 12h4M3 17h4M12 8h5M12 12h5"/>',
    page: "/studio/notebook.html", tile: "kindNotebook", oneDoor: true,
  },
  // ADR-387 §5.6: workflows, opened at their jobs; the design is a tab of the same page.
  workflows: {
    kind: "workflow", title: "Workflows", one: "workflow", many: "workflows",
    mine: "My workflows", shared: "Shared with me", organization: "My organization", favorites: "Favorites",
    about: "Jobs that go from step to step, with who does each and what is written down on the way.",
    more: ["/studio/workflow.html", "See the jobs that wait on you"],
    make: "New workflow",
    none: "You have no workflows yet.", noneShared: "No workflow is shared with you.",
    noneOrganization: "Nobody else in the organization has a workflow.",
    noneFavorite: "No workflow is among your favorites. Add one from a card's menu.",
    glyph: '<rect x="8" y="2.5" width="8" height="5" rx="1"/><rect x="2.5" y="16.5" width="8" height="5" rx="1"/><rect x="13.5" y="16.5" width="8" height="5" rx="1"/><path d="M12 7.5V12M6.5 16.5V12h11v4.5"/>',
    page: "/studio/workflow.html", tile: "kindWorkflow", oneDoor: true,
  },
  // ADR-404 §5.6: scheduled reports, opened at the ones that were made.
  reports: {
    kind: "scheduledreport", title: "Reports", one: "report", many: "reports",
    mine: "My reports", shared: "Shared with me", organization: "My organization", favorites: "Favorites",
    about: "Numbers, charts, tables and maps as a PDF, made on the day you choose and sent by e-mail.",
    make: "New report",
    none: "You have no reports yet.", noneShared: "No report is shared with you.",
    noneOrganization: "Nobody else in the organization has a report.",
    noneFavorite: "No report is among your favorites. Add one from a card's menu.",
    glyph: '<path d="M5 2.5h10l4 4v15H5z"/><path d="M8.5 17.5v-4M12 17.5v-7M15.5 17.5v-5"/>',
    page: "/studio/scheduled-report.html", tile: "kindReport", oneDoor: true,
  },
  // ADR-403 §5.7: data quality checks, opened at what they found.
  quality: {
    kind: "qualitycheck", title: "Data quality", one: "data quality check", many: "data quality checks",
    mine: "My checks", shared: "Shared with me", organization: "My organization", favorites: "Favorites",
    about: "Rules your layers have to keep. What breaks one is shown on a map and given to somebody to correct.",
    make: "New check",
    none: "You have no data quality checks yet.", noneShared: "No data quality check is shared with you.",
    noneOrganization: "Nobody else in the organization has a data quality check.",
    noneFavorite: "No data quality check is among your favorites. Add one from a card's menu.",
    glyph: '<path d="M3.5 6h10M3.5 12h6.5M3.5 18h6.5"/><path d="M13 16l3.2 3.5 5.3-8"/>',
    page: "/studio/quality.html", tile: "kindQuality", oneDoor: true,
  },
  // ADR-388 §5.6: knowledge graphs, opened at their chart.
  knowledge: {
    kind: "knowledge", title: "Knowledge graphs", one: "knowledge graph", many: "knowledge graphs",
    mine: "My knowledge graphs", shared: "Shared with me", organization: "My organization", favorites: "Favorites",
    about: "People, things, places and papers, and what ties them to one another.",
    make: "New knowledge graph",
    none: "You have no knowledge graphs yet.", noneShared: "No knowledge graph is shared with you.",
    noneOrganization: "Nobody else in the organization has a knowledge graph.",
    noneFavorite: "No knowledge graph is among your favorites. Add one from a card's menu.",
    glyph: '<circle cx="6" cy="6" r="3"/><circle cx="18" cy="8" r="3"/><circle cx="9" cy="18" r="3"/><path d="M8.9 6.5l6.2 1M7 8.8l1.3 6.3M15.9 10.2l-4.8 5.6"/>',
    page: "/studio/knowledge.html", tile: "kindKnowledge", oneDoor: true,
  },
};

/** Whole sentences per app, not a word put into one: a translation has to see the sentence (i18n.js). */
const AG_SAYS = {
  forms: { search: "Search forms", reading: "Reading your forms…", failed: "Your forms could not be read: {0}",
    none: "No form matches “{0}”.", one: "1 form", many: "{0} forms" },
  dashboards: { search: "Search dashboards", reading: "Reading your dashboards…", failed: "Your dashboards could not be read: {0}",
    none: "No dashboard matches “{0}”.", one: "1 dashboard", many: "{0} dashboards" },
  experiences: { search: "Search experiences", reading: "Reading your experiences…", failed: "Your experiences could not be read: {0}",
    none: "No experience matches “{0}”.", one: "1 experience", many: "{0} experiences" },
  stories: { search: "Search stories", reading: "Reading your stories…", failed: "Your stories could not be read: {0}",
    none: "No story matches “{0}”.", one: "1 story", many: "{0} stories" },
  instantapps: { search: "Search instant apps", reading: "Reading your instant apps…", failed: "Your instant apps could not be read: {0}",
    none: "No instant app matches “{0}”.", one: "1 app", many: "{0} apps" },
  sites: { search: "Search sites", reading: "Reading your sites…", failed: "Your sites could not be read: {0}",
    none: "No site matches “{0}”.", one: "1 site", many: "{0} sites" },
  notebooks: { search: "Search notebooks", reading: "Reading your notebooks…", failed: "Your notebooks could not be read: {0}",
    none: "No notebook matches “{0}”.", one: "1 notebook", many: "{0} notebooks" },
  workflows: { search: "Search workflows", reading: "Reading your workflows…", failed: "Your workflows could not be read: {0}",
    none: "No workflow matches “{0}”.", one: "1 workflow", many: "{0} workflows" },
  reports: { search: "Search reports", reading: "Reading your reports…", failed: "Your reports could not be read: {0}",
    none: "No report matches “{0}”.", one: "1 report", many: "{0} reports" },
  quality: { search: "Search data quality checks", reading: "Reading your data quality checks…", failed: "Your data quality checks could not be read: {0}",
    none: "No data quality check matches “{0}”.", one: "1 check", many: "{0} checks" },
  knowledge: { search: "Search knowledge graphs", reading: "Reading your knowledge graphs…", failed: "Your knowledge graphs could not be read: {0}",
    none: "No knowledge graph matches “{0}”.", one: "1 knowledge graph", many: "{0} knowledge graphs" },
};
const agSay = (key, value = "") => String(AG_SAYS[agState.app][key]).replace("{0}", value);

/** The gallery's state: which app, whose, what is typed, the order, how many are shown. */
const agState = { app: "forms", scope: "mine", filter: "", sort: "modified", shown: 24, docs: null, mayCreate: true };
const AG_PAGE = 24;

/** Opens an app's gallery — `/studio/forms` or `/studio/dashboards` (console.js route). */
async function showAppGallery(app, scope) {
  const changed = agState.app !== app;
  agState.app = AG_APPS[app] ? app : "forms";
  if (changed) { agState.filter = ""; agState.shown = AG_PAGE; }
  // ADR-362 §5.23: the second list is everybody else's. For a member that is what was shared with them; for an
  // administrator, who reads every item, it is the whole organization, and Shared with me was a false name for it.
  const others = agOthers();
  agState.scope = scope === "favorites" ? scope : scope === "shared" || scope === "organization" ? others : "mine";
  if (scope && scope !== agState.scope && scope !== "mine" && typeof history !== "undefined") {
    history.replaceState(history.state, "", pathOf(agState.scope === "mine" ? `#/${agState.app}` : `#/${agState.app}/${agState.scope}`));
  }
  agInstall();
  // The gallery's address is the list. New form is drawn inside this view and hides the list, so a reader who left it
  // open and went to Dashboards found Forms' choices under the Dashboards title (owner, 2026-12-16).
  agCloseMake(false);
  showView("view-apps", null);
  $("view-apps").dataset.app = agState.app;
  const a = AG_APPS[agState.app];
  document.title = `${a.title} · Graticula Studio`;
  $("agTitle").textContent = a.title;
  $("agAbout").textContent = a.about;
  if (a.more) { const way = document.createElement("a"); [way.href, way.textContent] = a.more; $("agAbout").append(" ", way); }
  $("agNew").textContent = a.make;
  $("agFilter").value = agState.filter;
  const search = agSay("search");
  $("agFilter").setAttribute("aria-label", search);
  $("agFilter").placeholder = search;
  $("agSort").value = agState.sort;
  agDrawScopes();
  $("agGrid").innerHTML = "";
  agRecordCounts.clear();
  // ADR-362 §5.24: Forms is closed to a viewer (owner, 2026-12-19). The page says why and offers nothing to press.
  const closed = agState.app === "forms" && typeof formsOpenToMe === "function" && !formsOpenToMe();
  $("agNew").hidden = closed || $("agNew").hidden;
  $("agFilter").hidden = closed || $("agFilter").hidden;
  $("view-apps").querySelector(".agbar").hidden = closed;
  $("agAbout").hidden = closed;
  if (closed) {
    agState.docs = null;
    $("agSays").textContent = "Your account may only view, so Forms is not open to it. A form shared with everyone opens for you from the link its owner sends.";
    $("agTitle").focus();
    return;
  }
  $("agSays").textContent = agSay("reading");
  $("agTitle").focus();
  try {
    // Survey123's favourites (June 2024) are the member's own list, the one Content's Favorites scope reads.
    // ADR-385: a notebook Python is on for says so on its card, since four may be on and each is ended where it runs.
    const [answer, , running] = await Promise.all([api("/content/documents"),
      typeof loadFavorites === "function" ? loadFavorites() : null,
      a.kind === "notebook" ? api("/content/notebooks").catch(() => null) : null]);
    agState.on = new Set((running?.open || []).map(o => o.item));
    agState.docs = (answer?.documents || []).filter(d => (a.anyKind || d.kind === a.kind) && (!a.variant || d.variant === a.variant));
    agState.mayCreate = answer?.mayCreate !== false;
    if (!agState.mayCreate) $("agNew").hidden = true;
  } catch (e) {
    agState.docs = null;
    $("agSays").textContent = agSay("failed", e.message || e);
    return;
  }
  agDraw();
}

/** The view, written once into the page beside the others. */
function agInstall() {
  if ($("view-apps")) return;
  const style = document.createElement("style");
  style.textContent = `
    #view-apps .aghead { display: flex; flex-wrap: wrap; align-items: flex-end; gap: 12px 24px; margin-bottom: 16px; }
    #view-apps .aghead > div:first-child { flex: 1 1 20rem; }
    #view-apps .aghead h1 { margin: 0 0 4px; }
    #view-apps .aghead h1:focus { outline: none; }
    #view-apps .aghead p { margin: 0; color: var(--muted); }
    #view-apps .agbar { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 16px; margin-bottom: 16px; }
    #view-apps .agbar input[type="search"] { flex: 1 1 16rem; max-width: 28rem; }
    #view-apps .agbar [hidden] { display: none; }
    #view-apps .agbar label { display: inline-flex; align-items: center; gap: 6px; white-space: nowrap; }
    #view-apps #agSays { margin: 0 0 12px; color: var(--muted); }
    #agGrid { list-style: none; margin: 0; padding: 0; display: grid; gap: 16px;
      grid-template-columns: repeat(auto-fill, minmax(280px, 1fr)); }
    #agGrid > li { display: flex; flex-direction: column; background: var(--surface); border: 1px solid var(--rule-strong);
      border-radius: var(--round); }
    /* The card's corners are on its picture, not a clip on the card: a clip would cut its menu off (ADR-362 §5.4). */
    #agGrid .agthumb { display: flex; align-items: center; justify-content: center; aspect-ratio: 16 / 9; overflow: hidden;
      background: var(--surface-2); color: var(--accent-ink); border-radius: var(--round) var(--round) 0 0; }
    #agGrid .agthumb img { width: 100%; height: 100%; object-fit: cover; display: block; }
    /* Without a picture the glyph needs a band, not a 16:9 box: a phone would show one card per screen. */
    #agGrid .agthumb.agnopic { aspect-ratio: auto; height: 72px; }
    #agGrid .agbody { padding: 12px 14px 8px; display: flex; flex-direction: column; gap: 6px; flex: 1 1 auto; }
    #agGrid .agbody h2 { font-size: 15px; margin: 0; line-height: 1.3; overflow-wrap: anywhere; }
    #agGrid .agbody h2 a { color: var(--ink); text-decoration: none; }
    #agGrid .agbody h2 a:hover { text-decoration: underline; }
    #agGrid .agbody h2 a::after { content: ""; position: absolute; inset: 0; }
    #agGrid > li { position: relative; }
    #agGrid .agmeta { margin: 0; font-size: 12.5px; color: var(--muted); }
    #agGrid .agstate { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
    #agGrid .agacts { display: flex; flex-wrap: wrap; gap: 2px 4px; padding: 6px 8px 10px; border-top: 1px solid var(--rule);
      position: relative; z-index: 1; background: var(--surface); }
    #agGrid .agacts .aglinks > a { font-size: 13px; padding: 6px 8px; border-radius: var(--round); color: var(--accent-ink);
      text-decoration: none; min-height: 32px; display: inline-flex; align-items: center; }
    #agGrid .agacts .aglinks > a:hover { background: var(--surface-2); text-decoration: underline; }
    /* 4: the links wrap among themselves and ⋯ keeps its place at the row's end (twenty-ninth review). */
    #agGrid .agacts { flex-wrap: nowrap; align-items: flex-start; }
    #agGrid .agacts .aglinks { display: flex; flex-wrap: wrap; gap: 2px 4px; flex: 1 1 auto; min-width: 0; }
    #agGrid .agacts .menu { flex: none; }
    #agGrid .agacts { border-radius: 0 0 var(--round) var(--round); }
    #agGrid .agacts .menu { margin-inline-start: auto; position: relative; }
    #agGrid .agacts .menu > summary { min-height: 32px; min-width: 32px; }
    #agGrid .agacts:has(details[open]) { z-index: 5; }

    /* ADR-362 §5.14: Survey123's tile — the number of records on the picture, and an icon by each way in. */
    #agGrid .agthumb { position: relative; }
    #agGrid .agthumb .agsketch { line-height: 0; color: var(--accent-ink, var(--accent)); } #agGrid .agthumb.agnopic .agsketch svg { width: 96px; height: 64px; }
    #agGrid .agrecords { position: absolute; inset-block-end: 8px; inset-inline-start: 8px; padding: 2px 8px; border-radius: 999px;
      background: rgba(16, 24, 38, .82); color: #fff; font-size: 12.5px; font-variant-numeric: tabular-nums; }
    #agGrid .agrecords:empty { display: none; }
    #agGrid .agacts .aglinks > a { gap: 5px; }
    #agGrid .agacts .aglinks svg { width: 15px; height: 15px; flex: none; }
    #agGrid .agacts .agfav { min-height: 32px; min-width: 32px; padding: 6px; border: 0; background: none; color: var(--muted);
      border-radius: var(--round); display: inline-flex; align-items: center; justify-content: center; }
    #agGrid .agacts .agfav:hover { background: var(--surface-2); }
    #agGrid .agacts .agfav[aria-pressed="true"] { color: var(--accent-ink); }
    #agGrid .agacts .agfav svg { width: 18px; height: 18px; }
    #agGrid .agacts .agfav[aria-pressed="true"] svg { fill: currentColor; }
    /* UX review 44: Collaborate was alone on a second line, and Tab went to it before the star above it. */
    #agGrid .agacts.agways { align-items: flex-end; }
    #agGrid .agacts.agways .aglinks { display: grid; grid-template-columns: repeat(auto-fit, minmax(62px, 1fr)); gap: 2px; }
    #agGrid .agacts.agways .aglinks > a { flex-direction: column; gap: 2px; padding: 4px 2px; font-size: 12px; text-align: center;
      justify-content: center; }
    #agGrid .agacts.agways .aglinks svg { width: 17px; height: 17px; }
    #agGrid .agrecords { background: var(--ag-scrim, rgba(16, 24, 38, .82)); }
    :root[data-theme="dark"] #agGrid .agrecords { --ag-scrim: rgba(0, 0, 0, .78); box-shadow: 0 0 0 1px var(--rule-strong); }
    #agGrid > li a:focus-visible { outline: 2px solid var(--accent); outline-offset: 1px; border-radius: 3px; text-decoration: underline; }
    #view-apps .agempty { grid-column: 1 / -1; padding: 40px 16px; text-align: center; border: 1px dashed var(--rule-strong);
      border-radius: var(--round); }
    #view-apps .agempty p { margin: 0 0 12px; }
    #view-apps #agMore { margin-top: 16px; text-align: center; }
    #view-apps .agchoices { list-style: none; margin: 0; padding: 0; display: grid; gap: 16px;
      grid-template-columns: repeat(auto-fill, minmax(220px, 1fr)); }
    #view-apps .agchoices button { width: 100%; height: 100%; display: flex; flex-direction: column; align-items: flex-start;
      gap: 8px; padding: 16px; text-align: start; background: var(--surface); border: 1px solid var(--rule-strong);
      border-radius: var(--round); color: var(--ink); cursor: pointer; font: inherit; }
    #view-apps .agchoices button:hover { border-color: var(--accent); }
    #view-apps .agchoices button b { font-size: 15px; }
    #view-apps .agchoices button span { color: var(--muted); font-size: 13px; }
    #view-apps .agchoices .agglyph { color: var(--accent-ink); }
    /* ADR-362 §5.21: Survey123's gallery — four large tiles a row on a wide window, and a tile without a picture of its
       own keeps the tile's shape, its glyph large on the accent's tint, so the row stays even. */
    #app:has(> .view.on#view-apps) { align-self: stretch; margin-inline: max(0px, calc((100% - 1720px) / 2)); }
    :root[data-assistant="open"] #app:has(> .view.on#view-apps) { margin-inline-end: min(420px, 100vw); }
    #agGrid { grid-template-columns: repeat(auto-fill, minmax(360px, 1fr)); gap: 20px; }
    #agGrid .agthumb.agnopic { aspect-ratio: 2 / 1; max-height: 180px; height: auto; background: var(--accent-soft); }
    #agGrid .agthumb.agnopic svg { width: 64px; height: 64px; }
    @media (max-width: 720px) {
      #agGrid .agthumb.agnopic { aspect-ratio: auto; height: 72px; }
      #agGrid .agthumb.agnopic svg { width: 40px; height: 40px; }
      #agGrid { grid-template-columns: 1fr; }
      #view-apps .aghead { align-items: stretch; }
      #agGrid .agacts .aglinks > a { min-height: 44px; }
      #agGrid .agacts .menu > summary { min-height: 44px; min-width: 44px; }
      #agGrid .agacts .agfav { min-height: 44px; min-width: 44px; }
    }
    /* Search sits in the head beside New, where Survey123's website keeps it (ADR-362 §5.22). */
    #view-apps .aghead { align-items: center; }
    #view-apps .aghead #agFilter { flex: 0 1 22rem; margin-inline-start: auto; }
    #view-apps .aghead #agFilter[hidden] { display: none; }
    /* Forms' head is the band every page of a form opens with: Survey123's My Surveys band, in Studio's colour. */
    #view-apps[data-app="forms"] .aghead { background: var(--band); color: var(--band-ink); border-radius: var(--round-lg);
      border: 1px solid transparent;
      box-shadow: var(--lift); padding: 12px var(--gap-5); margin-bottom: 20px; }
    #view-apps[data-app="forms"] .aghead h1 { color: var(--band-ink); font-size: 22px; font-weight: 600; }
    #view-apps[data-app="forms"] .aghead p { color: var(--band-soft); }
    #view-apps[data-app="forms"] .aghead #agNew { background: var(--band-ink); color: var(--band); border-color: var(--band-ink); }
    #view-apps[data-app="forms"] .aghead #agNew:hover { background: rgba(255, 255, 255, .88); }
    #view-apps[data-app="forms"] .aghead :focus-visible { outline: 2px solid var(--band-ink); outline-offset: 2px; }
    #view-apps[data-app="forms"] .aghead h1:focus-visible { outline: none; }
    #view-apps[data-app="forms"] .aghead #agFilter { border-color: var(--band-ink); }
    @media (max-width: 720px) {
      #view-apps[data-app="forms"] .aghead { border-radius: var(--round); padding: 12px 16px; }
      #view-apps .aghead #agFilter { flex: 1 1 100%; margin-inline-start: 0; }
    }
  `;
  document.head.appendChild(style);

  const view = document.createElement("section");
  view.className = "view";
  view.id = "view-apps";
  view.setAttribute("aria-labelledby", "agTitle");
  view.innerHTML = `
    <div class="aghead">
      <div><h1 id="agTitle" tabindex="-1"></h1><p id="agAbout"></p></div>
      <button type="button" class="primary" id="agNew"></button>
      <input type="search" id="agFilter" autocomplete="off" spellcheck="false">
    </div>
    <div id="agList">
      <div class="agbar">
        <nav class="segmented" id="agScopes" aria-label="Whose"></nav>
        <label for="agSort">Sort by <select id="agSort">
          <option value="modified">Recently changed</option>
          <option value="created">Newest</option>
          <option value="title">Title</option>
        </select></label>
      </div>
      <p id="agSays" role="status" aria-live="polite"></p>
      <ul id="agGrid" aria-labelledby="agTitle"></ul>
      <div id="agMore"></div>
    </div>
    <div id="agMake" hidden></div>`;
  const anchor = $("view-content");
  anchor.parentElement.insertBefore(view, anchor);

  $("agFilter").addEventListener("input", () => { agState.filter = $("agFilter").value; agState.shown = AG_PAGE; agDraw(); });
  $("agSort").addEventListener("change", () => { agState.sort = $("agSort").value; agDraw(); });
  view.addEventListener("click", agClick);
  view.addEventListener("keydown", event => {
    if (event.key === "Escape" && !$("agMake").hidden) { event.preventDefault(); agCloseMake(); }
  });
  // An item the assistant made, or one deleted elsewhere, is in the list the next time the reader looks.
  const before = typeof window.asstContentChanged === "function" ? window.asstContentChanged : null;
  window.asstContentChanged = () => {
    if (before) try { before(); } catch { /* the page's own step */ }
    if ($("view-apps").classList.contains("on")) showAppGallery(agState.app, agState.scope);
  };
}

/**
 * Which name the list of everybody else's items has for this reader (ADR-362 §5.23, owner 2026-12-19): *My organization*
 * for whoever may view all content, as Survey123's My organization, so an administrator who has to change somebody's
 * form finds it there; *Shared with me* for everybody else, because that is all they are shown.
 */
function agOthers() {
  return typeof privileges !== "undefined" && privileges.has("admin:viewAllContent") ? "organization" : "shared";
}

/** Mine, then Shared with me or My organization, as Survey123's. Links, so each is an address. */
function agDrawScopes() {
  const a = AG_APPS[agState.app];
  const base = `#/${agState.app}`;
  const others = agOthers();
  $("agScopes").innerHTML = [["mine", a.mine], [others, a[others]], ["favorites", a.favorites]].map(([key, label]) =>
    `<a href="${pathOf(key === "mine" ? base : `${base}/${key}`)}" data-ag-scope="${key}"${
      key === agState.scope ? ' aria-current="page"' : ""}>${h(label)}</a>`).join("");
}

/** Which of the app's items the gallery shows now. */
function agChosen() {
  const needle = agState.filter.trim().toLowerCase();
  const list = (agState.docs || [])
    .filter(d => agState.scope === "favorites" ? agFavorite(d) : agState.scope === "mine" ? d.mine : !d.mine)
    .filter(d => !needle || [d.title, d.snippet, d.owner, ...(d.tags || [])].some(v => String(v || "").toLowerCase().includes(needle)));
  const by = agState.sort;
  list.sort((x, y) => by === "title"
    ? String(x.title || "").localeCompare(String(y.title || ""), undefined, { sensitivity: "base" })
    : String(y[by] || "").localeCompare(String(x[by] || "")));
  return list;
}

function agDraw() {
  const a = AG_APPS[agState.app];
  const list = agChosen();
  const shown = list.slice(0, agState.shown);
  const had = document.activeElement?.dataset?.agFocus;

  const searching = agState.filter.trim() !== "";
  // Search and sort over nothing are noise: the bar is shown once the scope holds something, or while a search is typed.
  $("agSort").closest("label").hidden = !list.length && !searching;
  $("agFilter").hidden = !list.length && !searching;
  if (!list.length) {
    const typed = agState.filter.trim();
    $("agSays").textContent = !searching ? "" : agSay("none", typed);
    $("agGrid").innerHTML = searching ? "" : `<li class="agempty"><p>${h(agState.scope === "mine" ? a.none
      : agState.scope === "favorites" ? a.noneFavorite : agState.scope === "organization" ? a.noneOrganization : a.noneShared)}</p>${
      agState.scope === "mine" && agState.mayCreate ? `<button type="button" class="primary" data-ag-new>${h(a.make)}</button>` : ""}</li>`;
    $("agMore").innerHTML = "";
    return;
  }

  $("agSays").textContent = list.length === 1 ? agSay("one") : agSay("many", num(list.length));
  $("agGrid").innerHTML = shown.map(d => agCard(d)).join("");
  agFillRecords();
  $("agMore").innerHTML = list.length > shown.length
    ? `<button type="button" id="agShowMore">Show ${num(Math.min(AG_PAGE, list.length - shown.length))} more</button>` : "";
  if (had) document.querySelector(`[data-ag-focus="${CSS.escape(had)}"]`)?.focus();
}

/** The small pictures beside a form card's ways in, as Survey123's tile has an icon row (ADR-362 §5.14). */
const AG_ICONS = {
  o: '<circle cx="8" cy="8" r="6.2"/><path d="M8 7.2v4M8 4.8v.1"/>',
  d: '<path d="M10.8 2.6l2.6 2.6-7.6 7.6-3.2.6.6-3.2z"/>',
  a: '<path d="M2.5 13.5h11M4.5 11V8M8 11V4.5M11.5 11V6.5"/>',
  t: '<rect x="2.2" y="3" width="11.6" height="10" rx="1"/><path d="M2.2 6.3h11.6M2.2 9.6h11.6M6.1 3v10"/>',
  c: '<circle cx="5.6" cy="6" r="2.1"/><circle cx="11" cy="6.6" r="1.7"/><path d="M1.8 13c.4-2.3 2-3.4 3.8-3.4S9 10.7 9.4 13M9.6 10.3c.4-.3 1-.5 1.4-.5 1.5 0 2.6 1 3 3.2"/>',
};
const agIcon = key => AG_ICONS[key] ? `<svg viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round"
  stroke-linejoin="round" aria-hidden="true" focusable="false">${AG_ICONS[key]}</svg>` : "";
const AG_STAR = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linejoin="round" aria-hidden="true" focusable="false"><path d="M12 2.8l2.8 5.8 6.3.9-4.6 4.4 1.1 6.3L12 17.2l-5.6 3 1.1-6.3-4.6-4.4 6.3-.9z"/></svg>';

/** One card: the picture, the title that opens it, who and when, and the app's own ways in. */
function agCard(d) {
  const a = AG_APPS[agState.app];
  const id = encodeURIComponent(d.id);
  const item = pathOf(`#/item/${id}`);
  const tab = t => pathOf(`#/item/${id}?tab=${t}`);
  const instant = agState.app === "instantapps" && window.GraticulaInstant || null, template = instant ? instant.templateOf(d) : "";
  const picture = !d.thumbnail && instant && instant.TEMPLATES[template] ? `<span class="agsketch">${instant.sketchOf(template)}</span>` : d.thumbnail
    ? `<img src="${h(d.thumbnail)}" alt="" loading="lazy">`
    : `<svg viewBox="0 0 24 24" width="40" height="40" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round"
        stroke-linejoin="round" aria-hidden="true" focusable="false">${a.glyph}</svg>`;
  const published = a.kind === "form" ? (d.url ? "Published" : "Not published") : "";
  const which = d.variant === "briefing" ? "Briefing" : d.variant === "collection" ? "Collection" : instant && instant.TEMPLATES[template] ? instant.TEMPLATES[template].name : "";
  const ways = a.kind === "form"
    ? [["Overview", item, "o"], ...(d.manages ? [["Design", pathOf(`#/item/${id}/design`), "d"]] : []),
       ["Analyze", tab("analyze"), "a"], ["Data", tab("data"), "t"], ...(d.manages ? [["Collaborate", tab("collaborate"), "c"]] : [])]
    : a.page
    ? [["Open", `${a.page}?id=${id}`, "o"], ...(d.manages && !a.oneDoor ? [["Edit", `${a.page}?id=${id}#mode=edit`, "e"]] : []), ["Details", item, "i"]]
    : a.kind === "webexperience"
    ? [["Open", `/studio/experience.html?id=${id}`, "o"], ...(d.manages ? [["Edit", `/studio/experience.html?id=${id}&draft=true#mode=edit`, "e"]] : []),
       ["Details", item, "i"]]
    : [["Open", `/studio/dashboard.html?id=${id}`, "o"], ...(d.manages ? [["Edit", `/studio/dashboard.html?id=${id}#mode=edit`, "e"]] : []),
       ["Details", item, "i"]];
  const title = d.title || "Untitled";
  return `<li>
    <div class="agthumb${d.thumbnail ? "" : " agnopic"}">${picture}${a.kind === "form" && d.url
      ? `<span class="agrecords" data-ag-records="${h(d.id)}"></span>` : ""}</div>
    <div class="agbody">
      <h2><a href="${a.kind === "form" ? item : a.page ? `${a.page}?id=${id}` : a.kind === "webexperience" ? `/studio/experience.html?id=${id}` : `/studio/dashboard.html?id=${id}`}" data-ag-focus="${h(d.id)}:t" id="agt-${h(d.id)}" translate="no">${h(title)}</a></h2>
      <p class="agmeta">${d.mine ? "" : `<span translate="no">${h(d.owner || "")}</span> · `}<span>Changed ${h(day(d.modified))}</span></p>
      <div class="agstate">${pill(d.sharing || "private")}${published ? ` <span class="hint">${published}</span>` : ""}${which ? ` <span class="hint">${which}</span>` : ""}${agState.on?.has(d.id) ? ' <span class="hint">Python is on</span>' : ""}</div>
    </div>
    <nav class="agacts${a.kind === "form" ? " agways" : ""}" aria-labelledby="agt-${h(d.id)}"><span class="aglinks">${ways.map(([label, href, key]) =>
      `<a href="${href}" data-ag-focus="${h(d.id)}:${key}">${a.kind === "form" ? agIcon(key) : ""}<span>${label}</span></a>`).join("")}</span>${
      a.kind === "form" ? `<button type="button" class="agfav" data-ag-fav="${h(d.id)}" data-ag-focus="${h(d.id)}:v" aria-pressed="${agFavorite(d)}"
        aria-label="${h(`Favorite: ${title}`)}" title="Favorite">${AG_STAR}</button>` : ""}${agMenu(d, title)}</nav>
  </li>`;
}

/** Each published form's number of records, by item id: a number, or null where the reader cannot count them. */
const agRecordCounts = new Map();

/**
 * Survey123's "Records: N" on a tile (ADR-362 §5.14): the form's own table counted, through the layer the reader may
 * read. A reader who cannot read it sees no badge rather than a wrong zero.
 */
async function agFillRecords() {
  const spans = [...document.querySelectorAll("[data-ag-records]")];
  const put = (span, n) => { if (span.isConnected) span.textContent = n === null || n === undefined ? "" : `Records: ${num(n)}`; };
  const pending = [];
  for (const span of spans) {
    const id = span.dataset.agRecords;
    if (agRecordCounts.has(id)) { put(span, agRecordCounts.get(id)); continue; }
    pending.push([span, id]);
  }
  for (let i = 0; i < pending.length; i += 4) {
    await Promise.all(pending.slice(i, i + 4).map(async ([span, id]) => {
      let n = null;
      try {
        const client = await api(`/forms/${encodeURIComponent(id)}/form.json`);
        const top = (client?.publication?.layers || []).find(l => !l.repeat);
        if (top?.url) n = Number((await api(`${top.url}/query?${new URLSearchParams({ f: "json", where: "1=1", returnCountOnly: "true" })}`))?.count);
        if (!Number.isFinite(n)) n = null;
      } catch { n = null; }
      agRecordCounts.set(id, n);
      document.querySelectorAll(`[data-ag-records="${CSS.escape(id)}"]`).forEach(x => put(x, n));
    }));
  }
}

/** Whether an item is among the member's favourites (console.js keeps the list). */
const agFavorite = d => typeof favoriteIds !== "undefined" && typeof bareId === "function" && favoriteIds.has(bareId(d.id));

/**
 * A card's ⋯ menu, Survey123's tile menu (ADR-362 §5.4): open a published form's page and copy its link — the tile's
 * Link action — add it to favourites or take it off, its Settings, and Delete…, which goes to Settings, where delete
 * lives behind its lock, as Content's row menu does (rowMenu). Survey123's *Edit Survey Info* is the item's Overview,
 * which the card's title already opens.
 */
function agMenu(d, title) {
  const id = encodeURIComponent(d.id);
  const settings = pathOf(`#/item/${id}?tab=settings`);
  const page = agState.app === "forms" && d.url ? `${location.origin}/forms/${id}` : "";
  const items = [
    page ? `<a href="${h(page)}" target="_blank" rel="noopener" data-ag-focus="${h(d.id)}:f" aria-label="${h("Open the form in a new tab")}">Open the form</a>` : "",
    page ? `<button type="button" data-ag-copy="${h(page)}" data-ag-focus="${h(d.id)}:l">Copy link</button>` : "",
    agState.app === "forms" ? "" : `<button type="button" data-ag-fav="${h(d.id)}" data-ag-focus="${h(d.id)}:v">${agFavorite(d) ? "Remove from favorites" : "Add to favorites"}</button>`,
    d.manages ? `<a href="${settings}" data-ag-focus="${h(d.id)}:s">Settings</a>` : "",
    d.manages ? `<a class="danger" href="${settings}&amp;section=delete" data-ag-focus="${h(d.id)}:x">Delete…</a>` : "",
  ].filter(Boolean).join("");
  return `<details class="menu"><summary aria-label="${h(`More actions for ${title}`)}" data-ag-focus="${h(d.id)}:m">⋯</summary>
      <div class="sheet">${items}</div></details>`;
}

function agClick(event) {
  const t = event.target instanceof Element ? event.target : null;
  if (!t) return;
  const scope = t.closest("[data-ag-scope]");
  if (scope) {
    event.preventDefault();
    navigateTo(scope.getAttribute("href"));
    return;
  }
  if (t.closest("#agShowMore")) {
    const first = agState.shown;
    agState.shown += AG_PAGE;
    agDraw();
    // The first new card, so a keyboard reader goes on from where the list grew.
    $("agGrid").children[first]?.querySelector("h2 a")?.focus();
    return;
  }
  if (t.closest("#agNew, [data-ag-new]")) {
    if (agState.app === "dashboards") { agNewItem("kindDashboard"); return; }
    if (agState.app === "experiences") { agNewItem("kindExperience"); return; }
    if (AG_APPS[agState.app].tile) { agNewItem(AG_APPS[agState.app].tile); return; }
    agOpenMake();
    return;
  }
  const copy = t.closest("[data-ag-copy]");
  if (copy) { agCopy(copy); return; }
  const fav = t.closest("[data-ag-fav]");
  if (fav) { agToggleFavorite(fav); return; }
  const choice = t.closest("[data-ag-make]");
  if (choice) agMake(choice.dataset.agMake);
  if (t.closest("#agMakeBack")) agCloseMake();
}

/** Copy link, from a card's menu: the menu closes and focus goes back to its ⋯. */
async function agCopy(button) {
  const menu = button.closest("details");
  try {
    await navigator.clipboard.writeText(button.dataset.agCopy);
    toast("The form's link is on the clipboard.", true);
  } catch {
    toast("This browser would not let the page write to the clipboard. Open the form and copy its address.");
  }
  if (menu) { menu.open = false; menu.querySelector("summary")?.focus(); }
}

/** Add to favorites / Remove from favorites, from a card's menu, through the route the item page's button uses. */
async function agToggleFavorite(button) {
  const id = button.dataset.agFav;
  if (button.getAttribute("aria-busy") === "true") return;
  const want = !favoriteIds.has(bareId(id));
  button.setAttribute("aria-busy", "true");
  try {
    await api(`/content/items/${encodeURIComponent(id)}/favorite`, { method: want ? "PUT" : "DELETE" });
    if (want) favoriteIds.add(bareId(id)); else favoriteIds.delete(bareId(id));
    toast(want ? "Added to your favorites." : "Removed from your favorites.", true);
    const menu = button.closest("details");
    if (menu) menu.open = false;
    // Off the Favorites list it goes from the list; focus goes on to the next card's title, or the scope's link.
    const card = button.closest("li");
    const next = card?.nextElementSibling?.querySelector("h2 a") || card?.previousElementSibling?.querySelector("h2 a");
    agDraw();
    if (agState.scope === "favorites" && !want) (next ? document.querySelector(`[data-ag-focus="${CSS.escape(next.dataset.agFocus)}"]`) : $("agScopes").querySelector("[aria-current]"))?.focus();
    else document.querySelector(`[data-ag-focus="${CSS.escape(id)}:${button.classList.contains("agfav") ? "v" : "m"}"]`)?.focus();
  } catch (e) {
    toast(e.message || String(e));
  } finally {
    button.removeAttribute("aria-busy");
  }
}

/** New item, on a kind's step: the dialog Content uses, opened here. */
function agNewItem(tile) {
  if (typeof openAddItem !== "function") return;
  openAddItem();
  $(tile)?.click();
}

/**
 * New form: Survey123's New survey page, with the ways this server makes one. Feature layer sends the layer's name and the
 * server makes the questions, by the rule the assistant's create_form uses (ADR-353 §5.6).
 */
function agOpenMake() {
  const assistant = $("asstOpen") && !$("asstOpen").hidden;
  $("agList").hidden = true;
  $("agNew").hidden = true;
  $("agFilter").hidden = true;
  const make = $("agMake");
  make.hidden = false;
  const glyph = path => `<svg class="agglyph" viewBox="0 0 24 24" width="28" height="28" fill="none" stroke="currentColor"
    stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false">${path}</svg>`;
  make.innerHTML = `
    <h2 id="agMakeHead" tabindex="-1">New form</h2>
    <ul class="agchoices" aria-labelledby="agMakeHead">
      <li><button type="button" data-ag-make="blank">${glyph('<rect x="5" y="3" width="14" height="18" rx="2"/><path d="M12 9v6M9 12h6"/>')}
        <b>Blank form</b><span>Start from nothing and add questions one at a time in the designer.</span></button></li>
      ${assistant ? `<li><button type="button" data-ag-make="assistant">${glyph('<path d="M4 5h16v11H9l-5 4z"/><path d="M8 9.5h8M8 12.5h5"/>')}
        <b>With the assistant</b><span>Say what the form is for and the assistant writes the questions for you to approve.</span></button></li>` : ""}
      <li><button type="button" data-ag-make="layer">${glyph('<path d="M12 3l9 5-9 5-9-5z"/><path d="M3 12.5l9 5 9-5M3 17l9 5 9-5"/>')}
        <b>Feature layer</b><span>Choose a layer you have. Each field becomes a question, and the answers go to that layer.</span></button></li>
      <li><button type="button" data-ag-make="xlsform">${glyph('<path d="M6 3h9l4 4v14H6z"/><path d="M14 3v5h5M9 12l4 5M13 12l-4 5"/>')}
        <b>XLSForm workbook</b><span>Upload a form made in Survey123 Connect or any spreadsheet, and publish it as it is.</span></button></li>
    </ul>
    <p><button type="button" class="ghost" id="agMakeBack">Back to forms</button></p>`;
  $("agMakeHead").focus();
}

function agCloseMake(focus = true) {
  $("agMake").hidden = true;
  $("agMake").innerHTML = "";
  $("agList").hidden = false;
  $("agNew").hidden = false;
  $("agFilter").hidden = false;
  if (focus) $("agNew").focus();
}

function agMake(how) {
  if (how === "blank" || how === "xlsform" || how === "layer") {
    agNewItem("kindForm");
    // The form step asks how to start; the choice made here is made there too.
    const radio = $({ blank: "formPathBlank", layer: "formPathLayer", xlsform: "formPathUpload" }[how]);
    if (radio && !radio.checked) radio.click();
    return;
  }
  if (how === "assistant" && typeof window.asstShow === "function") {
    window.asstShow();
    const input = $("asstInput");
    if (input && !input.value) {
      // In the reader's language, as everything they type to the assistant is: the value of a box is not translated
      // by i18n.js, so it is asked for the words.
      const words = "Make a form for";
      const said = window.GraticulaI18n && typeof window.GraticulaI18n.translate === "function"
        ? window.GraticulaI18n.translate(words) || words : words;
      input.value = `${said} `;
      input.focus();
      input.setSelectionRange(input.value.length, input.value.length);
    }
  }
}
