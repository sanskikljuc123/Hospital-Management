#!/usr/bin/env python3
"""Quality gates G4 (risk coverage) and G5 (no silent skips), docs/testing/QUALITY_GATES.md §1.

G4 (a) every risk with status `Covered` in docs/testing/RISK_REGISTER.md is named by at least one test
       that is not skipped ([Trait("Risk", "R-xxx")] on the test method or its class; a tag such as @R-001
       on a Gherkin scenario or feature; a tag such as @R-001 in the title of a frontend component test or
       of its describe block) **at the risk's level**: a Unit risk needs a unit test, an API risk an API
       test, a Component risk a frontend component test, an E2E risk an E2E scenario. A test
       at another level does not count, so an E2E scenario (which does not run on every pull request)
       cannot keep a Unit or API risk Covered after its tests are deleted. A risk whose level names no
       test level (CI, Config, Ops) needs a unit or API test;
G4 (b) every Risk trait names a risk that exists in the register;
G4 (h) every test names at least one risk (on the test, its class, its describe block or its feature);
G4 (i) every Critical or High risk is Covered, Closed or accepted in RISK_REGISTER §5, except the ones in
       OPEN_CRITICAL_HIGH_BASELINE (open when the rule became a gate, Q-045). The baseline only shrinks: a baseline
       risk that is Covered, Closed, accepted or no longer Critical/High must be taken off the list;
G4 (j) every test a Covered risk names in its Tests column (a class, a test file or a feature) carries that risk, so the
       column cannot claim a proof the traits do not show;
G4     a gate-script or hook test (scripts/tests/test_*.py, .claude/hooks/*.test.mjs) counts as a test of level CI for
       the risks it names in a "Risk: R-xxx" line near its top;
G4     lists, without failing, the Critical/High risks of level API, Unit or CI that are not Covered yet.
G5     every skip names an open risk ("Known gap R-xxx") or a GitHub issue ("#123"): Skip = "..." in C# (the
       value must be a string literal, on one line or spread over several); the title of a skipped component test
       (it.skip, it.todo, it.skipIf, it.runIf, describe.skip, ...); a Gherkin @ignore, which needs @knowngap:R-xxx
       or @issue:123 next to it (on the feature, a Rule, a scenario or an Examples block). A component test with any
       other modifier (.only, .fails, ...) fails, and so does xit / xdescribe / fit.

Known limits (text heuristics, not a compiler): a component test takes the risk tags of every describe title in its
file, not only the block it is in; a skip decided inside a test body (ctx.skip(), Skip.If) and test functions made
with test.extend(...) or suite(...) are not seen; an acceptance in RISK_REGISTER §5 needs its Reason, Accepted by and
Until cells filled in, but their content is not judged.

Reads files only. Exit code 1 when a gate fails. Usage: python3 -I scripts/check_test_gates.py
"""
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
REGISTER = ROOT / "docs" / "testing" / "RISK_REGISTER.md"
FLOWS = ROOT / "docs" / "testing" / "BUSINESS_FLOWS.md"
SCENARIO_ROW = re.compile(r"^\|\s*(F-[0-9]{2}\.[0-9]+)\s*\|(.*)$")
SCENARIO_ID = re.compile(r"\bF-[0-9]{2}\.[0-9]+\b")
TEST_DIRS = [ROOT / "backend" / "tests", ROOT / "e2e"]
COMPONENT_TEST_DIR = ROOT / "frontend-web" / "src"

# G4 (i): Critical and High risks that were open on 2026-11-27, when the rule became a gate (Q-045). A risk leaves this
# list when it is Covered, Closed or accepted in §5; the script fails until it is removed here. Never add to it.
OPEN_CRITICAL_HIGH_BASELINE = frozenset({
    "R-008", "R-012", "R-027", "R-028", "R-029", "R-030", "R-044", "R-049", "R-050", "R-059", "R-060", "R-061",
    "R-062", "R-074",
})

