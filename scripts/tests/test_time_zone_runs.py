"""Every run of the unit and API tests, and every .NET mutation run, uses Europe/Sarajevo (test owner, 2026-12-21). Run:
python3 -m unittest discover -s scripts/tests

On a UTC host ToLocalTime() changes no digits, so a time that is relabelled as UTC instead of converted passes the time
tests (RED_EVIDENCE 2026-12-08, R-051, R-109). A step that loses the zone would hide that again without a failure.

Risk: R-051, R-109
"""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parent.parent.parent
WORKFLOWS = ROOT / ".github" / "workflows"
# A step that runs the unit or API tests, Stryker.NET or a .NET mutant script.
DOTNET_TESTS = re.compile(r"dotnet test \"?backend/|dotnet-stryker|_mutants\.py")


def steps(name):
    """(step name, its lines) of each `- name:` step of the workflow, read as text (no YAML library on the runner)."""
    lines = (WORKFLOWS / name).read_text(encoding="utf-8").splitlines()
    starts = [i for i, line in enumerate(lines) if re.match(r"\s*- name:", line)]
    for i in starts:
        indent = len(lines[i]) - len(lines[i].lstrip())
        end = next((j for j in range(i + 1, len(lines))
                    if lines[j].strip() and len(lines[j]) - len(lines[j].lstrip()) <= indent), len(lines))
        yield lines[i].split("- name:", 1)[1].strip(), lines[i + 1:end]


def body_of(name, step):
    return next(body for found, body in steps(name) if found == step)


def dotnet_test_steps(name):
    return [(step, body) for step, body in steps(name)
            if any(DOTNET_TESTS.search(line) and not line.strip().startswith("#") for line in body)]


class TimeZoneOfTheTestRuns(unittest.TestCase):
    def test_every_dotnet_test_step_sets_the_zone(self):
        # The number of steps per workflow, so a renamed command that the pattern no longer finds fails here (rule 4).
        expected = {"ci.yml": 2, "flaky.yml": 3, "smoke.yml": 2, "mutation.yml": 14}
        for name, count in expected.items():
            steps = dotnet_test_steps(name)
            with self.subTest(workflow=name):
                self.assertEqual(count, len(steps))
                self.assertEqual([], [step for step, body in steps
                                      if not any(re.match(r"\s+TZ: Europe/Sarajevo(\s|$)", line) for line in body)])

    def test_no_frontend_step_sets_the_zone(self):
        # The component tests and StrykerJS set their own zone where a test needs one (render.tsx); a step-wide TZ would
        # move every other component test into Europe/Sarajevo.
        frontend = re.compile(r"npm test|npx vitest|npx stryker")
        for name in ("ci.yml", "flaky.yml", "smoke.yml", "mutation.yml"):
            found = [step for step, body in steps(name) if any(frontend.search(line) for line in body)]
            with self.subTest(workflow=name):
                self.assertEqual([], [step for step in found if any("TZ:" in line for line in body_of(name, step))])
        # Positive control (rule 4): the frontend steps exist, so the check above ran over something.
        self.assertTrue(any(re.search(r"npx stryker", line) for _, body in steps("mutation.yml") for line in body),
                        "mutation.yml has a StrykerJS step")

    def test_verify_sh_runs_the_unit_and_api_tests_in_the_zone(self):
        lines = [line for line in (ROOT / "scripts" / "verify.sh").read_text(encoding="utf-8").splitlines()
                 if line.startswith("TZ=") or line.startswith("dotnet test")]
        self.assertEqual(
            ["TZ=Europe/Sarajevo dotnet test backend/tests/HospitalManagement.UnitTests --no-build -c Release || fail \"G2 unit tests\"",
             "TZ=Europe/Sarajevo dotnet test backend/tests/HospitalManagement.ApiTests --no-build -c Release || fail \"G3 API tests\""],
            lines)

    def test_verify_ps1_stops_on_a_utc_machine_before_the_gates(self):
        # Windows ignores TZ, so verify.ps1 checks the machine's zone itself (test owner, 2026-12-21, Q-175).
        text = (ROOT / "scripts" / "verify.ps1").read_text(encoding="utf-8")
        check = text.index("[TimeZoneInfo]::Local.BaseUtcOffset -eq [TimeSpan]::Zero")
        self.assertLess(check, text.index("verify.sh') @args"), "the zone is checked before verify.sh runs")
        self.assertIn("throw \"This machine's time zone", text[check:])

    def test_red_evidence_runs_dotnet_in_the_zone(self):
        # The run itself is tested in test_red_evidence.TimeZone; here only that the constant is the same zone.
        text = (ROOT / "scripts" / "red_evidence.py").read_text(encoding="utf-8")
        self.assertIn('DOTNET_TIME_ZONE = "Europe/Sarajevo"', text)


if __name__ == "__main__":
    unittest.main()
