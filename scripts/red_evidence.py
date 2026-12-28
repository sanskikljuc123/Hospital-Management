#!/usr/bin/env python3
"""Gate G11, red evidence per test (docs/testing/TEST_STRATEGY.md §4 rule 21, QUALITY_GATES §1, Q-099, R-074).

A test that has never been seen failing on a break of the control it names has proved nothing: the matrix test of
PUT /api/MedicalRecord/{id} stayed green with `DoctorOnly` removed, because another check refused the nurse with the
same status (#100). This script turns red evidence from text in a pull request into a run.

The break catalog is tests/breaks/*.json, one break per file:

  {
    "id": "B-0001",                          the file's name without .json
    "control": "Only a doctor may edit a medical record (DoctorOnly on PUT /api/MedicalRecord/{id})",
    "risks": ["R-020"],
    "file": "backend/api/Controllers/MedicalRecordController.cs",
    "find": "...",                           the code text, found exactly once in the file (whitespace aside)
    "replace": "...",                        what the break puts in its place
    "level": "api",                          unit | api | component
    "tests": ["MedicalRecordTests.Nurse_EditsRecord_IsRefused"],
    "expect_message": "DoctorOnly"           in the failure message of every test the break names
  }

A test is named as `Class.Method` (unit, api: a theory counts when any of its rows fails) or as
`src/path/File.test.tsx > title` (component: vitest's test title, or its full name with the describe titles). A test
may be an object {"test": ..., "expect_message": ..., "row": ...} to expect another message than the break's own, or
to require that one row of a theory or it.each fails: `row` is text of that row's display name (its arguments).

For each break it runs: (1) the named tests on the unchanged code, which must pass (once per level, for all breaks);
(2) the break applied, the tests built and run again: every named test must fail, with the expected message; (3) the
file restored byte for byte, also after Ctrl+C or a cancelled job. A break that does not apply (its text is not found
exactly once), a test that does not exist, or a run without results is an error, never a pass.

`find` is matched with its whitespace loosened, so reformatting the code does not stale a break: a run of whitespace
in `find` matches any run of whitespace (line breaks and indentation included), and between two characters that are
not both letters, digits or `_`, whitespace may be added or dropped (`f(a, b)` also finds the call split over
several lines). Two word characters stay as they are: `return x` never finds `returnx`, and a name is never split.
The whole match is replaced by `replace`. A change to the code itself (a renamed name, a trailing comma added) still
needs the break updated.

  --check                     the catalog only: every break is valid and applies; nothing is run (seconds)
  --changed-since <commit>    a pull request (G11): the breaks it adds or changes, the breaks that name a test it
                              adds or changes, and the breaks whose `file` it adds, changes, deletes or renames (a
                              deleted or renamed file fails validation, so that break is reported, not run); each
                              selected break runs once and the summary says why it was selected; and every unit,
                              API or component test it adds or changes is named by a
                              break, or carries `// Break exception: <reason of at least ten characters>` directly
                              above it, which the code owner approves in review (Q-099)
  (no option)                 nightly: every break
  B-0001 B-0002 ...           only these breaks (to try a new break locally)
  --part <k>/<n>              with any of the above: only part k of n of the breaks to run, so n jobs share them
                              (red-evidence.yml). Every break is in exactly one part; the checks that run no test
                              (the catalog, a changed test that no break names) are made in every part

The expected message is looked for in the failure itself (the assertion's message), never in the test's name, so a
test cannot hold by its name; validate refuses an expected message that is part of the test's name. xUnit shortens
long strings in its message (about 40 characters around the first difference), so expect a text from the start of a
detail.

Writes a Markdown summary to $GITHUB_STEP_SUMMARY when it is set. Exit code 1 on any failure. Changes production
files while it runs and restores them; run it in a clean checkout. E2E steps and scenarios are not covered yet: their
breaks need the whole stack (Docker Compose), and a later step adds them to the nightly E2E run.
"""
import json
import os
import pathlib
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ElementTree

