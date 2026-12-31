#!/usr/bin/env python3
"""Do the tests a pull request changes still catch what they caught before? (docs/testing/TEST_STRATEGY.md §10, R-074)

G9 mutates the code a pull request changes, so a pull request that changes only a test, and drops the assertion that
mattered, stays green. This script looks at the tests instead. It finds the C# tests of one project that the pull request
adds or changes, and lets Stryker.NET break the code with only those tests running, once with the pull request and, when a
test was changed, once with the base commit in a worktree of its own. It lists

  caught before, not any more   a break of code that is the same on both sides, which one of these tests noticed at the
                                base commit and none of them notices now
  caught nothing                a new or changed test that ran broken code and never failed
  ran no mutated code           a new or changed test mutation testing says nothing about

A test counts as changed when its attributes, its body, or a helper method of the same file that it calls changed;
comments do not count. A test that is gone, or has a new name, is listed by scripts/removed_tests.py. Not seen: a change in a helper of another file, in a constructor or a field, or in a break
Stryker.NET does not make (the text of a message, a number, an attribute; TEST_STRATEGY §11). Property tests are left
out, as in every other mutation run, and named. A break "not any more" may still be noticed by a test the pull request
does not touch: the list is for the person who reviews the tests. An API test takes seconds per break and runs hundreds
in the services, so the services are broken only for changed API tests, not for new ones.

Usage: python3 -I scripts/changed_tests.py <base commit> <UnitTests|ApiTests> [--list]     (--list: the tests, nothing run)
Report only: exit code 0 whatever it finds, 1 when something could not be run or read, because then nothing was
checked. Prints Markdown, also to $GITHUB_STEP_SUMMARY when it is set. Writes only to a temporary folder; the worktree is
removed again.
"""
import json
import os
import pathlib
import re
import subprocess
import sys
import tempfile
import time

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from check_assertion_rules import block, code_only  # noqa: E402
from removed_tests import CLASS, CSHARP_ATTRIBUTE, METHOD  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parent.parent
TESTS = "backend/tests/HospitalManagement."
SERVICES = ["**/*.cs", "!**/ServiceCollectionExtensions.cs"]
# Test project -> the projects to break, with the files. Start-up code is left out: every API test runs it.
TARGETS = {
    "UnitTests": {"Services.csproj": SERVICES,
                  "api.csproj": ["**/Auth/PatientAccessPolicy.cs", "**/Infrastructure/*.cs",
                                 "!**/Infrastructure/DatabaseInitializer.cs", "!**/Infrastructure/SwaggerExtensions.cs"]},
    "ApiTests": {"Services.csproj": SERVICES,
                 "api.csproj": ["**/Controllers/*.cs", "**/Auth/PatientAccessPolicy.cs"]},
}
ONLY_CHANGED = {("ApiTests", "Services.csproj")}  # too slow for new tests as well (measured 2026-12-31)
PROPERTY = re.compile(r'"Category"\s*,\s*"Property"')
NOTICED = {"Killed", "Timeout"}
UNNOTICED = {"Survived", "NoCoverage"}
SHOWN = 50


def test_bodies(text):
    """{Class.Method: its attributes and body, with the helper methods of the file it calls}, comments left out."""
    lines = text.splitlines()
    codes = [code_only(line) for line in lines]
    tests, helpers, cls, attribute, index = {}, {}, "", None, 0
    while index < len(lines):
        found_class = CLASS.match(lines[index])
        if found_class and attribute is None:
            cls = found_class.group(1)
        if attribute is None and CSHARP_ATTRIBUTE.match(lines[index]):
            attribute = index
        method = METHOD.match(lines[index])
        if method:
            found = block(codes, index, "{", "}")
            end = found[0] if found else index
            start = index if attribute is None else attribute
            body = [line.strip() for line in lines[start:end + 1]]
            body = "\n".join(line for line in body if line and not line.startswith("//")) + "\n"
            if attribute is None:
                helpers[method.group(1)] = helpers.get(method.group(1), "") + body
            else:
                tests[f"{cls}.{method.group(1)}"] = body
            attribute, index = None, end
        index += 1
    return {name: body + "".join(helpers[h] for h in called(body, helpers)) for name, body in tests.items()}


def called(body, helpers):
    """The helpers the body calls, directly or through another helper, in a fixed order."""
    found, waiting = set(), [body]
    while waiting:
        text = waiting.pop()
        for name in helpers:
            if name not in found and re.search(rf"\b{name}\b", text):
                found.add(name)
                waiting.append(helpers[name])
    return sorted(found)


