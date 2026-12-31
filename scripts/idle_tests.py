#!/usr/bin/env python3
"""Tests that no mutant was ever caught by (docs/testing/TEST_STRATEGY.md §10 and §11, rule 21, R-074).

A test that stays green on every deliberate break of the code it runs has proved nothing. The mutation runs already
break the code and record which tests failed, so this script reads their reports and lists, for each test project:

  idle          the test ran mutated code and never failed: it asserts too little, or checks something else than it runs
  not reached   no mutant is in the code the test runs, so mutation testing says nothing about it (start-up code, the
                database migrations, the sample data, the architecture rules)

A theory (or it.each) counts as one test, and catches a mutant when any of its rows does.

Reports, by their content:
  - Stryker.NET and StrykerJS JSON (`files`, `testFiles`, and per mutant `coveredBy` and `killedBy`). Every test that
    fails is recorded only with `disable-bail` (Stryker.NET) or `disableBail` (StrykerJS); without it a mutant names
    only the first test that failed, so a test may look idle that is not: --fail-on only a project whose runs set it.
  - the files scripts/authz_mutants.py, validation_mutants.py and rule_mutants.py write to $MUTATION_KILLS: one JSON object per
    line, {"mutant": ..., "killedBy": [...]}. They name no test that passed, so on their own they add no idle test.

An idle test that is right as it is carries, directly above its attributes:
    // Idle test accepted: <reason of at least ten characters>

Usage: python3 -I scripts/idle_tests.py [--fail-on <project>] <report or folder>...      (project: UnitTests, ApiTests, Component)
Prints Markdown, also to $GITHUB_STEP_SUMMARY when it is set. Exit code 1 when a report is missing or unreadable, when
the reports name no test, and with --fail-on when a test of that project is idle and not accepted, or no report names a
test of that project. Reads files only.
"""
import json
import os
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
TESTED = {"Killed", "Survived", "Timeout"}
ACCEPTED = re.compile(r"//\s*Idle test accepted:\s*(?P<reason>.*\S)")
SHOWN = 100  # tests listed per group; the count is always complete


def method(name):
    """The test's name without the arguments of a theory row: `Ns.Class.Method(row: 1)` -> `Ns.Class.Method`."""
    return name.split("(", 1)[0].strip() if re.match(r"[\w.+`]+\(", name) else name.strip()


def project(name, file):
    """The group a test is listed under: its .NET project, or the component tests."""
    match = re.match(r"HospitalManagement\.(\w+)\.", name)
    return match.group(1) if match else "Component" if re.search(r"\.test\.tsx?$", file) else "Other"


def read_stryker(report, tests):
    """Adds the tests of one Stryker report to `tests`: {name: {"project", "covered", "caught"}}."""
    names = {}
    for file, content in (report.get("testFiles") or {}).items():
        for test in content.get("tests", []):
            name = method(test["name"])
            names[test["id"]] = name
            tests.setdefault(name, {"project": project(name, file), "covered": 0, "caught": 0})
    for content in report["files"].values():
        for mutant in content["mutants"]:
            if mutant["status"] not in TESTED:
                continue
            caught = {names[i] for i in mutant.get("killedBy") or [] if i in names}
            for name in {names[i] for i in mutant.get("coveredBy") or [] if i in names} | caught:
                tests[name]["covered"] += 1
            for name in caught:
                tests[name]["caught"] += 1


def read_kills(lines, tests):
    for line in lines:
        for name in {method(n) for n in json.loads(line)["killedBy"]}:
            test = tests.setdefault(name, {"project": project(name, ""), "covered": 0, "caught": 0})
            test["covered"] += 1
            test["caught"] += 1


def report_files(arguments):
    """Every report among the arguments; a folder gives the mutation reports in it. Nothing found is an error."""
    found = []
    for argument in arguments:
        path = pathlib.Path(argument)
        files = [path] if path.is_file() else sorted(
            f for f in path.rglob("*") if f.name in ("mutation-report.json", "mutation.json") or f.suffix == ".jsonl")
        if not files:
            raise SystemExit(f"idle_tests: no mutation report in {argument}, so nothing was checked.")
        found += files
    return found


