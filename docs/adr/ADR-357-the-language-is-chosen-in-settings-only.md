# ADR-357 — The language is chosen in settings only

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2026-12-16, by owner decision |
| **Supersedes** | — (amends [ADR-351](ADR-351-an-organizations-default-language-and-number-format.md) §5.4 and [ADR-349](ADR-349-the-interface-in-the-reader-s-language.md) §5.4) |
| **Superseded by** | — |

---

## 1. Context

[ADR-351](ADR-351-an-organizations-default-language-and-number-format.md) moved the number format out of the account
menu, on the owner's word that it did not belong there. It put an organization default in Organization › Settings ›
General and a member's own choice in My profile. The language select stayed in two other places as well: the account
menu and the sign-in page.

On 2026-12-16 the owner pointed at the menu's *Dil · Language* select: *"bunu da genel ayarlara alalım ya. saçma
orada. girişte de soruyor, o da saçma"*. In English: move this to the general settings as well, it is out of place
there, and asking at sign-in is out of place too.

## 2. Alternatives considered

### Alternative A — keep the sign-in select, remove only the menu's

**Argument for.** A reader who cannot read the organization's default language has no other way to change the page
before they sign in. That is the reason [ADR-349](ADR-349-the-interface-in-the-reader-s-language.md)'s review
(finding 11) gave the select a globe and the English word *Language* beside the translated one.

**Argument against.** The owner named the sign-in page as well. Since ADR-351, the sign-in page follows the
organization's default, which the organization chose for its own members. Portal's sign-in page has no language
select either.

### Alternative B — settings only (chosen)

The organization's default is set in Organization › Settings › General. A member's own choice is in My profile. Both
already exist (ADR-351 §5.4). Nothing else asks.

## 3. Counterarguments to the preferred option

- **A stranger to the organization's language is stuck at sign-in.** Examples are a visiting consultant, or a member
  whose browser language differs from the default. The page follows the organization's default, else the browser's
  language. Before this decision, they could pick their own language at sign-in. Now they must sign in first and then
  find My profile in a language they may not read. The words *My profile* are translated too.
- **A public form or dashboard opened without an account has no select at all.** This was already true before this
  decision: neither page carried the select. The reader gets the organization's default, else their browser's
  language.
- **The choice is still kept in the browser** (ADR-351 §3). A member on a second computer chooses again in My profile.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Both settings already exist | `#orgLocaleCard` (Organization › Settings › General), `#pfLanguage` (My profile) | `index.html`, ADR-351 §4 |
| No other script named the removed selects | `menuLanguage` and `signinLanguage` appear nowhere else in `src/` or `tests/`; `i18n.js` fills every `select[data-language-pick]` it finds | grep, 2026-12-16 |

## 5. Decision

1. **The account menu and the sign-in page no longer have a language select.** Their markup and the styles only they
   used are removed: the globe, the English *· Language* beside the translated word, and the menu and drawer rows.
2. **The language is chosen in two places only.** The organization sets a default in Organization › Settings ›
   General. A member chooses their own in My profile. The order is the same as in ADR-351 §5.3: ~~the member's choice,
   else the organization's, else the browser's, else English~~ *(reversed 2026-12-16 by owner decision: the
   organization's language when it has set one, else the member's choice, else the browser's, else English; a member
   chooses only when the organization leaves it to each browser)*.

## 6. Consequences

**State.** None new. The organization's default and the member's choice are stored where ADR-351 put them.

**Positive.** One place per role to choose a language, as Portal has. The account menu is shorter.

**Negative.** The sign-in page cannot be changed by a reader who does not read its language. This is §3's first
counterargument, and the cost was accepted with the decision. Reopen it if a member reports it.

**Depends on:** [ADR-349](ADR-349-the-interface-in-the-reader-s-language.md),
[ADR-351](ADR-351-an-organizations-default-language-and-number-format.md).
