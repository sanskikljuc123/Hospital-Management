#!/usr/bin/env python3
"""Mutation of the business rules that Stryker.NET leaves alone (docs/testing/TEST_STRATEGY.md §11, R-074).

Stryker.NET turns `a || b || c` into `a && b && c` and removes some statements, but it never drops one operand of a
condition, moves a number, or takes the lock out of `await _context.FindPatientForUpdateAsync(...)`. A rule that lists
four fields could lose one of them and every gate stayed green. This script makes those mutants itself, one at a time,
in the services, the constants, and the controllers, `Auth/` and `Infrastructure/` of the API:

  operand removed    one operand of a chain of `||` or `&&` is dropped, with its operator
                     (not a null check of a value a later operand reads: without it the code
                     can only throw, or, in SQL, answers the same)
  constant +1, -1    the whole number of a `const int` or of a `static readonly TimeSpan` (TimeSpan.FromHours(24))
  number +1, -1      any other whole number in an expression but 0, `at` its place in the line: `Math.Clamp(size, 1, 200)`
  alternative removed  one value of a pattern `is A or B`, or one side of `> 1 and < 5`
  lock removed       Find<Entity>ForUpdateAsync(id, token) becomes the same read without FOR UPDATE

Each mutant is judged in up to three steps, the cheapest first; the first step with a failed test kills it, and it
survives only when every unit and API test passed:

  unit        every unit test (not for a lock: the in-memory database has none)
  api         every API test but the property tests
  property    the property tests (Category=Property), run apart as in scripts/validation_mutants.py

A step is used only after it passed once on the unchanged code. A mutant that does not compile cannot be shipped, so it
counts as refused by the compiler, never as killed by a test. A mutant
that never ends (a loop that lost its way out) is stopped after three times the time of the unchanged code and two
minutes more, and counts as noticed, as with Stryker. A step that could not run is an error. A mutant that
truly cannot be killed is accepted with a comment directly above the line of the operand, constant or lock, reviewed in
the diff (the text between the backticks is the one this script prints):
    // Rule mutant accepted: <kind> `<text>` : <reason of at least ten characters>

Usage:
  python3 -I scripts/rule_mutants.py --list [files...]    the mutants, nothing run
  python3 -I scripts/rule_mutants.py [files...]           every file in scope when no file is named
  ... --changed-since <commit>   only mutants on a line added or changed since the commit (G9)
  ... --part <k>/<n>             only part k of n of the mutants, so n jobs share them; every mutant is in exactly one
  ... --report-only              survivors are listed but do not fail the run; an error still does (nightly)
The log names every test that failed on a mutant, the summary the first ones, and the file $MUTATION_KILLS, when it is
set, each with its full name (scripts/idle_tests.py reads it). Writes a Markdown summary to
$GITHUB_STEP_SUMMARY when it is set. Changes the source files while it runs and restores
them byte for byte; run it in a clean checkout.
"""
import collections
import os
import pathlib
import re
import signal
import subprocess
import sys
import time

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from mutation_summary import changed_lines  # noqa: E402
from validation_mutants import _terminated, part_argument, record_kill  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parent.parent
SCOPE = ("backend/Services/**/*.cs", "backend/Domain/Constants/*.cs", "backend/api/Controllers/*.cs", "backend/api/Auth/*.cs",
         "backend/api/Infrastructure/*.cs")
LOCKS = ("backend/Data/*Locking.cs", "backend/Services/Common/*Locking.cs")
UNIT, API = "backend/tests/HospitalManagement.UnitTests", "backend/tests/HospitalManagement.ApiTests"
# Step name -> arguments of `dotnet test`. Together the steps run every unit and API test exactly once.
STEPS = {"unit": [UNIT], "api": [API, "--filter", "Category!=Property"], "property": [API, "--filter", "Category=Property"]}
# G1 runs the analyzers; here they would only slow every build down and refuse mutants a test should judge.
BUILD = ["-c", "Release", "-p:RunAnalyzers=false"]

