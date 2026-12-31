"""The mutation check of a pull request (G9) mutates what that pull request changes, in one job per area, and its last
job, the required check, is green only when every one of them passed (Q-203). Run:
python3 -I -m unittest discover -s scripts/tests

Risk: R-074, R-079

The step scripts are taken from mutation.yml and run (bash_support.py). The base commit is found in a real repository in
a temporary folder, with the real git.
"""
import json
import os
import pathlib
import re
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from bash_support import ROOT, bash, make_stubs, run_bash, step_script, write  # noqa: E402
sys.path.insert(0, str(ROOT / "scripts"))
import rule_mutants  # noqa: E402

MUTATION = (ROOT / ".github" / "workflows" / "mutation.yml").read_text(encoding="utf-8")
CONTROLLERS = ["controllers 1/3", "controllers 2/3", "controllers 3/3"]
DTOS = ["dtos 1/5", "dtos 2/5", "dtos 3/5", "dtos 4/5", "dtos 5/5"]
RULES = ["rules 1/3", "rules 2/3", "rules 3/3"]
# One changed file of each area, and the jobs it needs.
AREAS = (("backend/Services/PatientService.cs", ["services", *RULES]),
         ("backend/api/Auth/PatientAccessPolicy.cs", ["api", *RULES]),
         ("backend/api/Auth/UserSyncMiddleware.cs", ["auth", *RULES]),
         ("backend/api/Infrastructure/TransactionalWriteFilter.cs", ["infrastructure", *RULES]),
         ("backend/Data/NurseLocking.cs", ["data"]),
         ("frontend-web/src/App.tsx", ["frontend"]),
         ("backend/api/Controllers/UserController.cs", ["endpoints", *CONTROLLERS, *RULES]),
         ("backend/Domain/Dtos/NurseDtos.cs", DTOS),
         ("backend/Domain/Constants/PatientRules.cs", RULES))
VARIABLES = ("SERVICES", "API", "AUTH", "FRONTEND", "CONTROLLERS", "INFRASTRUCTURE", "DATA", "ENDPOINTS", "DTOS",
             "RULES")
UNSET = dict.fromkeys(VARIABLES, "")


def job(name):
    """The text of one job, from its key to the next job's key or the comment above it."""
    start = MUTATION.index(f"\n  {name}:\n")
    following = re.search(r"\n  (?:[a-z][\w-]*:\n|# )", MUTATION[start + 1:])
    return MUTATION[start:start + 1 + following.start()] if following else MUTATION[start:]


def run_step(marker, workflow=MUTATION, hunk=False, **env):
    with tempfile.TemporaryDirectory() as folder:
        make_stubs(folder)
        if hunk:  # `git diff -U0` of a frontend file answers with changed lines 3 to 4
            stub = pathlib.Path(folder) / "bin" / "git"
            text = stub.read_text(encoding="utf-8")
            write(stub, text.replace("  diff) ", '  diff) if [ "$2" = -U0 ]; then echo "@@ -3,0 +3,2 @@"; exit 0; fi; '))
        script = write(pathlib.Path(folder) / "step.sh", step_script(workflow, marker))
        return run_bash(["-e", script.as_posix()], folder, folder, **env)


def jobs_for(*changed):
    run = run_step("- id: diff", hunk=True, BASE_SHA="base", STUB_CHANGED="".join(f"{f}\n" for f in changed))
    assert run.code == 0, run.stderr
    return json.loads(re.search(r"^parts=(.*)$", run.output, re.M).group(1))


class MergedRepository:
    """A real repository with a pull request merged into a master that moved since it was opened."""

    def git(self, *args):
        return subprocess.run(["git", "-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c",
                               "commit.gpgsign=false", *args], cwd=self.repo, check=True, capture_output=True,
                              text=True, env=self.environment).stdout.strip()

    def commit(self, name):
        (self.repo / name).write_text(name, encoding="utf-8")
        self.git("add", name)
        self.git("commit", "-q", "-m", name)
        return self.git("rev-parse", "HEAD")

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.repo = pathlib.Path(folder.name) / "repo"
        self.repo.mkdir()
        # Without the variables a Git hook sets, which would point these commands at the real repository.
        self.environment = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
        self.git("init", "-q", "-b", "master")
        self.opened_on = self.commit("start.txt")
        self.git("checkout", "-q", "-b", "feature")
        self.head = self.commit("mine.txt")
        self.git("checkout", "-q", "master")
        self.newer_master = self.commit("theirs.txt")
        self.git("merge", "-q", "--no-ff", "-m", "merge", "feature")


