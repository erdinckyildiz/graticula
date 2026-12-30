# ADR-372 — Two deployments may share a group's items and keep them the same

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` on the operations and their answers (Esri documents them) and on the synchronisation (§4) · `MEDIUM` on the choices of §5.10, which are ours |
| **Decided** | 2026-12-28, under the owner's instruction to close every capability missing against ArcGIS Enterprise 12.2 (*"Hepsini sırayla yap"*). The choices of §5.10 are ours; the owner confirmed them on 2026-12-30. |
| **Supersedes** | — |
| **Superseded by** | — |

---

## 1. Context

A city and its water company each run a server. The company needs the city's streets in its own maps, and the city wants the pipe
network, without either signing in to the other's server. ArcGIS Enterprise calls this a distributed collaboration: a host, its
guests, and workspaces to which each side links one of its groups. What is shared with the group goes to the others.
[ADR-219](ADR-219-two-organisations-partner-before-their-groups-mix.md) joins two organisations of one server and copies nothing. It left this out.

Esri documents the REST operations an administrator calls. It does not publish what crosses between two portals.

## 2. Alternatives considered

### Alternative A — a portal of ArcGIS as the other side

**Argument for.** It is what an organisation that has ArcGIS would want.

**Argument against.** The exchange between portals is not published, and §5 of the governing prompt forbids taking it apart. An invitation file made by ArcGIS is refused with that reason.

### Alternative B — the shared group read through the other server's public REST API

**Argument for.** No protocol of our own.

**Argument against.** It needs an account on the other server, whose password would be kept here, and it needs both servers to reach each other.

### Alternative C — ArcGIS's operations for the administrator, and a channel of our own between two Graticula servers (chosen)

Scripts written for a portal administer it. Only the guest opens connections, so a guest behind a firewall takes part.

## 3. Counterarguments to the preferred option

- An organisation with ArcGIS on the other side gets nothing from it. For them an item that refers to the other server's service is what there is.
- A copy is as large as its source on the other server, and there is one for each guest.
- The two sides can change one feature between two synchronisations, and one of the changes is lost (§5.5).

## 4. Evidence

Two servers with two databases on one machine, 2026-12-28, each step checked on both sides:

| | |
|---|---|
| First synchronisation: a feature layer with attachments, a CSV and a web map | all three arrived, and the map draws the copy |
| Edits on the host, then on the guest's copy, in both directions | each arrived at the next synchronisation |
| The same feature changed on both sides | the guest's change on both sides |
| A second synchronisation with nothing changed | *Nothing had changed*, and no item written |
| An edit where changes are sent as they are made | seen on the other side after 52 s |
| A request without a signature; with a forged one; sent twice | 404; 403; 403 |
| A reference address: metadata, query, vector tile | 200; an edit or a delete is 403 |
| Leaving, with items taken away again | gone on both sides |

**Found while testing, and corrected.** The database does not keep the order of a JSON object's names, so a response that was signed
as text no longer matched after it was stored. It is signed over its names in order.

## 5. Decision

### 5.1 What an administrator calls

`portals/{id}/collaborations` and everything under it, with the parameters and answers of Esri's reference: create, invite, accept,
import the response, workspaces, access modes, the link to a group, schedule, synchronise, status and its details, leave, remove, delete.
An administrator of the organisation calls them. A member of a linked group may read the workspace's runs.

### 5.2 What is shared

A workspace is linked to one group on each side. Each participant has access to it: send, receive, or both. A guest exchanges with the
host only, and what the host received from one guest it sends to the others that may receive.

### 5.3 The invitation and the response

The host makes an invitation file for one address. That address is not looked up, because a person carries the file and nothing is sent there. The guest accepts it, at that address, and gives back a response file. Each file carries the
public half of a P-256 key and no secret, so somebody who reads both on their way can do nothing with them. Both sides derive the same key from the halves (ECDH and HKDF).
The response is proved with it. An invitation ends after the time the host chose, 24 hours when none is given and 30 days at most. Making it again ends the one before.

### 5.4 The channel

Every request goes from the guest to the host over https, signed with the shared key: method, path, time, a number used once and the body's hash.
A request older than five minutes or seen before is refused. A request to a private network address is refused unless
`Graticula:CollaborationAllowPrivate` is set. `Graticula:CollaborationCertificateAuthority` names a PEM file of the authorities trusted beside the machine's own.

### 5.5 A synchronisation

The guest asks what the host offers, takes what is new, and sends what it offers. Services go before the maps that draw them, and maps before
the apps. Of a feature layer that was sent already, only the rows that changed go. Of rows that both sides changed, the guest's stay.
Each run says what it did to each item and why one failed. It runs when somebody asks, at an interval of whole hours, or as changes are made.
The guest asks the host once a minute, so a change takes about a minute, and the host's *Synchronize* starts the guests within one.

### 5.6 Whose rights it has

Those of the member who linked the group, on each side. The synchronisation calls the server's own REST operations as that member, so sharing, quotas and layer rules
hold as they do for a person. A member who is disabled, or who may no longer read the group, stops it, and the run says so.

### 5.7 What arrives

A feature layer arrives as a hosted layer with its fields, domains, relationships, templates, drawing, attachments and GlobalIDs; other content as the item it is, with its
thumbnail. Ids and addresses in maps and apps are written over with those of this side. An item that arrived is updated by the next run, and
its owner is the member who linked the group. An item that its owner no longer shares is taken away.

### 5.8 References

A side may send its layers as references, which stay on its server. A reader signs in there, unless the side names a member as whom references are
read. Then each has an address of its own with a secret in it, which opens that one service, for reading only. The member may not be an administrator.
The address is written over before the request is logged, and ends when the item is no longer shared or the setting is changed.

### 5.9 The end

Each participant says what happens to the items it sent and to those it received when it leaves, is removed, or a workspace or the collaboration is
deleted. The default keeps what was received, without updates. An ended collaboration's records are deleted after 30 days.
When the host ends it, or removes a guest, the guest's administrator still finds it in the list for those 30 days: who ended it, when, and
whether the items that came were kept. `endedCollaborations` beside `collaborations` in the answer holds these, so that a script that reads
the list meets only collaborations that run. `removeParticipation` takes one off the list.

### 5.10 Choices that are ours (~~`INFERRED`~~ confirmed by the owner 2026-12-30)

(a) An invitation is accepted only at the address it was made for. (b) Of a feature changed on both sides the guest's change stays. (c) The host's *as changes are made* is
kept by the guest, which asks every minute. (d) When access is reduced to receiving, items sent before stay where they are. (e) A run that somebody started is recorded as `scheduled`, since the reference
has only `scheduled` and `realtime`. (f) `repeatCount` counts the runs after the first. (g) Beside ArcGIS's limits for an item (1 GB) and a package (5 GB) none is set.
(h) The other server must be a Graticula server of the same protocol version, and says so when it is not.

### 5.11 What it does not do

A collaboration with a portal of ArcGIS (§2 A). Branch versions, a utility network or a parcel fabric do not go with a copy: the layers and their current rows do. An
image service or a layer of a registered database goes as a reference. E-mail of the invitation file.

### 5.12 The screens

Organization › Settings › Collaborations lists the collaborations and opens one: its workspaces with their group, access, last success and
history, its organisations, and what happens at the end. An item that came from elsewhere names its source in Content and on its page. The partnered
collaborations of ADR-219 are below, on a server with more than one organisation.

Since 2026-12-29 the package of one item is also what [ADR-383](ADR-383-a-groups-content-goes-in-one-file.md) puts into a file, with the whole of a service: a change to it is a change to both.

## 6. Consequences

**Positive.** Two organisations keep each other's layers up to date without accounts on each other's server, and an outage of one does not stop the other's copies.

**Negative.** §3's costs. A new way in from outside: one address, admitted by signature alone.

**State.** In the catalogue: `collaboration` and its participants, workspaces, links, invitations, items, runs and reference addresses (migration 162), with
the shared keys sealed as other secrets are. Node-local: the numbers of the requests seen in the last ten minutes, so on a site of several nodes one request could be
taken twice within five minutes by two nodes: it asks for the same thing twice, and an import is by item and by row. The schedule runs on one node.

## 7. Assumptions this decision rests on

None in the register. It assumes that the two clocks are within five minutes of each other, and says so when they are not.

## 8. Dependencies

ADR-219 (partnered collaborations), ADR-082 (what changed since a generation), ADR-266 (outbound requests and private addresses), ADR-204 (one organisation's rows).

## 9. Revisit triggers

- Esri publishes what crosses between two portals.
- A workspace sends more than some thousands of items: each run reads the group's list whole.

## 10. Conditions

1. **DISCHARGED 2026-12-28.** The Collaborations screen passes the interface review (ADR-034). Two rounds: twenty findings, then *ship* with four more, all repaired; both rounds ran the whole scenario between two servers in English, Turkish, German and Arabic at 390 to 1440 pixels.
2. Two deployments on two machines, the host behind a reverse proxy on the public internet, keep a layer of 100,000 features and its attachments the same. **DISCHARGED 2026-12-30**: the development server behind its
   proxy and a computer elsewhere. The first copy took 178 seconds. All 100,000 rows and the 50 attachments were read
   from both sides and were equal. A change, a deletion and a new feature on each side reached the other in one sync of 7
   seconds, and a second sync changed nothing. The first try failed: the ids of a page were asked for in one clause longer
   than this server reads. They are asked for in parts now.
