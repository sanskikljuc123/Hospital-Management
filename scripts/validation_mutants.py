#!/usr/bin/env python3
"""Mutation of the validation attributes of the request DTOs (docs/testing/TEST_STRATEGY.md §11, R-119, Q-143).

Stryker.NET does not mutate attributes, so a removed `[Range(5, 480)]` or a `[MaxLength(500)]` moved to 501 reached
no mutation gate: the API would accept a visit of 481 minutes or a longer text, and every test could still pass. This
script makes those mutants itself, one at a time, in backend/Domain/Dtos/*.cs, as scripts/authz_mutants.py does for
`[Authorize]`:

  removed:<Attribute>     one attribute is deleted from its line (the line goes when it was the only one), so model
                          validation no longer applies that rule. Required, Range, MaxLength, MinLength,
                          StringLength and EmailAddress
  max+1:<Attribute>       the upper bound lets in one more: Range(a, b) -> Range(a, b + 1), MaxLength(n) ->
                          MaxLength(n + 1), StringLength(n) -> StringLength(n + 1). Not for int.MaxValue (no larger
                          int exists)
  min-1:<Attribute>       the lower bound lets in one less: Range(a, b) -> Range(a - 1, b), MinLength(n) ->
                          MinLength(n - 1), StringLength(n, MinimumLength = m) -> m - 1

A bound is written as an expression (`(PhoneNumber.MaxLength) + 1`), so a constant is moved too. The direction that
lets in one more value is the one a missing boundary test lets through (TEST_STRATEGY §4, rule 6). A line with the
phone number's own attribute (E164Phone) is left out, with every attribute on it (test owner, Q-143 5): its format
rule is the attribute itself.

First the tests of the first step run once on the unchanged code and must pass; the whole suite must too, before it judges
its first mutant (not needed when the first step kills every one, Q-222). Then,
for each mutant, it builds and runs the API tests in two steps, as scripts/authz_mutants.py, and restores the file byte
for byte (also after Ctrl+C, a cancelled job or an error):

  first step    every API test but the property tests (FIRST_STEP): when one fails, the mutant is killed
  whole suite   every API test, only when the first step passed: its result decides

So a mutant survives only when the whole suite passed on it. A mutant is killed only when the tests ran and some
failed, and is an error when a step could not run or when only tests that passed in the first step fail in the whole
suite: those are unstable and prove nothing. An error in the first step is never judged by the second. Exit code 1 when
a baseline failed, a mutant survived or could not be run, or an accepted mutant no longer exists.

A mutant that truly cannot be killed (for example a rule the service checks again with the same answer) is accepted
with a comment directly above the attribute line, reviewed in the diff:
    // Validation mutant accepted: <mutant id> : <reason of at least ten characters>

Usage:
  python3 -I scripts/validation_mutants.py --list [files...]      the mutants, nothing run
  python3 -I scripts/validation_mutants.py [files...]             every DTO file when no file is named
  ... --part <k>/<n>            with either: only part k of n of the mutants, so n jobs share them (mutation.yml); every
                                mutant is in exactly one part, and a stale acceptance fails every part. A part
                                without a mutant runs no test, not even the baselines
Writes a Markdown summary to $GITHUB_STEP_SUMMARY when it is set, and the tests that caught each mutant to
$MUTATION_KILLS (one JSON object per line, for scripts/idle_tests.py) when that is set. Changes the DTO files while it runs and restores
them; run it in a clean checkout.
"""
import json
import os
import pathlib
import re
import signal
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
DTOS = ROOT / "backend" / "Domain" / "Dtos"
TEST_COMMAND = ["dotnet", "test", "backend/tests/HospitalManagement.ApiTests", "-c", "Release"]
# Without the property tests, which build their worlds again for every mutant (Q-141 6, as in the Stryker configs).
FIRST_STEP = "Category!=Property"
# The tests only the whole suite runs, by full name.
OUTSIDE_FIRST_STEP = re.compile(r"HospitalManagement\.ApiTests\.PropertyBased\.")