ROOT = pathlib.Path(__file__).resolve().parent.parent
BREAKS = ROOT / "tests" / "breaks"
FRONTEND = ROOT / "frontend-web"
PROJECTS = {"unit": "backend/tests/HospitalManagement.UnitTests", "api": "backend/tests/HospitalManagement.ApiTests"}
TEST_ROOTS = {"unit": ROOT / PROJECTS["unit"], "api": ROOT / PROJECTS["api"], "component": FRONTEND / "src"}
LEVELS = ("unit", "api", "component")
FIELDS = ("id", "control", "risks", "file", "find", "replace", "level", "tests", "expect_message")
TRX = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}

CS_TEST_ATTRIBUTE = re.compile(r"^\s*\[(?:Fact|Theory|SkippableFact|SkippableTheory)\b")
CS_CLASS = re.compile(r"\bclass\s+(\w+)")
CS_METHOD = re.compile(r"\b(?:void|Task|ValueTask)\s+(\w+)\s*\(")
TS_TEST_START = re.compile(r"^\s*(?:it|test)\s*[.(]")
TS_TEST_FILE = re.compile(r"^frontend-web/src/.+\.test\.tsx?$")
CS_TEST_FILE = re.compile(r"^backend/tests/HospitalManagement\.(?:Unit|Api)Tests/.+\.cs$")
BREAK_EXCEPTION = re.compile(r"//\s*Break exception:\s*(?P<reason>.*)$")


# ---------------------------------------------------------------- the catalog

def find_pattern(find):
    """The regular expression of a break's `find`, with its whitespace loosened (module docstring)."""
    chars = _non_space(find)
    parts = []
    for index, (char, space_before) in enumerate(chars):
        if index:
            previous = chars[index - 1][0]
            word = _WORD.match(previous) and _WORD.match(char)
            parts.append(r"\s+" if word and space_before else "" if word else r"\s*")
        parts.append(re.escape(char))
    return re.compile("".join(parts))


_WORD = re.compile(r"\w")


def _non_space(text):
    """[(character, whether whitespace came before it)] of the characters of `text` that are not whitespace."""
    result, space = [], False
    for char in text:
        if char.isspace():
            space = True
        else:
            result.append((char, space))
            space = False
    return result


def find_matches(text, find):
    """The (start, end) spans where `find` occurs in `text`, whitespace loosened; empty for a blank `find`."""
    if not find.strip():
        return []
    return [match.span() for match in find_pattern(find).finditer(text)]


def apply_break(text, entry):
    """`text` with the one match of the break's `find` replaced by its `replace` (validate checked it is one). Where
    `find` still occurs as it is written, that text is replaced, its leading and trailing whitespace included, as
    before matching was loosened; otherwise the loosened match, which starts and ends with code, not whitespace."""
    if text.count(entry["find"]) == 1:
        return text.replace(entry["find"], entry["replace"], 1)
    start, end = find_matches(text, entry["find"])[0]
    return text[:start] + entry["replace"] + text[end:]


def load_breaks(directory=BREAKS):
    """[(path, break dict)] of every tests/breaks/*.json, sorted by file name."""
    return [(path, json.loads(path.read_text(encoding="utf-8"))) for path in sorted(directory.glob("*.json"))]


def named_tests(entry):
    """[(test name, expected message)] of one break."""
    return [(name, message) for name, message, _ in named_rows(entry)]


def named_rows(entry):
    """[(test name, expected message, row or "")] of one break: `row`, when given, is text of the display name of the
    theory or it.each row that must fail (its arguments)."""
    result = []
    for test in entry.get("tests", []):
        if isinstance(test, dict):
            result.append((test.get("test", ""), test.get("expect_message", entry.get("expect_message", "")),
                           test.get("row", "")))
        else:
            result.append((test, entry.get("expect_message", ""), ""))
    return result


