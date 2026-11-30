"""The PR template workflow puts the check's report in the job summary and keeps its exit code, still skips
Dependabot, and passes the description only through the environment. Run: python3 -I -m unittest discover -s scripts/tests

Risk: R-079, R-080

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


def run_check_step(body):
    with tempfile.TemporaryDirectory() as folder:
        make_stubs(folder, real_python=True)
        script = write(pathlib.Path(folder) / "step.sh", step_script(TEXT, STEP))
        return run_bash(["-e", script.as_posix()], folder, ROOT, PR_BODY=body)


class PrTemplateWorkflowTests(unittest.TestCase):
    def test_job_dependabot_pull_requests_are_still_skipped(self):
        self.assertIn("    name: Pull request template (G8)\n"
                      "    if: github.event.pull_request.user.login != 'dependabot[bot]'\n", TEXT)

    def test_step_description_reaches_the_script_only_through_env(self):
        script = step_script(TEXT, STEP)
        self.assertIn("python3 -I scripts/check_pr_template.py", script)  # positive control: the right script
        self.assertIn("          PR_BODY: ${{ github.event.pull_request.body }}\n", TEXT)
        self.assertNotIn("${{", script)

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
