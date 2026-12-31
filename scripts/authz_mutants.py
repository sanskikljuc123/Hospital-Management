#!/usr/bin/env python3
"""Mutation of the authorization attributes (docs/testing/TEST_STRATEGY.md §11, R-005, R-020, R-069).

Stryker.NET does not mutate attributes, and the controllers are outside its scope, so a removed or loosened
`[Authorize]` reached no mutation gate: with `DoctorOnly` removed from PUT /api/MedicalRecord/{id} the matrix still
passed (TEST_STRATEGY §4, rule 21). This script makes those mutants itself, one at a time, in
backend/api/Controllers/*.cs:

  removed   a method's or a class's [Authorize(Policy = ...)] or [Authorize(Roles = ...)] is deleted, so the
            class attribute or the fallback policy (any hospital role) applies instead
  role+:X   one hospital role X is let in that the attribute refuses: a method's policy is replaced by its roles plus
            X (AdminOnly -> [Authorize(Roles = Roles.Admin + "," + Roles.Doctor)], with Roles written
            in full), a class's Roles list gains X. One
            mutant per role, so every refused role needs a test of its own. A method's mutant only lets in roles its
            class's Roles list lets in: ASP.NET Core requires both attributes, so any other role changes nothing
  role-:X   a class's Roles list loses role X, so a caller who is allowed is refused

A bare [Authorize] is not mutated: removing it leaves the fallback policy, which is the same policy (Policies.cs),
so that mutant is equivalent. First the tests of the first step run once on the unchanged code and must pass: otherwise a broken environment (Docker, a
restore, a flaky test) would count every mutant as killed. The whole suite must pass on it too, before it judges its
first mutant; when the first step kills every mutant, that run is not needed (Q-222).
Then, for each mutant, it builds and runs the API tests in two steps and restores the file byte for byte (also after
Ctrl+C, a cancelled job or an error):

  first step    only the authorization matrix (FIRST_STEP): when one of its tests fails, the mutant is killed
  whole suite   every API test, only when the first step passed: its result decides

So a mutant survives only when the whole suite passed on it, as if every mutant ran every test. A mutant is killed
only when the tests ran and some failed, and is an error when a step could not run (the build failed, or no test
result) or when only tests that passed in the first step fail in the whole suite: those are unstable and prove nothing.
An error in the first step is never judged by the second. Exit code 1 when a baseline failed, a mutant survived or
could not be run, or an accepted mutant no longer exists.

A mutant that truly cannot be killed is accepted with a comment directly above the attribute, reviewed in the diff:
    // Authorization mutant accepted: <mutant id> : <reason of at least ten characters>
where the id is the one this script prints (e.g. `removed`, `role+:Nurse`, `role-:Nurse`).

Usage:
  python3 -I scripts/authz_mutants.py --list [files...]      the mutants, nothing run
  python3 -I scripts/authz_mutants.py [files...]             every controller when no file is named
  ... --part <k>/<n>            with either: only part k of n of the mutants, so n jobs share them (mutation.yml); every
                                mutant is in exactly one part, and a stale acceptance fails every part. A part
                                without a mutant runs no test, not even the baselines
Writes a Markdown summary to $GITHUB_STEP_SUMMARY when it is set, and the tests that caught each mutant to
$MUTATION_KILLS (one JSON object per line, for scripts/idle_tests.py) when that is set. Changes the controller files while it runs and
restores them; run it in a clean checkout.
"""
import json
import os
import pathlib
import re
import signal
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
CONTROLLERS = ROOT / "backend" / "api" / "Controllers"
POLICIES = ROOT / "backend" / "api" / "Auth" / "Policies.cs"
ROLES = ("Admin", "Doctor", "Nurse", "Patient")
TEST_COMMAND = ["dotnet", "test", "backend/tests/HospitalManagement.ApiTests", "-c", "Release"]
# The role-by-endpoint matrix: a test for every endpoint and identity, so it kills these mutants in seconds.
FIRST_STEP = "FullyQualifiedName~HospitalManagement.ApiTests.Security.AuthorizationMatrixTests."
# The tests only the whole suite runs, by full name.
OUTSIDE_FIRST_STEP = re.compile(r"(?!HospitalManagement\.ApiTests\.Security\.AuthorizationMatrixTests\.)")

ATTRIBUTE = re.compile(r"^(?P<indent>\s*)\[Authorize\((?P<args>[^\]]*)\)\]\s*$")
ACCEPTED = re.compile(r"//\s*Authorization mutant accepted:\s*(?P<id>[\w:+-]+)\s*:\s*(?P<reason>.*)$")
CLASS_LINE = re.compile(r"^\s*(?:public\s+|internal\s+)?(?:sealed\s+|abstract\s+)*class\s")


def policy_roles(text=None):
    """{policy name: set of roles} from Policies.cs (options.AddPolicy(Name, p => p.RequireRole(Roles.A, ...)))."""
    text = text if text is not None else POLICIES.read_text(encoding="utf-8")
    found = {}
    for match in re.finditer(r"AddPolicy\(\s*(\w+)\s*,\s*\w+\s*=>\s*\w+\.RequireRole\(([^)]*)\)\s*\)", text):
        found[match.group(1)] = set(re.findall(r"Roles\.(\w+)", match.group(2)))
    return found


