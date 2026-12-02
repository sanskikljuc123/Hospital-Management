"""The PR template workflow puts the check's report in the job summary and keeps its exit code, still skips
Dependabot, and passes the description only through the environment. Run: python3 -I -m unittest discover -s scripts/tests

Risk: R-079, R-080

The step also lists the files the pull request changes (git diff, stubbed here) for the documents check.

The step's script is taken from .github/workflows/pr-template.yml and run with `bash -e`, as GitHub runs it, with the
real check script and stub commands (bash_support.py).
"""
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from bash_support import ROOT, make_stubs, run_bash, step_script, write  # noqa: E402
from test_check_pr_template import FILLED, TEMPLATE  # noqa: E402  (strings only; its test class runs once, in its file)

TEXT = (ROOT / ".github" / "workflows" / "pr-template.yml").read_text(encoding="utf-8")
STEP = "- name: The template's test questions are answered (G8)"


def run_check_step(body, changed="docs/testing/QUALITY_GATES.md\n", **env):
    """The step, with `changed` as what the stubbed `git diff` prints."""
    with tempfile.TemporaryDirectory() as folder:
        make_stubs(folder, real_python=True)
        script = write(pathlib.Path(folder) / "step.sh", step_script(TEXT, STEP))
        return run_bash(["-e", script.as_posix()], folder, ROOT, PR_BODY=body, RUNNER_TEMP=folder,
                        STUB_CHANGED=changed, **env)


class PrTemplateWorkflowTests(unittest.TestCase):
    def test_job_dependabot_pull_requests_are_still_skipped(self):
        self.assertIn("    name: Pull request template (G8)\n"
                      "    if: github.event.pull_request.user.login != 'dependabot[bot]'\n", TEXT)

    def test_step_description_reaches_the_script_only_through_env(self):
        script = step_script(TEXT, STEP)
        self.assertIn("python3 -I scripts/check_pr_template.py", script)  # positive control: the right script
        self.assertIn("          PR_BODY: ${{ github.event.pull_request.body }}\n", TEXT)
        self.assertNotIn("${{", script)

    def test_step_checkout_keeps_the_parent_the_diff_needs(self):
        self.assertIn("          persist-credentials: false\n          fetch-depth: 2", TEXT)

    def test_step_lists_the_changed_files_and_holds_the_documents_against_them(self):
        run = run_check_step(FILLED)
        self.assertEqual(run.code, 0, run.stderr)
        self.assertIn("git diff --name-only HEAD^1 HEAD", run.calls)
        self.assertIn("- Documents against the changed files: passed", run.summary.splitlines())
        unnamed = run_check_step(FILLED, changed="docs/testing/QUALITY_GATES.md\ndocs/testing/README.md\n")
        self.assertEqual(unnamed.code, 1, unnamed.stderr)
        self.assertIn("- Documents against the changed files: failed: 'Documents updated' leaves out "
                      "docs/testing/README.md, which the pull request changes", unnamed.summary.splitlines())

    def test_step_git_diff_failing_stops_the_step_before_the_check(self):
        run = run_check_step(FILLED, STUB_FAIL="diff --name-only")
        self.assertNotEqual(run.code, 0)
        self.assertEqual(run.summary, "")

    def test_step_template_as_is_fails_and_the_report_reaches_the_summary(self):
        run = run_check_step(TEMPLATE)
        self.assertEqual(run.code, 1, run.stderr)
        self.assertEqual(run.summary, run.stdout)
        self.assertEqual(run.summary.splitlines()[0], "### Pull request template (G8): failed")

    def test_step_filled_description_passes_and_the_report_reaches_the_summary(self):
        run = run_check_step(FILLED)
        self.assertEqual(run.code, 0, run.stderr)
        self.assertEqual(run.summary, run.stdout)
        self.assertEqual(run.summary.splitlines()[0], "### Pull request template (G8): passed")


if __name__ == "__main__":
    unittest.main()
