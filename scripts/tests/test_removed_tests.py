"""Tests for scripts/removed_tests.py: the job summary lists every removed test and every test with fewer cases, a moved
test is not listed, and a comparison that could not run never reads "No test removed" (QUALITY_GATES §2, G8).
Run: python3 -I -m unittest discover -s scripts/tests

Risk: R-080, R-079
"""
import pathlib
import subprocess
import sys
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import removed_tests  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parents[2]
CS = "backend/tests/HospitalManagement.UnitTests/BookingTests.cs"
CS_OTHER = "backend/tests/HospitalManagement.UnitTests/Booking/MovedTests.cs"
FEATURE = "e2e/HospitalManagement.E2E/Features/Booking.feature"
COMPONENT = "frontend-web/src/pages/Appointment/appointments.test.tsx"
COMPONENT_OTHER = "frontend-web/src/pages/Appointment/booking.test.tsx"

CS_BASE = """namespace X;

public sealed class BookingTests
{
    [Fact]
    [Trait("Risk", "R-062")]
    public async Task Book_Twice_SendsOnePost() { }

    [Theory]
    [Trait("Risk", "R-063")]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Rejects_past_date(int days) { }

    // [Fact]
    public void NotATest() { }

    [Fact(Skip = "Known gap R-054")]
    public void Known_gap_is_still_a_test() { }
}
"""
FEATURE_BASE = """@R-001
Feature: Booking

  Scenario: Patient books a visit
    Given a patient

  Scenario Outline: Doctor sees <count> visits
    Given <count> visits

    Examples:
      | count |
      | 1     |
      | 2     |

    Examples: more
      | count |
      | 3     |
"""
COMPONENT_BASE = """import { it, test } from "vitest";
const regex = /`not a template/;
describe("@R-064 Appointments", () => {
  it("@R-064 ListPending shows loading", () => {});
  test.skip('@R-065 Skipped is still a test #12', () => {});
  it.each([
    { days: 0 },
    { days: 1 },
  ])("@R-066 Rejects $days", () => {});
  test.each`
    a    | b
    ${1} | ${2}
    ${3} | ${4}
  `("@R-067 Table $a", () => {});
  const values = [1, 2, 3];
  it.each(values)("@R-068 Named table %s", () => {});
  /* it("@R-069 inside a comment", () => {}); */
  expect(/^x$/.test("x")).toBe(true);
});
"""
BASE = {CS: CS_BASE, FEATURE: FEATURE_BASE, COMPONENT: COMPONENT_BASE}
NO_CHANGE = removed_tests.render(*removed_tests.compare(BASE, BASE))


def summary(head, base=BASE):
    return removed_tests.render(*removed_tests.compare(base, head))


class ParserTests(unittest.TestCase):
    def test_csharp_tests_and_their_inline_data_rows(self):
        self.assertEqual(removed_tests.csharp_tests(CS_BASE), [
            ("BookingTests.Book_Twice_SendsOnePost", 1),
            ("BookingTests.Rejects_past_date", 3),
            ("BookingTests.Known_gap_is_still_a_test", 1),
        ])

    def test_gherkin_scenarios_and_examples_rows_without_headers(self):
        self.assertEqual(removed_tests.gherkin_tests(FEATURE_BASE), [
            ("Booking › Patient books a visit", 1),
            ("Booking › Doctor sees <count> visits", 3),
        ])

    def test_component_titles_modifiers_and_each_tables(self):
        self.assertEqual(removed_tests.component_tests(COMPONENT_BASE), [
            ("@R-064 ListPending shows loading", 1),
            ("@R-065 Skipped is still a test #12", 1),
            ("@R-066 Rejects $days", 2),
            ("@R-067 Table $a", 2),
            ("@R-068 Named table %s", 3),
        ])

    def test_typed_each_and_skip_if_are_read(self):
        text = ('it.each<{ phone: string; ok: (a: number) => boolean }>([\n  { phone: "1" },\n  { phone: "2" },\n'
                '  { phone: "3" },\n])("@R-001 Phone $phone", () => {});\n'
                'it.skipIf(process.env.CI)("@R-002 Local only", () => {});\n')
        self.assertEqual(removed_tests.component_tests(text), [("@R-001 Phone $phone", 3), ("@R-002 Local only", 1)])

    def test_the_word_class_in_a_string_or_comment_does_not_rename_the_tests(self):
        text = ('public sealed class RealTests\n{\n    // a class Foo here\n    private const string S = "class Bar";\n'
                '    [Fact]\n    public void Works() { }\n}\n')
        self.assertEqual(removed_tests.csharp_tests(text), [("RealTests.Works", 1)])

    def test_out_of_scope_files_are_not_read(self):
        self.assertEqual([removed_tests.kind_of(path) for path in (
            CS, "e2e/HospitalManagement.E2E/Steps/BookingSteps.cs", FEATURE, COMPONENT, "frontend-web/src/a.test.ts",
            "scripts/tests/test_red_evidence.py", ".claude/hooks/secret-files.test.mjs", "backend/api/BookingTests.cs",
            "frontend-web/src/pages/Appointment/appointments.tsx",
        )], ["C#", "C#", "Gherkin", "Component", "Component", None, None, None, None])