def read_reports(paths):
    tests = {}
    for path in paths:
        text = path.read_text(encoding="utf-8")
        try:
            if path.suffix == ".jsonl":
                read_kills([line for line in text.splitlines() if line.strip()], tests)
            else:
                read_stryker(json.loads(text), tests)
        except (ValueError, KeyError, TypeError) as error:
            raise SystemExit(f"idle_tests: {path} is not a mutation report ({error!r}), so nothing was checked.")
    if not tests:
        raise SystemExit("idle_tests: the reports name no test, so nothing was checked.")
    return tests


def accepted_reason(name, root=ROOT):
    """The reason of an `Idle test accepted` comment above the .NET test `name`, or None."""
    parts = name.split(".")
    if len(parts) < 3:
        return None
    declaration = re.compile(rf"\b(?:void|Task|ValueTask)\s+{re.escape(parts[-1])}\s*\(")
    for file in (root / "backend" / "tests").rglob("*.cs"):
        lines = file.read_text(encoding="utf-8-sig").splitlines()
        if not any(re.search(rf"\bclass\s+{re.escape(parts[-2])}\b", line) for line in lines):
            continue
        for index, line in enumerate(lines):
            if not declaration.search(line):
                continue
            above = index - 1
            while above >= 0 and lines[above].strip().startswith(("[", "//")):
                match = ACCEPTED.search(lines[above])
                if match and len(match.group("reason")) >= 10:
                    return match.group("reason")
                above -= 1
    return None


def listed(title, names):
    if not names:
        return []
    more = [f"- … and {len(names) - SHOWN} more"] if len(names) > SHOWN else []
    return ["", f"<details><summary>{title} ({len(names)})</summary>", ""] \
        + [f"- `{name}`" for name in names[:SHOWN]] + more + ["", "</details>"]


def summarize(tests, root=ROOT):
    """(Markdown lines, {project: its idle tests that are not accepted})."""
    lines = ["## Tests that caught no mutant", "",
             "| Tests | Total | Caught a mutant | Idle | Accepted | Not reached |", "|---|---|---|---|---|---|"]
    details, unaccepted = [], {}
    for group in sorted({t["project"] for t in tests.values()}):
        own = {name: t for name, t in sorted(tests.items()) if t["project"] == group}
        idle = [name for name, t in own.items() if t["covered"] and not t["caught"]]
        accepted = {name: reason for name in idle if (reason := accepted_reason(name, root))}
        open_ = [name for name in idle if name not in accepted]
        unreached = [name for name, t in own.items() if not t["covered"]]
        lines.append(f"| {group} | {len(own)} | {len(own) - len(idle) - len(unreached)} | {len(open_)} | "
                     f"{len(accepted)} | {len(unreached)} |")
        details += listed(f"{group}: idle", open_) + listed(f"{group}: not reached", unreached)
        unaccepted[group] = open_
    return lines + details, unaccepted


def main(argv):
    arguments, failing = list(argv), None
    if "--fail-on" in arguments:
        at = arguments.index("--fail-on")
        failing = "".join(arguments[at + 1:at + 2])
        del arguments[at:at + 2]
    if not arguments:
        print(__doc__)
        return 2
    lines, by_project = summarize(read_reports(report_files(arguments)))
    if failing is not None and failing not in by_project:
        raise SystemExit(f"idle_tests: no report names a test of '{failing}', so nothing was checked.")
    idle = [name for names in by_project.values() for name in names]
    verdict = ("Every test that runs mutated code caught a mutant." if not idle else
               f"**{len(idle)} test(s) ran mutated code and never failed.** Assert what the test's name says, or accept "
               "it with `// Idle test accepted: <reason>`.")
    if failing is not None:
        verdict += (f" The run fails on `{failing}` only; the other lists are for a person to read.")
    text = "\n".join(lines + ["", verdict]) + "\n"
    print(text)
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as handle:
            handle.write(text)
    return 1 if failing is not None and by_project[failing] else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