def compare_tests(before, after):
    """(new, changed, property tests among them all) of two {path: text}; a test moved to another file is neither."""
    old, new = {}, {}
    for files, tests in ((before, old), (after, new)):
        for text in files.values():
            tests.update(test_bodies(text))
    return ([t for t in new if t not in old], [t for t in new if t in old and new[t] != old[t]],
            {t for t, body in new.items() if PROPERTY.search(body)})


def git(*args):
    result = subprocess.run(["git", *args], cwd=ROOT, capture_output=True)
    if result.returncode != 0:
        raise SystemExit(f"changed_tests: git {args[0]} failed, so nothing was checked: "
                         f"{result.stderr.decode('utf-8', 'replace').strip()[:300]}")
    return result.stdout.decode("utf-8-sig")


def changed_files(base, project):
    """({path: text at the base}, {path: text now}) of the project's C# files that differ."""
    folder = f"{TESTS}{project}/"
    names = [n for n in git("diff", "--name-only", "--no-renames", "-z", base, "--", folder).split("\0") if n.endswith(".cs")]
    at_base = set(git("ls-tree", "-r", "-z", "--name-only", base, "--", folder).split("\0"))
    return ({n: git("show", f"{base}:{n}") for n in names if n in at_base},
            {n: (ROOT / n).read_text(encoding="utf-8-sig") for n in names if (ROOT / n).is_file()})


def configuration(project, target, tests, mutate=None):
    return {"stryker-config": {
        "project": target, "test-projects": [f"HospitalManagement.{project}.csproj"], "mutate": mutate or TARGETS[project][target],
        "test-case-filter": "|".join(f"FullyQualifiedName~.{test}" for test in tests),
        "ignore-mutations": ["string"], "ignore-methods": ["*.LogInformation", "*.LogWarning", "*.LogError"],
        "reporters": ["json"], "thresholds": {"high": 95, "low": 90, "break": 0}, "concurrency": 2, "disable-bail": True}}