MUTATED = ("Required", "Range", "MaxLength", "MinLength", "StringLength", "EmailAddress")
# A line with one of these is left out with all its attributes (Q-143 5).
SKIPPED = ("E164Phone",)
LINE = re.compile(r"^(?P<indent>\s*)\[(?P<list>.+)\]\s*$")
ACCEPTED = re.compile(r"//\s*Validation mutant accepted:\s*(?P<id>[\w:+-]+)\s*:\s*(?P<reason>.*)$")


def split_top_level(text):
    """Splits on the commas that are not inside parentheses or a string: `Required, MaxLength(10)` -> two parts."""
    parts, depth, quoted, start = [], 0, False, 0
    for i, ch in enumerate(text):
        if ch == '"' and (i == 0 or text[i - 1] != "\\"):
            quoted = not quoted
        elif not quoted and ch == "(":
            depth += 1
        elif not quoted and ch == ")":
            depth -= 1
        elif not quoted and depth == 0 and ch == ",":
            parts.append(text[start:i].strip())
            start = i + 1
    parts.append(text[start:].strip())
    return parts


def parse(attribute):
    """(name, [arguments]) of one attribute: `Range(5, 480)` -> ("Range", ["5", "480"]); no parentheses -> []."""
    match = re.fullmatch(r"(\w+)\s*(?:\((.*)\))?", attribute.strip(), re.S)
    if not match:
        return None, []
    return match.group(1), split_top_level(match.group(2)) if match.group(2) is not None else []


def plus(expression, delta):
    """The C# expression moved by delta: a literal is computed (480 + 1 -> 481), anything else is wrapped."""
    if re.fullmatch(r"-?\d+", expression.strip()):
        return str(int(expression) + delta)
    return f"({expression.strip()}) {'+' if delta > 0 else '-'} {abs(delta)}"


def bound_mutants(name, args):
    """[(mutant id, new attribute text)] that move a bound of one attribute by one in the direction that lets more in."""
    result = []
    positional = [a for a in args if "=" not in a]
    named = [a for a in args if "=" in a]
    if name == "Range" and len(positional) >= 2:
        low, high, rest = positional[0], positional[1], positional[2:] + named
        tail = "".join(", " + a for a in rest)
        result.append((f"min-1:{name}", f"{name}({plus(low, -1)}, {high}{tail})"))
        if high.strip() != "int.MaxValue":
            result.append((f"max+1:{name}", f"{name}({low}, {plus(high, 1)}{tail})"))
    elif name in ("MaxLength", "StringLength") and positional:
        rest = positional[1:] + named
        result.append((f"max+1:{name}", f"{name}({', '.join([plus(positional[0], 1)] + rest)})"))
        for i, arg in enumerate(named):
            key, value = (part.strip() for part in arg.split("=", 1))
            if name == "StringLength" and key == "MinimumLength":
                moved = named[:i] + [f"MinimumLength = {plus(value, -1)}"] + named[i + 1:]
                result.append((f"min-1:{name}", f"{name}({', '.join(positional + moved)})"))
    elif name == "MinLength" and positional:
        result.append((f"min-1:{name}", f"{name}({plus(positional[0], -1)})"))
    return result


def mutants(text):
    """[(line index, mutant id, mutated text)] for one DTO file."""
    lines, result = text.split("\n"), []
    for index, line in enumerate(lines):
        match = LINE.match(line)
        if not match or line.strip().startswith("//"):
            continue
        attributes = split_top_level(match.group("list"))
        names = [parse(a)[0] for a in attributes]
        if any(name in SKIPPED for name in names) or not any(name in MUTATED for name in names):
            continue
        indent = match.group("indent")

        def replaced(position, new_attribute):
            rest = attributes[:position] + ([new_attribute] if new_attribute is not None else []) + attributes[position + 1:]
            new_line = [f"{indent}[{', '.join(rest)}]"] if rest else []
            return "\n".join(lines[:index] + new_line + lines[index + 1:])

        for position, attribute in enumerate(attributes):
            name, args = parse(attribute)
            if name not in MUTATED:
                continue
            result.append((index, f"removed:{name}", replaced(position, None)))
            for mutant_id, new_attribute in bound_mutants(name, args):
                result.append((index, mutant_id, replaced(position, new_attribute)))
    return result


