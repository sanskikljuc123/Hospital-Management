"""The nightly mutation run covers every service (TEST_STRATEGY §11, Scope). Run:
python3 -m unittest discover -s scripts/tests

A list of named files let new services (NurseService, CareTeamService) stay out of the nightly run after the pull
request that added them; this keeps the scope from narrowing back to a list.

Risk: R-107, R-109
"""
import json
import pathlib
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent.parent
CONFIG = ROOT / "backend" / "tests" / "HospitalManagement.UnitTests" / "stryker-config.json"


class NightlyServiceScope(unittest.TestCase):
    def test_the_services_run_mutates_every_file_of_the_services_project(self):
        config = json.loads(CONFIG.read_text(encoding="utf-8"))["stryker-config"]
        self.assertEqual("Services.csproj", config["project"])
        # Every file, with the one decided exclusion (Q-142: registrations only, resolved by the API host).
        self.assertEqual(["**/*.cs", "!**/ServiceCollectionExtensions.cs"], config["mutate"])


if __name__ == "__main__":
    unittest.main()
