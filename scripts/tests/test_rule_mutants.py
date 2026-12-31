"""Tests for scripts/rule_mutants.py (dropped operands, moved numbers, removed row locks). Run:
python3 -m unittest discover -s scripts/tests

Risk: R-074, R-079

`dotnet` never runs: run_step is replaced by scripted results, or subprocess.run by a scripted output.
"""
import contextlib
import io
import json
import os
import pathlib
import subprocess
import sys
import tempfile
import time
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import rule_mutants  # noqa: E402

ENTITIES = {"Patient": "Patient", "EmergencyAccess": "EmergencyAccessGrant"}
SAMPLE = "class S\n{\n    bool M() => a == x || b == y;\n    const int Max = 3;\n}\n"
IDS = ["operand removed `a == x`", "operand removed `b == y`", "constant +1 `const int Max = 3;`", "constant -1 `const int Max = 3;`"]


def results(text):
    """{mutant id: mutated text}"""
    return {m.id: m.text for m in rule_mutants.mutants(text, ENTITIES)}


class Operands(unittest.TestCase):
    def changed(self, expression):
        return [m.text[len("x = "):-1] for m in rule_mutants.mutants(f"x = {expression};", ENTITIES)
                if m.id.startswith("operand")]

    def test_each_operand_of_a_chain_is_dropped_alone_with_its_operator(self):
        self.assertEqual(["b != 2 || c != 3", "a != 1 || c != 3", "a != 1 || b != 2"], self.changed("a != 1 || b != 2 || c != 3"))
        self.assertEqual(["b", "a"], self.changed("a && b"))

    def test_and_binds_tighter_than_or_and_brackets_hold_chains_of_their_own(self):
        self.assertEqual(["c", "b || c", "a || c", "a && b"], self.changed("a && b || c"))
        self.assertEqual(["(b || c)", "a", "a && (c)", "a && (b)"], self.changed("a && (b || c)"))
        self.assertEqual(["await Q(r => r.B)", "await Q(r => r.A)"], self.changed("await Q(r => r.A && r.B)"))

    def test_an_operand_ends_where_a_weaker_operator_begins(self):
        self.assertEqual(["b ? c : d", "a ? c : d"], self.changed("a || b ? c : d"))
        self.assertEqual(["n?.P == 1 ? c : d", "a ? c : d"], self.changed("a || n?.P == 1 ? c : d"))
        self.assertEqual(["F(p, b)", "F(p, a)"], self.changed("F(p, a || b)"))
        for statement, expected in (("return a && b;", ["return b;", "return a;"]),
                                    ("if (x) y = a >= m && b <= n;", ["if (x) y = b <= n;", "if (x) y = a >= m;"])):
            with self.subTest(statement):
                self.assertEqual(expected, list(results(statement).values()))

    def test_text_in_comments_and_strings_is_no_code(self):
        self.assertEqual({}, results('// a || b\nvar s = "a || b"; /* a && b */ var t = $"{x} || y"; var v = @"c:\\" + "&&"; var c = \'"\';\n'))
        self.assertEqual(['b == "&&"', 'a == "||"'], self.changed('a == "||" // or || not\n || b == "&&"'))

    def test_a_null_check_of_what_a_later_operand_reads_is_left_out_any_other_stays(self):
        self.assertEqual(["d != null"], self.changed("d != null && d.Id == 1"))
        self.assertEqual(["p == null"], self.changed("p == null || p!.Archived"))
        self.assertEqual(["x.Id.HasValue"], self.changed("x.Id.HasValue && !Any(s => s.Id == x.Id.Value)"))
        self.assertEqual(["a.Id == id", "id != null"], self.changed("id != null && a.Id == id"), "SQL answers differently")
        self.assertEqual(["od.Id == 1", "d != null"], self.changed("d != null && od.Id == 1"), "another variable")

    def test_the_line_is_the_operands_and_the_id_is_its_text_on_one_line(self):
        found = rule_mutants.mutants("\nx = a\n    || F(b,\n        c);\n", ENTITIES)
        self.assertEqual([(2, 2, "operand removed `a`"), (3, 4, "operand removed `F(b, c)`")], [m[:3] for m in found])