LOCK_CALL = re.compile(r"\bFind(\w+)ForUpdateAsync\(")
LOCK_METHOD = re.compile(r"Task<(\w+)\?>\s+Find(\w+)ForUpdateAsync\(")
CONSTANT = re.compile(r"\bconst\s+int\s+\w+\s*=\s*(\d+)\s*;"
                      r"|\bstatic\s+readonly\s+TimeSpan\s+\w+\s*=\s*TimeSpan\.From\w+\(\s*(\d+)\s*\)\s*;")
ACCEPTED = re.compile(r"//\s*Rule mutant accepted:\s*(?P<id>[\w +-]+ `[^`]+`)\s*:\s*(?P<reason>.*)$")
# One side of a pattern `is A or B`, `> 1 and < 5`, `(A, B) or (C, D) =>`: a value, a comparison or a bracket.
SIDE = r"(?:not\s+)?(?:[<>]=?\s*)?(?:-?[\w.]*\w|\((?:[^()]|\([^()]*\))*\))"
ALTERNATIVES = re.compile(rf"(?<![\w.]){SIDE}(?:\s+(?:or|and)\s+{SIDE})+(?![\w.])")
# A whole number inside an expression. Not 0: it says "none" or "empty", and Stryker.NET mutates its comparisons.
NUMBER = re.compile(r"(?<![\w.])[1-9]\d*(?![\w.])")
# Comments, raw, verbatim and ordinary strings, and characters: their text is no code.
NOT_CODE = re.compile(r'//[^\n]*|/\*.*?\*/|\$*"{3,}.*?"{3,}|(?:\$@|@\$|@)"(?:[^"]|"")*"|\$?"(?:\\.|[^"\\\n])*"|'
                      r"'(?:\\.|[^'\\\n])+'", re.S)
# Where an expression ends at its own nesting level: everything that binds less tightly than || in C#.
BOUNDARY = re.compile(r"=>|\?\?=?|\?(?![.\[])|::|:|,|;|(?<![=!<>])=(?!=)|\b(?:return|when|throw|yield|in)\b")
NULL_CHECK = re.compile(r"(.+?)(?:\s*[!=]=\s*null|\s+is(?:\s+not)?\s+null|\.HasValue)", re.S)
OPEN, CLOSE = "([{", ")]}"

Mutant = collections.namedtuple("Mutant", "line last id text steps")


def mask(text):
    """The text with comments blanked and strings and characters filled with _, so its positions stay those of the source."""
    return NOT_CODE.sub(lambda m: re.sub(r"[^\n]", " " if m.group().startswith("/") else "_", m.group()), text)


def chains(code, start, end):
    """[[(start, end) of each operand]] of every chain of || or && between start and end, nested brackets included."""
    found, expression, i = [], [], start  # expression: (position, operator) at this nesting level
    since = start

    def close(stop):
        def split(first, last, operator):
            cuts = [p for p, o in expression if o == operator and first <= p < last]
            edges = list(zip([first] + [c + 2 for c in cuts], cuts + [last]))
            return [(a + len(code[a:b]) - len(code[a:b].lstrip()), a + len(code[a:b].rstrip())) for a, b in edges]
        alternatives = split(since, stop, "||")
        for chain in [alternatives] + [split(a, b, "&&") for a, b in alternatives]:
            if len(chain) > 1:
                found.append(chain)
        expression.clear()

    while i < end:
        if code[i] in OPEN:
            depth, inner = 1, i + 1
            i += 1
            while i < end and depth:
                depth += (code[i] in OPEN) - (code[i] in CLOSE)
                i += 1
            found += chains(code, inner, i - 1)
            continue
        if code.startswith(("||", "&&"), i):
            expression.append((i, code[i:i + 2]))
            i += 2
            continue
        boundary = BOUNDARY.match(code, i)
        if boundary and boundary.group() != "::":
            close(i)
            since = boundary.end()
        i = boundary.end() if boundary else i + 1
    close(end)
    return found


