"""Tests for scripts/red_evidence.py (gate G11, red evidence per test). Run:
python3 -m unittest discover -s scripts/tests

Risk: R-074
"""
import pathlib
import re
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import red_evidence  # noqa: E402

VALID = {"id": "B-0100", "control": "Only a doctor may create a medical record", "risks": ["R-020"],
         "file": "backend/api/Controllers/MedicalRecordController.cs",
         "find": "[ProducesResponseType<MedicalRecordDto>(StatusCodes.Status201Created)]",
         "replace": "", "level": "api", "tests": ["AuthorizationMatrixTests.Endpoint_Identity_IsRefusedWithExactStatus"],
         "expect_message": "MedicalRecord"}
PATH = pathlib.Path("tests/breaks/B-0100.json")


class Validate(unittest.TestCase):
    def test_a_valid_break_has_no_problems(self):
        self.assertEqual([], red_evidence.validate(PATH, VALID))

    def test_each_missing_field_is_named(self):
        entry = {k: v for k, v in VALID.items() if k not in ("find", "tests")}
        self.assertEqual(["missing field 'find'", "missing field 'tests'"], red_evidence.validate(PATH, entry))

    def test_a_find_that_occurs_twice_or_never_does_not_apply(self):
        twice = dict(VALID, find="[Authorize(Policy = Policies.DoctorOnly)]")
        self.assertEqual(["find occurs 4 times in backend/api/Controllers/MedicalRecordController.cs, not exactly once"],
                         red_evidence.validate(PATH, twice))
        never = dict(VALID, find="no such text in the controller")
        self.assertEqual(["find occurs 0 times in backend/api/Controllers/MedicalRecordController.cs, not exactly once"],
                         red_evidence.validate(PATH, never))

    def test_an_unknown_test_level_risk_or_id_is_refused(self):
        self.assertEqual(["test AuthorizationMatrixTests.NoSuchTest is not found in the api tests"],
                         red_evidence.validate(PATH, dict(VALID, tests=["AuthorizationMatrixTests.NoSuchTest"])))
        self.assertEqual(["level 'e2e' is not one of unit, api, component (E2E breaks are not run yet)"],
                         red_evidence.validate(PATH, dict(VALID, level="e2e")))
        self.assertEqual(["risks must be a list of risk IDs such as R-020"],
                         red_evidence.validate(PATH, dict(VALID, risks="R-020")))
        self.assertEqual(["id 'B-0100' is not the file name 'B-0101'"],
                         red_evidence.validate(pathlib.Path("tests/breaks/B-0101.json"), VALID))

    def test_a_break_that_changes_nothing_or_expects_no_message_is_refused(self):
        self.assertEqual(["find and replace are equal: that is no break"],
                         red_evidence.validate(PATH, dict(VALID, replace=VALID["find"])))
        self.assertEqual(["no expected failure message for AuthorizationMatrixTests.Endpoint_Identity_IsRefusedWithExactStatus"],
                         red_evidence.validate(PATH, dict(VALID, expect_message=" ")))

    def test_an_expected_message_that_is_part_of_the_test_name_is_refused(self):
        entry = dict(VALID, expect_message="IsRefused")
        self.assertEqual(["the expected message 'IsRefused' is part of the name of "
                          "AuthorizationMatrixTests.Endpoint_Identity_IsRefusedWithExactStatus: it must name the control in "
                          "the failure itself"], red_evidence.validate(PATH, entry))

    def test_a_test_may_carry_its_own_expected_message(self):
        entry = dict(VALID, tests=[{"test": "A.B", "expect_message": "own"}, "C.D"])
        self.assertEqual([("A.B", "own"), ("C.D", "MedicalRecord")], red_evidence.named_tests(entry))