def roles_expression(roles, prefix="Roles."):
    """The C# expression of a Roles list, as the controllers write it: Roles.A + "," + Roles.B."""
    return ' + "," + '.join(prefix + role for role in roles)


# A controller with only a policy need not import Domain.Constants, so a method's role+ mutant names Roles in full.
QUALIFIED = "global::Domain.Constants.Roles."


def is_class_attribute(lines, index):
    """True when the attribute on line `index` belongs to a class (the next non-attribute line declares one)."""
    for line in lines[index + 1:]:
        stripped = line.strip()
        if not stripped or stripped.startswith(("[", "//")):
            continue
        return bool(CLASS_LINE.match(line))
    return False


def class_roles(lines, policies):
    """The roles a class's [Authorize(Roles = ...)] or [Authorize(Policy = ...)] lets in, or every role when the class
    has neither. ASP.NET Core requires every [Authorize] on the class and the method, so a method can never let in a
    role its class refuses."""
    for index, line in enumerate(lines):
        match = ATTRIBUTE.match(line)
        if not match or not is_class_attribute(lines, index):
            continue
        roles = re.fullmatch(r"\s*Roles\s*=\s*(.+?)\s*", match.group("args"))
        if roles:
            return set(re.findall(r"Roles\.(\w+)", roles.group(1)))
        policy = re.fullmatch(r"\s*Policy\s*=\s*Policies\.(\w+)\s*", match.group("args"))
        if policy and policy.group(1) in policies:
            return set(policies[policy.group(1)])
    return set(ROLES)


def mutants(path, text, policies):
    """[(line index, mutant id, mutated text)] for one controller file."""
    lines = text.split("\n")
    result, allowed_by_class = [], class_roles(lines, policies)
    for index, line in enumerate(lines):
        match = ATTRIBUTE.match(line)
        if not match:
            continue
        args, indent = match.group("args"), match.group("indent")

        def replaced(new_line):
            return "\n".join(lines[:index] + ([new_line] if new_line is not None else []) + lines[index + 1:])

        result.append((index, "removed", replaced(None)))
        policy = re.fullmatch(r"\s*Policy\s*=\s*Policies\.(\w+)\s*", args)
        if policy:
            own = [role for role in ROLES if role in policies.get(policy.group(1), set())]
            limit = set(ROLES) if is_class_attribute(lines, index) else allowed_by_class
            for role in ROLES:
                if role not in own and role in limit:
                    result.append((index, f"role+:{role}",
                                   replaced(f"{indent}[Authorize(Roles = {roles_expression(own + [role], QUALIFIED)})]")))
        roles = re.fullmatch(r"\s*Roles\s*=\s*(.+?)\s*", args)
        if roles and is_class_attribute(lines, index):
            present = re.findall(r"Roles\.(\w+)", roles.group(1))
            for role in present:
                rest = [r for r in present if r != role]
                if rest:
                    result.append((index, f"role-:{role}", replaced(f"{indent}[Authorize(Roles = {roles_expression(rest)})]")))
            for role in ROLES:
                if role not in present:
                    result.append((index, f"role+:{role}",
                                   replaced(f"{indent}[Authorize(Roles = {roles_expression(present + [role])})]")))
    return result


def accepted(text, index):
    """{mutant id: reason} accepted by comments directly above the attribute on line `index`."""
    lines, found, above = text.split("\n"), {}, index - 1
    while above >= 0 and lines[above].strip().startswith("//"):
        match = ACCEPTED.search(lines[above])
        if match and len(match.group("reason").strip()) >= 10:
            found[match.group("id")] = match.group("reason").strip()
        above -= 1
    return found


def stale_acceptances(text, found):
    """Accepted ids above an attribute that no longer names one of its mutants: [(line index, id)]."""
    ids = {}
    for index, mutant_id, _ in found:
        ids.setdefault(index, set()).add(mutant_id)
    return [(index, accepted_id) for index in ids for accepted_id in accepted(text, index) if accepted_id not in ids[index]]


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
    files = named or sorted(CONTROLLERS.glob("*.cs"))
    policies = policy_roles()

    rows, failed, whole_suite, baselines = [], False, 0, []
    for path in files:
        original = path.read_text(encoding="utf-8")
        for index, stale in stale_acceptances(original, mutants(path, original, policies)):
            print(f"{path.relative_to(ROOT).as_posix()}:{index + 1}: accepted mutant {stale} does not exist "
                  "(any more): remove or correct the comment")
            failed = True
    # Every n-th mutant of one list over all files: every mutant is in exactly one part.
    every = [(path, *mutant) for path in files
             for mutant in mutants(path, path.read_bytes().decode("utf-8"), policies)]
    chosen = every[part - 1::parts]
    if not every and not named:
        print("No authorization attribute found, so nothing was verified.")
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
    summary = ["## Mutation of the authorization attributes", "",
               f"{counts['killed']} killed, {counts['survived']} survived, {counts['error']} could not be run, "
               f"{counts['accepted']} accepted, of {len(rows)} mutants in {len(files)} controller file(s). "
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
        print("A mutant survived or could not be run: add the test that refuses (or lets in) that caller, or accept an "
              "equivalent mutant with '// Authorization mutant accepted: <id> : <reason>' above the attribute.")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
