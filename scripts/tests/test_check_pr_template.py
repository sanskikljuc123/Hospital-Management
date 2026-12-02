"""Tests for scripts/check_pr_template.py (gate G8, the template part). Run: python3 -I -m unittest discover -s scripts/tests

Risk: R-079, R-080, R-081

R-080: a pull request merges with required information missing, the documentation questions included. R-081: behaviour is settled without the product owner,
so the description names the accepted behaviour and the decisions still open. R-079: the report never shows an item
that was not checked as passed. Every expected message is written out here, never read from check_pr_template, so a
dropped item or a changed message fails a test (assertion rule 2).
"""
import os
import pathlib
import re
import subprocess
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import check_pr_template  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parent.parent.parent
SCRIPT = ROOT / "scripts" / "check_pr_template.py"
TEMPLATE = (ROOT / ".github" / "pull_request_template.md").read_text(encoding="utf-8")


def replaced(text, old, new):
    """One line replaced; fails when it is not there exactly once, so a reworded template is never a silent no-op."""
    assert text.count(old) == 1, f"not exactly once, align this test with the template: {old!r}"
    return text.replace(old, new)


SEARCHED = "Searched the owning document for an existing entry before adding one?"
DOC_LABELS = ("Documents updated", SEARCHED)

# label: (line as in the template, answered line).
LINES = {
    "In plain language": ("**In plain language**:", "**In plain language**: the template asks what was checked."),
    "Risks this change touches": ("**Risks this change touches** (IDs from docs/testing/RISK_REGISTER.md):",
                                  "**Risks this change touches** (IDs from docs/testing/RISK_REGISTER.md): R-080"),
    "Accepted behaviour": ("**Accepted behaviour** (risk and flow IDs):",
                           "**Accepted behaviour** (risk and flow IDs): R-080 as decided in Q-049"),
    "Flow scenarios": ("**Flow scenarios** (IDs from docs/testing/BUSINESS_FLOWS.md):",
                       "**Flow scenarios** (IDs from docs/testing/BUSINESS_FLOWS.md): Not applicable – tooling only"),
    "Tests that prove them": ("**Tests that prove them** (names):",
                              "**Tests that prove them** (names): `test_check_pr_template`"),
    "Tests removed, skipped or loosened?": ("**Tests removed, skipped or loosened?** No / Yes — why:",
                                            "**Tests removed, skipped or loosened?** No"),
    "Risk set to `Covered`?": ("**Risk set to `Covered`?** No / Yes — **red evidence** for each:",
                               "**Risk set to `Covered`?** No"),
    "Commands run, with their results": ("**Commands run, with their results**:",
                                         "**Commands run, with their results**: "
                                         "`python3 -I -m unittest discover -s scripts/tests`: OK"),
    "Not run, and why": ("**Not run, and why**:", "**Not run, and why**: None"),
    "Decisions still needed from a person": ("**Decisions still needed from a person**:",
                                             "**Decisions still needed from a person**: None"),
    "Known limitations": ("**Known limitations**:", "**Known limitations**: None"),
    "Documents updated": ("**Documents updated** (file and section):",
                          "**Documents updated** (file and section): docs/testing/QUALITY_GATES.md §1, G8"),
    SEARCHED: (f"**{SEARCHED}** No / Yes — where:", f"**{SEARCHED}** Yes — QUALITY_GATES §1, the G8 row"),
}
FILLED = TEMPLATE
for template_line, answered_line in LINES.values():
    FILLED = replaced(FILLED, template_line, answered_line)

NEW_LABELS = ("In plain language", "Accepted behaviour", "Flow scenarios", "Commands run, with their results",
              "Not run, and why", "Decisions still needed from a person", "Known limitations") + DOC_LABELS
NO_COMMAND = ("'Commands run, with their results' names no command: put each command in `backticks` or a fenced "
              "block, or link the GitHub Actions run")
NO_FILE_AND_SECTION = ("'Documents updated' names no file and section: write the path and the section, e.g. "
                       "\"docs/testing/RISK_REGISTER.md §4\", or answer \"Not applicable – <why>\"")
SEARCH_NOT_CONFIRMED = (f"'{SEARCHED}' is not Yes: search the document that owns the topic and update its existing "
                        "entry before adding one (README, Making a change), or answer \"Not applicable – <why>\"")
RED_EVIDENCE_MISSING = ("a risk is set to Covered without red evidence: link the GitHub Actions run, or paste the "
                        "output in a fenced block, where its test failed before the change (QUALITY_GATES §2)")