class ConstantsAndLocks(unittest.TestCase):
    def test_a_whole_number_moves_one_up_and_one_down(self):
        self.assertEqual({"constant +1 `const int Max = 480;`": "private const int Max = 481;",
                          "constant -1 `const int Max = 480;`": "private const int Max = 479;"},
                         results("private const int Max = 480;"))
        text = "public static readonly TimeSpan Duration = TimeSpan.FromHours(24);"
        self.assertEqual([text.replace("24", "25"), text.replace("24", "23")], list(results(text).values()))
        self.assertEqual({}, results('const string A = "1"; const int C = D;'))

    def test_a_number_in_an_expression_moves_one_up_and_one_down_and_is_named_by_its_place(self):
        line = "var size = Math.Clamp(size, 1, 200);"
        self.assertEqual({f"number +1 at 29 `{line}`": line.replace("1,", "2,"), f"number -1 at 29 `{line}`": line.replace("1,", "0,"),
                          f"number +1 at 32 `{line}`": line.replace("200", "201"), f"number -1 at 32 `{line}`": line.replace("200", "199")},
                         {name: text.strip() for name, text in results(f"    {line}\n").items()})

    def test_zero_decimals_names_attributes_and_text_are_no_numbers_to_move(self):
        self.assertEqual({}, results('[Range(5, 480)]\n[HttpGet("{id}"), Cost(3)]\nvar a0 = b1.C2 == 0 ? 1.5m : x10; // 7\nvar s = "8";'))

    def test_each_alternative_of_a_pattern_is_dropped_alone(self):
        def changed(text):
            return [m.text for m in rule_mutants.mutants(text, ENTITIES) if m.id.startswith("alternative")]
        self.assertEqual(["s is S.B or S.C;", "s is S.A or S.C;", "s is S.A or S.B;"], changed("s is S.A or S.B or S.C;"))
        self.assertEqual(["if (s is not (B)) x();", "if (s is not (A)) x();"], changed("if (s is not (A or B)) x();"))
        self.assertEqual(["n is < 5;", "n is >= 1;"], changed("n is >= 1 and < 5;"))
        self.assertEqual(["(C, D) => true,", "(A, B) => true,"], changed("(A, B) or (C, D) => true,"))
        self.assertEqual([], changed('// A or B\nvar s = "A or B"; var order = or1 + b;'))

    def test_a_lock_becomes_the_same_read_without_it_and_is_judged_by_the_api_tests(self):
        found = rule_mutants.mutants("var g = await _context.FindEmergencyAccessForUpdateAsync(F(a, b), token);", ENTITIES)
        self.assertEqual(["var g = await _context.Set<global::Domain.Entities.EmergencyAccessGrant>()"
                          ".FindAsync(new object[] { F(a, b) }, token);"], [m.text for m in found])
        self.assertEqual([("api", "property")], [m.steps for m in found])
        self.assertEqual("lock removed `FindEmergencyAccessForUpdateAsync(F(a, b), token)`", found[0].id)

    def test_an_unknown_lock_stops_the_run(self):
        with self.assertRaisesRegex(SystemExit, "no lock method FindRoomForUpdateAsync"):
            results("await c.FindRoomForUpdateAsync(id, token);")

    def test_the_lock_method_itself_is_no_call(self):
        self.assertEqual({}, results("public static async Task<Patient?> FindPatientForUpdateAsync(this Db c, int id, Token t) { }"))


