"""Which of CI's jobs a change needs (ADR-343).

    python tools/ci-changes.py <base> [<head>]          key=value lines, for $GITHUB_OUTPUT
    python tools/ci-changes.py <base> [<head>] --why    the same, with the files behind each answer
    python tools/ci-changes.py --last-green <repo> <branch>   the commit a dispatch measures from
    python tools/ci-changes.py --tested-tree <repo>           a green full run of HEAD's tree, if any

<head> is HEAD when it is left out.

<base> is the commit the change is measured from. When it is empty, all zeros (a new
branch) or not in the checkout, everything runs: not knowing what changed is not a
reason to test less.

- code=false when every changed file is documentation: under docs/, or a Markdown file
  other than README.md, which the quickstart job runs. The build and every test job are
  then skipped; the registers job, which reads the documentation, always runs.
- oracle / mysql / sqlserver=true when a changed file is in a project that provider's
  test project builds from, followed through ProjectReference from its .csproj rather
  than listed here, so a reference added later is followed without anybody remembering
  this file. A change to what every build reads (Directory.*, global.json, the
  workflows) runs everything.
- web=true when code changed and every changed code file is the browser's: under the Host's
  wwwroot/, the scripts' own Node tests, the console suite (which CI does not run, D-398) or
  tools/i18n.py (ADR-365). The server's own jobs are then skipped, and conformance runs only
  the classes marked Reads=Web, the ones that fetch those files from a running server.
- android=true when a changed file is under clients/android-forms/, under the form
  expression corpus both evaluators read (tests/forms-corpus/), or in the workflows
  (ADR-363 condition 2). The app is not a .NET project, so the code jobs do not cover it.
"""
import json
import os
import re
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

EVERY_BUILD = ("Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props",
               "global.json", "nuget.config", "NuGet.config", ".github/workflows/")

PROVIDERS = {
    "oracle": ("tests/Graticula.Providers.Oracle.Tests/Graticula.Providers.Oracle.Tests.csproj",
               ["tools/oracle-test-seed.py", "tools/oracle-geodatabase-seed.py"]),
    "mysql": ("tests/Graticula.Providers.MySql.Tests/Graticula.Providers.MySql.Tests.csproj", []),
    "sqlserver": ("tests/Graticula.Providers.SqlServer.Tests/Graticula.Providers.SqlServer.Tests.csproj", []),
}

ANDROID = ("clients/android-forms/", "tests/forms-corpus/")
WEB = ("src/Graticula.Host/wwwroot/", "tests/studio-js/", "tests/js/", "tests/Graticula.Console.Tests/",
       "tools/i18n.py")
# The jobs a run must have passed for its tree to count as tested in full (ADR-365 §5.4).
FULL_JOBS = ("conformance (suites)", "datastore", "unit", "build and audit")

REFERENCE = re.compile(r'<ProjectReference\s+Include="([^"]+)"')


def is_documentation(path):
    return path.startswith("docs/") or (path.endswith(".md") and path != "README.md")


def project_directories(csproj, seen=None):
    """The directories of a project and of every project it references, repository-relative."""
    seen = set() if seen is None else seen
    directory = os.path.dirname(csproj)
    if directory in seen:
        return seen
    seen.add(directory)
    with open(os.path.join(ROOT, csproj), encoding="utf-8") as f:
        text = f.read()
    for include in REFERENCE.findall(text):
        target = os.path.normpath(os.path.join(directory, include.replace("\\", "/"))).replace("\\", "/")
        project_directories(target, seen)
    return seen


def changed_files(base, head="HEAD"):
    if not base or set(base) == {"0"}:
        return None
    known = subprocess.run(["git", "cat-file", "-e", base + "^{commit}"], cwd=ROOT, capture_output=True)
    if known.returncode != 0:
        return None
    out = subprocess.run(["git", "diff", "--name-only", base, head], cwd=ROOT,
                         capture_output=True, text=True, check=True).stdout
    return [line for line in out.splitlines() if line]


def decide(files):
    """{job: (runs, [files that make it run])}."""
    if files is None:
        answer = {k: (True, ["(base unknown: everything runs)"]) for k in ["code", *PROVIDERS, "android"]}
        answer["web"] = (False, [])
        return answer
    everything = [f for f in files if f.startswith(EVERY_BUILD)]
    code = [f for f in files if not is_documentation(f)]
    answer = {"code": (bool(code), code)}
    answer["web"] = (bool(code) and all(f.startswith(WEB) for f in code), [])
    for name, (csproj, extra) in PROVIDERS.items():
        directories = project_directories(csproj)
        hits = everything + [f for f in files if f in extra or any(f.startswith(d + "/") for d in directories)]
        answer[name] = (bool(code) and bool(hits), hits)
    android = [f for f in files if f.startswith(ANDROID) or f.startswith(".github/workflows/")]
    answer["android"] = (bool(android), android)
    return answer


def gh(path):
    """One GitHub API answer, through the runner's gh and the job's token."""
    out = subprocess.run(["gh", "api", path], cwd=ROOT, capture_output=True, text=True, check=True).stdout
    return json.loads(out)


def tree_of(sha):
    r = subprocess.run(["git", "rev-parse", "--verify", "--quiet", sha + "^{tree}"], cwd=ROOT,
                       capture_output=True, text=True)
    return r.stdout.strip() if r.returncode == 0 else None


def is_ancestor(sha, head="HEAD"):
    return subprocess.run(["git", "merge-base", "--is-ancestor", sha, head], cwd=ROOT,
                          capture_output=True).returncode == 0


def green_runs(repo, branch=None):
    """This workflow's successful runs, newest first, optionally on one branch."""
    query = "status=success&per_page=100" + (f"&branch={branch}" if branch else "")
    return gh(f"repos/{repo}/actions/workflows/ci.yml/runs?{query}")["workflow_runs"]


def last_green(runs, head="HEAD"):
    """The newest green run whose commit is in HEAD's history: a dispatch measures from it (ADR-365 §5.3).
    Any green run will do, a web one included: what it skipped was unchanged since a run that ran it."""
    for run in runs:
        if tree_of(run["head_sha"]) and is_ancestor(run["head_sha"], head):
            return run["head_sha"]
    return None


def ran_in_full(jobs):
    passed = {j["name"] for j in jobs if j.get("conclusion") == "success"}
    return all(name in passed for name in FULL_JOBS)


def tested_tree(runs, jobs_of, head="HEAD"):
    """The id of a green run that tested HEAD's very tree in full, or None (ADR-365 §5.4).
    A release commit is made from a branch's tree, so its push need not test that tree again."""
    mine = tree_of(head)
    for run in runs:
        if run["head_sha"] and tree_of(run["head_sha"]) == mine and ran_in_full(jobs_of(run["id"])):
            return run["id"]
    return None


def main():
    if "--last-green" in sys.argv:
        repo, branch = sys.argv[2], sys.argv[3]
        print(last_green(green_runs(repo, branch)) or "")
        return
    if "--tested-tree" in sys.argv:
        repo = sys.argv[2]
        found = tested_tree(green_runs(repo),
                            lambda run_id: gh(f"repos/{repo}/actions/runs/{run_id}/jobs?per_page=100")["jobs"])
        print(found or "")
        return
    args = [a for a in sys.argv[1:] if a != "--why"]
    base = args[0] if args else ""
    head = args[1] if len(args) > 1 else "HEAD"
    why = "--why" in sys.argv
    for name, (runs, files) in decide(changed_files(base, head)).items():
        print(f"{name}={'true' if runs else 'false'}")
        if why:
            for f in files[:10]:
                print(f"    {f}")


if __name__ == "__main__":
    main()
