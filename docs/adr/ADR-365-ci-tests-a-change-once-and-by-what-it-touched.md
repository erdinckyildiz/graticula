# ADR-365 — CI tests a change once, and by what it touched

| | |
|---|---|
| **Status** | `ACCEPTED WITH CONDITIONS` |
| **Confidence** | `HIGH` that a release commit whose tree a full run passed needs no second run · `MEDIUM` that the classes marked `Reads=Web` are every server test a change to the browser's files can break (condition 2) |
| **Decided** | 2026-12-23, **by owner decision.** Asked *"Ya her push'ta çok uzun testler koşuluyor"* after the measurement in §4, and offered §5 as one arrangement, the owner answered *"evet, kur"*. |
| **Supersedes** | — (extends [ADR-343](ADR-343-ci-runs-what-a-change-needs.md)) |
| **Superseded by** | — |

---

## 1. Context

On 2026-12-23 the owner asked why tests take so long, and why the same tests run again at a release. Three things in `ci.yml` caused it. [ADR-343](ADR-343-ci-runs-what-a-change-needs.md) left all three in place.

1. **A dispatch measured from where the branch left main.** A branch that had changed server code once ran the whole server suite for every later commit, a style sheet included.
2. **No change was smaller than "code".** Any file that was not documentation ran the build, the datastore suites, the conformance suite against a seeded server, the quickstart rehearsal and grapy.
3. **A release tested the same tree twice.** A release commit is made from a branch's tree (`git commit-tree <sha>^{tree}`), and the push to main ran every job again on bytes a branch run had already passed.

A fourth cost was in every run. Each test job waited for `build and audit` (5.7 min), then built the solution itself (3–3.7 min).

## 2. Alternatives considered

### Alternative A — fewer dispatches, the workflow unchanged

**Argument for.** No change to CI, and no risk of skipping something that mattered.

**Argument against.** Each run that remains still costs 18–20 minutes for a style-sheet change. A fault is found several commits later and is harder to place. The release push still repeats the run.

### Alternative B — test impact per test, from coverage

**Argument for.** This is the exact answer: run only the tests whose code a change reached.

**Argument against.** It needs coverage per test, a store for it, and a way to follow the browser's files into tests that fetch them over HTTP, which coverage does not see. ADR-343 rejected it for the same size. That still holds.

### Alternative C — §5. Chosen.

## 3. Counterarguments to the preferred option

- **A `Reads=Web` mark is a hand-kept list.** That is [D-46](../architecture-debt.md)'s shape. Suppose a test that fetches a page is written without the mark. Then a change to that page does not run it on the branch. It runs at the full run before the release (§5.5), so the fault reaches main no later than today. But it can reach dev and stay there for a day. Condition 2 is how this is watched.
- **A dispatch measured from the last green run trusts that run.** A green run on a web change did not run the server suite. Its base is still sound: the server's files did not change between it and the run that last ran them. So what was skipped was already tested on identical bytes. The argument fails if a server test depends on a browser file without the mark, which is the same risk as above.
- **Test jobs no longer wait for the build.** A commit that does not compile now fails in every job at once, not once. This costs runner minutes, not wall time, and the build's error is still the first line of each.

## 4. Evidence