def run_stryker(checkout, project, target, tests, folder, mutate=None):
    """The report of one run with only `tests`; anything but a report stops the script."""
    folder.mkdir(parents=True)
    config = folder / "config.json"
    config.write_text(json.dumps(configuration(project, target, tests, mutate)), encoding="utf-8")
    result = subprocess.run(["dotnet", "tool", "run", "dotnet-stryker", "--config-file", str(config), "--output", str(folder)],
                            cwd=checkout / f"{TESTS}{project}", stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    report = folder / "reports" / "mutation-report.json"
    if result.returncode != 0 or not report.is_file():
        print(result.stdout[-4000:])
        raise SystemExit(f"changed_tests: Stryker.NET could not judge {target} with {project}, so nothing was checked.")
    return json.loads(report.read_text(encoding="utf-8"))


def noticed_places(report):
    """`mutate` patterns of only the breaks a test noticed: their characters, or the whole file when it is not the same any
    more. A second run then repeats those instead of all."""
    patterns = []
    for path, file in sorted(report["files"].items()):
        name, source = "backend/" + short(path), file["source"]
        starts = [0]
        for line in source.splitlines(keepends=True):
            starts.append(starts[-1] + len(line))
        spans = sorted({tuple(starts[m["location"][end]["line"] - 1] + m["location"][end]["column"] - 1 for end in ("start", "end"))
                        for m in file["mutants"] if m["status"] in NOTICED})
        now = ROOT / name
        if spans and now.is_file():
            with now.open(encoding="utf-8-sig", newline="") as handle:
                same = handle.read() == source
            patterns.append(f"**/{name.split('/', 2)[2]}" + ("".join(f"{{{a}..{b}}}" for a, b in spans) if same else ""))
    return patterns


def short(path):
    return path.replace("\\", "/").split("/backend/")[-1]


def excerpt(source, location):
    lines = source.splitlines()[location["start"]["line"] - 1:location["end"]["line"]]
    if not lines:
        return ""
    lines[-1] = lines[-1][:location["end"]["column"] - 1]
    lines[0] = lines[0][location["start"]["column"] - 1:]
    return " ".join(" ".join(lines).split())


def read_report(report):
    """({mutant key: (status, line, tests that failed)}, {test: caught something}). The key survives moved lines: the
    file, the changed code, what it became, and which of several equal ones it is."""
    names = {test["id"]: ".".join(test["name"].split("(", 1)[0].split(".")[-2:])
             for file in (report.get("testFiles") or {}).values() for test in file.get("tests", [])}
    mutants, tests, seen = {}, {}, {}
    for path, file in sorted(report["files"].items()):
        path = short(path)
        for mutant in sorted(file["mutants"], key=lambda m: (m["location"]["start"]["line"], m["location"]["start"]["column"])):
            same = (path, mutant["mutatorName"], excerpt(file["source"], mutant["location"]), mutant.get("replacement"))
            seen[same] = seen.get(same, 0) + 1
            failed = sorted({names[i] for i in mutant.get("killedBy") or [] if i in names})
            mutants[(*same, seen[same])] = (mutant["status"], mutant["location"]["start"]["line"], failed)
            if mutant["status"] in NOTICED | {"Survived"}:
                for test in {names[i] for i in mutant.get("coveredBy") or [] if i in names}:
                    tests[test] = tests.get(test, False) or test in failed
    return mutants, tests


def lost(before, after):
    """[(file:line now, code, became, the tests that noticed before)] of the breaks no longer noticed."""
    return [(f"{key[0]}:{after[key][1]}", key[2], key[3], failed) for key, (status, _, failed) in before.items()
            if status in NOTICED and key in after and after[key][0] in UNNOTICED]


def code(text):
    text = " ".join((text or "").split()).replace("`", "'").replace("|", "\\|")
    return f"`{text[:97] + '...' if len(text) > 100 else text or ' '}`"


def bullets(title, names):
    more = [f"- … and {len(names) - SHOWN} more"] if len(names) > SHOWN else []
    return ["", f"**{title} ({len(names)})**", ""] + [f"- `{name}`" for name in names[:SHOWN]] + more if names else []


def render(project, new, changed, left_out, losses, tests, minutes):
    lines = [f"### Changed tests: {project}", "",
             f"{len(new)} new and {len(changed)} changed test(s), checked in {minutes:.0f} min. "
             "Report only: nothing here blocks the merge (TEST_STRATEGY §10)."]
    if losses:
        lines += ["", f"**Caught before, not any more ({len(losses)})**: check that each one is meant, or that another test "
                  "still notices it.", "", "| Code | Was | Became | Noticed before by |", "|---|---|---|---|"]
        lines += [f"| `{place}` | {code(was)} | {code(became)} | {', '.join(f'`{t}`' for t in failed)} |"
                  for place, was, became, failed in losses[:SHOWN]]
        lines += [f"| … and {len(losses) - SHOWN} more | | | |"] if len(losses) > SHOWN else []
    elif changed:
        lines += ["", "Every break the changed tests noticed before is still noticed."]
    present = new + changed
    lines += bullets("Caught nothing", [t for t in present if tests.get(t) is False])
    lines += bullets("Ran no mutated code", [t for t in present if t not in tests])
    lines += bullets("Property tests, not checked", left_out)
    return "\n".join(lines) + "\n"


def report(text):
    print(text)
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as handle:
            handle.write(text + "\n")


def main(argv):
    arguments = [a for a in argv if a != "--list"]
    if len(arguments) != 2 or not arguments[0] or arguments[1] not in TARGETS:
        print(__doc__)
        return 2
    base, project = arguments
    new, changed, properties = compare_tests(*changed_files(base, project))
    left_out = [t for t in new + changed if t in properties]
    new, changed = ([t for t in tests if t not in properties] for tests in (new, changed))
    if "--list" in argv:
        for kind, tests in (("new", new), ("changed", changed), ("not checked", left_out)):
            for test in tests:
                print(f"{kind}: {test}")
        return 0
    if not new + changed:
        report(f"### Changed tests: {project}\n\nNot applicable: no test to check was added or changed.\n"
               + "\n".join(bullets("Property tests, not checked", left_out)))
        return 0

    started, before, after, tests = time.monotonic(), {}, {}, {}
    with tempfile.TemporaryDirectory() as folder:
        folder = pathlib.Path(folder)
        old = folder / "base"
        try:
            if changed:
                git("worktree", "add", "--detach", str(old), base)
            for target in TARGETS[project]:
                places, now = None, new + changed
                if changed:
                    earlier = run_stryker(old, project, target, changed, folder / "before" / target)
                    before.update(read_report(earlier)[0])
                if (project, target) in ONLY_CHANGED:
                    places, now = noticed_places(earlier) if changed else [], changed
                    if not places:
                        continue
                mutants, caught = read_report(run_stryker(ROOT, project, target, now, folder / "now" / target, places))
                after.update(mutants)
                for test, noticed in caught.items():
                    tests[test] = tests.get(test, False) or noticed
        finally:
            if old.exists():
                subprocess.run(["git", "worktree", "remove", "--force", str(old)], cwd=ROOT, capture_output=True)
    report(render(project, new, changed, left_out, lost(before, after), tests, (time.monotonic() - started) / 60))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