def skip_balanced(text, at, opening, closing):
    """Index just past the bracket that closes the one at `at` (strings skipped), or -1."""
    depth, index = 0, at
    while index < len(text):
        char = text[index]
        if text.startswith("//", index):  # a comment's apostrophe ("patient's") is no string
            newline = text.find("\n", index)
            index = len(text) if newline < 0 else newline
            continue
        if text.startswith("/*", index):
            close = text.find("*/", index + 2)
            index = len(text) if close < 0 else close + 2
            continue
        if char in "'\"`":
            end = text.find(char, index + 1)
            while end > 0 and text[end - 1] == "\\":
                end = text.find(char, end + 1)
            if end < 0:
                return -1
            index = end + 1
            continue
        depth += (char == opening) - (char == closing)
        index += 1
        if depth == 0:
            return index
    return -1


def ts_title(lines, index):
    """The title of a vitest test that starts on line `index` (it(...), test(...), it.each(...)(...), it.each<T>(...)(...),
    it.only, the title possibly on a later line), or None."""
    found = ts_call(lines, index)
    return found[0] if found else None


def ts_call(lines, index):
    """(title, index of the test's last line) of a vitest test that starts on line `index`, or None."""
    if not TS_TEST_START.match(lines[index]):
        return None
    text = "\n".join(lines[index:])
    at = re.match(r"\s*(?:it|test)", text).end()
    while True:
        rest = text[at:]
        modifier = re.match(r"\s*\.\s*(only|concurrent|skip|todo|fails|each)\b", rest)
        if not modifier:
            break
        at += modifier.end()
        if modifier.group(1) == "each":
            space = re.match(r"\s*", text[at:]).end()
            at += space
            if text[at:at + 1] == "<":
                at = skip_balanced(text, at, "<", ">")
                if at < 0:
                    return None
            at += re.match(r"\s*", text[at:]).end()
            if text[at:at + 1] != "(":
                return None
            at = skip_balanced(text, at, "(", ")")
            if at < 0:
                return None
    title = re.match(r"\s*\(\s*(['\"`])(?P<title>(?:\\.|(?!\1).)+)\1", text[at:], re.S)
    if not title:
        return None
    call = at + text[at:].index("(")
    end = skip_balanced(text, call, "(", ")")
    return title.group("title"), index + text[:end if end > 0 else len(text)].count("\n")


def title_pattern(title):
    """A vitest title as a pattern: the placeholders of it.each ($name, %s, ...) match any text."""
    return re.sub(r"\\\$\w+(?:\\\.\w+)*|%[sdifjo#%]", ".+", re.escape(title))


def title_matches(named, title, full_name=None):
    """True when a break's component test title names this vitest test (its title or full name)."""
    pattern = title_pattern(named)
    return any(text is not None and re.fullmatch(pattern, text) for text in (title, full_name)) or (
        full_name is None and named.endswith(" " + title))


def test_exists(level, name):
    """True when the test a break names is declared in the test sources of its level."""
    if level == "component":
        file, _, title = name.partition(" > ")
        path = FRONTEND / file
        if not title or not path.is_file():
            return False
        lines = path.read_text(encoding="utf-8").split("\n")
        titles = [t for t in (ts_title(lines, i) for i in range(len(lines))) if t]
        return any(title == t or title.endswith(" " + t) for t in titles)
    class_name, _, method = name.rpartition(".")
    if not class_name or not method:
        return False
    for path in TEST_ROOTS[level].rglob("*.cs"):
        if "/obj/" in path.as_posix() or "/bin/" in path.as_posix():
            continue
        text = path.read_text(encoding="utf-8")
        if re.search(rf"\bclass\s+{re.escape(class_name)}\b", text) and re.search(rf"\b{re.escape(method)}\s*\(", text):
            return True
    return False


