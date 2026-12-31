"""The tests that scripts/authz_mutants.py and scripts/validation_mutants.py share: how the two steps of a mutant's run
decide it (TEST_STRATEGY §11). Each script's own test file subclasses TwoStepCases with its module, its first-step
filter as a literal, and a source file with exactly three mutants, and PartCases for `--part`. `dotnet` never runs: `run_tests` is replaced by
scripted results, or subprocess.run by a scripted output.
"""
import contextlib
import io
import json
import os
import pathlib
import subprocess
import tempfile
from unittest import mock

FULL = None  # run_tests() without a filter: the whole API suite
COMMAND = ["dotnet", "test", "backend/tests/HospitalManagement.ApiTests", "-c", "Release"]
GREEN = ["survived"]  # the baseline of the first step passes
WHOLE_GREEN = ["survived"]  # so does the one of the whole suite, run before it judges its first mutant


class TwoStepCases:
    script = None  # the module under test
    first_step = ""  # its filter, written out in the subclass
    source = ""  # a file with exactly three mutants
    mutant_ids = ()
    in_first_step = ""  # the full name of a test the first step runs
    only_whole_suite = ""  # the full name of a test only the whole suite runs

    def run_main(self, results, *args, kills=""):
        """Runs main() on a temporary file with scripted run_tests results; KeyboardInterrupt as a result is raised,
        and a list is a kill by the tests it names ("killed" alone: by one only the whole suite runs).
        Returns the exit code (None when interrupted), the calls as (filter, file bytes), the original and the final
        bytes, and the printed output."""
        with tempfile.TemporaryDirectory() as folder:
            path = pathlib.Path(folder) / "Sample.cs"
            original = self.source.replace("\n", "\r\n").encode()
            path.write_bytes(original)
            calls, remaining, output, code = [], list(results), io.StringIO(), None

            def run_tests(selection=None):
                calls.append((selection, path.read_bytes()))
                # A run the test did not script is an error, so the comparison of the calls reports it.
                result = remaining.pop(0) if remaining else "error"
                if result is KeyboardInterrupt:
                    raise KeyboardInterrupt
                if isinstance(result, list):
                    return "killed", "", result
                return result, "", [self.only_whole_suite] if result == "killed" else []

            with mock.patch.object(self.script, "run_tests", run_tests), \
                    mock.patch.object(self.script, "ROOT", pathlib.Path(folder)), \
                    mock.patch.dict(os.environ, {"GITHUB_STEP_SUMMARY": "", "MUTATION_KILLS": kills}), contextlib.redirect_stdout(output):
                try:
                    code = self.script.main([str(path), *args])
                except KeyboardInterrupt:
                    pass
            return code, calls, original, path.read_bytes(), output.getvalue()

    def test_the_whole_suite_must_pass_on_unchanged_code_before_it_judges_a_mutant(self):
        for baseline in ("killed", "error"):
            with self.subTest(baseline):
                code, calls, original, final, output = self.run_main([*GREEN, "survived", baseline])
                self.assertEqual([self.first_step, self.first_step, FULL], [selection for selection, _ in calls],
                                 "nothing runs after a failed baseline of the whole suite")
                self.assertNotEqual(original, calls[1][1], "precondition: the first step ran on the mutant")
                self.assertEqual((1, original, original), (code, calls[2][1], final), "the baseline ran on the original")
                self.assertIn("before the whole suite can judge Sample.cs:", output)
                self.assertEqual([], [line for line in output.splitlines() if line.startswith("Sample.cs:")],
                                 "the mutant gets no verdict")

    def test_the_whole_suite_has_one_baseline_for_all_mutants(self):
        code, calls, original, _, _ = self.run_main(
            [*GREEN, "survived", *WHOLE_GREEN, "killed", "survived", "killed", "survived", "killed"])
        first = self.first_step
        self.assertEqual((0, [first, first, FULL, FULL, first, FULL, first, FULL]),
                         (code, [selection for selection, _ in calls]))
        self.assertEqual([0, 2], [i for i, (_, content) in enumerate(calls) if content == original],
                         "only the two baselines run on the original")

    def test_the_whole_suite_does_not_run_when_the_first_step_kills_every_mutant(self):
        code, calls, _, _, _ = self.run_main(GREEN + ["killed"] * 3)
        self.assertEqual((0, [self.first_step] * 4), (code, [selection for selection, _ in calls]))

    def test_the_first_step_must_pass_on_unchanged_code_before_anything_else_runs(self):
        for baseline in ("killed", "error"):
            with self.subTest(baseline):
                code, calls, original, _, output = self.run_main([baseline])
                self.assertEqual((1, [(self.first_step, original)]), (code, calls),
                                 "no mutant may run after a failed first-step baseline")
                self.assertIn(f"--filter {self.first_step}", output)

    def test_each_mutant_is_decided_by_the_right_step(self):
        # The first of the three mutants takes the row's results; the other two are killed by the first step.
        first, rest = self.first_step, ["killed", "killed"]
        cases = (
            (["killed"], [first], "killed (first step)", 0),
            (["survived", "killed"], [first, FULL], "killed (whole suite)", 0),
            (["survived", "survived"], [first, FULL], "survived (whole suite)", 1),
            (["error"], [first], "error (first step)", 1),
            (["survived", "error"], [first, FULL], "error (whole suite)", 1),
            # A test that passed in the first step and fails in the whole suite is unstable: alone it proves no kill.
            (["survived", [self.in_first_step]], [first, FULL], "error (whole suite)", 1),
            (["survived", []], [first, FULL], "error (whole suite)", 1),
            (["survived", [self.in_first_step, self.only_whole_suite]], [first, FULL], "killed (whole suite)", 0),
        )
        for results, expected_calls, verdict, expected_code in cases:
            with self.subTest(results):
                if len(results) == 2:  # the whole suite judges, so its baseline runs between the two steps
                    results, expected_calls = [results[0], *WHOLE_GREEN, results[1]], [first, FULL, FULL]
                code, calls, _, _, output = self.run_main(GREEN + results + rest)
                lines = [line for line in output.splitlines() if line.startswith("Sample.cs:")]
                self.assertEqual(
                    ([first, *expected_calls, first, first], verdict, expected_code),
                    ([selection for selection, _ in calls], lines[0].split(": ", 1)[1], code),
                    "calls, verdict and exit code")

    def test_the_file_stays_mutated_in_both_steps_and_is_restored(self):
        _, calls, original, final, _ = self.run_main([*GREEN, "survived", *WHOLE_GREEN, "killed", "killed", "killed"])
        self.assertNotEqual(original, calls[1][1], "the first step judges the mutant")
        self.assertEqual(calls[1][1], calls[3][1], "the whole suite must judge the mutant, not the original")
        self.assertEqual(original, final)

    def test_the_file_is_restored_when_either_step_is_interrupted(self):
        for results in ([KeyboardInterrupt], ["survived", *WHOLE_GREEN, KeyboardInterrupt]):
            with self.subTest(steps=len(results)):
                code, calls, original, final, _ = self.run_main(GREEN + results)
                self.assertIsNone(code, "the interrupt reached the caller")
                # Precondition (rule 18): the interrupted run saw a mutated file.
                self.assertNotEqual(original, calls[-1][1])
                self.assertEqual(original, final)

    def test_the_output_names_the_deciding_step_and_counts_whole_suite_runs(self):
        _, _, _, _, output = self.run_main([*GREEN, "killed", "survived", *WHOLE_GREEN, "killed", "error"])
        lines = [line.split(" ", 1)[1] for line in output.splitlines() if line.startswith("Sample.cs:")]
        self.assertEqual([f"{self.mutant_ids[0]}: killed (first step)", f"{self.mutant_ids[1]}: killed (whole suite)",
                          f"{self.mutant_ids[2]}: error (first step)"], lines)
        self.assertIn(" 1 mutant(s) needed the whole suite.", output,
                      "only mutants that reached the whole suite count")

    def test_the_tests_that_caught_a_mutant_are_written_to_the_kills_file(self):
        # Killed by the first step, by the whole suite, and a survivor, which no test caught.
        with tempfile.TemporaryDirectory() as folder:
            kills = pathlib.Path(folder) / "kills.jsonl"
            self.run_main([*GREEN, [self.in_first_step, self.in_first_step], "survived",
                           *WHOLE_GREEN, [self.in_first_step, self.only_whole_suite], "survived", "survived"], kills=str(kills))
            found = [json.loads(line) for line in kills.read_text(encoding="utf-8").splitlines()]
        self.assertEqual([(self.mutant_ids[0], [self.in_first_step]),
                          (self.mutant_ids[1], sorted([self.in_first_step, self.only_whole_suite]))],
                         [(entry["mutant"].split(" ")[1], entry["killedBy"]) for entry in found])

    def test_run_tests_builds_the_exact_command(self):
        passed = subprocess.CompletedProcess([], 0, "Passed!  - Failed:     0, Passed:   302, Skipped: 0", "")
        for selection, expected in ((FULL, COMMAND), (self.first_step, [*COMMAND, "--filter", self.first_step])):
            with self.subTest(selection), mock.patch.object(self.script.subprocess, "run", return_value=passed) as run:
                self.script.run_tests(*([selection] if selection else []))
                self.assertEqual(expected, run.call_args.args[0], "exact command")

    def test_the_names_of_the_failed_tests_are_read_from_the_output(self):
        # As `dotnet test` prints them: the xUnit line, then the result with arguments and duration, then the summary.
        output = (f"[xUnit.net 00:00:04.11]     {self.in_first_step} [FAIL]\n"
                  f"  Failed {self.in_first_step} [12 ms]\n  Error Message:\n   Assert.Equal() Failure\n"
                  f"  Failed {self.only_whole_suite}(role: \"Nurse\", status: 403) [1 s]\n"
                  "Failed!  - Failed:     2, Passed:   300, Skipped: 0")
        with mock.patch.object(self.script.subprocess, "run",
                               return_value=subprocess.CompletedProcess([], 1, output, "")):
            self.assertEqual(("killed", [self.in_first_step, self.only_whole_suite]), self.script.run_tests()[::2])

    def test_a_filter_that_matches_no_test_is_an_error_not_a_pass(self):
        # Positive control: RunTests.test_survived_only_when_every_test_passed, with the same exit code.
        empty = subprocess.CompletedProcess([], 0, "No test matches the given testcase filter `X` in A.dll", "")
        with mock.patch.object(self.script.subprocess, "run", return_value=empty):
            self.assertEqual("error", self.script.run_tests(self.first_step)[0])

    def test_a_part_judges_its_own_mutants_and_the_parts_together_judge_them_all(self):
        judged = []
        for part, expected in ((1, [self.mutant_ids[0], self.mutant_ids[2]]), (2, [self.mutant_ids[1]])):
            with self.subTest(part=part):
                code, calls, original, final, output = self.run_main(GREEN + ["killed"] * len(expected),
                                                                     "--part", f"{part}/2")
                ids = [line.split(" ")[1].removesuffix(":") for line in output.splitlines()
                       if line.startswith("Sample.cs:")]
                self.assertEqual((0, expected, len(GREEN) + len(expected)), (code, ids, len(calls)))
                self.assertEqual(original, final)
                self.assertIn(f"Part {part} of 2: {len(expected)} of the 3 mutant(s); the other parts judge the rest.",
                              output)
                judged += ids
        self.assertEqual(sorted(self.mutant_ids), sorted(judged))

    def test_a_survivor_fails_the_part_that_judges_it(self):
        self.assertEqual(1, self.run_main([*GREEN, "survived", *WHOLE_GREEN, "survived"], "--part", "2/2")[0])
        self.assertEqual(0, self.run_main([*GREEN, "killed"], "--part", "2/2")[0], "positive control")

    def test_a_part_without_a_mutant_runs_no_test_and_says_so(self):
        # Positive control: test_a_part_judges_its_own_mutants_and_the_parts_together_judge_them_all runs the first baseline.
        code, calls, _, _, output = self.run_main([], "--part", "4/4")
        self.assertEqual((0, []), (code, calls))
        self.assertIn("Part 4 of 4: 0 of the 3 mutant(s); the other parts judge the rest.", output)


