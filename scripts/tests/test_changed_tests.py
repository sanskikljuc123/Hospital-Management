"""Tests for scripts/changed_tests.py (what the tests a pull request changes still catch). Run:
python3 -I -m unittest discover -s scripts/tests

Risk: R-074

The real git finds the changed tests in a small repository in a temporary folder; Stryker.NET is replaced by reports.
"""
import contextlib
import io
import os
import pathlib
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import changed_tests  # noqa: E402

FILE = "backend/tests/HospitalManagement.UnitTests/VisitTests.cs"
SOURCE = '''namespace HospitalManagement.UnitTests;
public class VisitTests
{
    [Fact]
    [Trait("Risk", "R-001")]
    public void Close_Works()
    {
        var visit = Visit();
        Assert.Equal("closed", visit.Close());
        Assert.Equal(1, visit.Audits);
    }

    // a comment
    [Theory]
    [InlineData(1)]
    public void Open_Works(int id) => Assert.Equal(id, Open(id));

    [Fact]
    [Trait("Category", "Property")]
    public void Any_Works()
    {
        Assert.True(Check(), "check");
    }

    private static Visit Visit() => Make(1);

    private static Visit Make(int id)
    {
        return new Visit(id);
    }
}
'''
CODE = "class S\n{\n    if (a > b) Audit();\n}\n"


def report(*mutants, source=CODE, line=3, project="UnitTests"):
    """A Stryker report; mutants: (code on `line`, what it became, status, tests that ran it, tests that failed)."""
    row = source.splitlines()[line - 1]
    ids = {name: name for m in mutants for name in m[3]}
    return {"files": {"/x/backend/Services/S.cs": {"source": source, "mutants": [
        {"mutatorName": "M", "replacement": became, "status": status, "coveredBy": ran, "killedBy": failed,
         "location": {"start": {"line": line, "column": row.index(was) + 1}, "end": {"line": line, "column": row.index(was) + len(was) + 1}}}
        for was, became, status, ran, failed in mutants]}},
        "testFiles": {"T.cs": {"tests": [{"id": i, "name": f"HospitalManagement.{project}.VisitTests.{i}(row: 1)"} for i in ids]}}}


class WhichTestsChanged(unittest.TestCase):
    def compare(self, old, new, before=SOURCE, path=FILE):
        self.assertIn(old, before)
        return changed_tests.compare_tests({path: before}, {path: before.replace(old, new)})[:2]

    def test_the_body_the_attributes_and_the_called_helpers_count(self):
        for old, new, changed in (("Assert.Equal(1, visit.Audits);", "", ["VisitTests.Close_Works"]),
                                  ('"R-001"', '"R-002"', ["VisitTests.Close_Works"]),
                                  ("[InlineData(1)]", "[InlineData(2)]", ["VisitTests.Open_Works"]),
                                  ("Open(id));", "Open(0));", ["VisitTests.Open_Works"]),
                                  ("new Visit(id)", "new Visit(0)", ["VisitTests.Close_Works"]),
                                  ("// a comment", "// another", []), ("    Assert.Equal(1", "Assert.Equal(1", [])):
            with self.subTest(new):
                self.assertEqual(([], changed), self.compare(old, new))

    def test_a_renamed_test_is_new_and_a_moved_one_is_neither(self):
        self.assertEqual((["VisitTests.Close_Closes"], []), self.compare("Close_Works", "Close_Closes"))
        self.assertEqual(([], []), changed_tests.compare_tests({FILE: SOURCE}, {"backend/tests/Other.cs": SOURCE})[:2])

    def test_a_property_test_is_named(self):
        self.assertEqual({"VisitTests.Any_Works"}, changed_tests.compare_tests({}, {FILE: SOURCE})[2])