RISK_ROW = re.compile(r"^[|] (R-[0-9]{3}) [|]")
RISK_TRAIT = re.compile(r'Trait[(]"Risk",\s*"(R-[0-9]{3})"[)]')
SKIP = re.compile(r'\bSkip\s*=\s*"([^"]*)"')
SKIP_ANY = re.compile(r"\bSkip\s*=")
KNOWN_GAP = re.compile(r"Known gap (R-[0-9]{3})")
ISSUE = re.compile(r"#[0-9]+")
DECLARATION = re.compile(r"^\s*(public|internal|private|protected)\b.*\b(class|Task|void)\b")
STRING = re.compile(r'@?"(?:[^"\\]|\\.)*"|\'(?:[^\'\\]|\\.)\'')  # a text or char literal
TEST_LEVELS = ("Unit", "API", "Component", "E2E", "CI")
PULL_REQUEST_LEVELS = {"Unit", "API"}  # a risk that names no test level needs one of these (G2, G3)
# CI-level tests: the tests of the gate scripts and of the hooks (run in the G4 job). A file counts for the risks it names
# in a "Risk: R-xxx" line among its first lines, e.g. the module docstring.
CI_TEST_FILES = (("scripts/tests", "test_*.py"), (".claude/hooks", "*.test.mjs"))
STRING_LITERAL = re.compile(r"\"(?:[^\"\\]|\\.)*\"|'(?:[^'\\]|\\.)*'")
CI_SKIP = re.compile(r"@unittest\.skip\w*|\bunittest\.skip\w*\(|\bself\.skipTest\(|\b(?:test|it|describe)\.skip\(|"
                     r"\{\s*skip\s*:\s*(?!false)|\bt\.skip\(")
CI_MARKER = re.compile(r"\bRisk:\s*(R-[0-9]{3}(?:\s*,\s*R-[0-9]{3})*)")
# A name in a register row's Tests column that is a test (class, test file, feature), not a workflow or a path.
TEST_NAME = re.compile(r"^[A-Za-z][\w.-]*?(?:Tests|\.test\.tsx?|\.feature|\.py|\.test\.mjs)$")

# Frontend component tests (Vitest): it(...) / test(...) / describe(...) with a chain of modifiers, some of them calls
# (it.each(rows)(...), it.skipIf(cond)(...)). The title is the first string literal; it may be on the next line
# (it.each(...)( on its own line), then the test still counts and takes its risks from the describe blocks.
CHAIN = r"(?P<chain>(?:\.(?:each|for|skipIf|runIf)\(.*?\)|\.[A-Za-z]+)*)"
TITLE = r"\s*\(\s*(?:(?P<q>[\"'`])(?P<title>.*?)(?P=q))?"
COMPONENT_TEST = re.compile(r"^\s*(?:it|test)" + CHAIN + TITLE)
# The title ends at the quote it opened with, so an apostrophe inside "the API's errors" does not cut it short
# and drop the risk tags after it. Like COMPONENT_TEST, the title is optional: a describe.skip whose title does
# not close on its line (a multi-line template string) still counts as a skip (G5), with no tags read from it.
COMPONENT_DESCRIBE = re.compile(r"^\s*describe" + CHAIN + TITLE)
JEST_ALIASES = re.compile(r"^\s*(xit|xtest|xdescribe|fit|fdescribe)\s*\(")
MODIFIERS_ALLOWED = {"each", "for", "concurrent", "sequential"}
MODIFIERS_SKIPPING = {"skip", "todo", "skipIf", "runIf"}
TAG = re.compile(r"@(R-[0-9]{3})\b")
GHERKIN_KNOWN_GAP = re.compile(r"@knowngap:(R-[0-9]{3})\b")
GHERKIN_ISSUE = re.compile(r"@issue:([0-9]+)\b")


