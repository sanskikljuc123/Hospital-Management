"""Tests for scripts/check_pr_template.py (gate G8, the template part). Run: python3 -m unittest discover -s scripts/tests"""
import pathlib
import sys
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import check_pr_template  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parent.parent.parent
TEMPLATE = (ROOT / ".github" / "pull_request_template.md").read_text(encoding="utf-8")

FILLED = TEMPLATE.replace("**Risks this change touches** (IDs from docs/testing/RISK_REGISTER.md):",
                          "**Risks this change touches** (IDs from docs/testing/RISK_REGISTER.md): none, tooling only") \
    .replace("**Tests that prove them** (names):", "**Tests that prove them** (names): `test_check_pr_template`") \
    .replace("**Tests removed, skipped or loosened?** No / Yes — why:", "**Tests removed, skipped or loosened?** No") \
    .replace("**Risk set to `Covered`?** No / Yes — **red evidence** for each:", "**Risk set to `Covered`?** No")


class TemplateTests(unittest.TestCase):
    def test_the_template_as_it_is_fails_on_every_question(self):
        self.assertEqual(check_pr_template.check(TEMPLATE), [
            "'Risks this change touches' is not answered",
            "'Tests that prove them' is not answered",
            "'Tests removed, skipped or loosened?' is not answered",
            "'Risk set to `Covered`?' is not answered",
        ])

    def test_a_filled_template_passes(self):
        self.assertEqual(check_pr_template.check(FILLED), [])

    def test_an_empty_description_names_every_missing_part(self):
        self.assertEqual(len(check_pr_template.check("")), len(check_pr_template.SECTIONS) + len(check_pr_template.ANSWERS))

    def test_a_missing_section_is_named(self):
        self.assertEqual(check_pr_template.check(FILLED.replace("## Security", "## Notes")),
                         ["the section '## Security' of the pull request template is missing"])

    def test_covered_needs_red_evidence(self):
        covered = FILLED.replace("**Risk set to `Covered`?** No", "**Risk set to `Covered`?** Yes, R-076")
        self.assertEqual(check_pr_template.check(covered), [
            "a risk is set to Covered without red evidence: link the GitHub Actions run, or paste the output in a "
            "fenced block, where its test failed before the change (QUALITY_GATES §2)"])
        with_run = covered.replace("Yes, R-076", "Yes, R-076: https://github.com/o/r/actions/runs/123 failed")
        self.assertEqual(check_pr_template.check(with_run), [])
        pasted = covered.replace("Yes, R-076", "Yes, R-076:\n  ```\n  Failed RecordTests\n  ```")
        self.assertEqual(check_pr_template.check(pasted), [])

    def test_any_answer_but_no_needs_red_evidence(self):
        for answer in ("R-076: yes", "R-076", "Covered: R-076"):
            body = FILLED.replace("**Risk set to `Covered`?** No", "**Risk set to `Covered`?** " + answer)
            self.assertEqual(len(check_pr_template.check(body)), 1, answer)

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