class WhatTheyCatch(unittest.TestCase):
    def lost(self, before, after):
        return changed_tests.lost(changed_tests.read_report(before)[0], changed_tests.read_report(after)[0])

    def test_a_break_noticed_before_and_not_now_is_lost_also_when_its_line_moved(self):
        killed, survived = (("Audit();", ";", "Killed", ["Close"], ["Close"]), ("Audit();", ";", "Survived", ["Close"], []))
        moved = report(survived, source="// new\n" + CODE, line=4)
        self.assertEqual([("Services/S.cs:4", "Audit();", ";", ["VisitTests.Close"])], self.lost(report(killed), moved))
        self.assertEqual(1, len(self.lost(report(killed), report(("Audit();", ";", "NoCoverage", [], [])))))
        self.assertEqual(1, len(self.lost(report(("Audit();", ";", "Timeout", ["Close"], [])), report(survived))))

    def test_nothing_is_lost_when_another_checked_test_notices_it_or_the_code_changed(self):
        killed = ("Audit();", ";", "Killed", ["Close"], ["Close"])
        self.assertEqual([], self.lost(report(killed), report(("Audit();", ";", "Killed", ["New"], ["New"]))))
        self.assertEqual([], self.lost(report(killed), report(("Audit();", ";", "Timeout", ["Close"], []))))
        self.assertEqual([], self.lost(report(killed), report(("Audit(1);", ";", "Survived", ["Close"], []), source=CODE.replace("Audit()", "Audit(1)"))))
        self.assertEqual([], self.lost(report(("a > b", "a < b", "Survived", ["Close"], [])), report(("a > b", "a < b", "Survived", ["Close"], []))))

    def test_equal_breaks_in_one_file_are_kept_apart(self):
        twice = CODE.replace("Audit();", "Audit(); Audit();")
        def both(first, second):
            built = report(("Audit();", ";", first, ["Close"], ["Close"]), ("Audit();", ";", second, ["Close"], ["Close"]), source=twice)
            place = built["files"]["/x/backend/Services/S.cs"]["mutants"][1]["location"]
            place["start"]["column"], place["end"]["column"] = place["start"]["column"] + 9, place["end"]["column"] + 9
            return built
        self.assertEqual(1, len(self.lost(both("Killed", "Killed"), both("Killed", "Survived"))))