def test_level(path):
    """The level of a test from where it lives: the unit project, the API project, a frontend test or a .feature file."""
    if path.suffix == ".feature":
        return "E2E"
    if path.suffix in (".py", ".mjs"):
        return "CI"
    if path.suffix in (".ts", ".tsx"):
        return "Component"
    if "HospitalManagement.UnitTests" in path.parts:
        return "Unit"
    if "HospitalManagement.ApiTests" in path.parts:
        return "API"
    return None


def risk_levels(level_cell):
    """The test levels a register row names, e.g. "Unit, API" -> {"Unit", "API"}; none -> Unit or API."""
    named = {level for level in TEST_LEVELS if re.search(rf"\b{level}\b", level_cell)}
    if re.search(r"\bConfig\b", level_cell):
        named.add("CI")  # a configuration fix is proven by a CI check of the files (G4 k, check_config.py)
    return named or PULL_REQUEST_LEVELS


def read_register(text=None):
    """Returns ({risk id: (severity, level, status)} from §2, {risk ids accepted in §5})."""
    text = REGISTER.read_text(encoding="utf-8") if text is None else text
    risks, accepted, section = {}, set(), None
    for line in text.splitlines():
        if line.startswith("## "):
            section = line[3:].split(".", 1)[0]
            continue
        match = RISK_ROW.match(line)
        if not match:
            continue
        if section == "5":
            # | ID | Reason | Accepted by | Until |: an acceptance counts only with all three filled in.
            cells = [c.strip() for c in line.strip().strip("|").split("|")]
            if len(cells) >= 4 and all(c and c not in ("–", "-") for c in cells[1:4]):
                accepted.add(match.group(1))
            continue
        if section != "2":
            continue
        cells = [c.strip() for c in line.strip().strip("[|]").split("|")]
        # Columns from the end: ... | Level | Tests | Status |
        severity = next((c.strip("*") for c in cells if re.search(r"(Critical|High|Medium|Low) \(", c)), "")
        risks[match.group(1)] = (severity, cells[-3], cells[-1])
    return risks, accepted


def attribute_closed(text):
    """True when every '[' and '(' of an attribute opened so far is closed (string and char contents ignored)."""
    code = STRING.sub('""', text)
    return code.count("[") <= code.count("]") and code.count("(") <= code.count(")")


def split_attributes(line):
    """A line that starts with '[': (the closed attributes at its start, the code after them). Text and char literals
    are blanked first, so a ']' inside one does not end the attribute."""
    code, attributes, depth, start = STRING.sub(lambda m: '"' + " " * (len(m.group(0)) - 2) + '"', line), [], 0, 0
    for index, c in enumerate(code):
        if c == "[":
            depth += 1
        elif c == "]":
            depth -= 1
            if depth == 0:
                attributes.append(line[start:index + 1].strip())
                rest = code[index + 1:]
                if not rest.lstrip().startswith("["):
                    return attributes, line[index + 1:].strip()
                start = index + 1 + (len(rest) - len(rest.lstrip()))
    return attributes, ""


def skip_reason(attribute):
    """The skip reason of an attribute, None when it does not skip, or a marker when the value is not a literal."""
    literal = SKIP.search(attribute)
    if literal:
        return literal.group(1)
    if SKIP_ANY.search(STRING.sub('""', attribute)):
        return "<Skip is not a string literal>"
    return None


