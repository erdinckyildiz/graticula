/*
  What the project says to whoever runs its server — ADR-382 §5.3, as ArcGIS Enterprise 12.2 shows Esri's.

  The newest one not put away is a line above every screen for an administrator of the server; all of them, and the switch
  that stops reading them, are on System › General. Read by the server once a day (ProjectAnnouncements.cs) and from
  /admin/announcements here. Classic script beside console.js, so every name here starts with "an".
*/
(function (root) {
  "use strict";

  /** An announcement's words in the reader's language, each falling back to the ones it was written in. */
  function anWords(a, language) {
    const own = (a.translations && a.translations[language]) || {};
    const pick = name => (typeof own[name] === "string" && own[name].trim()) || a[name] || "";
    return { title: pick("title"), description: pick("description"), linkText: a.linkUrl ? pick("linkText") || a.linkUrl : "", language: own.title ? language : "en" };
  }

  /** Those not put away, what is critical first and then the newest. */
  function anWaiting(list) {
    const rank = { critical: 0, important: 1, information: 2 };
    return list.filter(a => !a.dismissed).sort((a, b) => rank[a.severity] - rank[b.severity] || b.publicationDate - a.publicationDate);
  }

  const pure = { anWords, anWaiting };
  if (typeof module === "object" && module.exports) { module.exports = pure; return; }

  const $ = id => document.getElementById(id);
  const esc = text => String(text ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
  const anLanguage = () => (root.GraticulaI18n && root.GraticulaI18n.lang) || "en";
  const anDay = ms => new Date(ms).toLocaleDateString(undefined, { year: "numeric", month: "long", day: "numeric" });
  const KINDS = { critical: "Critical", important: "Important", information: "Information" };
  let anNow = null;

  const anLink = (words, a) => a.linkUrl ? `<a href="${esc(a.linkUrl)}" target="_blank" rel="noopener noreferrer" translate="no" dir="auto" lang="${words.language}">${esc(words.linkText)}</a>` : "";

  function anDrawLine() {
    const line = $("announcementNotice");
    if (!line) return;
    const waiting = anNow && anNow.enabled ? anWaiting(anNow.announcements) : [];
    line.hidden = !waiting.length;
    if (!waiting.length) return;
    const a = waiting[0], words = anWords(a, anLanguage());
    line.classList.toggle("tenantnotice", a.severity === "information");
    line.dataset.id = a.announcementId;
    $("announcementText").innerHTML = `${a.severity === "information" ? "" : `<b class="anKind">${KINDS[a.severity]}</b> `}<b translate="no" dir="auto" lang="${words.language}">${esc(words.title)}</b> <span translate="no" dir="auto" lang="${words.language}">${esc(words.description)}</span> ${anLink(words, a)}`;
    const more = $("announcementMore");
    more.hidden = waiting.length < 2;
    more.textContent = waiting.length === 2 ? "1 more announcement" : `${waiting.length - 1} more announcements`;
    $("announcementHide").setAttribute("aria-label", `Dismiss: ${words.title}`);
  }

  function anDrawCard() {
    const card = $("announcementsCard");
    if (!card) return;
    card.hidden = !anNow;
    if (!anNow) return;
    $("announcementsOn").checked = anNow.enabled;
    $("announcementsOn").disabled = !anNow.allowed;
    $("announcementsOff").hidden = anNow.allowed;
    $("announcementsRead").textContent = !anNow.enabled ? "" : anNow.readAt ? `Last read on ${anDay(anNow.readAt)}.` : "Not read yet. This server reads them a few minutes after it starts.";
    $("announcementsNone").hidden = !anNow.enabled || !anNow.readAt || anNow.announcements.length > 0;
    $("announcementsList").innerHTML = anNow.announcements.map(a => {
      const words = anWords(a, anLanguage());
      return `<li${a.dismissed ? ' class="anOld"' : ""}><h5 translate="no" dir="auto" lang="${words.language}">${esc(words.title)}</h5>
        <p class="hint"><span class="anKind an-${a.severity}">${KINDS[a.severity]}</span> <time datetime="${new Date(a.publicationDate).toISOString()}">${esc(anDay(a.publicationDate))}</time>${a.dismissed ? " <span>Dismissed</span>" : ""}</p>
        ${words.description ? `<p translate="no" dir="auto" lang="${words.language}">${esc(words.description)}</p>` : ""}${a.linkUrl ? `<p>${anLink(words, a)}</p>` : ""}
        ${a.dismissed ? "" : `<button type="button" class="tiny" data-andismiss="${esc(a.announcementId)}" aria-label="${esc(`Dismiss: ${words.title}`)}">Dismiss</button>`}</li>`;
    }).join("");
  }

  /** Reads them for whoever runs the server; for anybody else both stay away. */
  async function anLoad(administrator) {
    anNow = null;
    if (administrator) {
      try { anNow = await api("/admin/announcements"); } catch { /* 403 where another administrator runs the server */ }
    }
    anDrawLine();
    anDrawCard();
  }

  /** Puts one away for this person, on every page they open. */
  async function anDismiss(id) {
    await api(`/admin/announcements/${encodeURIComponent(id)}/dismiss`, { method: "POST" });
    const one = anNow.announcements.find(a => a.announcementId === id);
    if (one) one.dismissed = true;
    anDrawLine();
    anDrawCard();
  }

  function anWire() {
    if (!$("announcementNotice")) return;
    $("announcementHide").addEventListener("click", async () => {
      try { await anDismiss($("announcementNotice").dataset.id); } catch (e) { toast(`The announcement could not be dismissed: ${e.message || e}`); return; }
      // To the next one's button, or to the page when none is left: never to the document.
      if ($("announcementNotice").hidden) $("app").focus({ preventScroll: true }); else $("announcementHide").focus();
    });
    $("announcementsList").addEventListener("click", async event => {
      const button = event.target.closest("[data-andismiss]");
      if (!button) return;
      try { await anDismiss(button.dataset.andismiss); } catch (e) { $("announcementsSays").textContent = e.message || String(e); return; }
      $("announcementsSays").textContent = "Dismissed. It stays in this list until it expires.";
      ($("announcementsList").querySelector("[data-andismiss]") || $("announcementsOn")).focus();
    });
    $("announcementsOn").addEventListener("change", async () => {
      const on = $("announcementsOn").checked;
      try {
        anNow = await api("/admin/announcements", { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ enabled: on }) });
        $("announcementsSays").textContent = on ? "On. This server reads them once a day." : "Off. This server does not read them any more.";
      } catch (e) {
        $("announcementsSays").textContent = e.message || String(e);
      }
      anDrawLine();
      anDrawCard();
    });
  }

  root.anLoad = anLoad;
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", anWire);
  else anWire();
})(typeof window !== "undefined" ? window : globalThis);