class Run(unittest.TestCase):
    """main() in a real repository with one changed test file; the reports of Stryker by (checkout is the base, target)."""

    def run_main(self, new_source, reports, *args):
        with tempfile.TemporaryDirectory() as folder:
            root, calls, output = pathlib.Path(folder), [], io.StringIO()
            path = root / FILE
            path.parent.mkdir(parents=True)

            def git(*arguments):
                subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@example.test", "-c", "commit.gpgsign=false", *arguments],
                               cwd=root, check=True, capture_output=True)
            git("init", "-q")
            path.write_text(SOURCE, encoding="utf-8")
            git("add", ".")
            git("commit", "-qm", "base")
            path.write_text(new_source, encoding="utf-8")

            def run_stryker(checkout, project, target, tests, _, mutate=None):
                at_base = checkout != root
                self.assertEqual(SOURCE if at_base else new_source, (checkout / FILE).read_text(encoding="utf-8"))
                calls.append(("base" if at_base else "now", target, tests, *([mutate] if mutate else [])))
                return reports[calls[-1][0]] if target == "Services.csproj" else {"files": {}}
            with mock.patch.object(changed_tests, "ROOT", root), mock.patch.object(changed_tests, "run_stryker", run_stryker), \
                    mock.patch.dict(os.environ, {"GITHUB_STEP_SUMMARY": ""}), contextlib.redirect_stdout(output):
                code = changed_tests.main(["HEAD", "UnitTests", *args])
            worktrees = subprocess.run(["git", "worktree", "list"], cwd=root, capture_output=True, text=True).stdout
            self.assertEqual(1, len(worktrees.splitlines()), "the worktree of the base commit is gone")
            return code, calls, output.getvalue()

    def test_a_dropped_assertion_is_reported_with_the_test_that_noticed_before(self):
        code, calls, output = self.run_main(SOURCE.replace("        Assert.Equal(1, visit.Audits);\n", ""), {
            "base": report(("Audit();", ";", "Killed", ["Close_Works"], ["Close_Works"])),
            "now": report(("Audit();", ";", "Survived", ["Close_Works"], []))})
        test = ["VisitTests.Close_Works"]
        self.assertEqual((0, [("base", "Services.csproj", test), ("now", "Services.csproj", test), ("base", "api.csproj", test),
                              ("now", "api.csproj", test)]), (code, calls))
        self.assertIn("| `Services/S.cs:3` | `Audit();` | `;` | `VisitTests.Close_Works` |", output)
        self.assertIn("**Caught nothing (1)**\n\n- `VisitTests.Close_Works`", output)

    def test_a_new_test_needs_no_run_of_the_base_and_one_that_runs_nothing_is_named(self):
        added = SOURCE.replace("    // a comment\n", "    [Fact]\n    public void New_Works()\n    {\n        Assert.Null(null);\n    }\n\n")
        code, calls, output = self.run_main(added, {"now": report(("Audit();", ";", "Survived", ["Other"], []))})
        self.assertEqual((0, ["now", "now"]), (code, [c[0] for c in calls]))
        self.assertIn("**Ran no mutated code (1)**\n\n- `VisitTests.New_Works`", output)
        self.assertNotIn("still noticed.\n", output)

    def test_the_services_are_broken_for_changed_api_tests_only_and_then_only_where_they_noticed(self):
        added = SOURCE.replace("    // a comment\n", "    [Fact]\n    public void New_Works() => Assert.Null(null);\n\n")
        new, close = "VisitTests.New_Works", "VisitTests.Close_Works"
        noticed = report(("Audit();", ";", "Killed", ["Close_Works"], ["Close_Works"]), ("a > b", "a < b", "Survived", ["Close_Works"], []))
        unnoticed = report(("a > b", "a < b", "Survived", ["Close_Works"], []))
        with mock.patch.object(changed_tests, "TARGETS", {"UnitTests": changed_tests.TARGETS["ApiTests"]}), \
                mock.patch.object(changed_tests, "ONLY_CHANGED", {("UnitTests", "Services.csproj")}), \
                mock.patch.object(changed_tests, "noticed_places", lambda r: ["place"] if r is noticed else []):
            self.assertEqual([("now", "api.csproj", [new])], self.run_main(added, {})[1])
            changed = added.replace("Audits);", "Audit);")
            api = [("base", "api.csproj", [close]), ("now", "api.csproj", [new, close])]
            self.assertEqual([("base", "Services.csproj", [close]), ("now", "Services.csproj", [close], ["place"]), *api],
                             self.run_main(changed, {"base": noticed, "now": noticed})[1])
            self.assertEqual([("base", "Services.csproj", [close]), *api], self.run_main(changed, {"base": unnoticed})[1])
        self.assertEqual({("ApiTests", "Services.csproj")}, changed_tests.ONLY_CHANGED)

    def test_the_places_are_the_characters_of_the_noticed_breaks_or_the_whole_changed_file(self):
        found = report(("Audit();", ";", "Killed", ["C"], ["C"]), ("a > b", "a < b", "Survived", ["C"], []))
        with tempfile.TemporaryDirectory() as folder, mock.patch.object(changed_tests, "ROOT", pathlib.Path(folder)):
            path = pathlib.Path(folder) / "backend/Services/S.cs"
            path.parent.mkdir(parents=True)
            self.assertEqual([], changed_tests.noticed_places(found), "a deleted file has nothing left to break")
            path.write_text(CODE, encoding="utf-8", newline="")
            start = CODE.index("Audit();")
            self.assertEqual([f"**/S.cs{{{start}..{start + 8}}}"], changed_tests.noticed_places(found))
            path.write_text(CODE + "\n", encoding="utf-8", newline="")
            self.assertEqual(["**/S.cs"], changed_tests.noticed_places(found))

    def test_no_test_to_check_runs_nothing_and_says_so(self):
        for source in (SOURCE.replace("// a comment", "// b"), SOURCE.replace("Check(), ", "Check2(), ")):
            code, calls, output = self.run_main(source, {})
            self.assertEqual((0, []), (code, calls))
            self.assertIn("Not applicable: no test to check was added or changed.", output)
        self.assertIn("**Property tests, not checked (1)**\n\n- `VisitTests.Any_Works`", output)

    def test_an_unknown_base_or_a_run_without_a_report_is_an_error_never_a_pass(self):
        with self.assertRaisesRegex(SystemExit, "nothing was checked"):
            changed_tests.main(["0" * 40, "UnitTests"])
        self.assertEqual(2, self.quiet(["HEAD", "Other"]))
        with tempfile.TemporaryDirectory() as folder:
            failed = subprocess.CompletedProcess([], 0, stdout="No project found")
            with mock.patch.object(subprocess, "run", return_value=failed), contextlib.redirect_stdout(io.StringIO()), \
                    self.assertRaisesRegex(SystemExit, "could not judge Services.csproj with UnitTests"):
                changed_tests.run_stryker(pathlib.Path(folder), "UnitTests", "Services.csproj", ["A.B"], pathlib.Path(folder) / "out")

    def quiet(self, arguments):
        with contextlib.redirect_stdout(io.StringIO()):
            return changed_tests.main(arguments)


if __name__ == "__main__":
    unittest.main()
