"""The E2E and mutation workflows tell a person when G7 or G9 had nothing to check, instead of a skipped or empty run
looking passed, without changing when the jobs run (Q-049). Run: python3 -I -m unittest discover -s scripts/tests

Risk: R-079

Step scripts are taken from the workflow files and run with `bash -e` and stub commands (bash_support.py), so a wrong
condition fails here, not only a missing line. The conditions that decide when a job or step runs are text checks.
"""
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from bash_support import ROOT, make_stubs, run_bash, step_script, write  # noqa: E402

WORKFLOWS = ROOT / ".github" / "workflows"
E2E = (WORKFLOWS / "e2e.yml").read_text(encoding="utf-8")
MUTATION = (WORKFLOWS / "mutation.yml").read_text(encoding="utf-8")
DIFF = "- id: diff"
DETECTION = "- name: Change detection succeeded"
SUMMARY = "- name: Undetected mutants on changed lines"
AREAS_UNSET = {"SERVICES": "", "API": "", "AUTH": "", "FRONTEND": "", "CONTROLLERS": ""}
SKIPPED_SUMMARY = ("End-to-end journeys (G7): not run (not applicable): only docs, other tests, tooling or housekeeping "
                   "changed.\nNext step: to run the journeys anyway, add the label `e2e` to the pull request.\n")
LABELLED_SUMMARY = ("End-to-end journeys (G7) run, because the pull request has the label `e2e`; the changed files alone "
                    "would not need them.\n")
NOTHING_TO_MUTATE = "Mutation testing of changed code: not applicable: no mutation-tested code changed.\n"
NO_REPORT = "not applicable: Stryker found no mutable code on the changed lines (no report)."
SERVICES_REPORT = "stryker-services/reports/mutation-report.json"


def run_step(workflow, marker, reports=(), **env):
    """Runs one step's script in an empty folder (so no local report or checkout is read). Returns (run, RUNNER_TEMP)."""
    with tempfile.TemporaryDirectory() as folder:
        runner = pathlib.Path(folder) / "runner"
        for report in reports:
            (runner / report).parent.mkdir(parents=True, exist_ok=True)
            (runner / report).write_text("{}", encoding="utf-8")
        make_stubs(folder)
        script = write(pathlib.Path(folder) / "step.sh", step_script(workflow, marker))
        run = run_bash(["-e", script.as_posix()], folder, folder, RUNNER_TEMP=runner.as_posix(), BASE_SHA="base",
                       **{"LABELLED": "false", **AREAS_UNSET, **env})
        return run, runner.as_posix()


