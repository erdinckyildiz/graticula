# ADR-343 — CI runs what a change needs, measured from the diff

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` that a documentation-only change needs no build · `MEDIUM` that a provider's project references are the whole of what its suite depends on (condition 2) |
| **Decided** | 2026-12-11 |
| **Supersedes** | — |
| **Superseded by** | — |

> **Amended 2026-12-23 by [ADR-365](ADR-365-ci-tests-a-change-once-and-by-what-it-touched.md), by owner decision.** A change to the browser's files is now a class of its own, `web`, which skips the server's suites. A dispatch measures from the branch's last green run, not from where the branch left main. A push to main whose tree a full run already passed runs only the registers. Test jobs no longer wait for `build and audit`. §5 below is otherwise as decided.

---

## 1. Context

Until 2026-12-11, `ci.yml` ran every job on every push and every dispatch, whatever the change was. The jobs:

- the solution's build in two configurations;
- 3,100 Host tests against PostGIS;
- the conformance suites against a running server;
- the quickstart from a built image;
- one suite each against Oracle, MySQL, MariaDB and SQL Server;
- grapy, the Studio scripts and the registers.

A run takes 35 to 45 minutes. On the night of 2026-12-11 there were six runs in a row. One of them tested d6c58fbd, a commit that changed only `docs/`, and it built the solution and started five databases to test that.

The owner, the same day: *"bu kadar çok uzun süren ci ve testler saçma çünkü. değişmeyen bölümlerin testleri de mi koşuyor"*. Offered (a) skipping everything but the registers on a documentation-only change and (b) running a provider's job only when its code changed, the owner chose both: *"İkisi de"*.

## 2. Alternatives considered

1. **`paths-ignore` on the workflow's trigger.** This skips the whole workflow, the registers job included. But the registers job is the one that reads documentation: `tools/registers-check.py` fails when `docs/status.html` disagrees with the registers. Rejected.
2. **Per-job path lists written in `ci.yml`.** This is a hand-kept copy of the project graph, which is [D-46](../architecture-debt.md)'s shape. The day somebody adds a `ProjectReference`, the list is wrong, and nothing says so. Rejected.
3. **A job that measures the diff and follows the project graph from the `.csproj` files.** Chosen.
4. **Test-impact analysis at the level of single tests.** This would need coverage data per test and a store for it. That is a large mechanism to save the minutes that remain after (3). Not now.

## 3. Counterarguments to the preferred option

- **A skipped job is coverage not had.** If a change breaks a provider through a path the graph does not show, it is found later. Examples are a shared file read at run time, or a change to the server that a provider's suite reaches over HTTP. This is answered in part by §5's rule that anything not measured runs everything, and in part by condition 2.
- **The release still needs everything.** A release candidate is dispatched from its branch and measured from where the branch left `main`. That diff almost always touches code, so its run is the full one. `main`'s push run is measured from the previous `main`, which is the previous release.

## 4. Evidence

`tools/ci-changes.py <parent> <commit>` was run over the eleven commits of night-1211:

- one change was documentation only (d6c58fbd), so nothing but the registers would run;
- three changed a project in a provider's closure (4335f634, 4300f69a, 934d6964), so the full set would run;
- seven changed only Host, Studio or test code, so everything but the four provider jobs would run.

The closure followed from the `.csproj` files is the same for each provider: Core, Platform, the provider itself and its tests.

## 5. Decision

1. **A `changes` job runs first.** It runs `tools/ci-changes.py` on the diff:
   - for a push, from `github.event.before`;
   - for a pull request, from its base;
   - for a dispatch, from the input `since`, or else from the merge base with `main`.
2. **`code` is false when every changed file is documentation:** a file under `docs/`, or a Markdown file other than `README.md`, which the quickstart job runs.
   - When `code` is false, the build is skipped, and so is every job that needs it, and so are grapy and the Studio scripts.
   - The registers job always runs.
3. **`oracle`, `mysql` (which also drives MariaDB) and `sqlserver` are true when a changed file is in the closure of that provider's test project.** The closure is the test project and every project it references, followed through `ProjectReference` in the `.csproj` files at run time.
   - A change to what every build reads (`Directory.*`, `global.json`, NuGet configuration, `.github/workflows/`) runs them all.
   - Oracle's seed script counts as part of Oracle.
4. **When the base cannot be measured, everything runs.** This covers a new branch (all zeros), a base not in the checkout, and a dispatch with no merge base. Not knowing what changed is not a reason to test less.
5. Working rule, recorded in the session's memory: a documentation-only commit is not dispatched on its own. It is checked by `registers-check.py` locally and goes with the next run.

## 6. Consequences

**Positive.**

- A documentation commit costs the registers job, a few minutes, instead of 35–45.
- A change to Host or Studio alone no longer starts four database containers.

**Negative.**

- A green run no longer means *every suite ran on this tree*. It means *every suite this change could reach ran*.
- The "what CI does not cover" summary is skipped when its inputs are.

**State.** None: nothing in the catalogue and nothing at runtime. The decision lives in the workflow and in `tools/ci-changes.py`.

## 7. Assumptions this decision rests on

- A provider's suite depends only on the projects its test project references. Its tests run the provider in process against its database; they do not start the server.

## 8. Dependencies

- [ADR-050](ADR-050-releases-are-tags-and-two-images.md): every commit on `main` is a release. Its run is measured from the previous `main`.

## 9. Revisit triggers

- A provider's suite fails on `main`, or in a later full run, after a change its job skipped. That makes assumption 7 false, and the closure has to widen.

## 10. Dissent

None recorded.

## Conditions

1. **The first runs do what §5 says.** A dispatch of a documentation-only change runs `what changed` and `registers` and skips the rest. A Host-only change skips the four provider jobs. **DISCHARGED 2026-12-11**: run 48817761603 (`since` = the commit itself, an empty change) ran `what changed` and `registers` and skipped the rest, green in 49 seconds; run 48821835831 (Host and test changes since 051f0135) skipped the four provider jobs and ran the rest, green; run 48824449313, measured from `main`, ran everything and was the release candidate's.
2. **The closure is checked against a provider failure.** Condition 2 stays open until either a skipped provider job has been followed by a full run that passed, or the trigger in §9 fires. **DISCHARGED 2026-12-31**, on runs that were already there: run 48821835831 (223a49a0, 2026-12-11) skipped `oracle`, `mysql`, `mariadb` and `sqlserver`, and run 48824449313 (2accfda9, the same day) ran all four and everything else, green. Every full run before a release since, the last being 52719545920 (98a67584, 2026-12-30), has run the four too and passed.