class Repository(unittest.TestCase):
    def test_the_four_rules_no_gate_noticed_have_their_mutant(self):
        path = rule_mutants.ROOT / "backend/Services/AppointmentService/AppointmentService.cs"
        found = [m.id for m in rule_mutants.mutants(path.read_text(encoding="utf-8"), rule_mutants.lock_entities())]
        # The fourth, the allowed origins of Program.cs, is one line with a test of its own (CorsTests).
        for expected in ("operand removed `appointment.ServiceId != dto.ServiceId`", "constant -1 `const int MaxDurationMinutes = 480;`"):
            self.assertIn(expected, found)
        self.assertIn("alternative removed `AppointmentStatus.NoShow`", found)
        self.assertIn("lock removed `FindPatientForUpdateAsync(appointment.PatientId, cancellationToken)`", found)

    def test_every_lock_call_and_every_constant_of_the_services_has_its_mutants(self):
        entities, locks, constants, expected_locks, expected_constants = rule_mutants.lock_entities(), 0, 0, 0, 0
        for path in sorted((rule_mutants.ROOT / "backend/Services").glob("*/*.cs")):
            text = path.read_text(encoding="utf-8")
            code = [line for line in text.splitlines() if not line.strip().startswith("//")]
            expected_locks += sum("ForUpdateAsync(" in line and "static async" not in line for line in code)
            expected_constants += sum(" const int " in line for line in code)
            ids = [m.id for m in rule_mutants.mutants(text, entities)]
            locks += sum(i.startswith("lock") for i in ids)
            constants += sum(i.startswith("constant") and "const int" in i for i in ids)
        self.assertGreater(expected_locks, 30, "the real files were read")
        self.assertEqual((expected_locks, 2 * expected_constants), (locks, constants))