def validate(path, entry):
    """The problems of one break, as sentences; [] when it is valid and applies."""
    problems = [f"missing field '{field}'" for field in FIELDS if field not in entry]
    if problems:
        return problems
    if entry["id"] != path.stem:
        problems.append(f"id '{entry['id']}' is not the file name '{path.stem}'")
    if entry["level"] not in LEVELS:
        problems.append(f"level '{entry['level']}' is not one of {', '.join(LEVELS)} (E2E breaks are not run yet)")
        return problems
    if not isinstance(entry["risks"], list) or not all(re.fullmatch(r"R-\d{3}", r) for r in entry["risks"]):
        problems.append("risks must be a list of risk IDs such as R-020")
    if len(entry["control"].strip()) < 10:
        problems.append("control must say which control the break removes")
    if entry["find"] == entry["replace"]:
        problems.append("find and replace are equal: that is no break")
    target = ROOT / entry["file"]
    if not target.is_file():
        problems.append(f"file {entry['file']} does not exist")
    else:
        count = len(find_matches(target.read_bytes().decode("utf-8").replace("\r\n", "\n"), entry["find"]))
        if count != 1:
            problems.append(f"find occurs {count} times in {entry['file']}, not exactly once")
    tests = named_tests(entry)
    if not tests:
        problems.append("tests is empty: a break must name the tests it fails")
    for name, message in tests:
        if not message.strip():
            problems.append(f"no expected failure message for {name}")
        elif message in name:
            problems.append(f"the expected message '{message}' is part of the name of {name}: it must name the "
                            "control in the failure itself")
        if not test_exists(entry["level"], name):
            problems.append(f"test {name} is not found in the {entry['level']} tests")
    return problems


# ---------------------------------------------------------------- new and changed tests of a pull request

def added_lines(base, path):
    """Line numbers (1-based) of the lines a diff from `base` adds to `path`."""
    diff = subprocess.run(["git", "diff", "-U0", f"{base}...HEAD", "--", path], cwd=ROOT, capture_output=True,
                          text=True, check=True).stdout
    lines = set()
    for match in re.finditer(r"^@@ -\S+ \+(\d+)(?:,(\d+))? @@", diff, re.M):
        start, count = int(match.group(1)), int(match.group(2) if match.group(2) is not None else 1)
        # A hunk that only deletes (count 0) sits between line `start` and the next: both count as changed.
        lines.update(range(start, start + count) if count else (start, start + 1))
    return lines


def block_end(lines, start):
    """Index of the line that closes the block opened at or after `start` (braces counted, strings ignored)."""
    depth, opened = 0, False
    for index in range(start, len(lines)):
        code = re.sub(r'"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'|`[^`]*`|//.*$', "", lines[index])
        depth += code.count("{") + code.count("(") - code.count("}") - code.count(")")
        opened |= "{" in code or "(" in code
        if opened and depth <= 0:
            return index
    return len(lines) - 1


def exception_above(lines, index):
    """The reason of a `// Break exception:` comment directly above line `index` (past attributes), or None."""
    above = index - 1
    while above >= 0 and lines[above].strip().startswith(("[", "//")):
        match = BREAK_EXCEPTION.search(lines[above])
        if match and len(match.group("reason").strip()) >= 10:
            return match.group("reason").strip()
        above -= 1
    return None


def cs_tests(text):
    """[(Class.Method, first line, last line, exception reason or None)] of the xUnit tests of a C# file (1-based)."""
    lines, tests = text.split("\n"), []
    index = 0
    while index < len(lines):
        if not CS_TEST_ATTRIBUTE.match(lines[index]) or (index > 0 and CS_TEST_ATTRIBUTE.match(lines[index - 1])):
            index += 1
            continue
        first = index
        while first > 0 and lines[first - 1].strip().startswith("["):
            first -= 1
        method_line = next((i for i in range(index, min(index + 15, len(lines))) if CS_METHOD.search(lines[i])), None)
        if method_line is None:
            index += 1
            continue
        # A comment that says "the class data" is not a declaration: only code, before any trailing comment, names
        # the class.
        class_name = next((m.group(1) for line in reversed(lines[:index]) if not line.lstrip().startswith("//")
                           for m in [CS_CLASS.search(line.split("//", 1)[0])] if m), "?")
        body = next((i for i in range(method_line, len(lines)) if "{" in lines[i] or "=>" in lines[i]), method_line)
        last = block_end(lines, body) if "{" in lines[body] else next(
            (i for i in range(body, len(lines)) if lines[i].rstrip().endswith(";")), body)
        tests.append((f"{class_name}.{CS_METHOD.search(lines[method_line]).group(1)}", first + 1, last + 1,
                      exception_above(lines, first)))
        index = last + 1
    return tests


