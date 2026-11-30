"""Tests for scripts/check_test_gates.py (gates G4 a, b, h, i and G5). Run: python3 -m unittest discover -s scripts/tests"""
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import check_test_gates as gates  # noqa: E402

UNIT = pathlib.Path("backend/tests/HospitalManagement.UnitTests/X/XTests.cs")
COMPONENT = pathlib.Path("frontend-web/src/x.test.tsx")
FEATURE = pathlib.Path("e2e/HospitalManagement.E2E/Features/X.feature")

REGISTER = """## 2. Risks
| ID | Risk | STRIDE | I | L | Severity | Evidence | Level | Tests | Status |
| R-001 | a | I | 4 | 3 | **Critical (12)** | e | API | t | Covered |
| R-002 | b | I | 2 | 2 | Medium (4) | e | Unit | t | Proposed |
### 2.1 Production readiness
| R-025 | c | I | 4 | 3 | **Critical (12)** | e | Config | – | Accepted |
## 4. Open questions
| Q-001 | q | R-001 | answer |
## 5. Accepted risks
| R-025 | No TLS locally | Test owner, 2026-11-20 | Any deployment |
"""


def cs(body):
    return gates.read_cs_tests(UNIT, body)


def failures(risks, tests=(), skips=(), accepted=frozenset(), baseline=frozenset(), tests_cells=None):
    return gates.check(risks, set(accepted), list(tests), list(skips), frozenset(baseline), tests_cells)[0]


class RegisterTests(unittest.TestCase):
    def test_accepted_rows_are_read_from_section_5_and_do_not_replace_the_risk_row(self):
        risks, accepted = gates.read_register(REGISTER)
        self.assertEqual(risks["R-025"], ("Critical (12)", "Config", "Accepted"))
        self.assertEqual(accepted, {"R-025"})
        self.assertEqual(sorted(risks), ["R-001", "R-002", "R-025"])


class CSharpTests(unittest.TestCase):
    def test_a_skip_on_a_line_of_its_own_is_found(self):
        tests, skips = cs('[Fact(\n    Skip = "flaky")]\n[Trait("Risk", "R-001")]\npublic async Task A() { }\n')
        self.assertEqual(skips, [(UNIT, 1, "flaky")])
        self.assertEqual(tests, [(UNIT, 4, {"R-001"}, "flaky")])

    def test_a_skip_that_is_not_a_literal_is_a_skip_without_a_reason(self):
        tests, skips = cs('[Fact(Skip = Reasons.Later)]\npublic void A() { }\n')
        self.assertEqual(skips, [(UNIT, 1, "<Skip is not a string literal>")])
        self.assertEqual(len(tests), 1)

    def test_a_skip_inside_a_string_is_not_a_skip(self):
        _, skips = cs('[Fact(DisplayName = "Skip = later")]\npublic void A() { }\n')
        self.assertEqual(skips, [])

    def test_a_skip_on_a_one_line_test_is_found(self):
        tests, skips = cs('[Fact(Skip = "later")] public void A() { }\n')
        self.assertEqual(skips, [(UNIT, 1, "later")])
        self.assertEqual(tests, [(UNIT, 1, set(), "later")])

    def test_two_attributes_and_the_declaration_on_one_line(self):
        tests, _ = cs('[Fact] [Trait("Risk", "R-001")] public void A() { }\n')
        self.assertEqual(tests, [(UNIT, 1, {"R-001"}, None)])

    def test_a_bracket_in_a_char_literal_does_not_swallow_the_file(self):
        tests, _ = cs("[Theory]\n[InlineData('[')]\npublic void A(char c) { }\n\n[Fact]\npublic void B() { }\n")
        self.assertEqual([t[1] for t in tests], [3, 6])

    def test_a_class_trait_counts_for_its_tests(self):
        tests, _ = cs('[Trait("Risk", "R-002")]\npublic class XTests\n{\n    [Theory]\n    [InlineData(1)]\n'
                      '    public void A(int x) { }\n}\n')
        self.assertEqual(tests, [(UNIT, 6, {"R-002"}, None)])