class BaseCommit(MergedRepository, unittest.TestCase):
    """The base is the master this pull request was merged into, not the older one the event names."""

    def base(self, **env):
        output = self.repo.parent / "output"
        output.write_text("", encoding="utf-8")
        values = {"EVENT": "pull_request", "HEAD_SHA": self.head, "BEFORE_SHA": "", **env}
        run = subprocess.run([bash(), "-e", "-c", step_script(MUTATION, "- id: base")], cwd=self.repo, text=True,
                             capture_output=True, env={**self.environment, "GITHUB_OUTPUT": output.as_posix(), **values})
        return run.returncode, output.read_text(encoding="utf-8")

    def test_a_pull_request_is_compared_with_the_master_it_was_merged_into(self):
        self.assertEqual((0, f"sha={self.newer_master}\n"), self.base())
        self.assertEqual("mine.txt", self.git("diff", "--name-only", f"{self.newer_master}...HEAD"))
        # Precondition (rule 18): the older base would have added the other pull request's file.
        self.assertEqual("mine.txt\ntheirs.txt", self.git("diff", "--name-only", f"{self.opened_on}...HEAD"))

    def test_a_checkout_that_is_not_this_pull_requests_merge_commit_fails(self):
        self.assertEqual((1, ""), self.base(HEAD_SHA=self.opened_on), "merges another head")
        self.git("checkout", "-q", "feature")
        self.assertEqual((1, ""), self.base(), "no merge commit")
        self.git("merge", "-q", "--no-ff", "-m", "update", self.newer_master)
        self.assertEqual((1, ""), self.base(HEAD_SHA=self.git("rev-parse", "HEAD")), "a head that merged master")

    def test_a_merge_of_more_than_this_pull_request_fails(self):
        self.git("checkout", "-q", "-b", "other", self.opened_on)
        self.commit("other.txt")
        self.git("checkout", "-q", "-B", "master", self.newer_master)
        self.git("merge", "-q", "-m", "merge", "feature", "other")
        self.assertEqual(self.head, self.git("rev-parse", "HEAD^2"), "precondition: merged as second parent")
        self.assertEqual((1, ""), self.base())

    def test_a_push_is_compared_with_the_commit_before_it(self):
        self.assertEqual((0, f"sha={self.newer_master}\n"),
                         self.base(EVENT="push", HEAD_SHA="", BEFORE_SHA=self.newer_master))

    def test_a_push_without_a_known_commit_before_it_fails(self):
        for before in ("", "0" * 40):
            with self.subTest(before):
                self.assertEqual((1, ""), self.base(EVENT="push", HEAD_SHA="", BEFORE_SHA=before))

    def test_every_comparison_uses_this_base(self):
        self.assertIn("      base: ${{ steps.base.outputs.sha }}\n", job("changes"))
        self.assertIn("          BASE_SHA: ${{ steps.base.outputs.sha }}\n", job("changes"))
        self.assertIn("      BASE_SHA: ${{ needs.changes.outputs.base }}\n", job("changed-code-parts"))
        self.assertEqual(2, len(re.findall(r"BASE_SHA: ", MUTATION)), "no other source of the base")
        self.assertNotIn("pull_request.base.sha", MUTATION)

    def test_both_jobs_that_compare_check_out_the_whole_history(self):
        for name in ("changes", "changed-code-parts"):
            with self.subTest(name):
                self.assertRegex(job(name), r"      - uses: actions/checkout@\S+ # \S+\n        with:\n          fetch-depth: 0\b")