def ts_tests(path_text, text):
    """[(file > title, first line, last line, exception reason or None)] of the vitest tests of a file (1-based)."""
    lines, tests = text.split("\n"), []
    for index in range(len(lines)):
        found = ts_call(lines, index)
        if found:
            tests.append((f"{path_text.removeprefix('frontend-web/')} > {found[0]}", index + 1, found[1] + 1,
                          exception_above(lines, index)))
    return tests


def changed_tests(base):
    """[(level, test name, exception reason or None)] of the unit, API and component tests a pull request adds or
    changes: a test counts when the diff adds a line between its first attribute and its last line."""
    files = subprocess.run(["git", "diff", "--name-only", "--diff-filter=d", f"{base}...HEAD"], cwd=ROOT,
                           capture_output=True, text=True, check=True).stdout.split()
    result = []
    for name in files:
        if CS_TEST_FILE.match(name):
            level, tests = ("unit" if "UnitTests" in name else "api"), cs_tests
        elif TS_TEST_FILE.match(name):
            level, tests = "component", (lambda text, name=name: ts_tests(name, text))
        else:
            continue
        added = added_lines(base, name)
        text = (ROOT / name).read_bytes().decode("utf-8").replace("\r\n", "\n")
        for test, first, last, reason in tests(text):
            if any(first <= line <= last for line in added):
                result.append((level, test, reason))
    return result


def deleted_break_files(base):
    files = subprocess.run(["git", "diff", "--name-only", "--diff-filter=D", f"{base}...HEAD", "--", "tests/breaks"],
                           cwd=ROOT, capture_output=True, text=True, check=True).stdout.split()
    return sorted(name for name in files if name.endswith(".json"))


def changed_break_files(base):
    files = subprocess.run(["git", "diff", "--name-only", "--diff-filter=d", f"{base}...HEAD", "--", "tests/breaks"],
                           cwd=ROOT, capture_output=True, text=True, check=True).stdout.split()
    return {ROOT / name for name in files if name.endswith(".json")}


def changed_files(base):
    """Every repository path a pull request adds, changes, deletes or renames (both names of a rename), exactly as git
    writes it: -z, so a path with a space or a non-ASCII name is read whole and unquoted."""
    out = subprocess.run(["git", "diff", "--name-only", "--no-renames", "-z", f"{base}...HEAD"], cwd=ROOT,
                         capture_output=True, check=True).stdout.decode("utf-8")
    return {name for name in out.split("\0") if name}


def selection_reasons(catalog, changed, changed_breaks, changed_paths):
    """{break path: [reasons]} of the breaks a pull request selects; a break selected by several rules once, with
    every reason. A break whose file the pull request changes but that no longer exists is selected because its file
    is deleted or renamed (validation reports it and it is not run)."""
    result = {}
    for path, entry in catalog:
        reasons = []
        if path in changed_breaks:
            reasons.append("the break is added or changed")
        if any(entry.get("level") == level and any(same_test(level, n, test) for n, _ in named_tests(entry))
               for level, test, _ in changed):
            reasons.append("it names a changed test")
        if entry.get("file") in changed_paths:
            exists = (ROOT / entry["file"]).is_file()
            reasons.append("its file is changed" if exists else "its file is deleted or renamed")
        if reasons:
            result[path] = reasons
    return result


