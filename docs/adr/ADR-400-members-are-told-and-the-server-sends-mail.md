# ADR-400 — Members are told what is new for them: in Studio, by mail and on the phone

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2027-01-02 |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

Until now this server told nobody anything. A step of a workflow waited until its assignee opened the page ([ADR-387](ADR-387-a-workflow-moves-jobs-through-steps.md) §5.8), a stream's alert reached a webhook or nobody ([ADR-381](ADR-381-a-stream-reads-feeds-and-applies-its-owners-rules.md)), a comment was found by chance, and a member who forgot their password had to find an administrator. All of it has one cause: no mail left the server.

On 2027-01-02 the owner asked for a list of eleven things (*"Hepsini yapalım"*). This is the first of them, because the others stand on it: a task in the field is of little use if its assignee does not learn of it, and a scheduled report has to arrive somewhere.

## 2. Alternatives considered

### Alternative A — webhooks only, and somebody else's program sends the mail

**For.** Nothing to keep, no password of a mail server. **Against.** A deployment of one server and one database would need a second program for a forgotten password. That is the baseline this project serves.

### Alternative B — a push service for the phones (Firebase, or a self-hosted one)

**For.** A notice within a second, and no asking in vain. **Against.** Firebase needs a Google project for each app, whose key is built into it, and it learns who is told what and when. A self-hosted push service is a second server. A server in a closed network reaches neither.

### Alternative C (chosen) — the server keeps what is new for each member; Studio shows it, mail repeats it, the phone asks for it

**For.** One record of what was told, read and mailed. Mail is optional. Nothing leaves the organization but to its own mail server. **Against.** §3.

## 3. Counterarguments to the preferred option

- **A phone that asks is late.** Android lets an app ask about every quarter of an hour, and less often when the phone lies unused. That is enough for *a job was given to you* and not for an alarm. An alarm belongs to the stream's webhook.
- **Mail is a way in.** A link that sets a password is worth as much as the password. §5.2 is the whole of the answer.
- **Everybody will be told of everything, and read nothing.** So only what waits for the member is told without being asked for. The rest is followed, each kind can be turned off, and mail comes in one piece.
- **A mail library is a dependency.** SMTP's commands are simple; MIME, STARTTLS and the ways to sign in are not, and a fault there is a fault in security. [build-vs-adopt-policy.md](../build-vs-adopt-policy.md) allows it behind a port.

## 4. Evidence

Measured 2027-01-02 on a local server against a stand-in mail server.

| Claim | Evidence |
|---|---|
| A mail arrives, and what the mail server refused is said in its own words | test mail sent; *no such person here* of the mail server shown to the administrator |
| An invited member chooses their password; the link works once and a weak password does not use it up | 58 checks over the REST API, all as written here |
| A reset goes to a proven address only, ends the member's sessions, and its answer is the same for a name that is not there | same; both answers take at least 0.6 s |
| A changed address is no longer proven | same |
| The mail's text is not kept after it is sent | 0 bodies left in the table |
| A step's assignee is told, and is not told any more once the step is done | same |
| One line for several records, several comments or several alerts of one thing | 3 records in one line with the number 3 |
| Who follows a layer hears of a record that came through a view of it; who follows a form, of its answers | a second run of 20 checks |
| Who may not open the item any more hears nothing | the stream was made private and raised another alert: nothing was told |
| A job's title cannot put markup into a mail | `<b>` in a title arrives as text |
| No text is cut and nothing scrolls sideways | the new screens measured in six languages, at 1280, 1024 and 390 pixels |

Unit tests: `MailIsWrittenSafelyTests`, `MailPortTests`, `tests/studio-js/notify.test.js`, `NewsTest` of the apps.

## 5. Decision

### 5.1 The mail server

An administrator names it on **Organization › Settings › General › E-mail**: its name and port, how the connection is kept from being read (STARTTLS, TLS, or none), a user name and password where it asks for them, the address mail comes from, and this site's own address. Each organization has its own.

- **The site's address is typed, and never taken from a request.** Every link begins with it. A server that believed the `Host` header would mail a stranger's address to its own members.
- **The password is sealed** with the key the other secrets are sealed with, and is never shown. It is not carried to another mail server or to a connection without encryption: whoever changes either types it again. No password is sent over a connection that is not encrypted.
- **A server on a private address** is allowed where the deployment holds one organization, whose own network it is. Where it holds several, only if `Graticula:MailAllowPrivate` says so, because what the mail server answers is shown to whoever set it. The address that was checked is the one that is connected to.
- **A mail waits in the database** and is sent by whichever node takes it first; a mail server that is away is tried again for some nine hours. What was sent is listed for 30 days with its purpose and how it ended, and without its text.

The library is MailKit in its Lite build, behind `IMailSender` and named in one file.

### 5.2 Links that do something for an account

Three: **invitation** (7 days), **new password** (1 hour) and **proof of an address** (1 day).

- The token is 32 random bytes and the database keeps its hash. In the address it stands after `#`, so that no server and no proxy writes it down; the page removes it from the address bar at once.
- **Opening a link does nothing.** Mail programs open links to look for malware. A button does it, once.
- **A mail goes only to a proven address**, but for the invitation and the proof themselves. An address is proven by answering a link that was sent to it, and the proof is the address itself: change it and it is unproven.
- *Forgot your password?* appears on the sign-in page where mail is set up and the administrator left it on. It answers the same to every name. It sends only to a member of this server's own with a password here; somebody who signs in through the organization's identity provider has none to forget.
- A new password ends the member's other sessions. Five links an hour for each member and purpose, twenty requests an hour for each network address.
- The invitation replaces the one-time password an administrator had to hand over, and only where they choose it. `portals/self/invite` does the same for an invitation with an address and no password.

