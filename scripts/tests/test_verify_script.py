"""scripts/verify.sh says which local steps passed, failed or did not run, and never reports a step it did not run as
passed. Run: python3 -I -m unittest discover -s scripts/tests

Risk: R-079

The real script runs in Bash with stub commands first on PATH (bash_support.py): no build, test or container starts,
and a stub fails when its arguments contain STUB_FAIL, so each test picks the failing step. Step names and texts are
written out here, never read from verify.sh (assertion rule 2).
"""
import pathlib
import re
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from bash_support import NO_FAILURE, ROOT, make_stubs, run_bash  # noqa: E402

VERIFY = (ROOT / "scripts" / "verify.sh").as_posix()
STEP = re.compile(r"^- (?P<step>.+): (?P<status>passed|failed|not run \(.+\))$")
STOPPED = "not run (stopped at the first failure)"
NO_FRONTEND = "not run (--no-frontend)"
ON_THE_PULL_REQUEST = "Not run locally: G7, G8, G9, G10, G11 (they run on the pull request)."
AGAIN = "then run scripts/verify.sh again."
NEXT = {
    "Prerequisites": f"Next step: install or start what the message above names, {AGAIN}",
    "G3": f"Next step: run dotnet test backend/tests/HospitalManagement.ApiTests -c Release, fix the first failing test, {AGAIN}",
    "G6": f"Next step: remove the secret gitleaks found above from the files and from the branch's commits, {AGAIN}",
}
NAMES = ["Prerequisites", "G1 restore and package audit", "G1 build", "G1 formatting (.editorconfig)",
         "G1 frontend: install, audit, build, lint, formatting", "G2 frontend component tests", "G2 unit tests",
         "G3 API tests (.NET 10)", "G4 and G5 gate scripts", "G6 secret scan"]


def expected(*statuses):
    return list(zip(NAMES, statuses))


def verify(*flags, fail=NO_FAILURE):
    with tempfile.TemporaryDirectory() as folder:
        make_stubs(folder)
        return run_bash([VERIFY, *flags], folder, ROOT, STUB_FAIL=fail)


def steps(run):
    return [(m["step"], m["status"]) for m in map(STEP.match, run.stdout.splitlines()) if m]


def next_steps(run):
    return [line for line in run.stdout.splitlines() if line.startswith("Next step:")]


def commands(run):
    return [call.split(" ", 1)[0] for call in run.calls]


class VerifyScriptTests(unittest.TestCase):
    def test_verify_all_steps_pass_lists_each_as_passed_and_g7_to_g10_as_not_run(self):
        run = verify()
        self.assertEqual(run.code, 0, run.stdout + run.stderr)
        self.assertEqual(steps(run), expected(*["passed"] * 10))
        self.assertIn("All local gates passed (G1-G6).", run.stdout.splitlines())
        self.assertIn(ON_THE_PULL_REQUEST, run.stdout.splitlines())
        self.assertEqual(next_steps(run), [])
        # Positive controls for the tests below: here the frontend, the restore and the gate scripts really ran.
        self.assertIn("npm ci", run.calls)
        self.assertIn("node --version", run.calls)
        self.assertIn("dotnet restore backend/backend.sln", run.calls)
        self.assertIn("py -3 -I scripts/check_test_gates.py", run.calls)

    def test_verify_no_frontend_says_partially_verified_and_lists_frontend_not_run(self):
        run = verify("--no-frontend")
        self.assertEqual(run.code, 0, run.stdout + run.stderr)
        self.assertEqual(steps(run), expected("passed", "passed", "passed", "passed", NO_FRONTEND, NO_FRONTEND,
                                              "passed", "passed", "passed", "passed"))
        self.assertIn("Partially verified: the frontend steps did not run (--no-frontend).", run.stdout.splitlines())
        self.assertIn(ON_THE_PULL_REQUEST, run.stdout.splitlines())
        self.assertNotIn("All local gates passed", run.stdout)
        self.assertIn("py", commands(run))  # precondition: the run went on past the frontend
        self.assertNotIn("npm", commands(run))
        self.assertNotIn("node --version", run.calls)

    def test_verify_failing_step_named_rest_not_run_one_next_step(self):
        run = verify(fail="HospitalManagement.ApiTests")
        self.assertEqual(run.code, 1, run.stdout + run.stderr)
        self.assertIn("dotnet test backend/tests/HospitalManagement.ApiTests --no-build -c Release", run.calls)
        self.assertEqual(steps(run), expected(*["passed"] * 7, "failed", STOPPED, STOPPED))
        self.assertEqual(next_steps(run), [NEXT["G3"]])
        self.assertNotIn("All local gates passed", run.stdout)  # positive control: the all-pass test
        self.assertNotIn("Partially verified", run.stdout)  # positive control: test_verify_no_frontend_says_partially_verified_and_lists_frontend_not_run
        self.assertNotIn("py", commands(run))

    def test_verify_first_step_fails_everything_else_not_run(self):
        run = verify(fail="docker info")
        self.assertEqual(run.code, 1, run.stdout + run.stderr)
        self.assertIn("docker info", run.calls)
        self.assertEqual(steps(run), expected("failed", *[STOPPED] * 9))
        self.assertNotIn("dotnet restore backend/backend.sln", run.calls)  # positive control: the all-pass test
        self.assertEqual(next_steps(run), [NEXT["Prerequisites"]])

    def test_verify_last_step_fails_every_earlier_step_passed(self):
        run = verify(fail="--log-opts")
        self.assertEqual(run.code, 1, run.stdout + run.stderr)
        self.assertTrue(any("--log-opts=" in call for call in run.calls), run.calls)  # the commit scan ran
        self.assertEqual(steps(run), expected(*["passed"] * 9, "failed"))
        self.assertEqual(next_steps(run), [NEXT["G6"]])

    def test_verify_no_frontend_and_failure_keep_both_reasons(self):
        run = verify("--no-frontend", fail="HospitalManagement.ApiTests")
        self.assertEqual(run.code, 1, run.stdout + run.stderr)
        self.assertEqual(steps(run), expected("passed", "passed", "passed", "passed", NO_FRONTEND, NO_FRONTEND,
                                              "passed", "failed", STOPPED, STOPPED))
        self.assertEqual(next_steps(run), [NEXT["G3"]])
        self.assertNotIn("Partially verified", run.stdout)  # positive control: test_verify_no_frontend_says_partially_verified_and_lists_frontend_not_run
        self.assertNotIn("All local gates passed", run.stdout)  # positive control: the all-pass test

    def test_verify_a_failure_outside_fail_still_fails_its_step(self):
        # git merge-base runs under set -e without `|| fail`; its failure must not leave the step "passed" or unnamed.
        run = verify(fail="merge-base")
        self.assertEqual(run.code, 1, run.stdout + run.stderr)
        self.assertIn("git merge-base origin/master HEAD", run.calls)
        self.assertEqual(steps(run), expected(*["passed"] * 9, "failed"))
        self.assertEqual(next_steps(run), [NEXT["G6"]])
        self.assertNotIn("All local gates passed", run.stdout)


if __name__ == "__main__":
    unittest.main()