def same_test(level, named, declared):
    """True when a break's test name and a declared test are the same test."""
    if level == "component":
        file_a, _, title_a = named.partition(" > ")
        file_b, _, title_b = declared.partition(" > ")
        return file_a == file_b and (title_a == title_b or title_a.endswith(" " + title_b))
    return named == declared


# ---------------------------------------------------------------- running tests

# R-051, R-109 (test owner P2, 2026-12-21): the unit and API tests run outside UTC, so a time stored with SpecifyKind
# instead of ToUniversalTime fails them (B-0655 … B-0658). Only the .NET runs: the component tests set their own zone
# (frontend-web/src/test/render.tsx). .NET reads TZ on Linux, where G11 runs.
DOTNET_TIME_ZONE = "Europe/Sarajevo"


def run_dotnet(level, names, results):
    """{test name: [(outcome, message)]} of one dotnet test run filtered to `names`, or None when it did not run."""
    trx_dir = pathlib.Path(tempfile.mkdtemp(prefix="red-evidence-"))
    try:
        selection = "|".join(f"FullyQualifiedName~.{name}" for name in sorted(names))
        process = subprocess.run(["dotnet", "test", PROJECTS[level], "-c", "Release", "--filter", selection,
                                  "--logger", "trx;LogFileName=result.trx", "--results-directory", str(trx_dir)],
                                 cwd=ROOT, capture_output=True, text=True, env={**os.environ, "TZ": DOTNET_TIME_ZONE})
        trx = trx_dir / "result.trx"
        if not trx.is_file():
            results.append(process.stdout[-2000:] + process.stderr[-2000:])
            return None
        found = {name: [] for name in names}
        for result in ElementTree.parse(trx).getroot().iterfind(".//t:UnitTestResult", TRX):
            full = result.get("testName", "").split("(")[0]
            message = " ".join(m.text or "" for m in result.iterfind("t:Output/t:ErrorInfo/t:Message", TRX))
            for name in names:
                if full == name or full.endswith("." + name):
                    found[name].append((result.get("outcome", ""), message, result.get("testName", "")))
        return found
    finally:
        shutil.rmtree(trx_dir, ignore_errors=True)


def run_vitest(names, results):
    """{test name: [(outcome, message)]} of one vitest run of the files of `names`, or None when it did not run."""
    if not (FRONTEND / "node_modules").is_dir():
        subprocess.run(["npm", "ci"], cwd=FRONTEND, capture_output=True, text=True, check=True)
    files = sorted({name.partition(" > ")[0] for name in names})
    output = pathlib.Path(tempfile.mkdtemp(prefix="red-evidence-")) / "vitest.json"
    try:
        process = subprocess.run(["npx", "vitest", "run", *files, "--reporter=json", f"--outputFile={output}"],
                                 cwd=FRONTEND, capture_output=True, text=True)
        if not output.is_file():
            results.append(process.stdout[-2000:] + process.stderr[-2000:])
            return None
        report = json.loads(output.read_text(encoding="utf-8"))
        found = {name: [] for name in names}
        for test_file in report.get("testResults", []):
            relative = pathlib.Path(test_file["name"]).resolve().relative_to(FRONTEND).as_posix()
            for result in test_file.get("assertionResults", []):
                status = result.get("status")
                outcome = {"passed": "Passed", "failed": "Failed"}.get(status, "Skipped")  # skipped, todo, pending
                message = " ".join(result.get("failureMessages", []))
                for name in names:
                    file, _, title = name.partition(" > ")
                    if file == relative and title_matches(title, result.get("title"), result.get("fullName")):
                        found[name].append((outcome, message, result.get("fullName") or ""))
        return found
    finally:
        shutil.rmtree(output.parent, ignore_errors=True)


def run_tests(level, names, errors):
    return run_vitest(names, errors) if level == "component" else run_dotnet(level, names, errors)