class ChangeSummaryTests(unittest.TestCase):
    def test_e2e_only_skippable_files_changed_summary_says_not_run_not_applicable(self):
        for changed in ("docs/testing/README.md\nscripts/verify.sh\n.github/workflows/ci.yml\n",
                        "tests/breaks/B-0001.json\n.github/workflows/red-evidence.yml\n", ""):
            with self.subTest(changed=changed):
                run, _ = run_step(E2E, DIFF, STUB_CHANGED=changed)
                self.assertEqual(run.code, 0, run.stderr)
                self.assertEqual(run.output, "journeys=false\n")
                self.assertEqual(run.summary, SKIPPED_SUMMARY)

    def test_e2e_skippable_files_with_the_label_say_the_journeys_run(self):
        run, _ = run_step(E2E, DIFF, STUB_CHANGED="docs/testing/README.md\n", LABELLED="true")
        self.assertEqual(run.code, 0, run.stderr)
        self.assertEqual(run.output, "journeys=false\n")
        self.assertEqual(run.summary, LABELLED_SUMMARY)

    def test_e2e_changed_files_reaching_the_stack_are_listed_in_the_summary(self):
        run, _ = run_step(E2E, DIFF,
                          STUB_CHANGED="docs/testing/README.md\nbackend/api/Program.cs\nfrontend-web/src/App.tsx\n")
        self.assertEqual(run.code, 0, run.stderr)
        self.assertEqual(run.output, "journeys=true\n")
        self.assertEqual(run.summary, "End-to-end journeys (G7) run, because these changed files reach the E2E stack:\n"
                                      "- backend/api/Program.cs\n- frontend-web/src/App.tsx\n")

    def test_when_the_jobs_and_steps_run_is_unchanged(self):
        self.assertIn("    name: Does this change reach the E2E stack?\n    if: github.event_name == 'pull_request'\n", E2E)
        self.assertIn("    if: >-\n      !cancelled() && (\n        github.event_name != 'pull_request'\n"
                      "        || contains(github.event.pull_request.labels.*.name, 'e2e')\n"
                      "        || needs.changes.outputs.journeys == 'true'\n"
                      "        || needs.changes.result != 'success')\n", E2E)
        self.assertIn("    if: ${{ !cancelled() && (github.event_name == 'pull_request' || github.event_name == 'push') }}\n",
                      MUTATION)
        self.assertEqual(MUTATION.count(
            "        if: env.SERVICES == 'true' || env.API == 'true' || env.AUTH == 'true' || env.FRONTEND != ''\n"), 1)
        self.assertEqual(MUTATION.count(
            "        if: env.SERVICES == 'true' || env.API == 'true' || env.AUTH == 'true' || env.FRONTEND != ''"
            " || env.CONTROLLERS != ''\n"), 1)

    def test_mutation_changed_controllers_are_the_ones_whose_attributes_are_mutated(self):
        run, _ = run_step(MUTATION, DIFF, STUB_CHANGED="backend/api/Controllers/UserController.cs\n"
                                                       "backend/api/Controllers/DoctorController.cs\ndocs/x.md\n")
        self.assertEqual(run.code, 0, run.stderr)
        self.assertIn("controllers=backend/api/Controllers/UserController.cs backend/api/Controllers/DoctorController.cs \n",
                      run.output)

    def test_mutation_only_the_script_or_the_policies_changed_mutates_one_sample_controller(self):
        for changed in ("scripts/authz_mutants.py", "backend/api/Auth/Policies.cs"):
            with self.subTest(changed):
                run, _ = run_step(MUTATION, DIFF, STUB_CHANGED=changed + "\n")
                self.assertEqual(run.code, 0, run.stderr)
                self.assertIn("controllers=backend/api/Controllers/MedicalRecordController.cs\n", run.output)

    def test_mutation_no_controller_changed_mutates_none(self):
        run, _ = run_step(MUTATION, DIFF, STUB_CHANGED="docs/x.md\n")
        self.assertEqual(run.code, 0, run.stderr)
        self.assertIn("controllers=\n", run.output)  # positive control: the two tests above

    def test_mutation_no_area_changed_summary_says_not_applicable(self):
        run, _ = run_step(MUTATION, DETECTION, RESULT="success")
        self.assertEqual(run.code, 0, run.stderr)
        self.assertEqual(run.summary, NOTHING_TO_MUTATE)

    def test_mutation_one_area_changed_no_not_applicable_line(self):
        for area, value in (("SERVICES", "true"), ("API", "true"), ("AUTH", "true"), ("FRONTEND", "src/App.tsx:3-4"),
                            ("CONTROLLERS", "backend/api/Controllers/UserController.cs")):
            with self.subTest(area):
                run, _ = run_step(MUTATION, DETECTION, RESULT="success", **{area: value})
                self.assertEqual(run.code, 0, run.stderr)
                # positive control: test_mutation_no_area_changed_summary_says_not_applicable
                self.assertEqual(run.summary, "")

    def test_mutation_change_detection_not_successful_fails_without_not_applicable(self):
        for result in ("failure", "skipped"):
            with self.subTest(result):
                run, _ = run_step(MUTATION, DETECTION, RESULT=result)
                self.assertEqual(run.code, 1, run.stdout)
                self.assertIn(f"Change detection: {result}. G9 cannot decide.", run.stdout.splitlines())
                self.assertEqual(run.summary, "")  # positive control: the no-area test above writes one

    def test_mutation_area_that_ran_without_report_gets_a_not_applicable_line(self):
        run, runner = run_step(MUTATION, SUMMARY, reports=(SERVICES_REPORT,), SERVICES="true", API="true")
        self.assertEqual(run.code, 0, run.stderr)
        self.assertEqual(run.calls, [f"python3 -I scripts/mutation_summary.py {runner}/{SERVICES_REPORT} base "
                                     "--fail-on-changed"])
        self.assertEqual(run.summary, f"- Access policy: {NO_REPORT}\n")

    def test_mutation_every_area_that_ran_without_report_is_listed(self):
        run, _ = run_step(MUTATION, SUMMARY, SERVICES="true", API="true", AUTH="true", FRONTEND="src/App.tsx:3-4")
        self.assertEqual(run.code, 0, run.stderr)
        self.assertEqual(run.calls, [])  # positive control: test_mutation_area_that_ran_without_report_gets_a_not_applicable_line
        self.assertEqual(run.summary, f"- Services: {NO_REPORT}\n- Access policy: {NO_REPORT}\n"
                                      f"- Authentication and authorization: {NO_REPORT}\n- Frontend: {NO_REPORT}\n")

    def test_mutation_failing_summary_still_fails_the_step(self):
        run, runner = run_step(MUTATION, SUMMARY, reports=(SERVICES_REPORT,), SERVICES="true",
                               STUB_FAIL="mutation-report.json")
        self.assertEqual(run.code, 1, run.stdout + run.stderr)
        self.assertEqual(run.calls, [f"python3 -I scripts/mutation_summary.py {runner}/{SERVICES_REPORT} base "
                                     "--fail-on-changed"])


if __name__ == "__main__":
    unittest.main()
