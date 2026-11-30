"""The nightly flaky run shuffles the unit and API tests with a printed seed (Q-044, Q-048).
Run: python3 -I -m unittest discover -s scripts/tests

Risk: R-072

The workflow cannot be run here, so these tests read .github/workflows/flaky.yml and keep what makes an order
dependence findable and repeatable: a job of its own with its own time limit, a build with the shuffle switched on, a
new seed per run passed as HM_TEST_SEED, every run's seed and result in the job summary, a check that the shuffle was
really loaded, no retry, and no pull-request trigger. Text checks, so no YAML library is needed.
"""
import pathlib
import re
import unittest

WORKFLOW = pathlib.Path(__file__).resolve().parents[2] / ".github" / "workflows" / "flaky.yml"
TEXT = WORKFLOW.read_text(encoding="utf-8")


def job(name):
    """The text of one job: from '  <name>:' to the next job or the end."""
    match = re.search(rf"^  {name}:\n(.*?)(?=^  [a-z_-]+:\n|\Z)", TEXT, re.M | re.S)
    assert match, f"job {name} not found"
    return match.group(1)


SHUFFLED = job("shuffled-backend")


class FlakyShuffledWorkflowTests(unittest.TestCase):
    def test_it_runs_only_nightly_and_on_demand(self):
        triggers = re.search(r"^on:\n(.*?)^\S", TEXT, re.M | re.S).group(1)
        self.assertEqual(re.findall(r"^  ([a-z_]+):", triggers, re.M), ["schedule", "workflow_dispatch"])

    def test_the_shuffled_runs_have_a_job_and_a_time_limit_of_their_own(self):
        self.assertRegex(SHUFFLED, r"\n    timeout-minutes: \d+\n")
        self.assertNotIn("ShuffleTests", job("repeat"),
                         "the repeated runs keep one order, so flaky_report compares like with like")

    def test_the_build_switches_the_shuffle_on(self):
        self.assertIn("run: dotnet build backend/backend.sln -c Release -p:ShuffleTests=true\n", SHUFFLED)

    def test_each_run_of_each_project_gets_a_new_seed(self):
        self.assertIn("for project in UnitTests ApiTests; do", SHUFFLED)
        self.assertIn("for run in 1 2 3; do", SHUFFLED)
        self.assertIn('seed="$(shuf -i 1-2147483647 -n 1)"', SHUFFLED)
        self.assertIn('HM_TEST_SEED="$seed" dotnet test "backend/tests/HospitalManagement.$project" --no-build', SHUFFLED)
        self.assertIn("--results-directory shuffled -- xUnit.DiagnosticMessages=true", SHUFFLED)

    def test_every_run_reports_its_seed_and_result_and_a_missing_seed_line_fails(self):
        self.assertIn('echo "- $project run $run, seed $seed: $result" >> "$GITHUB_STEP_SUMMARY"', SHUFFLED)
        self.assertIn('grep -q "Shuffled with HM_TEST_SEED=$seed" "$log"', SHUFFLED)
        self.assertEqual(SHUFFLED.count("status=1"), 2, "a failed run and a run without the shuffle both fail the job")

    def test_a_hanging_run_names_its_seed_and_ends(self):
        script = SHUFFLED.split("run: |", 1)[1]
        self.assertLess(script.index('echo "Starting $project run $run with HM_TEST_SEED=$seed"'),
                        script.index('HM_TEST_SEED="$seed" dotnet test'), "the seed is printed before the run starts")
        self.assertRegex(script, r"--blame-hang-timeout \d+m --blame-hang-dump-type none \\\n")

    def test_only_this_job_switches_the_shuffle_on(self):
        """Q-048: pull requests (G2, G3) and Stryker (G9) keep xUnit's order, so nothing else may set the switch."""
        root = WORKFLOW.parents[2]
        skipped = {"bin", "obj", "node_modules", "StrykerOutput"}

        def source(pattern):
            return [p for p in root.glob(pattern) if not skipped & set(p.relative_to(root).parts)]

        places = {
            "other workflows": [p for p in WORKFLOW.parent.glob("*.yml") if p != WORKFLOW],
            "Stryker configurations": source("backend/**/stryker-config*.json"),
            "Directory.Build files": source("Directory.Build.*") + source("backend/**/Directory.Build.*"),
            "project files": source("backend/**/*.csproj") + source("e2e/**/*.csproj"),
            "local verify scripts": source("scripts/verify.*"),
        }
        for name, files in places.items():
            self.assertTrue(files, f"no {name} found, so the check would be over nothing")
        setting = [str(p.relative_to(root)) for files in places.values() for p in files
                   if "shuffletests" in p.read_text(encoding="utf-8").lower()]  # MSBuild names ignore case
        self.assertEqual(setting, [])
        code = [line.strip() for line in TEXT.splitlines()
                if "shuffletests" in line.lower() and not line.strip().startswith("#")]
        self.assertEqual(code, ["run: dotnet build backend/backend.sln -c Release -p:ShuffleTests=true"],
                         "in flaky.yml only the build of the shuffled job sets it")

    def test_the_props_file_only_reads_the_switch(self):
        """TestOrder.props must never give the switch a value of its own, or every build would shuffle."""
        props = WORKFLOW.parents[2] / "backend" / "tests" / "Shared" / "TestOrder.props"
        text = re.sub(r"<!--.*?-->", "", props.read_text(encoding="utf-8"), flags=re.S)
        lines = [line.strip() for line in text.splitlines() if "shuffletests" in line.lower()]
        self.assertEqual(lines, [
            """<PropertyGroup Condition="'$(ShuffleTests)' == 'true'">""",
            """<ItemGroup Condition="'$(ShuffleTests)' == 'true'">""",
        ])

    def test_no_retry_and_no_swallowed_failure(self):
        script = SHUFFLED.split("run: |", 1)[1].split("- name: Upload", 1)[0]
        for forbidden in ("|| true", "--retry", "continue-on-error", "rerun"):
            self.assertNotIn(forbidden, script)
        self.assertEqual(script.rstrip().splitlines()[-1].strip(), 'exit "$status"')


if __name__ == "__main__":
    unittest.main()