class PartCases:
    """`--part k/n` of both scripts: no mutant is lost or judged twice, and no part hides a failure."""
    script = None  # the module under test
    folder = ""  # the name of its constant for the folder of the source files
    stale_source = ""  # a file with fewer than nine mutants, and an acceptance that names none of them
    stale_id = ""
    nothing_found = ""  # what the script prints when a run of every file finds no mutant

    def mutants_of(self, path):
        raise NotImplementedError

    def listed(self, *args):
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            self.assertEqual(0, self.script.main(["--list", *args]))
        return output.getvalue().splitlines()

    def test_the_parts_of_the_real_files_hold_every_mutant_exactly_once(self):
        # From mutants() directly, not from main()'s list, so a mutant that no part gets shows. That mutants() finds
        # every attribute is checked in Repository of each test file.
        every = [f"{path.relative_to(self.script.ROOT).as_posix()}:{index + 1} {mutant_id}"
                 for path in getattr(self.script, self.folder).glob("*.cs")
                 for index, mutant_id, _ in self.mutants_of(path)]
        self.assertGreater(len(every), 100, "the real files were read")
        for parts in (1, 3, 4, 5, 7):
            with self.subTest(parts=parts):
                found = [line.split(" (accepted: ")[0] for part in range(1, parts + 1)
                         for line in self.listed("--part", f"{part}/{parts}")]
                self.assertEqual(sorted(every), sorted(found))

    def test_a_stale_acceptance_fails_every_part(self):
        # Part 9 has nothing to judge and still fails, also in a real run (without --list).
        for args in (["--part", "1/9", "--list"], ["--part", "9/9", "--list"], ["--part", "9/9"]):
            with self.subTest(args), tempfile.TemporaryDirectory() as folder, \
                    mock.patch.object(self.script, "ROOT", pathlib.Path(folder)), \
                    mock.patch.object(self.script, "run_tests", side_effect=AssertionError("no test may run")), \
                    mock.patch.dict(os.environ, {"GITHUB_STEP_SUMMARY": ""}), \
                    contextlib.redirect_stdout(io.StringIO()) as output:
                path = pathlib.Path(folder) / "Sample.cs"
                path.write_text(self.stale_source, encoding="utf-8")
                self.assertEqual(1, self.script.main([str(path), *args]))
                self.assertIn(f"accepted mutant {self.stale_id} does not exist", output.getvalue())

    def test_anything_but_a_part_of_the_whole_stops_the_run(self):
        for value in (["0/4"], ["5/4"], ["1/0"], ["x"], ["1"], ["/4"], ["1/4/4"], []):
            with self.subTest(value), self.assertRaisesRegex(SystemExit, "--part needs <k>/<n>"):
                self.script.main(["--list", "--part", *value])

    def test_a_run_of_every_file_that_finds_no_mutant_fails(self):
        output = io.StringIO()
        with tempfile.TemporaryDirectory() as folder, contextlib.redirect_stdout(output), \
                mock.patch.object(self.script, self.folder, pathlib.Path(folder)):
            self.assertEqual(1, self.script.main(["--part", "1/4"]))
        self.assertIn(self.nothing_found, output.getvalue())