def read_cs_tests(path, text):
    """Tests and skips of one C# file: ([(path, line, risks, skip reason or None)], [(path, line, reason)])."""
    tests, skips = [], []
    class_risks = set()
    pending = []  # attributes since the last declaration
    attribute, attribute_line = None, 0  # an attribute spread over several lines, joined
    for number, line in enumerate(text.splitlines(), start=1):
        stripped = line.strip()
        if attribute is not None:
            attribute += " " + stripped
            if attribute_closed(attribute):
                pending.append((attribute_line, attribute))
                attribute = None
            continue
        if stripped.startswith("["):
            if not attribute_closed(stripped):
                attribute, attribute_line = stripped, number
                continue
            closed, rest = split_attributes(stripped)
            pending += [(number, text) for text in closed]
            if not rest or rest.startswith("//"):
                continue
            stripped = line = rest  # [Fact(Skip = "x")] public void A() { } on one line
        if DECLARATION.match(line):
            block = " ".join(text for _, text in pending)
            risks = set(RISK_TRAIT.findall(block))
            if " class " in f" {stripped} ":
                class_risks = risks
            elif re.search(r"\b(Fact|Theory)\b", block):
                skip = None
                for attr_number, attr_text in pending:
                    reason = skip_reason(attr_text)
                    if reason is not None:
                        skips.append((path, attr_number, reason))
                        skip = reason
                tests.append((path, number, risks | class_risks, skip))
            pending = []
        elif stripped and not stripped.startswith("//"):
            pending = []
    return tests, skips


def read_tests():
    """Returns a list of (file, line, risks, skip reason or None), all skips found, and modifier findings."""
    tests, skips = [], []
    for directory in TEST_DIRS:
        if not directory.exists():
            continue
        for path in directory.rglob("*.cs"):
            if any(part in ("bin", "obj") for part in path.parts) or path.name.endswith(".feature.cs"):
                continue  # build output and code generated from .feature files (read below)
            found, skipped = read_cs_tests(path, path.read_text(encoding="utf-8"))
            tests += found
            skips += skipped
        for path in directory.rglob("*.feature"):
            found, skipped = read_feature_scenarios(path, path.read_text(encoding="utf-8"))
            tests += found
            skips += skipped
    tests += read_ci_tests(ROOT)
    skips += read_ci_skips(ROOT)
    component_tests, component_skips, findings = read_component_tests(COMPONENT_TEST_DIR)
    return tests + component_tests, skips + component_skips, findings


def read_ci_tests(root):
    """The gate-script and hook tests that name their risks (CI_MARKER in their first 10 lines), one entry per file."""
    tests = []
    for folder, pattern in CI_TEST_FILES:
        for path in sorted((root / folder).glob(pattern)):
            head = "\n".join(path.read_text(encoding="utf-8").splitlines()[:10])
            risks = {r.strip() for m in CI_MARKER.finditer(head) for r in m.group(1).split(",")}
            skip = any(CI_SKIP.search(without_literals(line)) for line in path.read_text(encoding="utf-8").splitlines())
            if risks:
                tests.append((path, 1, risks, "skipped test in the file" if skip else None))
    return tests


def without_literals(line):
    """The line with its string literals emptied, so a skip written inside a test's sample text is not a skip."""
    return STRING_LITERAL.sub('""', line)


def read_ci_skips(root):
    """G5 for the gate-script and hook tests: a skip there needs a reason, like any other skip (the line is the reason)."""
    skips = []
    for folder, pattern in CI_TEST_FILES:
        for path in sorted((root / folder).glob(pattern)):
            for number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), start=1):
                if CI_SKIP.search(without_literals(line)):
                    skips.append((path, number, line.strip()))
    return skips


def read_tests_cells(text=None):
    """{risk id: the names in its Tests column that are tests} for the rows of §2."""
    text = REGISTER.read_text(encoding="utf-8") if text is None else text
    cells, section = {}, None
    for line in text.splitlines():
        if line.startswith("## "):
            section = line[3:].split(".", 1)[0]
            continue
        match = RISK_ROW.match(line)
        if match and section == "2":
            tests_cell = [c.strip() for c in line.strip().strip("|").split("|")][-2]
            cells[match.group(1)] = [n for n in re.findall(r"`([^`]+)`", tests_cell) if TEST_NAME.match(n)]
    return cells