NEXT_STEP = "Next step: edit the pull request description; this check runs again on every edit."
REPORT_ITEM = re.compile(r"^- (?P<item>.+?): (?P<status>passed|failed|not applicable|not checked)(?::|$)", re.M)
MERGE_CLAIM = re.compile(r"(?i)\brequired\b|\bblocks? the merge\b|\bmust pass\b")
ALL_PASSED = [
    ("## What and why", "passed"), ("## Risks and tests", "passed"), ("## Validation", "passed"),
    ("## Open decisions and known limitations", "passed"), ("## Security", "passed"), ("## Documentation", "passed"),
    ("In plain language", "passed"), ("Risks this change touches", "passed"), ("Accepted behaviour", "passed"),
    ("Flow scenarios", "passed"), ("Tests that prove them", "passed"), ("Tests removed, skipped or loosened?", "passed"),
    ("Risk set to `Covered`?", "passed"), ("Commands run, with their results", "passed"), ("Not run, and why", "passed"),
    ("Decisions still needed from a person", "passed"), ("Known limitations", "passed"),
    ("Documents updated", "passed"), (SEARCHED, "passed"),
    ("Red evidence for `Covered`", "not applicable"),
]


def not_applicable_without_reason(label):
    return f"'{label}' says Not applicable without a reason: answer \"Not applicable – <why>\""


def none_refused(label):
    return (f"'{label}' says None, which answers only 'Not run, and why', 'Decisions still needed from a person' and "
            "'Known limitations': name what applies, or answer \"Not applicable – <why>\"")


def answered(label, text):
    """FILLED with the answer to one question replaced by text."""
    return replaced(FILLED, LINES[label][1], f"**{label}**: {text}")


def statuses(report):
    """Every item line of the report, in order, duplicates kept."""
    return [(m["item"], m["status"]) for m in REPORT_ITEM.finditer(report)]


def with_status(item, status):
    return [(name, status if name == item else old) for name, old in ALL_PASSED]


def run_main(body):
    return subprocess.run([sys.executable, "-I", "-X", "utf8", str(SCRIPT)], env=dict(os.environ, PR_BODY=body),
                          capture_output=True, encoding="utf-8", timeout=60)