class Run(unittest.TestCase):
    def run_main(self, outcomes, *args, source=SAMPLE, changed=None, kills=""):
        """main() on a temporary file; outcomes: the results of run_step in order. Returns code, [(step, bytes)], output."""
        with tempfile.TemporaryDirectory() as folder:
            path = pathlib.Path(folder) / "Sample.cs"
            original = source.replace("\n", "\r\n").encode()
            path.write_bytes(original)
            calls, remaining, output = [], list(outcomes), io.StringIO()

            def run_step(step, limit=None):
                self.assertEqual(path.read_bytes() == original, limit is None, "only a mutant has a time limit")
                calls.append((step, path.read_bytes()))
                result = remaining.pop(0) if remaining else "error"
                if result is KeyboardInterrupt:
                    raise KeyboardInterrupt
                return result, "HospitalManagement.UnitTests.X.T1, HospitalManagement.UnitTests.X.T2" if result == "killed" else "detail"
            with mock.patch.object(rule_mutants, "run_step", run_step), mock.patch.object(rule_mutants, "ROOT", pathlib.Path(folder)), \
                    mock.patch.object(rule_mutants, "changed_lines", lambda base, p: {"base": changed}[base]), \
                    mock.patch.dict(os.environ, {"GITHUB_STEP_SUMMARY": "", "MUTATION_KILLS": kills}), contextlib.redirect_stdout(output):
                try:
                    code = rule_mutants.main([str(path), *args])
                except KeyboardInterrupt:
                    code = "interrupted"
                except SystemExit as stop:
                    code = str(stop)
            self.assertEqual(original, path.read_bytes(), "the file is restored byte for byte")
            return code, [step for step, _ in calls], [b != original for _, b in calls], output.getvalue()

    def test_the_first_step_that_fails_kills_and_a_step_is_used_after_its_baseline(self):
        # part 1/4 is the first of the four mutants
        ok = "survived"
        for outcomes, steps, mutated, verdict, code in (
                ([ok, "killed"], ["unit", "unit"], [False, True], "killed unit", 0),
                ([ok, ok, ok, "killed"], ["unit", "unit", "api", "api"], [False, True, False, True], "killed api", 0),
                ([ok] * 5 + ["killed"], ["unit", "unit", "api", "api", "property", "property"], [False, True] * 3, "killed property", 0),
                ([ok] * 6, ["unit", "unit", "api", "api", "property", "property"], [False, True] * 3, "survived property", 1),
                ([ok, "compiler"], ["unit", "unit"], [False, True], "compiler unit", 0),
                ([ok, "timeout"], ["unit", "unit"], [False, True], "timeout unit", 0),
                ([ok, "error"], ["unit", "unit"], [False, True], "error unit", 1)):
            with self.subTest(verdict):
                actual = self.run_main(outcomes, "--part", "1/4")
                self.assertEqual((code, steps, mutated), actual[:3])
                self.assertIn(f"Sample.cs:3 {IDS[0]}: {verdict}", actual[3])

    def test_every_mutant_is_judged_and_the_summary_counts_them(self):
        code, steps, mutated, output = self.run_main(["survived", "killed", "killed", "compiler", "killed"])
        self.assertEqual((0, ["unit"] * 5, [False] + [True] * 4), (code, steps, mutated))
        self.assertIn("3 killed, 0 survived, 1 refused by the compiler, 0 stopped by the time limit, 0 could not be run, 0 accepted, of 4 mutant(s)", output)

    def test_the_tests_that_killed_a_mutant_are_recorded_and_a_survivor_is_not(self):
        with tempfile.TemporaryDirectory() as folder:
            kills = pathlib.Path(folder) / "kills.jsonl"
            _, _, _, output = self.run_main(["survived", "killed"], "--part", "1/4", kills=str(kills))
            self.run_main(["survived"] * 6, "--part", "2/4", kills=str(kills))
            self.assertEqual([{"mutant": f"Sample.cs:3 {IDS[0]}",
                               "killedBy": ["HospitalManagement.UnitTests.X.T1", "HospitalManagement.UnitTests.X.T2"]}],
                             [json.loads(line) for line in kills.read_text(encoding="utf-8").splitlines()])
        self.assertIn(f"Sample.cs:3 {IDS[0]}: killed unit X.T1, X.T2\n", output)

    def test_a_failed_baseline_stops_the_run_before_any_mutant(self):
        for status in ("killed", "error", "compiler"):
            code, steps, mutated, _ = self.run_main([status])
            self.assertEqual(("The unit tests must pass on the unchanged code before mutants can be judged.", ["unit"], [False]),
                             (code, steps, mutated))

    def test_report_only_lets_a_survivor_pass_but_not_an_error(self):
        survived = ["survived"] * 6
        self.assertEqual(0, self.run_main(survived, "--part", "1/4", "--report-only")[0])
        self.assertEqual(1, self.run_main(["survived", "error"], "--part", "1/4", "--report-only")[0])

    def test_an_interrupted_run_restores_the_file(self):
        self.assertEqual("interrupted", self.run_main(["survived", KeyboardInterrupt])[0])

    def test_only_mutants_on_changed_lines_run_and_none_without_one(self):
        code, steps, _, output = self.run_main(["survived", "killed", "killed"], "--changed-since", "base", changed={4})
        self.assertEqual((0, 3), (code, len(steps)))
        self.assertIn("constant +1", output)
        self.assertNotIn("operand removed", output)
        self.assertEqual((0, []), self.run_main([], "--changed-since", "base", changed={1})[:2])

    def test_an_accepted_mutant_is_not_run_and_one_that_names_nothing_fails(self):
        def source(comment):
            return SAMPLE.replace("    const", f"    {comment}\n    const")
        accepted = "// Rule mutant accepted: constant +1 `const int Max = 3;` : equivalent, checked again below"
        code, steps, _, output = self.run_main(["survived"] + ["killed"] * 3, source=source(accepted))
        self.assertEqual((0, 4), (code, len(steps)))
        self.assertIn("1 accepted, of 4 mutant(s)", output)
        for wrong in (accepted.replace("Max", "Min"), accepted.replace("+1", "+2"), "// Rule mutant accepted: constant +1 `const int Max = 3;` : short"):
            with self.subTest(wrong):
                code, _, _, output = self.run_main(["survived"] + ["killed"] * 4, source=source(wrong))
                self.assertEqual(1, code)
                self.assertIn("does not exist (any more) or gives no reason", output)

    def test_wrong_arguments_stop_the_run(self):
        for args in (["--changed-since"], ["--changed-since", ""], ["--changed-since", "--list"], ["--reportonly"], ["--part", "5/4"]):
            with self.subTest(args):
                code, steps, _, _ = self.run_main([], *args)
                self.assertIsInstance(code, str)
                self.assertEqual([], steps)

    def test_every_mutant_is_in_exactly_one_part(self):
        listed = [line for k in (1, 2, 3) for line in self.run_main([], "--list", "--part", f"{k}/3")[3].splitlines()]
        self.assertEqual(sorted(f"Sample.cs:{3 if i.startswith('operand') else 4} {i}" for i in IDS), sorted(listed))


