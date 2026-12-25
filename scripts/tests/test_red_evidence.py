"""Tests for scripts/red_evidence.py (gate G11, red evidence per test). Run:
python3 -m unittest discover -s scripts/tests

Risk: R-074, R-079, R-123
"""
import contextlib
import io
import json
import os
import pathlib
import re
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import red_evidence  # noqa: E402
from bash_support import make_stubs, run_bash, step_script  # noqa: E402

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
        twice = dict(VALID, find="[Authorize(Policy = Policies.ClinicalStaff)]")
        self.assertEqual(["find occurs 5 times in backend/api/Controllers/MedicalRecordController.cs, not exactly once"],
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


class TimeZone(unittest.TestCase):
    """R-051, R-109 (test owner P2, 2026-12-21): the .NET runs use Europe/Sarajevo, so a time relabelled as UTC fails;
    the component run keeps the job's zone, because the component tests set their own."""

    def ran_with(self, run, *args):
        with mock.patch.object(red_evidence.subprocess, "run",
                               return_value=subprocess.CompletedProcess([], 1, "", "")) as patched:
            run(*args, [])
        return patched.call_args.kwargs.get("env")

    def test_unit_and_api_runs_set_the_time_zone(self):
        for level in ("unit", "api"):
            with self.subTest(level=level):
                env = self.ran_with(red_evidence.run_dotnet, level, {"SomeTests.Some_Test"})
                self.assertEqual("Europe/Sarajevo", env["TZ"])
                self.assertEqual(os.environ.get("PATH"), env.get("PATH"))  # the rest of the job's environment stays

    def test_the_component_run_does_not_set_it(self):
        with mock.patch.object(red_evidence, "FRONTEND", pathlib.Path(tempfile.mkdtemp())) as frontend:
            (frontend / "node_modules").mkdir()
            env = self.ran_with(red_evidence.run_vitest, {"src/a.test.tsx > a"})
        self.assertIsNone(env)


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

    def test_a_comment_that_says_class_does_not_name_the_class(self):
        text = self.CS.replace("    [Fact]", "    // Positive control over the same class data as another test.\n    [Fact]")
        self.assertEqual(["RecordTests.First", "RecordTests.Second"], [t[0] for t in red_evidence.cs_tests(text)])

    def test_a_trailing_comment_that_says_class_does_not_name_the_class(self):
        text = self.CS.replace("    [Fact]", "    private int _x = 1; // xUnit builds the class per test\n    [Fact]")
        self.assertEqual(["RecordTests.First", "RecordTests.Second"], [t[0] for t in red_evidence.cs_tests(text)])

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


class SelectionReasons(unittest.TestCase):
    """--changed-since: which breaks a pull request selects, and why (R-074, G11)."""

    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = pathlib.Path(directory.name).resolve()
        (self.root / "backend/api").mkdir(parents=True)
        (self.root / "backend/api/A.cs").write_text("Check();\n", encoding="utf-8")
        patcher = mock.patch.object(red_evidence, "ROOT", self.root)
        patcher.start()
        self.addCleanup(patcher.stop)
        self.path = self.root / "tests/breaks/B-0001.json"
        self.catalog = [(self.path, dict(VALID, id="B-0001", file="backend/api/A.cs", tests=["RecordTests.First"]))]

    def reasons(self, changed_tests=(), changed_breaks=(), changed_paths=()):
        return red_evidence.selection_reasons(self.catalog, list(changed_tests), set(changed_breaks),
                                              set(changed_paths))

    def test_a_changed_file_selects_its_break(self):
        self.assertEqual({self.path: ["its file is changed"]}, self.reasons(changed_paths={"backend/api/A.cs"}))

    def test_a_deleted_or_renamed_file_selects_its_break_with_that_reason(self):
        (self.root / "backend/api/A.cs").unlink()
        self.assertEqual({self.path: ["its file is deleted or renamed"]},
                         self.reasons(changed_paths={"backend/api/A.cs"}))

    def test_a_break_selected_by_every_rule_is_listed_once_with_every_reason(self):
        self.assertEqual(
            {self.path: ["the break is added or changed", "it names a changed test", "its file is changed"]},
            self.reasons(changed_tests=[("api", "RecordTests.First", None)], changed_breaks={self.path},
                         changed_paths={"backend/api/A.cs", "tests/breaks/B-0001.json"}))

    def test_unrelated_changes_and_near_miss_paths_select_nothing(self):
        self.assertEqual({}, self.reasons(
            changed_tests=[("api", "RecordTests.FirstTwo", None), ("unit", "RecordTests.First", None)],
            changed_paths={"backend/api/a.cs", "backend/api/A.cs.orig", "api/A.cs", "backend/api/A.cs ",
                           "backend\\api\\A.cs", "./backend/api/A.cs", "backend/api"}))
        # Positive control (rule 4): the exact path does select.
        self.assertEqual({self.path: ["its file is changed"]}, self.reasons(changed_paths={"backend/api/A.cs"}))


class ChangedFiles(unittest.TestCase):
    def test_every_path_a_pull_request_adds_changes_deletes_or_renames_is_listed_exactly(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            git = lambda *args: subprocess.run(["git", *args], cwd=root, check=True, capture_output=True)  # noqa: E731
            git("init", "-q", "-b", "main")
            git("config", "user.email", "t@example.invalid")
            git("config", "user.name", "t")
            git("config", "core.autocrlf", "false")
            git("config", "core.quotePath", "true")  # without -z, git would quote the non-ASCII name
            api = root / "backend/api"
            api.mkdir(parents=True)
            for name in ("Keep.cs", "Gone.cs", "Old.cs", "Ärzte.cs"):
                (api / name).write_text(f"class {name[:-3]} {{}}\n", encoding="utf-8")
            (api / "Edit Me.cs").write_bytes(b"class EditMe\r\n{\r\n}\r\n")
            git("add", ".")
            git("commit", "-q", "-m", "base")
            (api / "Edit Me.cs").write_bytes(b"class EditMe\r\n{\r\n    int x;\r\n}\r\n")
            (api / "Ärzte.cs").write_text("class Aerzte {}\n", encoding="utf-8")
            (api / "Added.cs").write_text("class Added {}\n", encoding="utf-8")
            git("rm", "-q", "backend/api/Gone.cs")
            git("mv", "backend/api/Old.cs", "backend/api/New.cs")  # same content: git would see a rename
            git("add", ".")
            git("commit", "-q", "-m", "change")
            with mock.patch.object(red_evidence, "ROOT", root):
                self.assertEqual({"backend/api/Added.cs", "backend/api/Edit Me.cs", "backend/api/Gone.cs",
                                  "backend/api/New.cs", "backend/api/Old.cs", "backend/api/Ärzte.cs"},
                                 red_evidence.changed_files("HEAD~1"))


GUARD, OTHER = "backend/api/Guard.cs", "backend/api/Other.cs"
CODE = {GUARD: "Check();", OTHER: "Audit();"}


def section(summary, header):
    """The list lines under a header of the summary, up to the next blank line."""
    lines = summary.split("\n")
    start = lines.index(header) + 2
    return lines[start:lines.index("", start)]


class PullRequestRun(unittest.TestCase):
    """main() on a temporary repository; the test runner is a fake that fails a test when a control's code is gone."""

    def git(self, *args):
        subprocess.run(["git", *args], cwd=self.root, check=True, capture_output=True)

    def setUp(self):
        directory, out = tempfile.TemporaryDirectory(), tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.addCleanup(out.cleanup)
        self.root = pathlib.Path(directory.name).resolve()
        self.summary = pathlib.Path(out.name) / "summary.md"
        self.git("init", "-q", "-b", "main")
        self.git("config", "user.email", "t@example.invalid")
        self.git("config", "user.name", "t")
        for path, code in CODE.items():
            (self.root / path).parent.mkdir(parents=True, exist_ok=True)
            (self.root / path).write_text(f"class C\n{{\n    void M() {{ {code} }}\n}}\n", encoding="utf-8")
        tests_dir = self.root / "backend/tests/HospitalManagement.ApiTests"
        tests_dir.mkdir(parents=True)
        (tests_dir / "RecordTests.cs").write_text(ChangedTests.CS, encoding="utf-8")
        breaks = self.root / "tests/breaks"
        breaks.mkdir(parents=True)
        for number, path in (("B-0001", GUARD), ("B-0002", OTHER)):
            entry = dict(VALID, id=number, file=path, find=CODE[path], replace="", tests=["RecordTests.First"],
                         expect_message=f"{CODE[path][:-3]} missing")
            (breaks / f"{number}.json").write_text(json.dumps(entry, indent=2), encoding="utf-8")
        self.git("add", ".")
        self.git("commit", "-q", "-m", "base")
        self.calls = []
        load = red_evidence.load_breaks
        for patcher in (mock.patch.object(red_evidence, "ROOT", self.root),
                        mock.patch.object(red_evidence, "load_breaks", lambda: load(breaks)),
                        mock.patch.dict(red_evidence.TEST_ROOTS, {"api": tests_dir}),
                        mock.patch.object(red_evidence, "run_tests", self.fake_run),
                        mock.patch.dict(os.environ, {"GITHUB_STEP_SUMMARY": str(self.summary)})):
            patcher.start()
            self.addCleanup(patcher.stop)

    def fake_run(self, level, names, errors):
        broken = sorted(p for p, code in CODE.items()
                        if (self.root / p).is_file() and code not in (self.root / p).read_text(encoding="utf-8"))
        self.calls.append((level, sorted(names), broken))
        message = "; ".join(f"{CODE[p][:-3]} missing" for p in broken)
        return {name: [("Failed" if broken else "Passed", message, name)] for name in names}

    def run_main(self, *args):
        with contextlib.redirect_stdout(io.StringIO()):
            code = red_evidence.main(list(args))
        return code, self.summary.read_text(encoding="utf-8")

    def change_guard(self):
        (self.root / GUARD).write_text((self.root / GUARD).read_text(encoding="utf-8") + "// changed\n",
                                       encoding="utf-8")

    def test_a_pull_request_runs_each_selected_break_once_and_lists_every_reason(self):
        self.change_guard()
        entry = self.root / "tests/breaks/B-0001.json"
        entry.write_text(entry.read_text(encoding="utf-8").replace("Only a doctor", "Only a treating doctor"),
                         encoding="utf-8")
        self.git("commit", "-q", "-am", "change")
        code, summary = self.run_main("--changed-since", "HEAD~1")
        self.assertEqual([("api", ["RecordTests.First"], []), ("api", ["RecordTests.First"], [GUARD])], self.calls)
        self.assertEqual(["- `tests/breaks/B-0001.json`: the break is added or changed; its file is changed"],
                         section(summary, "Selected breaks and why:"))
        self.assertEqual(0, code)

    def assert_reported_listed_and_not_run(self, *git_change):
        self.assertTrue((self.root / OTHER).is_file(), "the base commit has the file that B-0002 breaks")
        self.git(*git_change)
        self.git("commit", "-q", "-m", "move or delete")
        code, summary = self.run_main("--changed-since", "HEAD~1")
        self.assertEqual([], self.calls)  # positive control: the same fake runs B-0001 in the test above
        self.assertEqual(["- `tests/breaks/B-0002.json`: file backend/api/Other.cs does not exist"],
                         section(summary, "Invalid breaks:"))
        self.assertEqual(["- `tests/breaks/B-0002.json`: its file is deleted or renamed"],
                         section(summary, "Selected breaks and why:"))
        self.assertEqual(1, code)

    def test_a_break_whose_file_is_deleted_is_reported_listed_and_not_run(self):
        self.assert_reported_listed_and_not_run("rm", "-q", OTHER)

    def test_a_break_whose_file_is_renamed_is_reported_listed_and_not_run(self):
        self.assert_reported_listed_and_not_run("mv", OTHER, "backend/api/Renamed.cs")

    def test_a_break_selected_by_its_changed_file_that_stays_green_fails_the_run(self):
        self.change_guard()
        self.git("commit", "-q", "-am", "change")
        with mock.patch.object(red_evidence, "run_tests",
                               lambda level, names, errors: {n: [("Passed", "", n)] for n in names}):
            code, summary = self.run_main("--changed-since", "HEAD~1")
        self.assertIn("| B-0001 | `RecordTests.First` | passed on the break | the test stays green when its control "
                      "is broken |", summary)
        self.assertEqual(1, code)

    def test_nightly_runs_every_valid_break_whatever_changed(self):
        code, summary = self.run_main()
        self.assertEqual([("api", ["RecordTests.First"], []), ("api", ["RecordTests.First"], [GUARD]),
                          ("api", ["RecordTests.First"], [OTHER])], self.calls)
        self.assertNotIn("Selected breaks and why:", summary)  # positive control: the pull-request test above
        self.assertEqual(0, code)

    def broken_files(self):
        return [broken for _, _, broken in self.calls if broken]

    def test_each_part_runs_its_own_breaks_and_the_parts_together_run_them_all(self):
        for part, expected in ((1, [[GUARD]]), (2, [[OTHER]])):
            with self.subTest(part):
                self.calls.clear()
                self.summary.unlink(missing_ok=True)
                code, summary = self.run_main("--part", f"{part}/2")
                self.assertEqual((0, expected), (code, self.broken_files()))
                self.assertIn(f"Part {part} of 2: 1 of the 2 valid break(s) to run; the other parts run the rest.",
                              summary)

    def test_a_part_without_breaks_says_that_it_verified_none(self):
        code, summary = self.run_main("--part", "3/3")
        self.assertEqual((0, []), (code, self.calls))
        self.assertIn("This part has no break to run, so it verified none.", summary)

    def test_a_break_that_does_not_hold_fails_only_the_part_that_runs_it(self):
        def stays_green_without_audit(level, names, errors):
            found = self.fake_run(level, names, errors)
            broken = self.calls[-1][2]
            return {n: [("Passed", "", n)] for n in names} if broken == [OTHER] else found
        with mock.patch.object(red_evidence, "run_tests", stays_green_without_audit):
            codes = [self.run_main("--part", f"{part}/2")[0] for part in (1, 2)]
        self.assertEqual([0, 1], codes)

    def test_an_invalid_break_and_an_unnamed_changed_test_fail_every_part(self):
        broken = self.root / "tests/breaks/B-0002.json"
        original = broken.read_text(encoding="utf-8")
        broken.write_text(original.replace("Audit();", "NotThere();"), encoding="utf-8")
        for part in ("1/2", "2/2"):
            with self.subTest("invalid", part=part):
                self.summary.unlink(missing_ok=True)
                code, summary = self.run_main("--part", part)
                self.assertEqual((1, ["- `tests/breaks/B-0002.json`: find occurs 0 times in backend/api/Other.cs, not "
                                      "exactly once"]), (code, section(summary, "Invalid breaks:")))
        broken.write_text(original, encoding="utf-8")
        tests = self.root / "backend/tests/HospitalManagement.ApiTests/OtherTests.cs"
        tests.write_text(ChangedTests.CS.replace("RecordTests", "OtherTests"), encoding="utf-8")
        self.git("add", ".")
        self.git("commit", "-q", "-m", "a test no break names")
        for part in ("1/2", "2/2"):
            with self.subTest("unnamed", part=part):
                self.summary.unlink(missing_ok=True)
                code, summary = self.run_main("--changed-since", "HEAD~1", "--part", part)
                self.assertEqual(1, code)
                self.assertIn("New or changed tests that no break names", summary)
                self.assertIn("- `OtherTests.First (api)`\n", summary)

    def test_a_run_of_every_break_that_finds_none_fails(self):
        with mock.patch.object(red_evidence, "load_breaks", lambda: []):
            code, summary = self.run_main("--part", "1/2")
        self.assertEqual(1, code)
        self.assertIn("No valid break found, so nothing was verified.", summary)


class Parts(unittest.TestCase):
    def ids(self, items):
        return [entry["id"] for _, entry in items]

    def test_the_parts_of_the_real_catalog_hold_every_break_exactly_once(self):
        catalog = red_evidence.load_breaks()
        self.assertGreater(len(catalog), 900, "the real catalog was read")
        for parts in (1, 2, 6, 7, len(catalog) + 1):
            with self.subTest(parts=parts):
                found = [i for part in range(1, parts + 1) for i in self.ids(red_evidence.part_of(catalog, part, parts))]
                self.assertEqual(sorted(self.ids(catalog)), sorted(found))

    def test_every_level_is_spread_evenly_over_the_parts(self):
        catalog = [(None, {"id": f"{level}{n}", "level": level}) for n in range(12) for level in ("api", "unit", "component")]
        for part in range(1, 7):
            with self.subTest(part=part):
                levels = [entry["level"] for _, entry in red_evidence.part_of(catalog, part, 6)]
                self.assertEqual(["unit", "unit", "api", "api", "component", "component"], levels)

    def test_the_part_argument_is_read_and_anything_else_stops_the_run(self):
        self.assertEqual((1, 1), red_evidence.part_argument(["--check"]))
        self.assertEqual((2, 6), red_evidence.part_argument(["--changed-since", "abc", "--part", "2/6"]))
        for value in (["0/6"], ["7/6"], ["1/0"], ["x"], ["1"], ["/6"], ["1/6/6"], []):
            with self.subTest(value), self.assertRaisesRegex(SystemExit, "--part needs <k>/<n>"):
                red_evidence.part_argument(["--part", *value])


class Workflow(unittest.TestCase):
    TEXT = (red_evidence.ROOT / ".github" / "workflows" / "red-evidence.yml").read_text(encoding="utf-8")

    def test_the_job_has_the_gate_name_and_runs_the_script_for_a_pull_request_and_nightly(self):
        self.assertIn("    name: Red evidence (G11)\n", self.TEXT)
        runs = re.findall(r"^        if: (.+)\n        env:\n((?:          .+\n)+)        run: (.+)$", self.TEXT, re.M)
        part = "          PART: ${{ matrix.part }}/${{ strategy.job-total }}\n"
        self.assertEqual([
            ("github.event_name == 'pull_request'",
             "          BASE_SHA: ${{ github.event.pull_request.base.sha }}\n" + part,
             'python3 -I scripts/red_evidence.py --changed-since "$BASE_SHA" --part "$PART"'),
            ("github.event_name != 'pull_request'", part, 'python3 -I scripts/red_evidence.py --part "$PART"')], runs)
        self.assertEqual(2, self.TEXT.count("scripts/red_evidence.py --"), "no other step runs the script")
        self.assertIn("  schedule:\n", self.TEXT)

    def test_the_parts_are_numbered_without_a_gap(self):
        # job-total is the number of entries: [1, 2, 2] would leave part 3 of 3 out, and every job would be green.
        parts = [int(n) for n in re.search(r"^        part: \[([\d, ]+)\]", self.TEXT, re.M).group(1).split(",")]
        self.assertEqual(list(range(1, len(parts) + 1)), parts)
        self.assertNotRegex(self.TEXT, r"(?m)^\s+(?:exclude|include|continue-on-error):")
        self.assertIn("      fail-fast: false", self.TEXT)

    def test_the_gate_passes_only_when_every_part_passed(self):
        gate = self.TEXT[self.TEXT.index("  red-evidence:\n"):]
        self.assertIn("    needs: parts\n    if: always()", gate)
        self.assertIn("          RESULT: ${{ needs.parts.result }}\n", gate)
        script = step_script(gate, "- name: Every part passed")
        for result, expected in (("success", 0), ("failure", 1), ("cancelled", 1), ("skipped", 1), ("", 1)):
            with self.subTest(result), tempfile.TemporaryDirectory() as folder:
                make_stubs(folder)
                run = run_bash(["-e", "-c", script], folder, folder, RESULT=result)
                self.assertEqual(expected, run.code)
                self.assertIn(f"All parts together: {result}.", run.summary)
                self.assertEqual(result == "cancelled", "its breaks are not verified" in run.summary)


if __name__ == "__main__":
    unittest.main()