def accepted(text, index):
    """{mutant id: reason} accepted by comments directly above the attribute line `index`."""
    lines, found, above = text.split("\n"), {}, index - 1
    while above >= 0 and lines[above].strip().startswith("//"):
        match = ACCEPTED.search(lines[above])
        if match and len(match.group("reason").strip()) >= 10:
            found[match.group("id")] = match.group("reason").strip()
        above -= 1
    return found


def stale_acceptances(text, found):
    """Accepted ids above an attribute line that no longer names one of its mutants: [(line index, id)]."""
    ids = {}
    for index, mutant_id, _ in found:
        ids.setdefault(index, set()).add(mutant_id)
    lines = text.split("\n")
    stale = []
    for index, line in enumerate(lines):
        match = ACCEPTED.search(line)
        if not match:
            continue
        below = index + 1
        while below < len(lines) and lines[below].strip().startswith("//"):
            below += 1
        if match.group("id") not in ids.get(below, set()):
            stale.append((below, match.group("id")))
    return stale


def run_tests(selection=None):
    """'killed' (tests ran and some failed), 'survived' (all passed) or 'error' (also when `selection` matches no test),
    the result lines of the output and the names of the failed tests. The whole API suite, or only the tests of the
    --filter `selection`."""
    command = TEST_COMMAND + (["--filter", selection] if selection else [])
    process = subprocess.run(command, cwd=ROOT, capture_output=True, text=True)
    output = process.stdout + process.stderr
    tail = "\n".join(line for line in output.splitlines() if re.search(r"Failed!|Passed!|error CS|Build FAILED", line))
    if process.returncode == 0 and re.search(r"Passed!.*Failed:\s+0\b", output):
        return "survived", tail, []
    if process.returncode != 0 and re.search(r"Failed!\s+-\s+Failed:\s+[1-9]", output):
        return "killed", tail, re.findall(r"^\s+Failed (HospitalManagement\.[\w.]+)", output, re.M)
    return "error", tail, []


def record_kill(name, failed):
    """Appends the tests that caught mutant `name` to $MUTATION_KILLS, for scripts/idle_tests.py. The first step stops
    before the rest of the suite, so a test it does not run is never listed for a mutant the first step killed."""
    if os.environ.get("MUTATION_KILLS"):
        with open(os.environ["MUTATION_KILLS"], "a", encoding="utf-8") as handle:
            handle.write(json.dumps({"mutant": name, "killedBy": sorted(set(failed))}) + "\n")


class BaselineFailed(Exception):
    """The API tests do not pass on the unchanged code, so the whole suite can judge no mutant."""


def whole_suite_baseline(done):
    """Runs the whole suite on the unchanged code, once for all mutants (`done` remembers it), before it first judges one."""
    if done:
        return
    status, tail, _ = run_tests()
    print(f"Baseline (unchanged code): {status}", flush=True)
    if status != "survived":
        raise BaselineFailed(tail)
    done.append(status)


def run_on(path, mutated, selection=None):
    """run_tests() with `mutated` in the file, which has its original bytes again afterwards, whatever happens."""
    original = path.read_bytes()
    try:
        path.write_bytes(mutated.encode("utf-8"))
        return run_tests(selection)
    finally:
        path.write_bytes(original)


def judge(name, path, mutated, baselines):
    """(status, result lines, deciding step) of one mutant of the file `path`. The first step can only confirm a
    kill; when all its tests pass, the whole suite decides, so 'survived' always means that every API test passed. A test
    that passed in the first step and fails in the whole suite is unstable on this mutant and proves nothing, so
    without another failed test the result is an error, never a kill: no test gets two chances to kill by accident."""
    status, tail, failed = run_on(path, mutated, FIRST_STEP)
    if status != "survived":
        if status == "killed":
            record_kill(name, failed)
        return status, tail, "first step"
    whole_suite_baseline(baselines)
    status, tail, failed = run_on(path, mutated)
    if status == "killed" and not any(OUTSIDE_FIRST_STEP.match(name) for name in failed):
        names = ", ".join(failed) or "no test name in the output"
        return "error", f"Passed in the first step, failed in the whole suite: {names}", "whole suite"
    if status == "killed":
        record_kill(name, failed)
    return status, tail, "whole suite"


def _terminated(signum, frame):
    raise KeyboardInterrupt  # so the finally below restores the mutated file when the job is cancelled