def guards(code, chain, index):
    """Whether the operand only checks for null what a later operand of its chain reads (`a != null && a.Id == id`)."""
    check = NULL_CHECK.fullmatch(code[slice(*chain[index])])
    return bool(check) and any(re.search(r"(?<![\w.])" + re.escape(check.group(1)) + r"!?\.", code[slice(*later)])
                               for later in chain[index + 1:])


def lock_entities():
    """{name in the lock method: entity it returns}, from the lock methods themselves."""
    entities = {}
    for pattern in LOCKS:
        for path in ROOT.glob(pattern):
            entities.update({name: entity for entity, name in LOCK_METHOD.findall(path.read_text(encoding="utf-8"))})
    return entities


def mutants(text, entities):
    """Every mutant of one file, in the order of the file."""
    code, result = mask(text), []

    def add(kind, start, end, cut_start, cut_end, replacement, steps):
        shown = " ".join(text[start:end].replace("`", "'").split())
        line, last = text.count("\n", 0, start) + 1, text.count("\n", 0, end) + 1
        result.append((start, Mutant(line, last, f"{kind} `{shown}`", text[:cut_start] + replacement + text[cut_end:], steps)))

    for chain in chains(code, 0, len(code)):
        for i, (start, end) in enumerate(chain):
            if guards(code, chain, i):
                continue
            cut = (start, chain[i + 1][0]) if i + 1 < len(chain) else (chain[i - 1][1], end)
            add("operand removed", start, end, *cut, "", ("unit", "api", "property"))
    for match in CONSTANT.finditer(code):
        group = 1 if match.group(1) else 2
        for delta in (1, -1):
            add(f"constant {delta:+d}", *match.span(), *match.span(group), str(int(match.group(group)) + delta),
                ("unit", "api", "property"))
    constants = [match.span() for match in CONSTANT.finditer(code)]
    for match in NUMBER.finditer(code):
        line_start = code.rfind("\n", 0, match.start()) + 1
        if any(a <= match.start() < b for a, b in constants) or code[line_start:].lstrip().startswith("["):
            continue  # a constant has its own mutants; the numbers of attributes are those of validation_mutants.py
        line_end = (code + "\n").index("\n", match.end())
        first = line_start + len(code[line_start:]) - len(code[line_start:].lstrip())
        for delta in (1, -1):
            # The place in the line, so two equal numbers of one line are two mutants.
            add(f"number {delta:+d} at {match.start() - first + 1}", first, line_end, *match.span(), str(int(match.group()) + delta),
                ("unit", "api", "property"))
    for match in ALTERNATIVES.finditer(code):
        sides, at = [], match.start()
        while at < match.end():
            side = re.compile(SIDE).match(code, at)
            sides.append(side.span())
            joint = re.compile(r"\s+(?:or|and)\s+").match(code, side.end())
            at = joint.end() if joint and joint.end() < match.end() else match.end()
        for i, (start, end) in enumerate(sides):
            cut = (start, sides[i + 1][0]) if i + 1 < len(sides) else (sides[i - 1][1], end)
            add("alternative removed", start, end, *cut, "", ("unit", "api", "property"))
    for match in LOCK_CALL.finditer(code):
        if LOCK_METHOD.search(code[max(0, match.start() - 60):match.end()]):
            continue  # the lock method itself, which Stryker.NET mutates (G9, row locks)
        if match.group(1) not in entities:
            raise SystemExit(f"rule_mutants: no lock method Find{match.group(1)}ForUpdateAsync in {', '.join(LOCKS)}, so "
                             "its call cannot be mutated and nothing would be verified.")
        depth, end = 1, match.end()
        while depth:
            depth += (code[end] in OPEN) - (code[end] in CLOSE)
            end += 1
        arguments = text[match.end():end - 1]
        identifier, token = arguments.rsplit(",", 1)
        plain = (f"Set<global::Domain.Entities.{entities[match.group(1)]}>()"
                 f".FindAsync(new object[] {{ {identifier.strip()} }}, {token.strip()})")
        add("lock removed", match.start(), end, match.start(), end, plain, ("api", "property"))
    return [mutant for _, mutant in sorted(result, key=lambda pair: pair[0])]


