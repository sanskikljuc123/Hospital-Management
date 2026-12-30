"""Tests for scripts/idle_tests.py (the nightly list of tests that caught no mutant, TEST_STRATEGY §10). Run:
python3 -I -m unittest discover -s scripts/tests

Risk: R-074, R-079
"""
import contextlib
import io
import json
import os
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import idle_tests  # noqa: E402

UNIT = "HospitalManagement.UnitTests.Users.UserServiceTests."


def stryker(mutants, tests, file="UserServiceTests.cs"):
    """A Stryker report: `tests` {id: name}, `mutants` [(status, covered by, killed by)]."""
    return {"testFiles": {file: {"tests": [{"id": i, "name": n} for i, n in tests.items()]}},
            "files": {"UserService.cs": {"mutants": [
                {"status": status, "coveredBy": covered, "killedBy": killed} for status, covered, killed in mutants]}}}


class IdleTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = pathlib.Path(folder.name)

    def report(self, content, name="mutation-report.json", folder="a"):
        path = self.folder / folder / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content if isinstance(content, str) else json.dumps(content), encoding="utf-8")
        return path

    def run_main(self, *arguments):
        output = io.StringIO()
        summary = os.environ.pop("GITHUB_STEP_SUMMARY", None)
        try:
            with contextlib.redirect_stdout(output):
                return idle_tests.main([str(a) for a in arguments]), output.getvalue()
        finally:
            if summary is not None:
                os.environ["GITHUB_STEP_SUMMARY"] = summary

    def states(self, *reports):
        return {name.rsplit(".", 1)[-1]: (t["covered"], t["caught"]) for name, t in idle_tests.read_reports(reports).items()}

    def test_a_test_that_ran_a_mutant_and_never_failed_is_idle_and_fails_the_run(self):
        path = self.report(stryker([("Killed", ["1", "2"], ["1"]), ("Survived", ["2"], [])],
                                   {"1": UNIT + "Good", "2": UNIT + "Weak", "3": UNIT + "Elsewhere"}))
        self.assertEqual({"Good": (1, 1), "Weak": (2, 0), "Elsewhere": (0, 0)}, self.states(path))
        code, output = self.run_main("--fail-on", "UnitTests", path)
        self.assertEqual(1, code)
        self.assertIn("| UnitTests | 3 | 1 | 1 | 0 | 1 |", output)
        self.assertIn("**1 test(s) ran mutated code and never failed.**", output)

    def test_without_fail_on_or_for_another_project_it_only_lists(self):
        weak = self.report(stryker([("Survived", ["1"], [])], {"1": "HospitalManagement.ApiTests.A.Weak"}))
        good = self.report(stryker([("Killed", ["1"], ["1"])], {"1": UNIT + "Good"}), folder="b")
        self.assertEqual(0, self.run_main(weak)[0])
        code, output = self.run_main("--fail-on", "UnitTests", weak, good)
        self.assertEqual(0, code)
        self.assertIn("The run fails on `UnitTests` only", output)
        self.assertEqual(1, self.run_main("--fail-on", "ApiTests", weak, good)[0])

    def test_a_theory_is_one_test_and_one_row_that_fails_is_enough(self):
        path = self.report(stryker([("Killed", ["1", "2"], ["2"])], {"1": UNIT + "Rows(a: 1)", "2": UNIT + 'Rows(a: "(x)")'}))
        self.assertEqual({"Rows": (1, 1)}, self.states(path))

    def test_a_kill_in_another_report_counts(self):
        first = self.report(stryker([("Survived", ["1"], [])], {"1": UNIT + "Weak"}))
        second = self.report(stryker([("Killed", ["9"], ["9"])], {"9": UNIT + "Weak"}), folder="b")
        self.assertEqual({"Weak": (2, 1)}, self.states(first, second))

    def test_mutants_that_did_not_run_prove_nothing_about_a_test(self):
        path = self.report(stryker([("Ignored", ["1"], []), ("CompileError", ["1"], []), ("NoCoverage", ["1"], [])],
                                   {"1": UNIT + "Weak"}))
        self.assertEqual({"Weak": (0, 0)}, self.states(path))

    def test_the_kills_of_the_attribute_scripts_count(self):
        name = "HospitalManagement.ApiTests.Security.AuthorizationMatrixTests.Endpoint"
        report = self.report(stryker([("Survived", ["1"], [])], {"1": name + "(row: 1)"}))
        kills = self.report(json.dumps({"mutant": "removed", "killedBy": [name]}) + "\n\n", "kills-authz.jsonl", "b")
        self.assertEqual({"Endpoint": (2, 1)}, self.states(report, kills))

    def test_an_accepted_idle_test_needs_a_reason_directly_above_its_attributes(self):
        source = self.folder / "backend" / "tests" / "X" / "UserServiceTests.cs"
        source.parent.mkdir(parents=True)
        tests = {"covered": 1, "caught": 0, "project": "UnitTests"}
        for comment, accepted in (("// Idle test accepted: a smoke test of the start-up", True),
                                  ("// Idle test accepted: short", False), ("// another comment", False)):
            with self.subTest(comment=comment):
                source.write_text(f"public class UserServiceTests\n{{\n    {comment}\n    [Fact]\n"
                                  "    public async Task Weak()\n    {\n    }\n\n    [Fact]\n    public void Other() { }\n}\n",
                                  encoding="utf-8")
                _, idle = idle_tests.summarize({UNIT + "Weak": dict(tests), UNIT + "Other": dict(tests)}, self.folder)
                self.assertEqual({"UnitTests": [UNIT + "Other"] + ([] if accepted else [UNIT + "Weak"])}, idle)

    def test_nothing_to_check_is_an_error_never_a_pass(self):
        empty = self.folder / "empty"
        empty.mkdir()
        none, broken, no_test = "no mutation report in", "is not a mutation report", "the reports name no test"
        for argument, reason in ((empty, none), (self.folder / "missing", none), (self.report("{", folder="c"), broken),
                                 (self.report({"files": {}}, folder="d"), no_test),
                                 (self.report("{}", "kills.jsonl", "e"), broken)):
            with self.subTest(argument=argument), self.assertRaises(SystemExit) as error:
                self.run_main(argument)
            self.assertIn(reason, str(error.exception))
        good = self.report(stryker([("Killed", ["1"], ["1"])], {"1": UNIT + "Good"}))
        with self.assertRaises(SystemExit) as error:
            self.run_main("--fail-on", "ApiTests", good)
        self.assertIn("no report names a test of 'ApiTests'", str(error.exception))

    def test_the_unit_configs_record_every_test_that_fails(self):
        # Without disable-bail a mutant names only the first test that failed, and --fail-on UnitTests would be wrong.
        for name in ("stryker-config.json", "stryker-config.api.json"):
            config = json.loads((idle_tests.ROOT / "backend/tests/HospitalManagement.UnitTests" / name).read_text("utf-8"))
            self.assertIs(True, config["stryker-config"].get("disable-bail"), name)


if __name__ == "__main__":
    unittest.main()
