# ADR-397 — A machine for notebooks joins by the server's address

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2027-01-01 |
| **Supersedes** | — |
| **Superseded by** | — |

> Adds a second way to [ADR-396](ADR-396-notebooks-may-run-on-a-machine-of-their-own.md)'s machine for notebooks. The first, a machine of the site, stays as it is.

---

## 1. Context

ADR-396 lets notebooks run on a machine of their own. On another computer that machine is a full member of the site. It needs the database's address and password, the secret key,
every setting the server has, and a folder both can write. That is a lot to set up, and a lot to hand to the computer that runs members' code.

The owner asked on 2027-01-01 whether the notebook machine could simply be shown the Graticula server when it is installed. Two ways were put to them, and they chose the second.

## 2. Alternatives considered

### Alternative A — the machine asks the server for the settings of ADR-396

**For.** Little new code: the address and a code fetch the store's password, the key and the rest. **Against.** The secrets then travel to that computer and stay there. It must still reach the
database, and still needs the shared folder.

### Alternative B (chosen) — the machine holds the Python processes and nothing else

**For.** It needs the address and a code. It has no database, no key and no shared folder, and it opens no port. **Against.** What passed through a pipe on one computer now crosses
a network, and a lost connection ends the notebooks that are open.

## 3. Counterarguments to the preferred option

- **There are now two ways to do one thing.** ADR-396's serves a site that is already on one Docker host, with one more file and no code. This one serves another computer. The documentation says which is for which.
- **The connection is a single point of failure for the notebooks on it.** It is. What a member wrote is saved in the item by the server, so what is lost is what was in the process's memory (§5.5 (c)).
- **Large layers cross the network.** They do, through the server, because the server is what decides what a member may read.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| The address and a code are enough | A process started with those two settings and a state folder joined in 0.8 s and ran a notebook as the member who opened it: search, a layer of 20,000 features published and read back, a plot, a whole run with its results kept | measured 2027-01-01, two processes on Windows, unfenced |
| It starts as quickly as on the server | ready in 0.6 to 0.8 s | the same |
| A wrong or used code is refused with its reason | said in the machine's log in 0.7 s | the same |
| A machine that disappears ends its notebooks at once, and comes back without a code | the open cell ended as the process was killed; back 0.7 s after it was started again | the same |
| On Linux, behind the fence, the address and a code are enough, and the site's secrets are not there | A container on a network of its own joined a new site in 1.7 s. The store's password, the secret key and the administrator's password were in neither its settings, its processes' environments nor its files, and it listened on no port. A cell imported an added package; reading `/etc/passwd`, the machine's state and its key, writing into a package, and opening a connection were each refused | measured 2027-01-01, arm64 Linux, the branch's build; the joined machine held to 1.5 processors and 1.1 GB, the server to 1 and 900 MB |
| The connection costs a small cell little, and a large layer is not slower | A cell of one line 0.28 s on the server, 0.32 s on the joined machine. 20,000 features published in 7.0 s and 4.8 s, read back in 3.7 s and 2.3 s: the joined machine no longer shares the server's processor. Both were on one computer, so a real network adds its own time | the same |
| A cut network ends the notebook with its reason, and nothing else | The member was told after 63 s. 588 feature queries meanwhile, none wrong. The machine was back 1 to 2 s after the network was, without a code | the same |
| Two notebooks on one connection do not hear each other, a file arrives whole, and one that writes without end is ended alone | [AMachineJoinsByTheServersAddressTests](../../tests/Graticula.Host.Tests/AMachineJoinsByTheServersAddressTests.cs) | unit tests over a real socket |

## 5. Decision

### 5.1 The machine holds processes, and the server keeps the rest

The image is the server's. With `Graticula:Server` set it is no server: it has no store and listens on no port. It starts a notebook's Python in the fence of ADR-223 when the server asks for one, and carries what is said
between the two. Who may open a notebook, as whom it runs, what a cell may read, where results are kept, the schedules and the history are the server's, unchanged. The machine never learns a member's
password or token, because a cell's requests go to the server as lines and are answered there.