class Steps(unittest.TestCase):
    def step(self, code, output):
        process = mock.Mock(returncode=code, communicate=mock.Mock(return_value=(output, None)))
        with mock.patch.object(subprocess, "Popen", return_value=process) as started:
            return rule_mutants.run_step("api"), started.call_args.args[0]

    def test_the_output_decides_and_anything_unclear_is_an_error(self):
        failed = ("  Failed HospitalManagement.ApiTests.X.T2 [1 s]\n  Failed HospitalManagement.ApiTests.X.T1(a: 1) [1 s]\n"
                  "  Failed HospitalManagement.ApiTests.X.T1(a: 2) [1 s]\nFailed!  - Failed:     1, Passed:     2")
        for expected, code, output in (("survived", 0, "Passed!  - Failed:     0, Passed:     3"), ("killed", 1, failed),
                                       ("compiler", 1, "a.cs(1,2): error CS0103: The name 'x' does not exist [p.csproj]"),
                                       ("error", 0, "No test matches the given testcase filter"), ("error", 1, "Docker is not running"),
                                       ("error", 0, failed), ("error", 1, "Failed!  - Failed:     1, Passed:     2")):
            with self.subTest(output):
                self.assertEqual(expected, self.step(code, output)[0][0])

        self.assertEqual("HospitalManagement.ApiTests.X.T1, HospitalManagement.ApiTests.X.T2", self.step(1, failed)[0][1], "every failed test, once")

    def test_a_run_over_its_limit_is_stopped_with_everything_it_started(self):
        # The real Popen: a process that starts another, as `dotnet test` starts its test host. The one it started holds
        # the output open, so communicate() returns only once both are gone; without that this would take 60 seconds.
        with tempfile.TemporaryDirectory() as folder:
            sleep = [sys.executable, "-c", "import time; time.sleep(60)"]
            command = [sys.executable, "-c", f"import subprocess; subprocess.run({sleep!r})"]
            started = time.monotonic()
            real = subprocess.Popen
            with mock.patch.object(subprocess, "Popen", lambda _, **kw: real(command, **kw)), \
                    mock.patch.object(rule_mutants, "ROOT", folder):
                self.assertEqual(("timeout", "still running after 1 s"), rule_mutants.run_step("unit", 1))
            self.assertLess(time.monotonic() - started, 30, "the process it started was left running")

    def test_the_api_and_property_steps_together_run_every_api_test_once(self):
        self.assertEqual(["dotnet", "test", "backend/tests/HospitalManagement.ApiTests", "--filter", "Category!=Property",
                          "-c", "Release", "-p:RunAnalyzers=false"], self.step(0, "")[1])
        self.assertEqual(["backend/tests/HospitalManagement.ApiTests", "--filter", "Category=Property"], rule_mutants.STEPS["property"])
        self.assertEqual(["backend/tests/HospitalManagement.UnitTests"], rule_mutants.STEPS["unit"])


if __name__ == "__main__":
    unittest.main()
