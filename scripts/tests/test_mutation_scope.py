"""The nightly mutation run covers every service (TEST_STRATEGY §11, Scope). Run:
python3 -m unittest discover -s scripts/tests

A list of named files let new services (NurseService, CareTeamService) stay out of the nightly run after the pull
request that added them; this keeps the scope from narrowing back to a list.

Risk: R-107, R-109, R-117, R-121
"""
import json
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent.parent
CONFIG = ROOT / "backend" / "tests" / "HospitalManagement.UnitTests" / "stryker-config.json"
API_TESTS = ROOT / "backend" / "tests" / "HospitalManagement.ApiTests"
WORKFLOW = ROOT / ".github" / "workflows" / "mutation.yml"


class NightlyServiceScope(unittest.TestCase):
    def test_the_services_run_mutates_every_file_of_the_services_project(self):
        config = json.loads(CONFIG.read_text(encoding="utf-8"))["stryker-config"]
        self.assertEqual("Services.csproj", config["project"])
        # Every file, with the one decided exclusion (Q-142: registrations only, resolved by the API host).
        self.assertEqual(["**/*.cs", "!**/ServiceCollectionExtensions.cs"], config["mutate"])



def config(name):
    return json.loads((API_TESTS / name).read_text(encoding="utf-8"))["stryker-config"]


def job(name):
    """The text of one job of mutation.yml, from its key to the next job's key."""
    text = WORKFLOW.read_text(encoding="utf-8")
    start = text.index(f"\n  {name}:\n")
    following = re.search(r"\n  [a-z][\w-]*:\n", text[start + 1:])
    return text[start:start + 1 + following.start()] if following else text[start:]


class InfrastructureScope(unittest.TestCase):
    """Q-143, R-117: backend/api/Infrastructure and the row locks of backend/Data are mutated, against both test projects."""

    def test_every_infrastructure_file_but_start_up_and_swagger_code_is_mutated(self):
        infrastructure = config("stryker-config.infrastructure.json")
        self.assertEqual("api.csproj", infrastructure["project"])
        self.assertEqual(["**/Infrastructure/*.cs", "!**/Infrastructure/DatabaseInitializer.cs",
                          "!**/Infrastructure/SwaggerExtensions.cs"], infrastructure["mutate"])

    def test_the_row_locks_and_the_own_transaction_of_backend_data_are_mutated(self):
        data = config("stryker-config.data.json")
        self.assertEqual("Data.csproj", data["project"])
        self.assertEqual(["**/*Locking.cs", "**/OwnTransaction.cs"], data["mutate"])

    def test_every_controller_and_program_are_mutated(self):
        endpoints = config("stryker-config.endpoints.json")  # Q-219
        self.assertEqual("api.csproj", endpoints["project"])
        self.assertEqual(["**/Controllers/*.cs", "**/Program.cs"], endpoints["mutate"])

    def test_both_run_against_the_api_and_the_unit_tests_and_break_below_80(self):
        # The unit tests are the only ones that run the outbox loop and the in-memory branch of the locks (Q-143 6).
        for name in ("stryker-config.infrastructure.json", "stryker-config.data.json"):
            with self.subTest(name):
                self.assertEqual(["HospitalManagement.ApiTests.csproj",
                                  "../HospitalManagement.UnitTests/HospitalManagement.UnitTests.csproj"],
                                 config(name)["test-projects"])
                self.assertEqual(80, config(name)["thresholds"]["break"])


class NightlyJobs(unittest.TestCase):
    """R-121: each newer area has a job of its own, so the services keep their 75 minutes."""

    def test_the_services_job_runs_none_of_the_newer_areas(self):
        services = job("stryker")
        self.assertIn("timeout-minutes: 75", services)
        for other in ("stryker-config.infrastructure.json", "stryker-config.data.json", "validation_mutants.py",
                      "rule_mutants.py", "npx stryker"):
            self.assertNotIn(other, services)

    def test_each_newer_area_runs_nightly_in_its_own_job(self):
        expected = {"stryker-infrastructure": "stryker-config.data.json", "stryker-endpoints": "stryker-config.endpoints.json",
                    "validation-attributes": "validation_mutants.py",
                    "rule-mutants": "rule_mutants.py", "frontend-mutation": "--incremental"}
        for name, marker in expected.items():
            with self.subTest(name):
                text = job(name)
                self.assertIn("github.event_name == 'schedule' || github.event_name == 'workflow_dispatch'", text)
                self.assertIn(marker, text)

    def test_the_mutants_of_a_script_are_shared_by_parts_numbered_without_a_gap(self):
        # job-total is the number of entries: [1, 2, 2] would leave part 3 of 3 out, and every job would be green.
        for name, command in (("validation-attributes", 'scripts/validation_mutants.py --part "$PART"'),
                              ("rule-mutants", 'scripts/rule_mutants.py --report-only --part "$PART"')):
            with self.subTest(name):
                text = job(name)
                parts = [int(n) for n in re.search(r"^        part: \[([\d, ]+)\]", text, re.M).group(1).split(",")]
                self.assertGreater(len(parts), 1)
                self.assertEqual(list(range(1, len(parts) + 1)), parts)
                self.assertIn("          PART: ${{ matrix.part }}/${{ strategy.job-total }}\n"
                              f"        run: python3 -I {command}\n", text)
                self.assertIn("      fail-fast: false", text)
                self.assertNotRegex(text, r"(?m)^\s+(?:exclude|include|continue-on-error):")

    def test_the_first_run_of_the_component_tests_may_take_longer_than_the_default_five_minutes(self):
        stryker = (ROOT / "frontend-web" / "stryker.config.mjs").read_text(encoding="utf-8")
        self.assertGreaterEqual(int(re.search(r"^  dryRunTimeoutMinutes: (\d+),$", stryker, re.M).group(1)), 10)

    def test_the_frontend_nightly_run_is_report_only(self):
        # Q-143 4: no --break-at and the config's own break stays null, so the score never fails the run.
        self.assertNotIn("--break", job("frontend-mutation"))
        stryker = (ROOT / "frontend-web" / "stryker.config.mjs").read_text(encoding="utf-8")
        self.assertIn("break: null", stryker)


if __name__ == "__main__":
    unittest.main()