def untested_scenarios(flows_text, test_texts):
    """The flow scenarios (BUSINESS_FLOWS §3) no test names, without those marked Gap (not handled yet: a known-gap
    risk covers them). Listed, not failed (TEST_STRATEGY §6: every scenario is covered at the lowest level)."""
    named = {s for text in test_texts for s in SCENARIO_ID.findall(text)}
    rows = [(m.group(1), m.group(2)) for m in map(SCENARIO_ROW.match, flows_text.splitlines()) if m]
    return [scenario for scenario, rest in rows if scenario not in named and "**Gap" not in rest]


def test_files():
    """Every test source the gates read: C#, Gherkin, component tests."""
    for directory, patterns in ((ROOT / "backend" / "tests", ("*.cs",)), (ROOT / "e2e", ("*.cs", "*.feature")),
                                (COMPONENT_TEST_DIR, ("*.test.ts", "*.test.tsx"))):
        for pattern in patterns:
            for path in directory.rglob(pattern):
                if not {"bin", "obj", "node_modules"}.intersection(path.parts):
                    yield path


def test_key(name):
    """A test's file or class name without its extension: `PatientForm.test.tsx` and `PatientForm` both -> PatientForm."""
    for suffix in (".test.tsx", ".test.ts", ".test.mjs", ".feature", ".py", ".cs"):
        if name.endswith(suffix):
            return name[: -len(suffix)]
    return name


def modifiers(chain):
    return re.findall(r"\.([A-Za-z]+)", chain or "")


def read_component_file(path, text):
    """
    Frontend component tests (Vitest, *.test.ts / *.test.tsx): risk tags such as @R-059 in the title of a test or
    of any describe block in the file. A skipped test or describe block (.skip, .todo, .skipIf, .runIf) is a skip; its
    title must name the reason, as Skip = "..." does in C# (G5). Any modifier that is neither allowed nor skipping
    (.only, .fails, ...) is a finding.
    """
    tests, skips, findings = [], [], []
    lines = text.splitlines()
    file_risks, skipped_block = set(), None
    for number, line in enumerate(lines, start=1):
        alias = JEST_ALIASES.match(line)
        if alias:
            findings.append(f"G5 {rel(path)}:{number} {alias.group(1)}(...) is not allowed; use it/describe "
                            "(a skip with .skip and its reason in the title)")
        describe = COMPONENT_DESCRIBE.match(line)
        if describe:
            title = describe.group("title") or ""
            file_risks |= set(TAG.findall(title))
            used = modifiers(describe.group("chain"))
            for name in used:
                if name not in MODIFIERS_ALLOWED | MODIFIERS_SKIPPING:
                    findings.append(f"G5 {rel(path)}:{number} describe.{name} is not allowed")
            if MODIFIERS_SKIPPING.intersection(used):
                skipped_block = title
                skips.append((path, number, skipped_block))
    for number, line in enumerate(lines, start=1):
        test = COMPONENT_TEST.match(line)
        if not test:
            continue
        title = test.group("title") or ""
        used = modifiers(test.group("chain"))
        for name in used:
            if name not in MODIFIERS_ALLOWED | MODIFIERS_SKIPPING:
                findings.append(f"G5 {rel(path)}:{number} .{name} is not allowed on a test")
        skip = None
        if MODIFIERS_SKIPPING.intersection(used):
            skip = title
            skips.append((path, number, title))
        elif skipped_block is not None:
            skip = skipped_block
        tests.append((path, number, file_risks | set(TAG.findall(title)), skip))
    return tests, skips, findings


def read_component_tests(directory):
    tests, skips, findings = [], [], []
    if not directory.exists():
        return tests, skips, findings
    for path in sorted(directory.rglob("*.test.ts*")):
        if "node_modules" in path.parts or path.suffix not in (".ts", ".tsx"):
            continue
        found, skipped, problems = read_component_file(path, path.read_text(encoding="utf-8"))
        tests += found
        skips += skipped
        findings += problems
    return tests, skips, findings


