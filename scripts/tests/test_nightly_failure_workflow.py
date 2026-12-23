"""The nightly failure report (.github/workflows/nightly-failure.yml) covers every scheduled workflow, and stays without
AI and with the least token. Run: python3 -m unittest discover -s scripts/tests

Risk: R-123

Text checks, so no YAML library is needed.
"""
import pathlib
import re
import unittest

WORKFLOWS = pathlib.Path(__file__).resolve().parents[2] / ".github" / "workflows"
REPORT = (WORKFLOWS / "nightly-failure.yml").read_text(encoding="utf-8")


def scheduled_workflow_names():
    names = set()
    for path in WORKFLOWS.glob("*.yml"):
        text = path.read_text(encoding="utf-8")
        if re.search(r"\bschedule\s*:", text):
            names.add(re.search(r"^name:\s*(.+?)\s*$", text, re.M).group(1).strip("\"'"))
    return names


def run_scripts(text):
    """The text of every `run:` of the workflow, a `run: |` block with its indented lines."""
    lines, scripts = text.splitlines(), []
    for i, line in enumerate(lines):
        match = re.match(r"^(\s+)(?:- )?run: (.*)$", line)
        if not match:
            continue
        if match.group(2).strip() != "|":
            scripts.append(match.group(2).strip())
            continue
        indent, body = len(match.group(1)), []
        for following in lines[i + 1:]:
            if following.strip() and len(following) - len(following.lstrip()) <= indent:
                break
            body.append(following)
        scripts.append("\n".join(body))
    return scripts


class NightlyFailureWorkflowTests(unittest.TestCase):
    def test_it_listens_to_every_scheduled_workflow(self):
        listed = re.search(r"^    workflows:\s*\[(.*)\]", REPORT, re.M).group(1)
        self.assertEqual({w.strip().strip("\"'") for w in listed.split(",")}, scheduled_workflow_names())
        self.assertEqual({"CodeQL", "E2E", "Flaky tests", "Mutation"} <= scheduled_workflow_names(), True,
                         "the known scheduled workflows are found, so the comparison above is not over an empty set")

    def test_every_scheduled_run_but_a_skip_is_reported(self):
        # A pass must reach the script too: it writes the "next run passed" comment and the overdue reminders (R-123).
        # A cancelled run too: GitHub gives that conclusion to a job over its timeout-minutes (R-121).
        condition = re.search(r"^    if: >-\n((?:      .*\n)+)", REPORT, re.M).group(1)
        self.assertEqual([line.strip() for line in condition.splitlines()], [
            "github.event.workflow_run.event == 'schedule'",
            "&& github.event.workflow_run.conclusion != 'skipped'",
        ])

    def test_every_job_can_read_the_code_and_write_issues_and_nothing_else(self):
        self.assertIn("\npermissions: {}\n", REPORT)
        jobs = re.findall(r"^  [\w-]+:\n", REPORT.split("\njobs:\n", 1)[1], re.M)
        blocks = re.findall(r"^    permissions:\n((?:      .*\n)+)", REPORT, re.M)
        self.assertEqual(len(blocks), len(jobs), "every job has its own permissions block")
        for block in blocks:
            self.assertEqual(sorted(line.strip() for line in block.splitlines()), ["contents: read", "issues: write"])

    def test_the_checkout_keeps_no_token(self):
        self.assertIn("persist-credentials: false", REPORT)

    def test_no_ai_and_no_expression_inside_any_script(self):
        self.assertNotIn("claude", REPORT.lower().split("name: nightly failure report")[1])
        scripts = run_scripts(REPORT)
        self.assertEqual(scripts, ["python3 -I scripts/nightly_triage.py"],
                         "the run blocks found are the ones expected, so the check below is not over nothing")
        for script in scripts:
            self.assertNotIn("${{", script, "event values reach the script through env, never pasted into it")

    def test_the_run_attempt_reaches_the_script(self):
        # Without it a re-run to green would count as a pass (QUALITY_GATES §3, step 1; R-123).
        self.assertIn("RUN_ATTEMPT: ${{ github.event.workflow_run.run_attempt }}", REPORT)

if __name__ == "__main__":
    unittest.main()