### 5.3 What is told, and to whom

| | Whom | Of what |
|---|---|---|
| Work that waits | the member a workflow's step is given to, or the members of its group | a step to do |
| Jobs that stopped | the same | a step the server could not do |
| Comments | the item's owner, and who follows it | a comment |
| New records | who follows the layer or the form | records added by somebody else |
| Alerts | who follows the stream | an alert of its rules |

- **Follow** is in an item's menu. It is each member's own, and nobody is made to follow.
- A step that anybody may do tells nobody, since it would tell everybody.
- Whether the member may open the item is asked **when something is told**, not when they followed it. Who follows a form but may not read its answers is told of its comments and not of the answers.
- One line stands for one subject until it is read: twenty records are *20 new records*, not twenty lines.
- Lines are kept for 60 days, and at most 500 for each member.
- Telling never fails the act it tells of.

### 5.4 Mail repeats it, in one piece

A member with a proven address is mailed what they have not read: a minute after it happened, everything that is new in one mail, and at most one mail in fifteen minutes. What is read in Studio meanwhile is not mailed. The member can turn mail off, or any one kind everywhere. A mail is written in the organization's language.

### 5.5 In Studio

A bell with a number in the bar, and a page, `/studio/notifications.html`, with the lines, the choices and what the member follows. The REST interface is ours: `/notifications`, `/notifications/read`, `/notifications/settings`, `/notifications/follow/{id}`, `/rest/auth/forgotten`, `/rest/auth/link`, `/rest/auth/link/use`, `/rest/auth/verify`, `/admin/settings/mail` and `/admin/members/{name}/invitation`. ArcGIS's `community/users/{name}/notifications` is not answered with these.

### 5.6 On the phone

Graticula Field and Graticula Forms ask the person's own server, about every quarter of an hour, whenever the app is opened, and every five minutes while a location is shared. What is new appears as the phone's own notification; touching it marks it read and opens it. After a long absence the newest five are shown, and the page has the rest. What is read in Studio disappears from the phone at the next look. Android asks the person whether the app may show notifications, once.

### 5.7 Choices that are ours — `INFERRED`, for the owner

(a) The phone asks; there is no push service and no Google account.

(b) *Forgot your password?* is offered as soon as mail is set up, unless the administrator turns it off.

(c) Comments on a member's own items are told without being asked for; new records and alerts only to who follows.

(d) Mail is on for a member whose address is proven, and comes at most every fifteen minutes.

(e) Lines are kept 60 days.

(f) An organization on a server of several may not name a mail server on the private network unless the operator allows it.

### 5.8 Not done

- SMS, Teams, Slack. A webhook of the stream or the workflow can reach them.
- Signing in to the mail server with OAuth, as Microsoft 365 asks for since it ends passwords for SMTP. Such an organization needs a relay. [D-660](../architecture-debt.md).
- Mail for a visitor of a site or a form, and templates the organization writes itself.
- A workflow's timers and reminders (*this has waited for three days*).
- An administrator following something for others.

## 6. Consequences

**Positive.** A member learns of work without looking for it. Nobody needs an administrator for a forgotten password. Reports and quality rules have somewhere to go.

**Negative.** A wrong site address makes every link wrong, and the server cannot know. Whoever reads a member's mail can take their account where resetting is on; two-step sign-in still stands in the way, because a reset does not remove it.

**State.** Migration 180: the tables `mail_outbox` (the text sealed, removed once sent), `account_link` (hashes), `notification`, `notification_follow` and `notification_setting`, all under row-level security, and the column `principal.email_verified`. The setting `mail` in `server_setting`, one for each organization. Expand only: an older node runs beside it and tells nobody. On the phone, which lines were shown, and nothing of their text.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-381 (alerts), ADR-387 (jobs), ADR-204 (several organizations), ADR-262 (`portals/self/invite`), ADR-398 and ADR-363 (the apps).

## 9. Revisit triggers

- An organization whose mail server takes no password.
- Somebody missed something that could not wait a quarter of an hour.
- Members turn kinds off because there are too many.

## 10. Conditions

1. A mail goes through a real mail server, with STARTTLS and a password, and is not thrown away as spam. Needs the owner's mail server.
2. The phone shows a notification of a server it is signed in to, touching it opens it, and it disappears once it was read elsewhere. **DISCHARGED 2027-01-02.** On Android 15 (emulator), signed in to the development server as two members: a step that came to wait on each was shown by Graticula Field and by Graticula Forms with the apps in the background, by the quarter-hourly job; all marked as read through the server's API, the next turn took the notices away; touching one opened the job in the browser, marked it read and removed the notice. The job was forced with `cmd jobscheduler run`, so the quarter-hour itself was not waited for.
3. A design review of the new screens with no serious finding open. **DISCHARGED 2027-01-02.** Two rounds. The first found 7 major and 32 smaller faults, the second confirmed the 7 gone and found 2 major (the password page scrolled sideways; a sentence that begins with an address ran left to right in Arabic) and 5 smaller. All are repaired and were measured again in English, Turkish and Arabic at 360 to 1280 pixels.
4. The owner confirms §5.7.