def gherkin_skip_reason(tags):
    """The G5 reason of an @ignore: 'Known gap R-xxx' or '#123' from its tags, or '' when it names neither."""
    gap = next((GHERKIN_KNOWN_GAP.fullmatch(t) for t in tags if GHERKIN_KNOWN_GAP.fullmatch(t)), None)
    if gap:
        return f"Known gap {gap.group(1)}"
    issue = next((GHERKIN_ISSUE.fullmatch(t) for t in tags if GHERKIN_ISSUE.fullmatch(t)), None)
    return f"#{issue.group(1)}" if issue else "@ignore without @knowngap:R-xxx or @issue:123"


SCENARIO_KEYWORDS = ("Scenario:", "Scenario Outline:", "Scenario Template:", "Example:")
EXAMPLES_KEYWORDS = ("Examples:", "Scenarios:")


def ignored(tags):
    """@ignore in any letter case: Reqnroll's ignore tag is not matched case-sensitively here, to fail closed."""
    return any(t.lower() == "@ignore" for t in tags)


def read_feature_scenarios(path, text):
    """Gherkin scenarios (E2E): risk tags such as @R-001 on the feature, a Rule or the scenario; @ignore skips (G5),
    also on a Rule (all its scenarios) or an Examples block (those rows)."""
    scenarios, skips = [], []
    feature_tags, rule_tags, pending_tags = set(), set(), set()
    for number, line in enumerate(text.splitlines(), start=1):
        stripped = line.strip()
        if stripped.startswith("@"):
            pending_tags |= set(stripped.split())
        elif stripped.startswith("Feature:"):
            feature_tags, rule_tags, pending_tags = pending_tags, set(), set()
            if ignored(feature_tags):
                skips.append((path, number, gherkin_skip_reason(feature_tags)))
        elif stripped.startswith("Rule:"):
            rule_tags, pending_tags = pending_tags, set()
            if ignored(rule_tags):
                skips.append((path, number, gherkin_skip_reason(feature_tags | rule_tags)))
        elif stripped.startswith(SCENARIO_KEYWORDS):
            tags = feature_tags | rule_tags | pending_tags
            risks = {t[1:] for t in tags if re.fullmatch(r"@R-[0-9]{3}", t)}
            skip = None
            if ignored(tags):
                skip = gherkin_skip_reason(tags)
                if ignored(pending_tags):
                    skips.append((path, number, skip))
            scenarios.append((path, number, risks, skip))
            pending_tags = set()
        elif stripped.startswith(EXAMPLES_KEYWORDS):
            if ignored(pending_tags):  # only these rows are skipped; the scenario still runs its other rows
                skips.append((path, number, gherkin_skip_reason(feature_tags | rule_tags | pending_tags)))
            pending_tags = set()
        elif stripped and not stripped.startswith("#"):
            pending_tags = set()
    return scenarios, skips