def part_argument(args):
    """(k, n) of `--part k/n`, (1, 1) without it; both are taken out of `args`. Anything else stops the run, so no part
    is silently left out."""
    if "--part" not in args:
        return 1, 1
    at = args.index("--part")
    value = "".join(args[at + 1:at + 2])
    match = re.fullmatch(r"([1-9]\d*)/([1-9]\d*)", value)
    if not match or int(match.group(1)) > int(match.group(2)):
        raise SystemExit(f"--part needs <k>/<n> with 1 <= k <= n, not '{value}'")
    del args[at:at + 2]
    return int(match.group(1)), int(match.group(2))


def main(argv):
    signal.signal(signal.SIGTERM, _terminated)
    args = list(argv)
    part, parts = part_argument(args)
    listing = "--list" in args
    named = [ROOT / a for a in args if a != "--list"]
    files = named or sorted(DTOS.glob("*.cs"))

    rows, failed, whole_suite, baselines = [], False, 0, []
    for path in files:
        original = path.read_text(encoding="utf-8")
        for index, stale in stale_acceptances(original, mutants(original)):
            print(f"{path.relative_to(ROOT).as_posix()}:{index + 1}: accepted mutant {stale} does not exist "
                  "(any more): remove or correct the comment")
            failed = True
    # Every n-th mutant of one list over all files: every mutant is in exactly one part.
    every = [(path, *mutant) for path in files for mutant in mutants(path.read_bytes().decode("utf-8"))]
    chosen = every[part - 1::parts]
    if not every and not named:
        print("No validation attribute found, so nothing was verified.")
        return 1
    if chosen and not listing:  # without a mutant there is nothing a baseline could vouch for
        # The whole suite has its own baseline, run only when a mutant needs it (whole_suite_baseline).
        # Tests that fail when they run without the others would count every mutant as killed.
        status, tail, _ = run_tests(FIRST_STEP)
        print(f"Baseline of the first step (unchanged code): {status}", flush=True)
        if status != "survived":
            print(f"The tests of the first step (--filter {FIRST_STEP}) must pass on the unchanged code on their own "
                  "before mutants can be judged:\n" + tail)
            return 1
    for path, index, mutant_id, mutated in chosen:
        name = f"{path.relative_to(ROOT).as_posix()}:{index + 1} {mutant_id}"
        reason = accepted(path.read_bytes().decode("utf-8"), index).get(mutant_id)
        if listing:
            print(name + (f" (accepted: {reason})" if reason else ""))
            continue
        if reason:
            rows.append((name, "accepted", reason))
            continue
        try:
            status, tail, step = judge(name, path, mutated, baselines)
        except BaselineFailed as error:
            print(f"The API tests must pass on the unchanged code before the whole suite can judge {name}:\n{error}")
            return 1
        whole_suite += step == "whole suite"
        print(f"{name}: {status} ({step})", flush=True)
        rows.append((name, status, tail.replace("\n", " ")[:200]))
        failed |= status != "killed"
    if listing:
        return 1 if failed else 0
    counts = {s: sum(1 for _, status, _ in rows if status == s) for s in ("killed", "survived", "error", "accepted")}
    summary = ["## Mutation of the validation attributes", "",
               f"{counts['killed']} killed, {counts['survived']} survived, {counts['error']} could not be run, "
               f"{counts['accepted']} accepted, of {len(rows)} mutants in {len(files)} DTO file(s). "
               f"{whole_suite} mutant(s) needed the whole suite.", ""]
    if parts > 1:
        summary += [f"Part {part} of {parts}: {len(chosen)} of the {len(every)} mutant(s); the other parts judge the "
                    "rest.", ""]
    if rows:
        summary += ["| Mutant | Result | Detail |", "|---|---|---|"]
        summary += [f"| `{name}` | {status} | {detail.replace('|', '/')} |" for name, status, detail
                    in sorted(rows, key=lambda r: (r[1] == "killed", r[0]))]
    text = "\n".join(summary) + "\n"
    print(text)
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as handle:
            handle.write(text)
    if failed:
        print("A mutant survived or could not be run: add the API test that sends the value just outside the rule (or "
              "leaves the field out), or accept an equivalent mutant with "
              "'// Validation mutant accepted: <id> : <reason>' above the attribute line.")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