def accepted(text, line):
    """{mutant id: reason} accepted by the comments directly above a line (1-based)."""
    lines, found, above = text.split("\n"), {}, line - 2
    while above >= 0 and lines[above].strip().startswith("//"):
        match = ACCEPTED.search(lines[above])
        if match and len(match.group("reason").strip()) >= 10:
            found[match.group("id")] = match.group("reason").strip()
        above -= 1
    return found


def stale_acceptances(text, found):
    """[(line, id)] of every acceptance comment that is not directly above a mutant of that id, or gives no reason."""
    valid = {(m.line, m.id) for m in found if m.id in accepted(text, m.line)}
    lines, stale = text.split("\n"), []
    for index, line in enumerate(lines):
        if "Rule mutant accepted:" not in line:
            continue
        below = index + 1
        while below < len(lines) and lines[below].strip().startswith("//"):
            below += 1
        match = ACCEPTED.search(line)
        if not match or (below + 1, match.group("id")) not in valid:
            stale.append((index + 1, match.group("id") if match else line.strip()))
    return stale


def stop_with_children(process):
    if os.name == "nt":
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)], capture_output=True)
    else:
        os.killpg(process.pid, signal.SIGKILL)  # the group start_new_session gave it
    process.communicate()


def run_step(step, limit=None):
    """'killed', 'survived', 'compiler' (the code does not build), 'timeout' or 'error', and why: for a kill every failed
    test. The run and everything it started are stopped after `limit` seconds."""
    process = subprocess.Popen(["dotnet", "test", *STEPS[step], *BUILD], cwd=ROOT, stdout=subprocess.PIPE,
                               stderr=subprocess.STDOUT, text=True, start_new_session=True)
    try:
        output = process.communicate(timeout=limit)[0]
    except subprocess.TimeoutExpired:
        return "timeout", f"still running after {limit:.0f} s"
    finally:
        if process.returncode is None:  # a test host left alone would keep looping, and the next build would wait for it
            stop_with_children(process)
    names = re.findall(r"^\s+Failed (HospitalManagement\.[\w.]+)", output, re.M)
    if process.returncode == 0 and re.search(r"Passed!.*Failed:\s+0\b", output):
        return "survived", ""
    if process.returncode != 0 and re.search(r"Failed!\s+-\s+Failed:\s+[1-9]", output) and names:
        return "killed", ", ".join(sorted(set(names)))
    errors = re.findall(r"error (?:CS|CA|IDE)\d+[^\n\[]*", output)
    if process.returncode != 0 and errors:
        return "compiler", errors[0]
    return "error", " ".join(output.split())[-200:]


class Judge:
    def __init__(self):
        self.baselines, self.limits = {}, {}

    def baseline(self, step):
        """Every test of the step must pass on the unchanged code before it can judge a mutant."""
        if step not in self.baselines:
            started = time.monotonic()
            status, detail = run_step(step)
            self.limits[step] = 120 + 3 * (time.monotonic() - started)
            print(f"Baseline of the {step} tests (unchanged code): {status} {detail}", flush=True)
            self.baselines[step] = status
        if self.baselines[step] != "survived":
            raise SystemExit(f"The {step} tests must pass on the unchanged code before mutants can be judged.")

    def __call__(self, path, mutant):
        """(status, step that decided, detail). The file holds its original bytes before and after every step."""
        for step in mutant.steps:
            self.baseline(step)
            original = path.read_bytes()
            try:
                path.write_bytes(mutant.text.encode("utf-8"))
                status, detail = run_step(step, self.limits[step])
            finally:
                path.write_bytes(original)
            if status != "survived":
                break
        return status, step, detail


