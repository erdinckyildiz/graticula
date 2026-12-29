# ADR-351 — An organization's default language and number format

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-12-14, by owner decision |
| **Supersedes** | — (amends [ADR-349](ADR-349-the-interface-in-the-reader-s-language.md) §6's placement of the number format) |
| **Superseded by** | — |

---

## 1. Context

v2.0.10 ([ADR-349](ADR-349-the-interface-in-the-reader-s-language.md)) put two selects in the account menu: the reader's
language and, beside it, how numbers are written (1,234.5, 1.234,5 or 1 234,5). Both were kept in the reader's browser,
and with no choice made a page followed the browser's language.

On 2026-12-14 the owner pointed at the number format in the menu: *"genel ayarlara alalım … orada işi ne"* — move it
to the general settings; what is it doing there. Asked whether "general settings" meant the organization's or the
member's own, the owner chose the recommended answer, as in Portal: **the organization sets a default language and
number format in Organization › Settings › General, a member may choose their own in My profile, and the menu keeps
the language only.**

## 2. Alternatives considered

1. **The organization's setting only**, with no choice for the member. Rejected by the owner: a reader in another
   country would read numbers in a style that is not theirs.
2. **My profile only**, with no organization default. Rejected by the owner: an organization in Turkey would have every
   new member, and every sign-in page and public form, in the browser's language until each person changed it.
3. **Organization default, member override (chosen).** Portal's Organization › Settings › General has a default language
   and region for the organization; a member's profile has their own.

## 3. Counterarguments to the preferred option

- **The member's choice is kept in the browser, not on the server.** A member who signs in on a second computer chooses
  again. Portal keeps it in the user's profile. Keeping it on the server would mean the page knows the signed-in member
  before its first script runs, which `i18n.js` does not (it chooses the language before anything else loads), or a
  second load once the member is known. The browser keeps the dark mode the same way. The profile says so in its own
  hint ("Kept in this browser"). Revisit if members ask for it to follow them.
- **The default is read by one more request on every page.** `org-locale.js` is a few dozen bytes, answered 304 with an
  ETag when unchanged, as `org-theme.css` is.

## 4. Evidence

- The fixture with the organization's default set to Turkish and 1,234.5, and a browser in English with nothing kept:
  `document.documentElement.lang` is `tr` and `(1234.5).toLocaleString()` is `1,234.5`, on desktop and phone.
- `AnOrganisationsDefaultLocaleIsCheckedTests` (what may be stored, the script) and
  `AnOrganisationsSettingIsKeptPerOrganisationTests` (the setting is the organization's, not the server's).

## 5. Decision

1. **Stored** as the organization's server setting `locale`, `{"language": …, "numbers": …}`; each may be null, which is
   the reader's browser, and both null is stored as nothing. Only languages `i18n.js` has and the three number styles
   are accepted; anything else is refused with the list. `GET`/`PUT /admin/settings/locale` require
   `admin:manageServer`, as the other organization settings do, and are among the paths an organization's own
   administrator may call (`TenantRouting.OrganisationOwn`).
2. **Read by every page** from `org-locale.js`, generated per request and loaded just before `i18n.js` on every page that
   loads it (Studio, Server, System, Map Viewer, Scene, Dashboards, the stream and view pages, and the form app's fill
   page). Anyone may read it: the sign-in page and a public form are in the organization's language too. It is the same
   bytes under `/server/`, `/studio/` and `/system/` (ADR-034 condition 2).
3. **Order:** ~~the reader's choice kept in this browser, else the organization's default, else the browser's language,
   else English.~~ **Changed 2026-12-16 by owner decision:** *"genel ayarlarda dil ne ise o olacak. profile göre dil mi
   gösterilir"* — the language set here is the language. **The organization's language, when it has set one; else the
   reader's choice kept in this browser; else the browser's language; else English.** Numbers: the reader's style, else
   the organization's, else the language's own. **One page goes before all of this:** an Instant App whose author offers
   several languages keeps the one its reader chooses there, for that app only
   ([ADR-384](ADR-384-studio-runs-and-builds-stories-and-instant-apps.md) §5.9 (l), `INFERRED`).
4. **Organization › Settings › General** has a card *Language and number format*, shown to whoever holds
   `admin:manageServer`. **My profile** has a card with the reader's two selects, on one's own profile only; "Default
   (…)" names what the organization chose. ~~**The account menu** keeps the language select, and the sign-in page keeps
   its own.~~ *(Since 2026-12-16 neither does: the language is chosen in these two settings only —
   [ADR-357](ADR-357-the-language-is-chosen-in-settings-only.md).)*
5. ~~**The organization's card says when this browser's own choice hides the default**, and offers to drop it.~~
   *(Written and withdrawn the same day, 2026-12-16: the owner answered that a member's choice should not hide the
   organization's language at all, which is §5.3 as it now reads.)* When the organization has set a language, My
   profile's language select shows *Set by the organization (…)* and cannot be changed.

`INFERRED` from the owner's sentence of 2026-12-16, listed for confirmation:

- a. *Each member's browser language* stays a choice for the organization, and with it a member may still choose their
  own in My profile.
- b. The number format is unchanged: it is still a default a member may change. The owner spoke of the language.
- c. A language a browser kept before the organization set one is not erased; it applies again if the organization
  returns to *Each member's browser language*.

## 6. Consequences

- **State.** The organization's default is one server setting, `locale`, in the platform store, per organization and
  shared by every node; nothing is held at runtime beyond the request. A member's choice is in their browser
  (`localStorage`), not on the server.
- A choice in My profile or the menu is applied when it is made — a pointer's at once, a key's on Enter or on leaving
  the select — and the reloaded page puts the cursor back on that select (ux review 2026-12-14: an arrow key on a
  closed select had reloaded the page after one step).

- An organization can make Studio Turkish for everyone who has not chosen otherwise, without each member finding the
  menu.
- The menu is one row shorter. On a phone the drawer had overflowed until v2.0.11; this helps it too.
- The form app's offline cache does not hold `org-locale.js`; offline, a form follows the browser's language.

## 7. Assumptions this decision rests on

- That a per-browser choice is enough for members (see §3).

## 8. Dependencies

- [ADR-349](ADR-349-the-interface-in-the-reader-s-language.md) (the languages and number styles),
  [ADR-034](ADR-034-server-and-studio.md) condition 2 (one copy across surfaces).

## 9. Revisit triggers

- Members asking for their choice to follow them to another computer.
- A language added to `i18n.js`: `OrganizationLocale.Languages` lists the same codes and must follow.

## 10. Dissent

None recorded.