class CheckedContent(MergedRepository, unittest.TestCase):
    """The name of a content holds its files and its base, and only a push asks whether it was checked (Q-222)."""

    def content(self, event, answer="", code=0):
        folder = pathlib.Path(tempfile.mkdtemp(dir=self.repo.parent))
        calls, output = folder / "calls", folder / "output"
        write(folder / "python3", f'#!/usr/bin/env bash\necho "$@" >> "{calls.as_posix()}"\nprintf "%s" "{answer}"\nexit {code}\n')
        output.write_text("", encoding="utf-8")
        run = subprocess.run([bash(), "-e", "-c", step_script(MUTATION, "- id: content")], cwd=self.repo, text=True,
                             capture_output=True, env={**self.environment, "PATH": f"{folder}{os.pathsep}{os.environ['PATH']}",
                                                       "GITHUB_OUTPUT": output.as_posix(), "EVENT": event, "BASE": "abc"})
        self.assertEqual(0, run.returncode, run.stderr)
        return output.read_text(encoding="utf-8"), calls.read_text(encoding="utf-8") if calls.exists() else ""

    def test_a_push_asks_for_the_merged_head_and_a_pull_request_does_not(self):
        name = f"mutation-passed-{self.git('rev-parse', 'HEAD^{tree}')}-abc"
        self.assertEqual((f"name={name}\n", ""), self.content("pull_request"))
        self.assertEqual((f"name={name}\nchecked=https://x/1\n", f"-I scripts/checked_content.py {name} {self.head}\n"),
                         self.content("push", "https://x/1"))

    def test_a_script_that_fails_leaves_everything_to_run(self):
        self.assertIn("\nchecked=\n", self.content("push", code=1)[0])

    def test_a_push_without_a_merge_asks_without_a_head(self):
        self.commit("direct.txt")
        output, calls = self.content("push")
        self.assertIn("\nchecked=\n", output)
        self.assertRegex(calls, r"^-I scripts/checked_content\.py mutation-passed-\w+-abc \n$")

    def test_the_changes_are_read_unless_this_content_was_checked(self):
        text = job("changes")
        self.assertIn("      - id: diff\n        if: steps.content.outputs.checked == ''\n", text)
        self.assertIn("      checked: ${{ steps.content.outputs.checked }}\n", text)
        self.assertIn("      content: ${{ steps.content.outputs.name }}\n", text)
        self.assertIn("          BASE: ${{ steps.base.outputs.sha }}\n", text)
        self.assertIn("      CHECKED: ${{ needs.changes.outputs.checked }}\n", job("changed-code"))