class TemplateTests(unittest.TestCase):
    def test_check_template_as_is_names_every_unanswered_item(self):
        self.assertEqual(check_pr_template.check(TEMPLATE), [
            "'In plain language' is not answered",
            "'Risks this change touches' is not answered",
            "'Accepted behaviour' is not answered",
            "'Flow scenarios' is not answered",
            "'Tests that prove them' is not answered",
            "'Tests removed, skipped or loosened?' is not answered",
            "'Risk set to `Covered`?' is not answered",
            "'Commands run, with their results' is not answered",
            "'Not run, and why' is not answered",
            "'Decisions still needed from a person' is not answered",
            "'Known limitations' is not answered",
            "'Documents updated' is not answered",
            f"'{SEARCHED}' is not answered",
        ])

    def test_check_empty_description_names_every_section_and_question(self):
        self.assertEqual(check_pr_template.check(""), [
            "the section '## What and why' of the pull request template is missing",
            "the section '## Risks and tests' of the pull request template is missing",
            "the section '## Validation' of the pull request template is missing",
            "the section '## Open decisions and known limitations' of the pull request template is missing",
            "the section '## Security' of the pull request template is missing",
            "the section '## Documentation' of the pull request template is missing",
            "the question 'In plain language' of the template is missing",
            "the question 'Risks this change touches' of the template is missing",
            "the question 'Accepted behaviour' of the template is missing",
            "the question 'Flow scenarios' of the template is missing",
            "the question 'Tests that prove them' of the template is missing",
            "the question 'Tests removed, skipped or loosened?' of the template is missing",
            "the question 'Risk set to `Covered`?' of the template is missing",
            "the question 'Commands run, with their results' of the template is missing",
            "the question 'Not run, and why' of the template is missing",
            "the question 'Decisions still needed from a person' of the template is missing",
            "the question 'Known limitations' of the template is missing",
            "the question 'Documents updated' of the template is missing",
            f"the question '{SEARCHED}' of the template is missing",
        ])

    def test_a_filled_template_passes(self):
        self.assertEqual(check_pr_template.check(FILLED), [])

    def test_check_new_section_missing_is_named(self):
        for section in ("## What and why", "## Validation", "## Open decisions and known limitations"):
            with self.subTest(section):
                body = replaced(FILLED, section + "\n", "## Notes\n")
                self.assertEqual(check_pr_template.check(body),
                                 [f"the section '{section}' of the pull request template is missing"])

    def test_check_new_question_left_empty_is_named(self):
        for label in NEW_LABELS:
            with self.subTest(label):
                template_line, answered_line = LINES[label]
                self.assertEqual(check_pr_template.check(replaced(FILLED, answered_line, template_line)),
                                 [f"'{label}' is not answered"])

    def test_check_new_question_removed_is_named(self):
        for label in NEW_LABELS:
            with self.subTest(label):
                body = replaced(FILLED, "- " + LINES[label][1] + "\n", "")
                self.assertEqual(check_pr_template.check(body), [f"the question '{label}' of the template is missing"])

    def test_check_not_applicable_without_reason_is_not_an_answer(self):
        for answer in ("Not applicable", "Not applicable.", "Not applicable –", "not applicable", "N/A", "N/A:",
                       "Not applicable because tooling only"):
            with self.subTest(answer):
                self.assertEqual(check_pr_template.check(answered("Flow scenarios", answer)),
                                 [not_applicable_without_reason("Flow scenarios")])

    def test_check_not_applicable_without_reason_is_refused_on_every_question(self):
        # Covered and Commands run have rules of their own (the tests below).
        for label in ("In plain language", "Risks this change touches", "Accepted behaviour", "Flow scenarios",
                      "Tests that prove them", "Tests removed, skipped or loosened?", "Not run, and why",
                      "Decisions still needed from a person", "Known limitations") + DOC_LABELS:
            with self.subTest(label):
                self.assertEqual(check_pr_template.check(answered(label, "Not applicable")),
                                 [not_applicable_without_reason(label)])

    def test_check_not_applicable_with_reason_answers(self):
        for answer in ("Not applicable – tooling only", "Not applicable - tooling only", "Not applicable: tooling only",
                       "Not applicable — tooling only", "N/A – tooling only", "n/a: tooling only"):
            with self.subTest(answer):
                self.assertEqual(check_pr_template.check(answered("Tests that prove them", answer)), [])

    def test_check_none_is_refused_outside_the_three_questions_that_allow_it(self):
        for label in ("In plain language", "Risks this change touches", "Accepted behaviour", "Flow scenarios",
                      "Tests that prove them", "Tests removed, skipped or loosened?") + DOC_LABELS:
            for answer in ("None", "none", "None.", "*None*", "**None**", "`None`", "_None_"):
                with self.subTest(label=label, answer=answer):
                    self.assertEqual(check_pr_template.check(answered(label, answer)), [none_refused(label)])

    def test_report_none_refused_is_a_failed_line(self):
        body = answered("Tests that prove them", "None")
        report = check_pr_template.report(check_pr_template.check(body), body)
        self.assertEqual(statuses(report), with_status("Tests that prove them", "failed"))
        self.assertIn("- Tests that prove them: failed: " + none_refused("Tests that prove them"), report.splitlines())

    def test_check_none_answers_not_run_decisions_and_known_limitations(self):
        for label in ("Not run, and why", "Decisions still needed from a person", "Known limitations"):
            with self.subTest(label):
                self.assertEqual(LINES[label][1], f"**{label}**: None")  # precondition: FILLED answers it "None"
                self.assertEqual(check_pr_template.check(answered(label, "None.")), [])
        # positive control for "None" being read at all: the refusal test above

    def test_check_none_in_a_sentence_is_an_answer(self):
        body = answered("Risks this change touches", "None of the register's risks; tooling only, see R-080")
        self.assertEqual(check_pr_template.check(body), [])

    def test_check_none_on_commands_run_and_covered_keeps_their_own_rules(self):
        self.assertEqual(check_pr_template.check(answered("Commands run, with their results", "None")), [NO_COMMAND])
        self.assertEqual(check_pr_template.check(answered("Risk set to `Covered`?", "None")), [RED_EVIDENCE_MISSING])

    # Documentation (README, Making a change): the file and section updated, and the search for an existing entry.

    def test_check_documents_updated_without_file_and_section_fails(self):
        for answer in ("updated the docs", "README", "README.md", "docs/testing/README.md", "section Gates",
                       "QUALITY_GATES §1", "→ Making a change", "e.g. section 4"):
            with self.subTest(answer):
                self.assertEqual(check_pr_template.check(answered("Documents updated", answer)), [NO_FILE_AND_SECTION])

    def test_check_documents_updated_with_file_and_section_passes(self):
        for answer in ("docs/testing/RISK_REGISTER.md §4, Q-049", "docs/testing/README.md#making-a-change",
                       "docs/testing/README.md → Making a change", "`contracts/openapi.json` -> /api/patients",
                       "ARCHITECTURE.md, section 11", "docs/API_ENDPOINTS.md Patients section"):
            with self.subTest(answer):
                self.assertEqual(check_pr_template.check(answered("Documents updated", answer)), [])

    def test_check_documents_updated_not_applicable_with_reason_passes(self):
        self.assertEqual(check_pr_template.check(answered("Documents updated", "Not applicable – test-only change")), [])

    def test_check_search_not_confirmed_fails(self):
        for answer in ("No", "no – there was no time", "Not yet", "Will do", "docs/testing/README.md §1"):
            with self.subTest(answer):
                self.assertEqual(check_pr_template.check(answered(SEARCHED, answer)), [SEARCH_NOT_CONFIRMED])

    def test_check_search_confirmed_or_not_applicable_passes(self):
        for answer in ("Yes", "yes", "**Yes**", "Yes — RISK_REGISTER §4 had no entry, added Q-050",
                       "Not applicable – no document changed"):
            with self.subTest(answer):
                self.assertEqual(check_pr_template.check(answered(SEARCHED, answer)), [])

    def test_check_documentation_answer_inside_html_comment_does_not_answer(self):
        body = answered("Documents updated", "<!-- docs/testing/README.md §1 -->")
        self.assertEqual(check_pr_template.check(body), ["'Documents updated' is not answered"])

    def test_report_documentation_failures_are_failed_lines(self):
        body = replaced(answered("Documents updated", "the README"), LINES[SEARCHED][1], f"**{SEARCHED}** No")
        report = check_pr_template.report(check_pr_template.check(body), body)
        self.assertEqual(report.splitlines()[0], "### Pull request template (G8): failed")
        self.assertEqual(statuses(report), [(name, "failed" if name in DOC_LABELS else old) for name, old in ALL_PASSED])
        self.assertIn("- Documents updated: failed: " + NO_FILE_AND_SECTION, report.splitlines())
        self.assertIn(f"- {SEARCHED}: failed: " + SEARCH_NOT_CONFIRMED, report.splitlines())
        self.assertEqual([line for line in report.splitlines() if line.startswith("Next step:")], [NEXT_STEP])

    def test_check_covered_not_applicable_needs_red_evidence(self):
        self.assertEqual(check_pr_template.check(answered("Risk set to `Covered`?", "Not applicable – tooling only")),
                         [RED_EVIDENCE_MISSING])

    def test_check_commands_run_without_command_or_run_link_fails(self):
        for answer in ("ran every test, all green", "``: green", "https://github.com/o/r/pull/80",
                       "https://github.com/o/r/actions/runs/ green", "Not applicable – docs only", "Not applicable",
                       "Not applicable – see `verify.sh`", "N/A: `verify.sh` not needed"):
            with self.subTest(answer):
                self.assertEqual(check_pr_template.check(answered("Commands run, with their results", answer)),
                                 [NO_COMMAND])

    def test_check_commands_run_with_command_block_or_run_link_passes(self):
        for answer in ("`dotnet test backend/tests/HospitalManagement.UnitTests`: 212 passed",
                       "\n  ```\n  python3 -I -m unittest discover -s scripts/tests\n  OK\n  ```",
                       "https://github.com/o/r/actions/runs/123 green"):
            with self.subTest(answer):
                self.assertEqual(check_pr_template.check(answered("Commands run, with their results", answer)), [])

    def test_check_not_run_with_a_check_and_its_reason_passes(self):
        body = answered("Not run, and why", "E2E (G7): Docker not running here; it runs on the pull request")
        self.assertEqual(check_pr_template.check(body), [])

    def test_check_command_inside_html_comment_does_not_answer(self):
        self.assertEqual(check_pr_template.check(answered("Commands run, with their results", "<!-- `python3 x.py` -->")),
                         ["'Commands run, with their results' is not answered"])

    def test_report_filled_description_marks_every_item_passed_and_red_evidence_not_applicable(self):
        report = check_pr_template.report(check_pr_template.check(FILLED), FILLED)
        self.assertEqual(report.splitlines()[0], "### Pull request template (G8): passed")
        self.assertEqual(statuses(report), ALL_PASSED)
        self.assertIn("- Red evidence for `Covered`: not applicable: no risk is set to Covered", report.splitlines())
        self.assertNotIn("Next step:", report)  # positive control: test_report_failing_item_is_failed_with_one_next_step

    def test_report_failing_item_is_failed_with_one_next_step(self):
        body = answered("Commands run, with their results", "ran every test, all green")
        report = check_pr_template.report(check_pr_template.check(body), body)
        self.assertEqual(report.splitlines()[0], "### Pull request template (G8): failed")
        self.assertEqual(statuses(report), with_status("Commands run, with their results", "failed"))
        self.assertIn("- Commands run, with their results: failed: " + NO_COMMAND, report.splitlines())
        self.assertEqual([line for line in report.splitlines() if line.startswith("Next step:")], [NEXT_STEP])

    def test_report_missing_section_is_failed(self):
        body = replaced(FILLED, "## Validation\n", "## Notes\n")
        report = check_pr_template.report(check_pr_template.check(body), body)
        self.assertEqual(statuses(report), with_status("## Validation", "failed"))

    def test_report_red_evidence_failed_without_evidence_passed_with_run_link(self):
        claimed = answered("Risk set to `Covered`?", "Yes, R-076")
        with_run = claimed.replace("Yes, R-076", "Yes, R-076: https://github.com/o/r/actions/runs/123 failed")
        for body, expected in ((claimed, "failed"), (with_run, "passed")):
            with self.subTest(expected):
                result = statuses(check_pr_template.report(check_pr_template.check(body), body))
                self.assertEqual(result, with_status("Red evidence for `Covered`", expected))

    def test_report_red_evidence_not_checked_when_covered_is_not_answered(self):
        body = replaced(FILLED, LINES["Risk set to `Covered`?"][1], LINES["Risk set to `Covered`?"][0])
        report = check_pr_template.report(check_pr_template.check(body), body)
        self.assertIn("- Red evidence for `Covered`: not checked: the `Covered` question is not answered",
                      report.splitlines())
        self.assertNotIn("- Red evidence for `Covered`: passed", report)

    def test_report_never_calls_the_check_merge_required(self):
        self.assertRegex("This check is required before merging.", MERGE_CLAIM)  # the pattern finds such a claim
        for body in (FILLED, answered("Commands run, with their results", "ran every test"), TEMPLATE, ""):
            with self.subTest(body[:20]):
                self.assertNotRegex(check_pr_template.report(check_pr_template.check(body), body), MERGE_CLAIM)

    def test_main_template_as_is_exits_1_with_report_and_next_step(self):
        result = run_main(TEMPLATE)
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertEqual(result.stdout.splitlines()[0], "### Pull request template (G8): failed")
        self.assertEqual(result.stdout.splitlines().count(NEXT_STEP), 1)

    def test_main_filled_description_exits_0_without_next_step(self):
        result = run_main(FILLED)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.splitlines()[0], "### Pull request template (G8): passed")
        self.assertNotIn("Next step:", result.stdout)  # positive control: the test above

    # The rules from before the plain-language questions (red evidence, comments, label forms, line endings).

    def test_a_missing_section_is_named(self):
        self.assertEqual(check_pr_template.check(FILLED.replace("## Security", "## Notes")),
                         ["the section '## Security' of the pull request template is missing"])

    def test_covered_needs_red_evidence(self):
        covered = answered("Risk set to `Covered`?", "Yes, R-076")
        self.assertEqual(check_pr_template.check(covered), [RED_EVIDENCE_MISSING])
        with_run = covered.replace("Yes, R-076", "Yes, R-076: https://github.com/o/r/actions/runs/123 failed")
        self.assertEqual(check_pr_template.check(with_run), [])
        pasted = covered.replace("Yes, R-076", "Yes, R-076:\n  ```\n  Failed RecordTests\n  ```")
        self.assertEqual(check_pr_template.check(pasted), [])

    def test_any_answer_but_no_needs_red_evidence(self):
        for answer in ("R-076: yes", "R-076", "Covered: R-076"):
            with self.subTest(answer):
                self.assertEqual(check_pr_template.check(answered("Risk set to `Covered`?", answer)),
                                 [RED_EVIDENCE_MISSING])

    def test_an_unclosed_comment_hides_the_answers_after_it(self):
        hidden = FILLED.replace("## Risks and tests", "<!-- notes\n## Risks and tests")
        self.assertIn("the section '## Risks and tests' of the pull request template is missing",
                      check_pr_template.check(hidden))

    def test_text_inside_html_comments_does_not_answer(self):
        hidden = FILLED.replace("**Tests removed, skipped or loosened?** No",
                                "**Tests removed, skipped or loosened?** <!-- No -->")
        self.assertEqual(check_pr_template.check(hidden), ["'Tests removed, skipped or loosened?' is not answered"])

    def test_the_colon_may_be_inside_the_bold_label(self):
        inside = FILLED.replace("**Tests removed, skipped or loosened?** No", "**Tests removed, skipped or loosened?:** No")
        self.assertEqual(check_pr_template.check(inside), [])

    def test_windows_line_endings_are_read(self):
        self.assertEqual(check_pr_template.check(FILLED.replace("\n", "\r\n")), [])


if __name__ == "__main__":
    unittest.main()
