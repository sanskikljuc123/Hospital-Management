"""The nightly failure report (.github/workflows/nightly-failure.yml) covers every scheduled workflow, and stays without
AI and with the least token. Run: python3 -m unittest discover -s scripts/tests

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


class NightlyFailureWorkflowTests(unittest.TestCase):
    def test_it_listens_to_every_scheduled_workflow(self):
        listed = re.search(r"^    workflows:\s*\[(.*)\]", REPORT, re.M).group(1)
        self.assertEqual({w.strip().strip("\"'") for w in listed.split(",")}, scheduled_workflow_names())
        self.assertEqual({"CodeQL", "E2E", "Flaky tests", "Mutation"} <= scheduled_workflow_names(), True,
                         "the known scheduled workflows are found, so the comparison above is not over an empty set")

    def test_any_scheduled_run_that_did_not_pass_opens_an_issue(self):
        condition = re.search(r"^    if: >-\n((?:      .*\n)+)", REPORT, re.M).group(1)
        self.assertEqual([line.strip() for line in condition.splitlines()], [
            "github.event.workflow_run.event == 'schedule'",
            "&& github.event.workflow_run.conclusion != 'success'",
            "&& github.event.workflow_run.conclusion != 'cancelled'",
            "&& github.event.workflow_run.conclusion != 'skipped'",
        ])

    def test_the_token_can_write_issues_and_nothing_else(self):
        self.assertIn("\npermissions: {}\n", REPORT)
        block = re.search(r"^    permissions:\n((?:      .*\n)+)", REPORT, re.M).group(1)
        self.assertEqual([line.strip() for line in block.splitlines()], ["issues: write"])

    def test_no_ai_and_no_expression_inside_the_script(self):
        self.assertNotIn("claude", REPORT.lower().split("name: nightly failure report")[1])
        script = REPORT.split("run: |", 1)[1]
        self.assertNotIn("${{", script, "event values reach the script through env, never pasted into it")


if __name__ == "__main__":
    unittest.main()