class FindMatching(unittest.TestCase):
    """A break's `find` survives reformatting: whitespace is loosened, the code text is not."""

    def spans(self, text, find):
        return red_evidence.find_matches(text, find)

    def test_a_find_matches_the_code_reflowed_over_several_lines(self):
        text = "x = Call(alpha, beta);"
        reflowed = "x = Call(\n    alpha,\n    beta\n);"
        self.assertEqual([(4, 22)], self.spans(text, "Call(alpha, beta);"))
        self.assertEqual([(4, len(reflowed))], self.spans(reflowed, "Call(alpha, beta);"))
        self.assertEqual([(4, len(reflowed))], self.spans(reflowed, "Call(\n  alpha,\n  beta\n);"))

    def test_indentation_and_line_endings_of_a_multi_line_find_do_not_matter(self):
        text = "if (a)\n{\n\treturn b;\n}"
        self.assertEqual([(0, len(text))], self.spans(text, "if (a)\n    {\n        return b;\n    }"))

    def test_two_word_characters_are_never_joined_or_split(self):
        self.assertEqual([], self.spans("returnx;", "return x;"))
        self.assertEqual([], self.spans("return x;", "returnx;"))
        self.assertEqual([], self.spans("Patient AutoLink", "PatientAutoLink"))
        self.assertEqual([(0, 10)], self.spans("return   x", "return x"))

    def test_other_code_text_is_matched_exactly(self):
        self.assertEqual([], self.spans("a <= b", "a < b"))
        self.assertEqual([], self.spans("f(a, b,)", "f(a, b)"))
        self.assertEqual([], self.spans("anything", "   "))

    def test_each_occurrence_is_counted_so_an_ambiguous_find_does_not_apply(self):
        self.assertEqual([(0, 4), (6, 11)], self.spans("f(a)\n f( a)", "f(a)"))

    def test_the_break_replaces_the_whole_match_and_keeps_the_rest_byte_for_byte(self):
        entry = dict(VALID, find="Allowed(role, user)", replace="true")
        text = "if (!Allowed(\n  role,\n  user)) return;\n"
        self.assertEqual("if (!true) return;\n", red_evidence.apply_break(text, entry))


    def test_a_find_written_as_it_stands_is_replaced_with_its_surrounding_whitespace(self):
        entry = dict(VALID, find="\n    Guard();\n", replace="\n")
        self.assertEqual("a\nb", red_evidence.apply_break("a\n    Guard();\nb", entry))


class TheCatalog(unittest.TestCase):
    def test_every_break_in_the_repository_is_valid_and_applies(self):
        catalog = red_evidence.load_breaks()
        self.assertGreater(len(catalog), 0)  # positive control: the loop below checks something
        for path, entry in catalog:
            with self.subTest(path.name):
                self.assertEqual([], red_evidence.validate(path, entry))


class Judge(unittest.TestCase):
    ENTRY = dict(VALID, tests=["T.A"], expect_message="DoctorOnly")

    def verdict(self, found, entry=None):
        return [(name, verdict) for name, verdict, _ in red_evidence.judge(entry or self.ENTRY, found)]

    def test_a_failure_with_the_expected_message_holds(self):
        self.assertEqual([("T.A", "failed as expected")], self.verdict({"T.A": [("Failed", "policy DoctorOnly", "T.A")]}))

    def test_one_failing_row_of_a_theory_is_enough(self):
        self.assertEqual([("T.A", "failed as expected")],
                         self.verdict({"T.A": [("Passed", "", "T.A(1)"), ("Failed", "DoctorOnly missing", "T.A(2)")]}))

    def test_the_test_name_never_supplies_the_expected_message(self):
        self.assertEqual([("T.A", "wrong reason")],
                         self.verdict({"T.A": [("Failed", "connection refused", "T.A(policy: DoctorOnly)")]}))

    def test_a_named_row_must_be_the_one_that_fails(self):
        entry = dict(self.ENTRY, tests=[{"test": "T.A", "row": "identity: Nurse"}])
        self.assertEqual([("T.A", "passed on the break")], self.verdict(
            {"T.A": [("Failed", "DoctorOnly", "T.A(identity: Admin)"), ("Passed", "", "T.A(identity: Nurse)")]}, entry))
        self.assertEqual([("T.A", "failed as expected")], self.verdict(
            {"T.A": [("Passed", "", "T.A(identity: Admin)"), ("Failed", "DoctorOnly", "T.A(identity: Nurse)")]}, entry))

    def test_a_test_that_stays_green_skipped_or_fails_for_another_reason_does_not_hold(self):
        self.assertEqual([("T.A", "passed on the break")], self.verdict({"T.A": [("Passed", "", "T.A")]}))
        self.assertEqual([("T.A", "passed on the break")], self.verdict({"T.A": [("Skipped", "", "T.A")]}))
        self.assertEqual([("T.A", "wrong reason")], self.verdict({"T.A": [("Failed", "connection refused", "T.A")]}))

    def test_no_result_or_no_run_is_an_error_never_a_pass(self):
        self.assertEqual([("T.A", "error")], self.verdict({"T.A": []}))
        self.assertEqual([("T.A", "error")], self.verdict(None))