class JobsOfAChange(unittest.TestCase):
    def test_each_area_gets_its_jobs_and_all_areas_together_get_all(self):
        for changed, expected in AREAS:
            with self.subTest(changed):
                self.assertEqual(expected, jobs_for(changed))
        self.assertEqual(sorted({part for _, expected in AREAS for part in expected}), sorted(jobs_for(*(f for f, _ in AREAS))))

    def test_a_change_outside_the_areas_gets_no_job(self):
        self.assertEqual([], jobs_for("docs/x.md"))

    def test_a_script_alone_gets_the_jobs_of_its_sample_file(self):
        self.assertEqual(CONTROLLERS, jobs_for("scripts/authz_mutants.py"))
        self.assertEqual(DTOS + RULES, jobs_for("scripts/validation_mutants.py"), "rule_mutants.py uses it")
        self.assertEqual(RULES, jobs_for("scripts/rule_mutants.py"))

    def test_rule_mutants_get_the_changed_files_and_the_base_or_one_whole_sample(self):
        def rules(*changed):
            run = run_step("- id: diff", BASE_SHA="base", STUB_CHANGED="".join(f"{f}\n" for f in changed))
            self.assertEqual(0, run.code, run.stderr)
            return re.search(r"^rules=(.*)$", run.output, re.M).group(1)
        service, constants = "backend/Services/UserService/UserService.cs", "backend/Domain/Constants/PatientRules.cs"
        self.assertEqual(f"{service} {constants} --changed-since base",
                         rules(service, constants, "backend/Domain/Dtos/UserDtos.cs", "scripts/rule_mutants.py"))
        self.assertEqual("backend/Services/NurseService/NurseService.cs", rules("scripts/rule_mutants.py"))
        self.assertEqual("", rules("backend/Domain/Entities/Nurse.cs"))
        api = [f"backend/api/{name}.cs" for name in ("Controllers/UserController", "Auth/Policies", "Infrastructure/OutboxDispatcher")]
        self.assertEqual(f"{' '.join(api)} --changed-since base", rules(*api))
        self.assertEqual("", rules("backend/api/Program.cs"))

    def test_every_file_the_script_mutates_at_night_is_mutated_when_a_pull_request_changes_it(self):
        files = sorted(path.relative_to(ROOT).as_posix() for pattern in rule_mutants.SCOPE for path in ROOT.glob(pattern)
                       if not {"bin", "obj"} & set(path.parts))
        self.assertGreater(len(files), 40, "the real files were read")
        run = run_step("- id: diff", BASE_SHA="base", STUB_CHANGED="".join(f"{f}\n" for f in files))
        self.assertEqual(files, re.search(r"^rules=(.*) --changed-since base$", run.output, re.M).group(1).split(" "))

    def test_each_job_gets_the_variable_of_its_own_area_only(self):
        # The conditions are read from the workflow, so a mistyped name leaves its job without an area.
        conditions = dict(re.findall(r"^      ([A-Z]+): \$\{\{ (.*) && needs\.changes\.outputs\.\w+ \|\| '' \}\}$",
                                     job("changed-code-parts"), re.M))
        self.assertEqual(sorted(VARIABLES), sorted(conditions))

        def holds(condition, part):
            exact = re.fullmatch(r"matrix\.part == '([a-z]+)'", condition)
            return part == exact.group(1) if exact else part.startswith(
                re.fullmatch(r"startsWith\(matrix\.part, '([a-z]+ )'\)", condition).group(1))

        for _, parts in AREAS:
            for part in parts:
                with self.subTest(part):
                    self.assertEqual([part.split(" ")[0].upper()], [v for v in VARIABLES if holds(conditions[v], part)])
        for variable in VARIABLES:
            with self.subTest(variable):
                self.assertIn(f"      {variable}: ${{{{ {conditions[variable]} && needs.changes.outputs.{variable.lower()} ",
                              job("changed-code-parts"))
                self.assertIn(f"      {variable.lower()}: ${{{{ steps.diff.outputs.{variable.lower()} }}}}\n", job("changes"))
                self.assertIn(f"      {variable}: ${{{{ needs.changes.outputs.{variable.lower()} }}}}\n", job("changed-code"))

    def test_a_job_without_exactly_one_area_or_without_a_base_fails(self):
        marker = "- name: This part has one area and a base commit"
        for expected, env in ((0, {"DATA": "true"}), (1, {}), (1, {"DATA": "true", "DTOS": "a.cs"}),
                              (1, {"DATA": "true", "BASE_SHA": ""})):
            with self.subTest(env):
                self.assertEqual(expected, run_step(marker, **{**UNSET, "PART": "data", "BASE_SHA": "abc", **env}).code)

    def test_the_attribute_scripts_get_the_part_of_their_job(self):
        text = job("changed-code-parts")
        self.assertIn("      PART: ${{ matrix.part }}\n", text)
        for script, files in (("authz", "$CONTROLLERS"), ("validation", "$DTOS"), ("rule", "$RULES")):
            self.assertIn(f'        run: python3 -I scripts/{script}_mutants.py {files} --part "${{PART#* }}"\n', text)
        self.assertEqual("2/3", subprocess.run([bash(), "-c", 'PART="controllers 2/3"; printf %s "${PART#* }"'],
                                               capture_output=True, text=True).stdout)

    def test_every_job_runs_and_none_may_fail_unseen(self):
        text = job("changed-code-parts")
        self.assertIn("      parts: ${{ steps.diff.outputs.parts }}\n", job("changes"))
        self.assertIn("        part: ${{ fromJSON(needs.changes.outputs.parts) }}\n", text)
        self.assertIn("    if: needs.changes.outputs.parts != '[]' && needs.changes.outputs.parts != ''\n", text)
        self.assertIn("      fail-fast: false", text)
        self.assertNotRegex(MUTATION, r"(?m)^\s+(?:exclude|include|continue-on-error):")