class ComponentTests(unittest.TestCase):
    def read(self, text):
        return gates.read_component_file(COMPONENT, text)

    def test_skip_if_and_run_if_are_skips(self):
        tests, skips, findings = self.read('it.skipIf(slow)("a @R-001", () => {});\n'
                                           'test.runIf(fast)("b @R-001", () => {});\n')
        self.assertEqual([s[2] for s in skips], ["a @R-001", "b @R-001"])
        self.assertEqual([t[3] for t in tests], ["a @R-001", "b @R-001"])
        self.assertEqual(findings, [])

    def test_only_and_fails_are_findings(self):
        _, _, findings = self.read('it.only("a @R-001", () => {});\ndescribe.only("b", () => {});\n'
                                   'it.fails("c @R-001", () => {});\n')
        self.assertEqual(findings, [
            "G5 frontend-web/src/x.test.tsx:2 describe.only is not allowed",
            "G5 frontend-web/src/x.test.tsx:1 .only is not allowed on a test",
            "G5 frontend-web/src/x.test.tsx:3 .fails is not allowed on a test",
        ])

    def test_jest_aliases_are_findings(self):
        _, _, findings = self.read('xit("a", () => {});\n')
        self.assertEqual(findings, ["G5 frontend-web/src/x.test.tsx:1 xit(...) is not allowed; use it/describe "
                                    "(a skip with .skip and its reason in the title)"])

    def test_each_is_a_test_with_the_describe_tags(self):
        tests, skips, findings = self.read('describe("form @R-002", () => {\n  it.each([1, 2])("x %s", () => {});\n});\n')
        self.assertEqual(tests, [(COMPONENT, 2, {"R-002"}, None)])
        self.assertEqual((skips, findings), ([], []))


class GherkinTests(unittest.TestCase):
    def read(self, text):
        return gates.read_feature_scenarios(FEATURE, text)

    def test_ignore_without_a_reason_is_a_skip_that_names_nothing(self):
        scenarios, skips = self.read("Feature: F\n  @R-001 @ignore\n  Scenario: S\n    Given x\n")
        self.assertEqual(skips, [(FEATURE, 3, "@ignore without @knowngap:R-xxx or @issue:123")])
        self.assertEqual(scenarios[0][3], "@ignore without @knowngap:R-xxx or @issue:123")

    def test_ignore_on_a_rule_or_examples_and_other_scenario_keywords(self):
        scenarios, skips = self.read(
            "Feature: F\n  @R-001\n  Scenario Outline: S\n    Given <x>\n    @ignore\n    Examples:\n      | x |\n"
            "  @ignore @issue:4\n  Rule: R\n    @R-001\n    Example: E\n    @R-001\n    Scenario Template: T\n")
        self.assertEqual(skips, [(FEATURE, 6, "@ignore without @knowngap:R-xxx or @issue:123"), (FEATURE, 9, "#4")])
        self.assertEqual([(s[1], s[3]) for s in scenarios], [(3, None), (11, "#4"), (13, "#4")])

    def test_ignore_in_another_letter_case_is_a_skip(self):
        _, skips = self.read("Feature: F\n  @R-001 @Ignore\n  Scenario: S\n")
        self.assertEqual(skips, [(FEATURE, 3, "@ignore without @knowngap:R-xxx or @issue:123")])

    def test_ignore_names_its_known_gap_or_issue(self):
        _, skips = self.read("Feature: F\n  @R-001 @ignore @knowngap:R-002\n  Scenario: S\n"
                             "  @R-001 @ignore @issue:12\n  Scenario: T\n")
        self.assertEqual([s[2] for s in skips], ["Known gap R-002", "#12"])