| Claim | Evidence | Source |
|---|---|---|
| Most branch runs changed only the browser's files | 35 of 38 consecutive `ci.yml` dispatches on `exb-gaps` (2026-12-21 to 23) changed only files under `src/Graticula.Host/wwwroot/`, `tests/studio-js/` and the locales, measured commit to commit. 2 changed server code; 1 changed tests only. | `git diff --name-only` between the runs' commits |
| Each such run took the full time | Median of first attempts in December: 18 minutes. On 2026-12-22 alone, 20 runs, about six hours of CI. | Actions API, `ci.yml` runs |
| The critical path was build, then conformance | Run 51326911260: `build and audit` 5.7 min, then `conformance (suites)` 13.4 min. Inside conformance: its own build 3.7, the converters and real models 1.6, the suite 6.4. Inside `datastore`: build 3.5, platform store 4.3, host 3.2. | job and step times of that run |
| The release push repeated a tested tree | v2.0.19's main commit 5377f676 has tree `fbbb06ce`, the tree of the branch commit it was made from. | `git log --format=%T` |
| `--tested-tree` finds a full run of the same tree, and only that | Against the live runs: commit 2d336eb0 finds its own run 51326911260. v2.0.19's tree finds none, correctly: 43f4221e, a README commit, was never run. | `tools/ci-changes.py` with the Actions API, 2026-12-23 |
| Few server tests read the browser's files | Six conformance classes fetch Studio or Server pages, scripts or styles, or read `wwwroot`. One Host class reads a file under `wwwroot/forms`. The architecture tests that read `wwwroot` are in `unit`, which still runs. | grep of `tests/` for `wwwroot`, `/studio/`, `/server/console.js` |

## 5. Decision

1. **Test jobs start with the build, not after it.** `unit`, `datastore`, `conformance`, `quickstart` and the four provider jobs need `changes` only. Each already builds what it runs.
2. **A change to the browser's files is its own class: `web`.** `tools/ci-changes.py` says `web=true` when code changed and every changed code file is one of these:
   - under `src/Graticula.Host/wwwroot/`;
   - in `tests/studio-js/` or `tests/js/`;
   - in the console suite, which CI does not run (D-398);
   - `tools/i18n.py`.

   For `web` the jobs change as follows:
   - `build and audit` skips the Debug build.
   - `datastore` skips the platform store and runs only the Host classes marked `Reads=Web`.
   - `conformance` runs as the part `web`: the server is started and seeded as before, but the converters are not installed and only the classes marked `Reads=Web` run.
   - `quickstart` and `grapy` are skipped.
   - `unit`, the Node tests and the registers run as before.
3. **A dispatch measures from the branch's last green run.** That is the newest successful `ci.yml` run on the branch whose commit is in HEAD's history. If there is none, it measures from where the branch left main, as before. A `since` input still wins.
4. **A push to main whose tree a green full run has tested runs the registers and nothing else.** A full run is one in which `conformance (suites)`, `datastore`, `unit` and `build and audit` all passed. A `web` run cannot count, because its conformance job is named `conformance (web)`.
5. **A release is preceded by a full run of the exact commit to be released.** Dispatch with `full: true`, which measures from nothing, so everything runs. The push of the release commit then finds that run by §4. Working rule, recorded in the session's memory.

6. **Branch work does not run CI at all; the full suite runs only before a release.** By owner decision, 2026-12-23.
   The owner said *"Ben bu kadar test driven bir şey istemiyorum. Test koşulmalı ama hep değil."* Offered three choices:
   - before a release and nightly;
   - only before a release;
   - once a day on the branch, and before a release.

   The owner chose *"Yalnız sürümden önce"*. So during work nothing is dispatched on the branch, and no full suite is run
   locally. §5.5's full run before a release is then the one run that tests the branch. §5.1–5.4 stay as written: they
   make that run, and any run somebody asks for, shorter. Dev does not wait for CI either.
   - **INFERRED (a):** a change is still built locally before it goes to dev. A fix for a fault is still checked by the
     one test that shows the fault, because without it nobody knows the fix works. Neither is a suite.
   - **INFERRED (b):** the scheduled workflows (`security.yml`, `cite.yml`, `spec-drift.yml`) are not branch testing.
     They watch what changes outside the repository: advisories, the OGC suite, the specification. So they stay.
   - **INFERRED (c):** a ux review of a changed screen is a design review, not a test run, and is not affected.
   - **(a)–(c) confirmed by the owner 2026-12-23, all as written** (*"kalsın"*). The same day the owner also narrowed
     ux reviews (*"geç"*): one review per finished piece of work, another round only for a critical or major finding,
     every new screen reviewed, and a small change to an existing screen not sent to review.