def check(risks, accepted, tests, skips, baseline=OPEN_CRITICAL_HIGH_BASELINE, tests_cells=None):
    """The gate's failures and the informational list of uncovered Critical/High risks."""
    failures = []
    carried = {}  # test file or class name -> the risks its tests carry
    for path, _, test_risks, _ in tests:
        carried.setdefault(test_key(pathlib.Path(path).name), set()).update(test_risks)
    for risk, names in sorted((tests_cells or {}).items()):
        if risks.get(risk, ("", "", ""))[2] != "Covered":
            continue
        for name in names:
            if risk not in carried.get(test_key(name), set()):
                failures.append(f"G4(j) {risk} names `{name}` in its Tests column, but no test there carries {risk}")

    active = {}  # risk -> {test level: number of active tests}
    for path, number, test_risks, skip in tests:
        if not test_risks:
            failures.append(f"G4(h) {rel(path)}:{number} names no risk: add [Trait(\"Risk\", \"R-xxx\")] "
                            "(@R-xxx in a component test or Gherkin)")
        for risk in test_risks:
            if risk not in risks:
                failures.append(f"G4(b) {rel(path)}:{number} names {risk}, which is not in the register")
            if skip is None:
                by_level = active.setdefault(risk, {})
                level = test_level(path)
                by_level[level] = by_level.get(level, 0) + 1

    for risk, (_, level, status) in sorted(risks.items()):
        if status != "Covered":
            continue
        wanted = risk_levels(level)
        if not any(active.get(risk, {}).get(l) for l in wanted):
            found = ", ".join(f"{n} {l}" for l, n in sorted(active.get(risk, {}).items(), key=str)) or "none"
            failures.append(f"G4(a) {risk} is Covered at level {'/'.join(sorted(wanted))}, but no active test "
                            f"at that level names it (active tests: {found})")

    for risk, (severity, _, status) in sorted(risks.items()):
        open_critical_high = (severity.startswith(("Critical", "High")) and status not in ("Covered", "Closed")
                              and risk not in accepted)
        if open_critical_high and risk not in baseline:
            failures.append(f"G4(i) {risk} is {severity.split(')')[0]}) and {status}: a Critical or High risk must be "
                            "Covered, Closed or accepted in RISK_REGISTER section 5 with a reason and an end date")
        if not open_critical_high and risk in baseline:
            failures.append(f"G4(i) {risk} is no longer an open Critical/High risk: remove it from "
                            "OPEN_CRITICAL_HIGH_BASELINE in scripts/check_test_gates.py")
    for risk in sorted(baseline - set(risks)):
        failures.append(f"G4(i) {risk} is in OPEN_CRITICAL_HIGH_BASELINE but not in the register: remove it")

    for path, number, reason in skips:
        gap = KNOWN_GAP.search(reason)
        if gap:
            status = risks.get(gap.group(1), (None, None, None))[2]
            if status is None:
                failures.append(f"G5 {rel(path)}:{number} skips for {gap.group(1)}, which is not in the register")
            elif status in ("Covered", "Closed"):
                failures.append(f"G5 {rel(path)}:{number} is still skipped for {gap.group(1)}, which is {status}")
        elif not ISSUE.search(reason):
            failures.append(f'G5 {rel(path)}:{number} skip "{reason}" names neither a risk nor an issue')

    uncovered = [
        f"  {risk}  {severity}  level {level}  status {status}  active tests: {sum(active.get(risk, {}).values())}"
        for risk, (severity, level, status) in sorted(risks.items())
        if severity.startswith(("Critical", "High")) and level in ("API", "Unit", "Component", "CI")
        and status not in ("Covered", "Closed")  # Closed: the risk no longer applies
    ]
    return failures, uncovered, active


def main():
    risks, accepted = read_register()
    tests, skips, findings = read_tests()
    failures, uncovered, active = check(risks, accepted, tests, skips, tests_cells=read_tests_cells())
    failures = findings + failures

    print(f"Register: {len(risks)} risks. Tests: {len(tests)} test methods, {len(skips)} skipped.")
    print(f"Risks named by at least one active test: {len(active)}")
    print(f"Open Critical/High risks in the baseline (G4 i, may only shrink): {len(OPEN_CRITICAL_HIGH_BASELINE)}")
    print("Critical/High risks of level API, Unit, Component or CI not yet Covered (informational):")
    print("\n".join(uncovered) if uncovered else "  none")
    scenarios = untested_scenarios(FLOWS.read_text(encoding="utf-8"),
                                   (path.read_text(encoding="utf-8") for path in test_files()))
    print(f"Flow scenarios no test names, Gap rows left out (informational, TEST_STRATEGY §6): {len(scenarios)}")
    print("  " + (", ".join(scenarios) if scenarios else "none"))

    if failures:
        print("\nFAILED:")
        print("\n".join(f"  {f}" for f in failures))
        return 1
    print("\nG4 and G5 passed.")
    return 0


def rel(path):
    path = pathlib.Path(path)
    return path.relative_to(ROOT).as_posix() if path.is_absolute() else path.as_posix()


if __name__ == "__main__":
    sys.exit(main())