def option(args, name):
    """The value of an option, taken out of args; None without it. A missing value stops the run."""
    if name not in args:
        return None
    at = args.index(name)
    if len(args) <= at + 1 or not args[at + 1].strip() or args[at + 1].startswith("--"):
        raise SystemExit(f"{name} needs a value")
    value = args[at + 1]
    del args[at:at + 2]
    return value


def main(argv):
    signal.signal(signal.SIGTERM, _terminated)
    args = list(argv)
    part, parts = part_argument(args)
    base = option(args, "--changed-since")
    listing, report_only = "--list" in args, "--report-only" in args
    named = [ROOT / a for a in args if a not in ("--list", "--report-only")]
    unknown = [a for a in args if a.startswith("--") and a not in ("--list", "--report-only")]
    if unknown:
        raise SystemExit(f"Unknown option {unknown[0]}")
    files = named or sorted(path for pattern in SCOPE for path in ROOT.glob(pattern) if not {"bin", "obj"} & set(path.parts))
    entities = lock_entities()

    every, failed = [], False
    for path in files:
        text = path.read_bytes().decode("utf-8")
        found = mutants(text, entities)
        for line, stale in stale_acceptances(text, found):
            print(f"{path.relative_to(ROOT).as_posix()}:{line}: accepted mutant {stale} does not exist (any more) or gives "
                  "no reason: remove or correct the comment")
            failed = True
        if base:
            lines = changed_lines(base, path)
            found = [m for m in found if lines & set(range(m.line, m.last + 1))]
        every += [(path, mutant, accepted(text, mutant.line).get(mutant.id)) for mutant in found]
    if not every and not named and not base:
        print("No rule to mutate found, so nothing was verified.")
        return 1

    rows, judge = [], Judge()
    chosen = every[part - 1::parts]  # every mutant is in exactly one part
    for path, mutant, reason in chosen:
        name = f"{path.relative_to(ROOT).as_posix()}:{mutant.line} {mutant.id}"
        if listing:
            print(name + (f" (accepted: {reason})" if reason else ""))
            continue
        status, step, detail = ("accepted", "", reason) if reason else judge(path, mutant)
        if status == "killed":
            record_kill(name, detail.split(", "))
            detail = ", ".join(".".join(test.split(".")[-2:]) for test in detail.split(", "))
        print(f"{name}: {status} {step} {detail}".rstrip(), flush=True)
        rows.append((name, status, step, detail))
        failed |= status == "error" or (status == "survived" and not report_only)
    if listing:
        return 1 if failed else 0

    count = collections.Counter(status for _, status, _, _ in rows)
    summary = ["## Mutation of the rules Stryker.NET leaves alone", "",
               f"{count['killed']} killed, {count['survived']} survived, {count['compiler']} refused by the compiler, "
               f"{count['timeout']} stopped by the time limit, {count['error']} could not be run, {count['accepted']} accepted, of {len(rows)} mutant(s) in "
               f"{len(files)} file(s).", ""]
    if parts > 1:
        summary += [f"Part {part} of {parts}: {len(chosen)} of the {len(every)} mutant(s); the other parts judge the rest.", ""]
    if report_only:
        summary += ["Report only: a survivor is a missing test, but it does not fail this run.", ""]
    if rows:
        order = ["error", "survived", "accepted", "compiler", "timeout", "killed"]
        summary += ["| Mutant | Result | Step | Detail |", "|---|---|---|---|"]
        summary += ["| {} | {} | {} | {} |".format(name.replace("|", "\\|"), status, step, detail.replace("|", "\\|")[:200])
                    for name, status, step, detail in sorted(rows, key=lambda r: (order.index(r[1]), r[0]))]
    text = "\n".join(summary) + "\n"
    print(text)
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as handle:
            handle.write(text)
    if failed:
        print("A mutant survived or could not be run: add the test that fails when that operand, number or lock is wrong, "
              "or accept an equivalent mutant with '// Rule mutant accepted: <kind> `<text>` : <reason>' above its line.")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