class RequiredCheck(unittest.TestCase):
    def test_it_always_runs_after_both_jobs_under_the_required_name(self):
        text = job("changed-code")
        self.assertIn("    name: Mutation testing of changed code\n    needs: [changes, changed-code-parts]\n"
                      "    if: ${{ always() && (github.event_name == 'pull_request' || github.event_name == 'push') }}\n",
                      text)
        self.assertIn("          RESULT: ${{ needs.changes.result }}\n", text)
        self.assertIn("          PARTS: ${{ needs.changes.outputs.parts }}\n"
                      "          RESULT: ${{ needs.changed-code-parts.result }}\n", text)

    def passed(self, parts, result, **areas):
        return run_step("- name: Every part passed", PARTS=parts, RESULT=result, **{**UNSET, **areas})

    def test_it_passes_only_when_every_part_passed_or_nothing_changed(self):
        self.assertEqual(0, self.passed('["data"]', "success", DATA="true").code)
        self.assertEqual(0, self.passed("[]", "skipped").code)
        for parts, result, areas in (('["data"]', "failure", {"DATA": "true"}), ('["data"]', "cancelled", {"DATA": "true"}),
                                     ('["data"]', "skipped", {"DATA": "true"}), ("[]", "skipped", {"DATA": "true"}),
                                     ("[]", "success", {"DATA": "true"}), ("", "success", {"DATA": "true"}),
                                     ("", "skipped", {}), ("", "", {}), ("[]", "failure", {}), ("[]", "success", {}),
                                     ('["data"]', "success", {}), ('["data"]', "skipped", {})):
            with self.subTest(parts=parts, result=result, areas=areas):
                self.assertEqual(1, self.passed(parts, result, **areas).code)

    def test_content_a_pull_request_passed_with_needs_no_part_but_any_other_state_fails(self):
        url = "https://github.com/o/r/actions/runs/1"
        self.assertEqual(0, self.passed("", "skipped", CHECKED=url).code)
        for parts, result, env in (("", "skipped", {}), ("", "failure", {"CHECKED": url}), ("", "success", {"CHECKED": url}),
                                   ('["data"]', "skipped", {"CHECKED": url}), ("", "skipped", {"CHECKED": url, "DATA": "true"})):
            with self.subTest(parts=parts, result=result, env=env):
                self.assertEqual(1, self.passed(parts, result, **env).code)

    def test_only_a_pull_request_whose_parts_passed_writes_down_its_content(self):
        text = job("changed-code")
        condition = "        if: github.event_name == 'pull_request' && needs.changes.outputs.parts != '[]'\n"
        self.assertEqual(2, text.count(condition), "without always(), so not after a failed step")
        self.assertLess(text.index("- name: Every part passed"), text.index(condition))
        self.assertIn("          name: ${{ needs.changes.outputs.content }}\n", text)

    def test_a_part_that_did_not_finish_is_named_as_not_verified(self):
        self.assertIn("so its mutants are not verified.", self.passed('["data"]', "cancelled", DATA="true").summary)


class SummaryScript(unittest.TestCase):
    def test_the_gate_without_a_base_commit_stops_instead_of_finding_no_changed_line(self):
        with tempfile.TemporaryDirectory() as folder:
            report = pathlib.Path(folder) / "report.json"
            report.write_text('{"files": {}}', encoding="utf-8")
            for base, expected in (([""], 1), ([], 1), (["HEAD"], 0)):
                with self.subTest(base):
                    run = subprocess.run([sys.executable, "-I", str(ROOT / "scripts" / "mutation_summary.py"), str(report),
                                          *base, "--fail-on-changed"], capture_output=True, text=True)
                    self.assertEqual((expected, bool(expected)), (run.returncode, "needs the base commit" in run.stderr))


if __name__ == "__main__":
    unittest.main()