class SummaryTests(unittest.TestCase):
    def test_nothing_removed_says_so_with_the_counts(self):
        self.assertEqual(NO_CHANGE, "\n".join([
            "### Tests removed in this pull request", "",
            "| Kind | Tests before | Tests after | Cases before | Cases after |", "|---|---|---|---|---|",
            "| C# | 3 | 3 | 5 | 5 |", "| Gherkin | 2 | 2 | 4 | 4 |", "| Component | 5 | 5 | 9 | 9 |", "",
            "No test removed and no test lost a case: every C# test, Gherkin scenario and component test of the base "
            "commit still exists with at least as many cases.",
        ]))

    def test_removed_test_of_each_kind_is_listed_with_counts(self):
        head = {
            CS: CS_BASE.replace("public async Task Book_Twice_SendsOnePost() { }", "").replace(
                "    [Fact]\n    [Trait(\"Risk\", \"R-062\")]\n\n", ""),
            FEATURE: FEATURE_BASE.replace("  Scenario: Patient books a visit\n    Given a patient\n", ""),
            COMPONENT: COMPONENT_BASE.replace('  it("@R-064 ListPending shows loading", () => {});\n', ""),
        }
        self.assertEqual(summary(head), "\n".join([
            "### Tests removed in this pull request", "",
            "| Kind | Tests before | Tests after | Cases before | Cases after |", "|---|---|---|---|---|",
            "| C# | 3 | 2 | 5 | 4 |", "| Gherkin | 2 | 1 | 4 | 3 |", "| Component | 5 | 4 | 9 | 8 |", "",
            "The person who merges checks that each one is meant (the PR template's \"removed, skipped or loosened?\"). "
            "A moved test is not listed.", "",
            "| Kind | Removed test |", "|---|---|",
            "| C# | BookingTests.Book_Twice_SendsOnePost |",
            "| Gherkin | Booking › Patient books a visit |",
            "| Component | @R-064 ListPending shows loading |",
        ]))

    def test_moved_test_is_not_removed(self):
        moved_out = '  it("@R-064 ListPending shows loading", () => {});\n'
        head = {CS: CS_BASE, FEATURE: FEATURE_BASE, COMPONENT: COMPONENT_BASE.replace(moved_out, ""),
                COMPONENT_OTHER: moved_out}
        self.assertEqual(summary(head), NO_CHANGE)

    def test_renamed_test_shows_removed_and_added(self):
        head = {**BASE, CS: CS_BASE.replace("Book_Twice_SendsOnePost", "Book_Twice_SendsSinglePost")}
        text = summary(head)
        self.assertIn("| C# | BookingTests.Book_Twice_SendsOnePost |", text)
        self.assertIn("Tests this pull request adds (a removed test may have been renamed to one of these):", text)
        self.assertIn("| C# | BookingTests.Book_Twice_SendsSinglePost |", text)

    def test_inline_data_drop_is_listed_as_cases_before_and_after(self):
        head = {**BASE, CS: CS_BASE.replace("    [InlineData(2)]\n", "")}
        self.assertEqual(summary(head).split("\n")[-3:], [
            "| Kind | Test with fewer cases | Cases before | Cases after |", "|---|---|---|---|",
            "| C# | BookingTests.Rejects_past_date | 3 | 2 |",
        ])

    def test_same_or_more_rows_or_reordered_rows_are_not_listed(self):
        for head_text in (CS_BASE.replace("[InlineData(0)]\n    [InlineData(1)]", "[InlineData(1)]\n    [InlineData(0)]"),
                          CS_BASE.replace("[InlineData(2)]", "[InlineData(2)]\n    [InlineData(3)]")):
            with self.subTest(head=head_text):
                text = summary({**BASE, CS: head_text})
                self.assertEqual(text.split("\n")[-1], NO_CHANGE.split("\n")[-1])
                self.assertNotIn("fewer cases", text)

    def test_examples_and_each_row_drops_are_listed(self):
        head = {**BASE, FEATURE: FEATURE_BASE.replace("      | 2     |\n", ""),
                COMPONENT: COMPONENT_BASE.replace("    { days: 1 },\n", "").replace("    ${3} | ${4}\n", "")}
        self.assertEqual(summary(head).split("\n")[-5:], [
            "| Kind | Test with fewer cases | Cases before | Cases after |", "|---|---|---|---|",
            "| Gherkin | Booking › Doctor sees <count> visits | 3 | 2 |",
            "| Component | @R-066 Rejects $days | 2 | 1 |",
            "| Component | @R-067 Table $a | 2 | 1 |",
        ])

    def test_one_copy_of_a_duplicate_name_removed_shows_as_fewer_cases(self):
        # Rows are summed over every file holding the name, so removing one copy is listed as a case lost.
        copy = '  it("@R-064 ListPending shows loading", () => {});\n'
        text = summary(BASE, base={**BASE, COMPONENT_OTHER: copy})
        self.assertEqual(text.split("\n")[-3:], [
            "| Kind | Test with fewer cases | Cases before | Cases after |", "|---|---|---|---|",
            "| Component | @R-064 ListPending shows loading | 2 | 1 |",
        ])
        self.assertNotIn("Removed test", text, "the name still exists, so it is not listed as removed")

    def test_a_pipe_in_a_name_does_not_break_the_table(self):
        head = {**BASE, COMPONENT: COMPONENT_BASE.replace("ListPending shows loading", "a | b")}
        self.assertIn("| Component | @R-064 a \\| b |", summary(head))