### 5.2 Joining

An administrator names the machine under *System › Machines* and gets a command with a code in it. The code is good once, for an hour. The machine changes it for a key and keeps the key in its state folder, readable by its own account alone. The store holds
both as SHA-256 hashes.

The code also carries the SHA-256 fingerprint of the server's own certificate. A server with a certificate nobody signed is therefore trusted by that machine and no other server is. A certificate the machine can check by itself needs no fingerprint.
When a server's unsigned certificate is replaced, the machine refuses it and says the new fingerprint; `Graticula:ServerCertificate` takes it.

The address must be `https`. Plain `http` is accepted for the same computer only, because the key and the members' data travel over it.

### 5.3 The connection

The machine opens one WebSocket to the server and keeps it. Every message has a kind, a session and a payload: a line of JSON, or a piece of a file, 256 KB at most, so that a large file does not hold up the other notebooks.
The machine says every ten seconds what it offers. Both ends give up on a connection that has been silent for about a minute, so a shorter break costs nothing. The machine then tries again, at most 30 s apart.

The messages have a version. A machine and a server that speak different ones refuse each other and say so.

A process on the server is held back by its pipe when nobody reads what it writes. One across the network shares its connection, so it cannot be held back: with more than 128 MB unread it is ended, alone.

### 5.4 Once one has joined, notebooks run only on such machines

A server that has no role set ran notebooks until then. From the moment a machine has joined it runs none, and that does not change while the machine is down. Keeping notebooks off the map server is what the machine is for. When the last one is removed, the server runs them again.
Machines of ADR-396 and machines that joined may serve one site together; a notebook goes to whichever has room.

The number at once, the memory, the times and the added packages are set on the joined machine. The server gives one machine 64 notebooks at most, whatever it offers.

Maintenance and removal are on the Machines page. Under maintenance it keeps what it has and takes no more. Removed, its key is worth nothing and its connection is closed.

### 5.5 Choices that were ours, confirmed by the owner on 2027-01-01

(a) Notebooks do not fall back to the map server when the joined machine is down.

(b) Limits and packages are set on the machine, when it is started, and not in Studio.

(c) A lost connection ends the notebooks that are open. They are not resumed.

(d) The code carries the fingerprint of the server's certificate, so a server without a signed certificate works with no further step.

### 5.6 Not done

- Resuming a notebook after the connection was lost.
- Choosing the machine a notebook runs on.

## 6. Consequences

**Positive.** Another computer is added with one command. The computer that runs members' code holds no secret of the site but its own key.

**Negative.** A second path between the runner and its process has to be kept working. The server passes on everything a notebook reads and writes.

**State.** Migration 178: `notebook_machine`, a table of the system: name, the two hashes, its state, and what it last offered. On the machine: `notebook-machine.json` with its key, and its added packages. Losing them costs a new code and an install; no backup holds them.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-012 (the site's machines), ADR-016 (the server's certificate), ADR-223 (the sandbox and its fence), ADR-385 (notebooks), ADR-396 (a machine for them).

## 9. Revisit triggers

- Connections are lost often enough that members lose work.
- Notebooks read layers so large that passing them through the server is what makes them slow.
- Somebody needs a certain notebook on a certain machine, as for a GPU.

## 10. Conditions

1. A container on Linux, on a network of its own and given only the address and a code, runs a notebook behind the fence, with an added package, and holds neither the store's password nor the secret key.
   **DISCHARGED 2027-01-01.** See §4.
2. The network is cut while a notebook is open: the member is told, the server goes on answering, and the machine joins again by itself.
   **DISCHARGED 2027-01-01.** Cut twice; see §4.
3. The owner confirms §5.5.
   **DISCHARGED 2027-01-01.** The owner confirmed all four.