class TestsColumnAndCiLevelTests(unittest.TestCase):
    risks = {"R-001": ("High (8)", "Unit", "Covered"), "R-070": ("Medium (6)", "CI", "Covered")}

    def test_a_covered_row_may_name_only_tests_that_carry_it(self):
        tests = [(UNIT, 3, {"R-001"}, None), (pathlib.Path("scripts/tests/test_check_ids.py"), 1, {"R-070"}, None),
                 (pathlib.Path("backend/tests/HospitalManagement.UnitTests/X/OtherTests.cs"), 3, {"R-070"}, None)]
        cells = {"R-001": ["XTests", "OtherTests"], "R-070": ["test_check_ids.py"]}
        self.assertEqual(failures(self.risks, tests, tests_cells=cells), [
            "G4(j) R-001 names `OtherTests` in its Tests column, but no test there carries R-001"])

    def test_the_tests_cells_keep_test_names_only(self):
        text = REGISTER.replace("| API | t | Covered |", "| API | `BolaTests`, `PatientForm.test.tsx`, `.github/workflows/ci.yml` | Covered |")
        self.assertEqual(gates.read_tests_cells(text)["R-001"], ["BolaTests", "PatientForm.test.tsx"])

    def test_a_gate_script_test_counts_at_level_ci_for_the_risks_it_names(self):
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            (root / "scripts" / "tests").mkdir(parents=True)
            (root / ".claude" / "hooks").mkdir(parents=True)
            (root / "scripts" / "tests" / "test_a.py").write_text('"""Tests.\n\nRisk: R-070, R-074\n"""\n', encoding="utf-8")
            (root / "scripts" / "tests" / "test_b.py").write_text('"""No marker."""\n', encoding="utf-8")
            (root / ".claude" / "hooks" / "h.test.mjs").write_text("// Risk: R-073\n", encoding="utf-8")
            found = gates.read_ci_tests(root)
        self.assertEqual([(p.name, r) for p, _, r, _ in found], [("test_a.py", {"R-070", "R-074"}), ("h.test.mjs", {"R-073"})])
        self.assertEqual(gates.test_level(pathlib.Path("scripts/tests/test_a.py")), "CI")

    def test_a_skip_in_a_ci_level_test_is_a_skip_that_needs_a_reason(self):
        with tempfile.TemporaryDirectory() as folder:
            root = pathlib.Path(folder)
            (root / "scripts" / "tests").mkdir(parents=True)
            (root / ".claude" / "hooks").mkdir(parents=True)
            (root / "scripts" / "tests" / "test_a.py").write_text(
                '"""Risk: R-070"""\n@unittest.skip("later")\ndef test_x(): pass\n', encoding="utf-8")
            (root / ".claude" / "hooks" / "h.test.mjs").write_text('// Risk: R-073\ntest("x", { skip: true }, () => {});\n',
                                                                    encoding="utf-8")
            tests, skips = gates.read_ci_tests(root), gates.read_ci_skips(root)
        self.assertEqual([t[3] for t in tests], ["skipped test in the file", "skipped test in the file"])
        self.assertEqual([(p.name, n) for p, n, _ in skips], [("test_a.py", 2), ("h.test.mjs", 2)])
        self.assertEqual(failures(self.risks, [(pathlib.Path("scripts/tests/test_a.py"), 1, {"R-070"}, None),
                                               (UNIT, 1, {"R-001"}, None)]), [])


class ScenarioTests(unittest.TestCase):
    def test_scenarios_no_test_names_are_listed_without_the_gaps(self):
        flows = ("| F-01.1 | Signs in | OK | R-006 |\n| F-01.2 | Signs out | OK | R-006 |\n"
                 "| F-01.7 | Role removed | **Gap:** old role works | R-052 |\n| F-02.1 | Registers | 201 | R-069 |\n")
        tests = ['[Trait("Scenario", "F-01.1")]', "@R-069 @F-02.1\nScenario: x"]
        self.assertEqual(gates.untested_scenarios(flows, tests), ["F-01.2"])