def judge(entry, found):
    """[(test, verdict, detail)] for a break's run: 'failed as expected', or why the evidence does not hold."""
    rows = []
    for name, message, row in named_rows(entry):
        outcomes = (found or {}).get(name, [])
        failures = [text for outcome, text, display in outcomes if outcome == "Failed" and row in display]
        if found is None:
            rows.append((name, "error", "the tests did not run (build error or no result file)"))
        elif not outcomes:
            rows.append((name, "error", "no result for this test"))
        elif not failures:
            rows.append((name, "passed on the break", "the test stays green when its control is broken"
                         + (f" (row {row})" if row else "")))
        elif not any(message in text for text in failures):
            rows.append((name, "wrong reason", f"failed, but its message does not contain '{message}': "
                         + failures[0].replace("\n", " ")[:400]))
        else:
            first = next(text for text in failures if message in text)
            rows.append((name, "failed as expected", first.replace("\n", " ")[:400]))
    return rows


# ---------------------------------------------------------------- main

def part_argument(args):
    """(k, n) of `--part k/n`, (1, 1) without it. Anything else stops the run, so no part is silently left out."""
    if "--part" not in args:
        return 1, 1
    value = "".join(args[args.index("--part") + 1:][:1])
    match = re.fullmatch(r"([1-9]\d*)/([1-9]\d*)", value)
    if not match or int(match.group(1)) > int(match.group(2)):
        raise SystemExit(f"--part needs <k>/<n> with 1 <= k <= n, not '{value}'")
    return int(match.group(1)), int(match.group(2))


def part_of(runnable, part, parts):
    """The breaks of one part: every n-th break, level by level, so each part gets as many slow ones as the others."""
    ordered = [item for level in LEVELS for item in runnable if item[1]["level"] == level]
    return ordered[part - 1::parts]


def _terminated(signum, frame):
    raise KeyboardInterrupt  # so the finally below restores the broken file when the job is cancelled