class MainTests(unittest.TestCase):
    def run_main(self, base):
        result = subprocess.run([sys.executable, "-I", str(ROOT / "scripts" / "removed_tests.py"), base],
                                capture_output=True, text=True, encoding="utf-8")
        return result.returncode, result.stdout

    def test_unknown_base_says_could_not_compare_and_exits_0(self):
        code, output = self.run_main("0000000000000000000000000000000000000000")
        self.assertEqual(code, 0)
        self.assertTrue(output.startswith("### Tests removed in this pull request\n\nCould not compare with "
                                          "`0000000000000000000000000000000000000000`, so removed tests could not be "
                                          "listed: git ls-tree failed:"), output)
        self.assertNotIn("No test removed", output)

    def test_undecodable_file_says_could_not_compare(self):
        with mock.patch.object(removed_tests, "base_files", side_effect=UnicodeDecodeError("utf-8", b"\xff", 0, 1, "x")), \
                mock.patch.object(sys, "argv", ["removed_tests.py", "HEAD"]), \
                mock.patch("builtins.print") as printed:
            self.assertEqual(removed_tests.main(), 0)
        text = "\n".join(str(call.args[0]) for call in printed.call_args_list if call.args)
        self.assertIn("Could not compare with `HEAD`", text)
        self.assertNotIn("No test removed", text)

    def test_head_compared_with_itself_removes_nothing(self):
        # Positive control for the two tests above: a readable base gives the normal summary.
        code, output = self.run_main("HEAD")
        self.assertEqual(code, 0)
        self.assertIn("| Kind | Tests before | Tests after | Cases before | Cases after |", output)
        self.assertNotIn("Could not compare", output)

    def test_ci_runs_it_on_every_pull_request_without_failing(self):
        ci = (ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
        step = ci.split("      - name: Tests removed in this pull request\n", 1)[1].split("\n\n", 1)[0]
        self.assertEqual(step.splitlines(), [
            "        if: always() && github.event_name == 'pull_request'",
            "        env:",
            "          BASE_SHA: ${{ github.event.pull_request.base.sha }}",
            '        run: python3 -I scripts/removed_tests.py "$BASE_SHA" >> "$GITHUB_STEP_SUMMARY"',
        ])


if __name__ == "__main__":
    unittest.main()