class GateTests(unittest.TestCase):
    risks = {"R-001": ("Critical (12)", "API", "Covered"), "R-002": ("Medium (4)", "Unit", "Proposed")}

    def test_a_test_with_no_risk_fails_h(self):
        self.assertEqual(failures(self.risks, [(UNIT, 3, set(), None)]), [
            'G4(h) backend/tests/HospitalManagement.UnitTests/X/XTests.cs:3 names no risk: add [Trait("Risk", '
            '"R-xxx")] (@R-xxx in a component test or Gherkin)',
            "G4(a) R-001 is Covered at level API, but no active test at that level names it (active tests: none)",
        ])

    def test_a_new_open_high_risk_fails_i_unless_accepted(self):
        risks = {"R-090": ("High (8)", "Unit", "Proposed")}
        self.assertEqual(failures(risks), [
            "G4(i) R-090 is High (8) and Proposed: a Critical or High risk must be Covered, Closed or accepted in "
            "RISK_REGISTER section 5 with a reason and an end date"])
        self.assertEqual(failures(risks, accepted={"R-090"}), [])

    def test_the_baseline_only_shrinks(self):
        baseline = {"R-008"}
        self.assertEqual(failures({"R-008": ("High (8)", "Unit", "Proposed")}, baseline=baseline), [])
        covered = {"R-008": ("High (8)", "Unit", "Covered")}
        self.assertEqual(failures(covered, [(UNIT, 1, {"R-008"}, None)], baseline=baseline), [
            "G4(i) R-008 is no longer an open Critical/High risk: remove it from "
            "OPEN_CRITICAL_HIGH_BASELINE in scripts/check_test_gates.py"])
        self.assertEqual(failures({}, baseline=baseline), [
            "G4(i) R-008 is in OPEN_CRITICAL_HIGH_BASELINE but not in the register: remove it"])

    def test_the_baseline_never_gains_a_risk(self):
        # Q-045: the risks open on 2026-11-27. Taking one off is allowed; adding one needs this list changed too, in the diff.
        open_on_2026_11_27 = {"R-008", "R-012", "R-027", "R-028", "R-029", "R-030", "R-044", "R-049", "R-050", "R-059",
                              "R-060", "R-061", "R-062", "R-074"}
        self.assertEqual(set(), gates.OPEN_CRITICAL_HIGH_BASELINE - open_on_2026_11_27)

    def test_an_acceptance_without_its_reason_owner_or_end_date_does_not_count(self):
        text = REGISTER.replace("| R-025 | No TLS locally | Test owner, 2026-11-20 | Any deployment |",
                                "| R-025 | No TLS locally | Test owner, 2026-11-20 | – |")
        self.assertEqual(gates.read_register(text)[1], set())

    def test_the_real_baseline_matches_the_register(self):
        risks, accepted = gates.read_register()
        self.assertEqual([f for f in gates.check(risks, accepted, [], [])[0] if f.startswith("G4(i)")], [])

    def test_a_skip_must_name_an_open_risk_or_an_issue(self):
        risks = {"R-002": ("Medium (4)", "Unit", "Proposed"), "R-003": ("Medium (4)", "Unit", "Closed")}
        skips = [(UNIT, 1, "later"), (UNIT, 2, "Known gap R-002"), (UNIT, 3, "Known gap R-003"), (UNIT, 4, "#7")]
        self.assertEqual(failures(risks, skips=skips), [
            'G5 backend/tests/HospitalManagement.UnitTests/X/XTests.cs:1 skip "later" names neither a risk nor an issue',
            "G5 backend/tests/HospitalManagement.UnitTests/X/XTests.cs:3 is still skipped for R-003, which is Closed",
        ])


if __name__ == "__main__":
    unittest.main()