class ChangedTests(unittest.TestCase):
    CS = "\n".join([
        "public class RecordTests",                                  # 1
        "{",                                                          # 2
        "    [Fact]",                                                 # 3
        "    public async Task First()",                              # 4
        "    {",                                                      # 5
        "        Assert.True(true);",                                 # 6
        "    }",                                                      # 7
        "",                                                           # 8
        "    // Break exception: a pure contract test of the response shape",  # 9
        "    [Theory]",                                               # 10
        "    [InlineData(1)]",                                        # 11
        "    public void Second(int x) => Assert.Equal(1, x);",       # 12
        "}"])

    def test_the_xunit_tests_of_a_file_and_their_lines(self):
        self.assertEqual([("RecordTests.First", 3, 7, None),
                          ("RecordTests.Second", 10, 12, "a pure contract test of the response shape")],
                         red_evidence.cs_tests(self.CS))

    def test_the_vitest_tests_of_a_file_and_their_lines(self):
        text = "\n".join(['describe("who @R-067", () => {', '  it("Admin may", () => {', "    expect(1).toBe(1);",
                          "  });", '  it.each(cases)("$name → $expected", ({ x }) => {', "    expect(x).toBe(1);",
                          "  });", "});"])
        self.assertEqual([("src/a.test.ts > Admin may", 2, 4, None), ("src/a.test.ts > $name → $expected", 5, 7, None)],
                         red_evidence.ts_tests("frontend-web/src/a.test.ts", text))

    def test_it_each_with_a_type_parameter_and_a_title_on_a_later_line_is_found(self):
        text = "\n".join(['  // the patient\'s phone', '  it.each<{ phone: string }>([', '    { phone: "+1" },',
                          "  ])(", '    "the phone $phone is accepted @R-044",', "    async ({ phone }) => {",
                          "      expect(phone).toBe(1); // it's checked", "    },", "  );", '  it("next", () => {});'])
        self.assertEqual([("src/a.test.ts > the phone $phone is accepted @R-044", 2, 9, None),
                          ("src/a.test.ts > next", 10, 10, None)], red_evidence.ts_tests("frontend-web/src/a.test.ts", text))

    def test_every_component_test_in_the_repository_is_found(self):
        found = total = 0
        for path in sorted((red_evidence.FRONTEND / "src").rglob("*.test.ts*")):
            lines = path.read_text(encoding="utf-8").split("\n")
            starts = [i for i, line in enumerate(lines) if re.match(r"^\s*(?:it|test)\s*[.(]", line)]
            total += len(starts)
            found += sum(1 for i in starts if red_evidence.ts_title(lines, i))
        self.assertGreater(total, 100)  # positive control: the repository's component tests were read
        self.assertEqual(total, found)

    def test_an_it_each_title_names_every_row(self):
        self.assertTrue(red_evidence.title_matches("who @R-067 $name → $expected", "Nurse → false",
                                                   "who @R-067 Nurse → false"))
        self.assertFalse(red_evidence.title_matches("other @R-067 $name → $expected", "Nurse → false",
                                                    "who @R-067 Nurse → false"))

    def test_a_pull_request_counts_only_the_tests_whose_lines_it_changes(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            git = lambda *args: subprocess.run(["git", *args], cwd=root, check=True, capture_output=True)  # noqa: E731
            git("init", "-q", "-b", "main")
            git("config", "user.email", "t@example.invalid")
            git("config", "user.name", "t")
            test_file = root / "backend/tests/HospitalManagement.ApiTests/RecordTests.cs"
            test_file.parent.mkdir(parents=True)
            test_file.write_text(self.CS, encoding="utf-8")
            git("add", ".")
            git("commit", "-q", "-m", "base")
            test_file.write_text(self.CS.replace("Assert.True(true);", "Assert.True(false);"), encoding="utf-8")
            git("commit", "-q", "-am", "change")
            original = red_evidence.ROOT
            red_evidence.ROOT = root
            try:
                self.assertEqual([("api", "RecordTests.First", None)], red_evidence.changed_tests("HEAD~1"))
                # A change that only deletes a line inside the second test counts too.
                test_file.write_text(self.CS.replace("Assert.True(true);", "Assert.True(false);")
                                 .replace("    [InlineData(1)]\n", ""), encoding="utf-8")
                git("commit", "-q", "-am", "delete")
                self.assertEqual([("api", "RecordTests.Second", "a pure contract test of the response shape")],
                                 red_evidence.changed_tests("HEAD~1"))
            finally:
                red_evidence.ROOT = original

    def test_a_break_names_a_changed_test_by_class_and_method_or_by_file_and_title(self):
        self.assertTrue(red_evidence.same_test("api", "RecordTests.First", "RecordTests.First"))
        self.assertFalse(red_evidence.same_test("api", "RecordTests.First", "RecordTests.FirstTwo"))
        self.assertTrue(red_evidence.same_test("component", "src/a.test.ts > who Admin may", "src/a.test.ts > Admin may"))
        self.assertFalse(red_evidence.same_test("component", "src/b.test.ts > Admin may", "src/a.test.ts > Admin may"))


class Workflow(unittest.TestCase):
    TEXT = (red_evidence.ROOT / ".github" / "workflows" / "red-evidence.yml").read_text(encoding="utf-8")

    def test_the_job_has_the_gate_name_and_runs_the_script_for_a_pull_request_and_nightly(self):
        self.assertIn("    name: Red evidence (G11)\n", self.TEXT)
        self.assertIn('python3 -I scripts/red_evidence.py --changed-since "$BASE_SHA"', self.TEXT)
        self.assertIn("python3 -I scripts/red_evidence.py\n", self.TEXT)
        self.assertIn("  schedule:\n", self.TEXT)


if __name__ == "__main__":
    unittest.main()