def main(argv):
    signal.signal(signal.SIGTERM, _terminated)
    args = list(argv)
    check_only = "--check" in args
    part, parts = part_argument(args)
    base = args[args.index("--changed-since") + 1] if "--changed-since" in args else None
    only = {a for a in args if re.fullmatch(r"B-\d+", a)}
    catalog = [(path, entry) for path, entry in load_breaks() if not only or path.stem in only]
    summary, failed = ["## Red evidence (G11)", ""], False

    invalid = {path: validate(path, entry) for path, entry in catalog}
    for path, problems in invalid.items():
        for problem in problems:
            print(f"tests/breaks/{path.name}: {problem}")
            failed = True
    if any(invalid.values()):
        summary += ["Invalid breaks:", ""] + [f"- `tests/breaks/{p.name}`: {x}" for p, xs in invalid.items() for x in xs]
        summary.append("")

    selected = catalog
    if base is not None:
        changed = changed_tests(base)
        changed_breaks = changed_break_files(base)
        changed_paths = changed_files(base)
        uncovered = []
        for level, test, reason in changed:
            naming = [entry for _, entry in catalog
                      if entry.get("level") == level and any(same_test(level, n, test) for n, _ in named_tests(entry))]
            if not naming and reason is None:
                uncovered.append(f"{test} ({level})")
        reasons = selection_reasons(catalog, changed, changed_breaks, changed_paths)
        selected = [(path, entry) for path, entry in catalog if path in reasons]
        exceptions = [(test, reason) for _, test, reason in changed if reason]
        summary.append(f"{len(changed)} new or changed test(s) in this pull request; {len(selected)} break(s) to run.")
        summary.append("")
        if reasons:
            summary += ["Selected breaks and why:", ""]
            summary += [f"- `tests/breaks/{path.name}`: {'; '.join(why)}" for path, why in reasons.items()] + [""]
        if uncovered:
            failed = True
            summary += ["New or changed tests that no break names (add a break in `tests/breaks/`, or a "
                        "`// Break exception: <reason>` above the test for the code owner to approve):", ""]
            summary += [f"- `{test}`" for test in uncovered] + [""]
            for test in uncovered:
                print(f"no break names the new or changed test {test}")
        deleted = deleted_break_files(base)
        if deleted:
            summary += ["Breaks this pull request deletes (the reviewer checks why the control needs none):", ""]
            summary += [f"- `{name}`" for name in deleted] + [""]
        if exceptions:
            summary += ["Break exceptions (the code owner approves each in review):", ""]
            summary += [f"- `{test}`: {reason}" for test, reason in exceptions] + [""]

    if check_only:
        summary.append(f"{len(catalog)} break(s) checked; nothing run (--check).")
        return finish(summary, failed)

    valid = [(path, entry) for path, entry in selected if not invalid.get(path)]
    runnable = part_of(valid, part, parts)
    if parts > 1:
        summary += [f"Part {part} of {parts}: {len(runnable)} of the {len(valid)} valid break(s) to run; the other "
                    "parts run the rest.", ""]
        if not runnable:
            summary += ["This part has no break to run, so it verified none.", ""]
    if base is None and not valid:
        summary += ["No valid break found, so nothing was verified.", ""]
        print("no valid break found")
        failed = True
    dirty = subprocess.run(["git", "status", "--porcelain", "--", *sorted({e["file"] for _, e in runnable})], cwd=ROOT,
                           capture_output=True, text=True).stdout.strip() if runnable else ""
    if dirty:
        # A file left broken by a killed run (or work in progress) would make every judgement wrong.
        summary += ["Files the breaks change have uncommitted changes; commit, stash or restore them first:", "", dirty]
        print(dirty)
        return finish(summary, True)
    rows = []
    for level in LEVELS:
        breaks = [(path, entry) for path, entry in runnable if entry["level"] == level]
        if not breaks:
            continue
        names = sorted({name for _, entry in breaks for name, _ in named_tests(entry)})
        errors = []
        baseline = run_tests(level, names, errors)
        green = {name for name in names if baseline and baseline.get(name)
                 and all(outcome == "Passed" for outcome, _, _ in baseline[name])}
        print(f"Baseline ({level}, unchanged code): {len(green)} of {len(names)} named tests pass", flush=True)
        for path, entry in breaks:
            red_before = [name for name, _ in named_tests(entry) if name not in green]
            if red_before:
                rows += [(entry["id"], name, "error", "not green on the unchanged code" + (": " + errors[-1][:200]
                          if errors else "")) for name in red_before]
                failed = True
                continue
            target = ROOT / entry["file"]
            original = target.read_bytes()
            text = original.decode("utf-8")
            crlf = "\r\n" in text
            broken = apply_break(text.replace("\r\n", "\n"), entry)
            try:
                target.write_bytes((broken.replace("\n", "\r\n") if crlf else broken).encode("utf-8"))
                found = run_tests(level, [name for name, _ in named_tests(entry)], errors)
            finally:
                target.write_bytes(original)
            for name, verdict, detail in judge(entry, found):
                print(f"{entry['id']} {name}: {verdict}", flush=True)
                rows.append((entry["id"], name, verdict, detail))
                failed |= verdict != "failed as expected"

    held = sum(1 for row in rows if row[2] == "failed as expected")
    summary.append(f"{held} of {len(rows)} test result(s) failed as expected on their break, in "
                   f"{len({row[0] for row in rows})} break(s).")
    if rows:
        summary += ["", "| Break | Test | Result | Failure message |", "|---|---|---|---|"]
        summary += [f"| {b} | `{t}` | {v} | {d.replace('|', '/')} |"
                    for b, t, v, d in sorted(rows, key=lambda r: (r[2] == "failed as expected", r[0], r[1]))]
    return finish(summary, failed)


def finish(summary, failed):
    text = "\n".join(summary) + "\n"
    print(text)
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as handle:
            handle.write(text)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