## 6. Consequences

**Positive.**
- A change to the browser's files no longer waits for the datastore suites, the full conformance suite, the converters, quickstart or grapy.
- A full run loses the wait for `build and audit`.
- A release tests its tree once.

**Negative.**
- Server tests that read a browser file without the mark are skipped on the branch until the full run (§3).
- The workflow now reads the Actions API, so the `changes` job needs `actions: read`. If the API fails, `--last-green` and `--tested-tree` print nothing and the run measures as before, so every job runs. That is slower, never less tested.
- A release needs one deliberate full dispatch.
- Under §5.6 a fault made during work is found at the release's run, possibly many commits after it was made. Placing it then costs time on the release day, and dev may carry it until then.

**State.** None. The decision is in `ci.yml` and `tools/ci-changes.py`. What it reads at run time, GitHub's record of earlier runs, is GitHub's.

## 7. Assumptions this decision rests on

- A test that reads a browser file does so from `wwwroot` or over HTTP from a running server, and the classes that do are those marked.
- A successful run's conclusion includes reruns that passed: GitHub reports the latest attempt.

## 8. Dependencies

[ADR-343](ADR-343-ci-runs-what-a-change-needs.md) (the `changes` job and its tool). [D-398](../architecture-debt.md) (the console suite is out of CI).

## 9. Revisit triggers

- A full run fails in a class without `Reads=Web` after a `web` run of the same server files passed. Then the mark missed something: widen it, or give up §5.2.
- Branch runs stop being mostly browser changes.

## 10. Dissent

None recorded. §5.6 trades how early a fault is found for how long work waits. The owner made that trade knowingly: the option that found faults earlier was offered, and was not chosen.

## Conditions

1. **The first runs do what §5 says.** Required:
   - a `web` dispatch skips what §5.2 skips and runs the marked classes;
   - a full dispatch runs everything;
   - the push of a release commit after a full run runs only `what changed` and `registers`.

   **PARTLY DISCHARGED 2026-12-23.** The first runs after the change: 51361592144 (f8567fd6) and 51365545594 (eb34cb3a). Both ran everything, because the workflow itself had changed, and every test job started with the build. They took 12.4 and 14.1 minutes, against an 18-minute median before; the longest jobs were `conformance (suites)` at 11.8 and `datastore` at 13.4. The first failed in `datastore` on a product race: a backup still being written was listed. That race is fixed in eb34cb3a. *(2026-12-31: the release push is seen. Run 52722135509, the push of v2.0.24 to `main` (4ef3e466) after the full run 52719545920 of the same tree, ran `what changed` and `registers` and skipped the other thirteen, green in 71 seconds.)* Still to see: a `web` dispatch.
   **DISCHARGED 2026-12-31.** All three are seen. *A `web` dispatch:* run 52876982439 of 31d5c407, whose only change since
   8f2c9511 was the browser's files and the console tests, took six and a half minutes. It built without the Debug build, ran
   `datastore` without the platform store, `conformance` as the part `web` without the converters and with only the classes
   marked `Reads=Web`, and skipped `quickstart`, `grapy` and the four providers. *A full dispatch:* 52719545920, before
   v2.0.24, ran every job. *The release push after it:* 52722135509, above. The first `web` dispatch, 52861531801 the same
   night, chose the right jobs and then ran the whole console suite, which D-398 had taken out: that step asked whether its
   part was not `suites`, and `web` is not. It asks for the console's own parts now. The mistaken run was worth its hour —
   D-398 records what it found.
2. **The mark is checked against a miss.** This stays open until either five full runs after `web` runs have passed with no failure in an unmarked class, or the trigger in §9 fires. **OPEN.** Under §5.6 there are few `web` runs to count, so this condition may stay open for a long time. That is the honest state of it, not a reason to close it.
