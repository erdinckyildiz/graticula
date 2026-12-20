"""Which of CI's jobs a change needs (ADR-343).

    python tools/ci-changes.py <base> [<head>]          key=value lines, for $GITHUB_OUTPUT
    python tools/ci-changes.py <base> [<head>] --why    the same, with the files behind each answer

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
- android=true when a changed file is under clients/android-forms/, under the form
  expression corpus both evaluators read (tests/forms-corpus/), or in the workflows
  (ADR-363 condition 2). The app is not a .NET project, so the code jobs do not cover it.
"""
import os
import re
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

EVERY_BUILD = ("Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props",
               "global.json", "nuget.config", "NuGet.config", ".github/workflows/")

PROVIDERS = {
    "oracle": ("tests/Graticula.Providers.Oracle.Tests/Graticula.Providers.Oracle.Tests.csproj",
               ["tools/oracle-test-seed.py"]),
    "mysql": ("tests/Graticula.Providers.MySql.Tests/Graticula.Providers.MySql.Tests.csproj", []),
    "sqlserver": ("tests/Graticula.Providers.SqlServer.Tests/Graticula.Providers.SqlServer.Tests.csproj", []),
}

ANDROID = ("clients/android-forms/", "tests/forms-corpus/")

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
        return {k: (True, ["(base unknown: everything runs)"]) for k in ["code", *PROVIDERS, "android"]}
    everything = [f for f in files if f.startswith(EVERY_BUILD)]
    code = [f for f in files if not is_documentation(f)]
    answer = {"code": (bool(code), code)}
    for name, (csproj, extra) in PROVIDERS.items():
        directories = project_directories(csproj)
        hits = everything + [f for f in files if f in extra or any(f.startswith(d + "/") for d in directories)]
        answer[name] = (bool(code) and bool(hits), hits)
    android = [f for f in files if f.startswith(ANDROID) or f.startswith(".github/workflows/")]
    answer["android"] = (bool(android), android)
    return answer


def main():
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
