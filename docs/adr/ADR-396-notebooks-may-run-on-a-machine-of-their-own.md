# ADR-396 — Notebooks may run on a machine of their own, with packages an administrator adds

| | |
|---|---|
| **Status** | `ACCEPTED` |
| **Confidence** | `MEDIUM` |
| **Decided** | 2027-01-01 |
| **Supersedes** | — |
| **Superseded by** | — (amended by [ADR-397](ADR-397-a-machine-for-notebooks-joins-by-the-servers-address.md): a machine on another computer may join by the server's address alone) |

> Amends [ADR-385](ADR-385-a-notebook-runs-on-the-server.md) §5.3 and §5.9 (c). A server on its own runs notebooks as ADR-385 says, unchanged.

---

## 1. Context

Notebooks run on the map server, beside the tiles and the queries, with the packages of its image ([ADR-385](ADR-385-a-notebook-runs-on-the-server.md)).
Two things follow. A heavy notebook slows the maps, and nobody can import a package the image does not have. ArcGIS answers both with Notebook
Server, a server role of its own over containers.

The owner asked on 2027-01-01 why there is no such structure, whether it could be a product of its own, *Graticula Notebooks*, and approved the
recommendation: an optional part of Graticula and not a product beside it, beginning with two steps, a machine of its own and packages an administrator chooses.

## 2. Alternatives considered

### Alternative A — a product of its own, with its own sign-in and store

**For.** It could be used and sold without Graticula. **Against.** It would stand against JupyterHub, Databricks and Colab. What sets these notebooks apart is that they
read the layers a member may read and publish what they make, and that is lost without the server.

### Alternative B — a second image, built by each administrator with their packages in it

**For.** It is what ArcGIS does, and an image is the same everywhere it runs. **Against.** A second artifact to build, keep and upgrade at every release. It would also
be a modified copy of the server's image, which the licence allows only with permission ([ADR-180](ADR-180-the-outbound-licence-is-the-community-licence.md)).

### Alternative C — a container for each notebook

**For.** Each has its own limits, and its own packages. **Against.** The server would have to start containers, and whoever may do that on a Docker host is its administrator in effect.

### Alternative D (chosen) — the same image as another machine of the site, and packages in a folder beside it

## 3. Counterarguments to the preferred option

- **One set of packages for the whole site.** Two teams that need two versions of a package cannot both have theirs. That is so, and nobody has asked for it yet (§9).
- **The machine for notebooks holds the store's password and the key.** It is a server, and must read layers as a member may. A cell's process gets neither: the fence and the clean environment are those of ADR-223.
- **Installing a package runs somebody else's code.** Wheels alone are installed, which are unpacked and not run. What is imported runs in the fence, as any cell does.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| A notebook asked for at one machine runs at the other, as the member | Opened at a machine with `Role=server`; its cell printed the path of the other machine's environment, imported the added package, and `graticula.rest` named the member | measured 2027-01-01, two processes on Windows, unfenced |
| It starts as quickly as is useful | ready 1.2 s and 2.8 s after it was opened at the other machine; 0.6 s on a server alone | the same |
| A package that does not fit the server's is refused, and nothing changes | `numpy==1.20.0`: *ResolutionImpossible*; the environment in use was the same after | the same |
| Two small packages are installed in 4 s | `humanize`, `tinydb` | the same |
| The two containers of the overlay work on Linux, behind the fence | A new site from the two compose files: the cell ran in the `notebooks` container with the added packages, and `graticula.rest` named the member. Reading `/etc/passwd`, the server's state and the packages folder, and writing into a package, were each refused. Ready in 3.4 s | measured 2027-01-01, arm64 Linux, the branch's build over the v2.0.25 image |
| A notebook that fills its memory does not slow the map server | One feature query after another, in ms (median / 95th / longest): 54 / 83 / 105 alone, 53 / 82 / 154 while a cell filled its 700 MB 43 times in 20 s, 55 / 88 / 96 while a cell kept a processor busy. No query failed, every fill ended in `MemoryError`, no container was killed or restarted | the same; containers held to 1.5 processors and 1.1 GB (notebooks), 1 and 700 MB (server) |
| A machine that started before the site had an administrator went on refusing | Found by the first run above: `graticula.rest` answered *This server has no administrator yet* on the machine for notebooks after setup at the other. It happened on any site of several machines. Repaired: §5.1 | the same |

## 5. Decision

### 5.1 A machine has a role

`Graticula:Role` is unset for a server that does everything. With `server` it does everything but run notebooks. With `notebooks` it runs notebooks and nothing else: it takes no other job, none of the work a site
does once, and sends no webhooks. A client that asks it anything but its health is answered 503 with one sentence. Any other value stops the start.

Machines of both roles are one site ([ADR-012](ADR-012-clustering.md)), with one store, one key, the same server directories and the same settings. `Role` and `Notebooks:*` are a machine's own and are not compared.

While a site has no administrator, each machine asks the store every two seconds whether one was made, and starts serving when it was. A machine for notebooks prints no setup token, because it has no setup to answer. Two servers started
in the same second may each print one; the first that is used spends the other.

There may be several machines for notebooks. A notebook goes to whichever has room.

### 5.2 What each may use is set on that machine

`Graticula:Notebooks:MemoryMegabytes` is the memory of one notebook's process; unset, it is a tool's. `Sessions` and the times of ADR-385 §5.3 are read there too.

### 5.3 Packages are added by a command

`graticula notebook-packages install <requirements file>` makes a Python environment in the folder `Graticula:Notebooks:Packages` names. It sees the server's own packages and holds each at its version, so what is asked for fits them or
is refused. Only wheels are installed. The environment is used once it is whole; a notebook that is open keeps the one it started with, and the next one gets the new. Nothing has to be restarted.

An upgrade of the server may change its Python or its packages. The machine then says so in its log and on the Machines page. If Python's own version changed, it refuses to run notebooks until the command is run again,
because the added packages would be missing with no reason given.

A member installs nothing: ADR-385 §5.9 (c) stands for `%pip`, the shell and the internet.

### 5.4 What it offers is said

Each machine writes in its row what it offers: how many at once, the memory, Python's version and the packages. The notebook page lists the packages under *Python › Packages*; with several machines, those that every one of them has. Machines shows each machine's role.
When no machine that runs notebooks is up, the page says that instead of waiting.

A machine under maintenance keeps the notebooks it has and takes no other.

### 5.5 Choices that were ours, confirmed by the owner on 2027-01-01

(a) No image of its own, though the recommendation the owner approved named one: the same image with a role does the work, and there is one thing to upgrade.

(b) Packages are added with a command at the server, not in Studio.

(c) Wheels alone.

(d) With `Role=server` set and no machine for notebooks up, notebooks are refused. They do not fall back to the map server, which is what the role was set to prevent.

### 5.6 Not done

- Limits for each member, and a page of who uses how much.
- Addresses on the internet that notebooks may read.
- A GPU. The server's PyTorch is the processor's build, and the fence opens no device.
- Notebooks use one processor thread in the numeric libraries, as tools do, on a large machine too.

## 6. Consequences

**Positive.** Heavy analysis can be moved off the map server with one file, and a package can be had without a new image. A small deployment installs nothing more.

**Negative.** The two machines share files, so on two computers they need shared storage. The notebooks' packages are one more thing to do after an upgrade that changes Python.

**State.** Migration 177: `role` and `notebooks` in `site_node`, written with the heartbeat. The added packages are files in the folder the setting names; they can be made again from the requirements file, and no backup holds them.

## 7. Assumptions this decision rests on

None in the register.

## 8. Dependencies

ADR-012 (the site's machines), ADR-223 (the sandbox and its fence), ADR-385 (notebooks).

## 9. Revisit triggers

- Two teams need packages that do not fit each other.
- Somebody needs a GPU, or data from the internet.
- One member's notebooks keep the others waiting.

## 10. Conditions

1. Two containers of the image on Linux run a notebook behind the fence, on the machine for notebooks, with an added package.
   **DISCHARGED 2027-01-01.** From `compose.yaml` and `compose.notebooks.yaml` on a fresh site (arm64 Linux): see §4.
2. The owner confirms §5.5.
   **DISCHARGED 2027-01-01.** The owner confirmed all four.
3. A notebook that uses all the memory it is given leaves the map server answering as before, measured.
   **DISCHARGED 2027-01-01.** 43 fills in 20 s and no wrong answer: see §4.
