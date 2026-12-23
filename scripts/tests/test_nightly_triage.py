"""Tests for scripts/nightly_triage.py: the nightly-failure issues get a pass note only after the latest failure, a re-run
counts only on an environment issue, nothing is closed, and an untriaged issue gets one reminder after 1 working day
(QUALITY_GATES §3, §4). Run: python3 -I -m unittest discover -s scripts/tests

Risk: R-123, R-079, R-121

gh is replaced by FakeGh, which records every call; no test reaches GitHub.
"""
import datetime
import pathlib
import subprocess
import sys
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent.parent))
import nightly_triage as triage  # noqa: E402

UTC = datetime.timezone.utc
ROOT = pathlib.Path(__file__).resolve().parents[2]
URL = "https://github.com/o/r/actions/runs/7"
FAILED = {"body": triage.failure_text("E2E", "failure", "abc", "https://github.com/o/r/actions/runs/1")}
PASSED = {"body": triage.pass_text("E2E", "abc", "https://github.com/o/r/actions/runs/3", 1)}
CANCELLED = {"body": triage.failure_text("E2E", "cancelled", "abc", "https://github.com/o/r/actions/runs/4")}
PERSON = {"body": "Looks like Keycloak did not start; I will check."}
# Wednesday 2026-12-16 10:00 UTC: no issue below is overdue at this time unless the test says so.
NOW = datetime.datetime(2026, 12, 16, 10, 0, tzinfo=UTC)


def at(day, hour, minute=0):
    """A time in December 2026, UTC. The 11th is a Friday."""
    return datetime.datetime(2026, 12, day, hour, minute, tzinfo=UTC)


def issue(number=91, workflow="E2E", labels=("nightly-failure",), assignees=(), created="2026-12-16T03:00:00Z"):
    return {"number": number, "title": triage.title(workflow), "labels": [{"name": n} for n in labels],
            "assignees": [{"login": a} for a in assignees], "createdAt": created}


class FakeGh:
    def __init__(self, issues=(), comments=None, fail=False):
        self.issues, self.comment_list, self.fail, self.calls = list(issues), comments or {}, fail, []

    def open_issues(self):
        if self.fail:
            raise RuntimeError("gh issue list failed: HTTP 502")
        return self.issues

    def comments(self, number):
        return self.comment_list.get(number, [])

    def comment(self, number, body):
        self.calls.append(("comment", number, body))

    def create(self, workflow, body):
        self.calls.append(("create", workflow, body))

    def add_label(self, number, name):
        self.calls.append(("label", number, name))
        for found in self.issues:
            if found["number"] == number:
                found["labels"].append({"name": name})


def run(gh, workflow="E2E", conclusion="success", attempt=1, now=NOW):
    return triage.report(gh, workflow, conclusion, "abc", URL, attempt, now)


class PassCommentTests(unittest.TestCase):
    def test_first_pass_after_failure_comments_once_with_run_url(self):
        gh = FakeGh([issue()], {91: [FAILED, PERSON]})
        run(gh)
        self.assertEqual(gh.calls, [("comment", 91, triage.pass_text("E2E", "abc", URL, 1))])
        self.assertIn(URL, gh.calls[0][2], "the comment links the run that passed")

    def test_pass_after_a_pass_note_comments_nothing(self):
        # Positive control: test_first_pass_after_failure_comments_once_with_run_url.
        gh = FakeGh([issue()], {91: [FAILED, PASSED, PERSON]})
        run(gh)
        self.assertEqual(gh.calls, [])

    def test_pass_after_new_failure_following_old_pass_comments_again(self):
        gh = FakeGh([issue()], {91: [FAILED, PASSED, FAILED]})
        run(gh)
        self.assertEqual([call[0] for call in gh.calls], ["comment"])

    def test_pass_on_an_issue_with_no_comment_counts_the_issue_body_as_the_failure(self):
        gh = FakeGh([issue()], {91: []})
        run(gh)
        self.assertEqual([call[0] for call in gh.calls], ["comment"])

    def test_pass_with_no_open_issue_does_nothing(self):
        # Positive control: the first test, where the issue exists.
        gh = FakeGh([issue(number=112, workflow="Flaky tests")], {112: [FAILED]})
        log = run(gh)
        self.assertEqual(gh.calls, [])
        self.assertEqual(log, ["passed; no open issue for this workflow"])

    def test_rerun_counts_only_with_triage_environment(self):
        cases = (
            (1, ("nightly-failure",), 1),
            (2, ("nightly-failure",), 0),
            (2, ("nightly-failure", "triage: environment"), 1),
            (3, ("nightly-failure", "triage: environment"), 1),
            (2, ("nightly-failure", "triage: test"), 0),
            (2, ("nightly-failure", "triage-overdue"), 0),
        )
        for attempt, labels, expected in cases:
            with self.subTest(attempt=attempt, labels=labels):
                gh = FakeGh([issue(labels=labels, assignees=("anita",))], {91: [FAILED]})
                run(gh, attempt=attempt)
                self.assertEqual(gh.calls, [("comment", 91, triage.pass_text("E2E", "abc", URL, attempt))] * expected)

    def test_rerun_comment_says_why_it_counts(self):
        gh = FakeGh([issue(labels=("nightly-failure", "triage: environment"))], {91: [FAILED]})
        run(gh, attempt=2)
        self.assertEqual(gh.calls[0][2], triage.pass_text("E2E", "abc", URL, 2))
        self.assertIn("This was attempt 2; it counts because the issue is labelled `triage: environment`.",
                      gh.calls[0][2])

    def test_pass_text_says_it_proves_only_one_pass(self):
        self.assertEqual(triage.pass_text("E2E", "abc", URL, 1), (
            "<!-- nightly-failure: passed -->\n"
            f"The next scheduled run of **E2E** passed on `abc`: {URL}\n\n"
            "This says only that the workflow passed once. It does not close the issue or prove the cause is fixed; "
            "a person closes it.\n"))

    def test_flaky_tests_pass_comment_says_one_pass_proves_nothing(self):
        flaky = triage.pass_text("Flaky tests", "abc", URL, 1)
        self.assertEqual(flaky, (
            "<!-- nightly-failure: passed -->\n"
            f"The next scheduled run of **Flaky tests** passed on `abc`: {URL}\n\n"
            "This says only that the workflow passed once. It does not close the issue or prove the cause is fixed; "
            "a person closes it. One pass does not prove the flaky test is fixed: QUALITY_GATES §3 asks for it to be "
            "reproduced and its cause found.\n"))
        self.assertNotIn("flaky test is fixed", triage.pass_text("E2E", "abc", URL, 1))

    def test_title_match_is_exact_and_needs_the_label(self):
        near_misses = [
            {**issue(number=1), "title": "Nightly failure: E2E2"},
            {**issue(number=2), "title": "nightly failure: E2E"},
            {**issue(number=3), "title": "Nightly failure: E2E (old)"},
            issue(number=4, labels=()),
        ]
        gh = FakeGh(near_misses, {n: [FAILED] for n in range(1, 6)})
        run(gh)
        self.assertEqual(gh.calls, [])
        gh = FakeGh([*near_misses, issue(number=5)], {n: [FAILED] for n in range(1, 6)})
        run(gh)
        self.assertEqual([(call[0], call[1]) for call in gh.calls], [("comment", 5)])


class FailureTests(unittest.TestCase):
    def test_failure_with_no_open_issue_opens_one(self):
        gh = FakeGh([])
        run(gh, conclusion="failure")
        self.assertEqual(gh.calls, [("create", "E2E", triage.failure_text("E2E", "failure", "abc", URL))])

    def test_failure_on_an_open_issue_comments(self):
        gh = FakeGh([issue()])
        run(gh, conclusion="timed_out")
        self.assertEqual(gh.calls, [("comment", 91, triage.failure_text("E2E", "timed_out", "abc", URL))])

    def test_issue_body_names_labels_assignee_and_deadline(self):
        self.assertEqual(triage.failure_text("E2E", "failure", "abc", URL), (
            "<!-- nightly-failure: failed -->\n"
            f"The scheduled run of **E2E** ended `failure` on `abc`: {URL}\n\n"
            "Next step (QUALITY_GATES §3, §4): do not re-run it to green. Within 1 working day, classify the failure "
            "with one label (`triage: product`, `triage: test`, `triage: environment`, `triage: unknown`) and assign "
            "an owner. Fill in the flaky-test or incident template (§6) here. A person closes this issue.\n"))

    def test_a_cancelled_run_is_reported_with_its_possible_causes(self):
        text = (
            "<!-- nightly-failure: failed -->\n"
            f"The scheduled run of **E2E** ended `cancelled` on `abc`: {URL}\n\n"
            "Next step (QUALITY_GATES §3, §4): do not re-run it to green. Within 1 working day, classify the failure "
            "with one label (`triage: product`, `triage: test`, `triage: environment`, `triage: unknown`) and assign "
            "an owner. Fill in the flaky-test or incident template (§6) here. A person closes this issue.\n\n"
            "`cancelled` means the run did not finish, so its checks are not verified. Possible causes: a job reached "
            "its time limit (`timeout-minutes`), a person cancelled it, or a newer run on the same commit replaced it. "
            "The run's annotations say which.\n")
        # Attempt 2: the re-run rule is about passes only, a cancelled re-run is still a run that did not finish.
        for issues, attempt, expected in (([], 1, ("create", "E2E", text)), ([issue()], 1, ("comment", 91, text)),
                                          ([issue()], 2, ("comment", 91, text))):
            with self.subTest(issues=len(issues), attempt=attempt):
                gh = FakeGh(issues)
                run(gh, conclusion="cancelled", attempt=attempt)
                self.assertEqual(gh.calls, [expected])

    def test_a_pass_after_a_cancelled_night_is_noted_once(self):
        gh = FakeGh([issue()], {91: [FAILED, PASSED, CANCELLED]})
        run(gh)
        self.assertEqual(gh.calls, [("comment", 91, triage.pass_text("E2E", "abc", URL, 1))],
                         "a cancelled night reopens the wait for a pass")
        gh = FakeGh([issue()], {91: [FAILED, PASSED, CANCELLED, PASSED]})
        run(gh)
        self.assertEqual(gh.calls, [])

    def test_the_deadline_is_the_one_quality_gates_states(self):
        text = (ROOT / "docs" / "testing" / "QUALITY_GATES.md").read_text(encoding="utf-8")
        gates = text.split("## 3. Flaky tests", 1)[1].split("## 5.", 1)[0]  # §3 and §4, where the rule is written
        self.assertIn(f"Within {triage.DEADLINE} (24 hours of Monday to Friday, UTC)", gates)
        for label in (*triage.CLASSIFICATIONS, triage.OVERDUE):
            self.assertIn(f"`{label}`", gates)

    def test_nothing_ever_closes_an_issue(self):
        gh = FakeGh([issue(created="2026-12-01T03:00:00Z")], {91: [FAILED]})
        run(gh)
        run(gh, conclusion="failure")
        self.assertEqual([call[0] for call in gh.calls], ["comment", "comment", "label", "comment"])
        source = (ROOT / "scripts" / "nightly_triage.py").read_text(encoding="utf-8")
        self.assertNotIn('"close"', source)

    def test_gh_failure_is_not_silent(self):
        with self.assertRaisesRegex(RuntimeError, "HTTP 502"):
            run(FakeGh(fail=True))


class GhTests(unittest.TestCase):
    """The real Gh class and main(), with subprocess.run replaced: a failing gh call fails the step (R-079)."""

    def test_a_failing_gh_call_raises_with_its_error(self):
        failed = subprocess.CompletedProcess([], 1, stdout="", stderr="HTTP 502: Bad Gateway")
        with mock.patch.object(triage.subprocess, "run", return_value=failed):
            with self.assertRaisesRegex(RuntimeError, "^gh issue list failed: HTTP 502: Bad Gateway$"):
                triage.Gh("o/r").open_issues()

    def test_calls_name_the_repository_and_send_the_body_on_stdin(self):
        answers = [subprocess.CompletedProcess([], 0, stdout='{"comments": [{"body": "x"}]}', stderr=""),
                   subprocess.CompletedProcess([], 0, stdout="", stderr="")]
        with mock.patch.object(triage.subprocess, "run", side_effect=answers) as called:
            gh = triage.Gh("o/r")
            self.assertEqual(gh.comments(91), [{"body": "x"}])
            gh.comment(91, "the body")
        self.assertEqual(called.call_args_list[0].args[0],
                         ["gh", "issue", "view", "91", "--json", "comments", "--repo", "o/r"])
        self.assertEqual(called.call_args_list[1].args[0],
                         ["gh", "issue", "comment", "91", "--body-file", "-", "--repo", "o/r"])
        self.assertEqual(called.call_args_list[1].kwargs["input"], "the body")

    def test_main_reports_a_gh_failure_and_returns_1(self):
        failed = subprocess.CompletedProcess([], 1, stdout="", stderr="HTTP 502")
        env = {"REPO": "o/r", "WORKFLOW": "E2E", "CONCLUSION": "success", "SHA": "abc", "RUN_URL": URL,
               "RUN_ATTEMPT": "1"}
        with mock.patch.object(triage.subprocess, "run", return_value=failed), \
                mock.patch.dict(triage.os.environ, env, clear=True), \
                mock.patch("builtins.print") as printed:
            self.assertEqual(triage.main(), 1)
        self.assertEqual(printed.call_args.args[0], "::error::Nightly triage failed: gh issue list failed: HTTP 502")

    def test_main_with_working_gh_returns_0(self):
        # Positive control for the test above.
        ok = subprocess.CompletedProcess([], 0, stdout="[]", stderr="")
        env = {"REPO": "o/r", "WORKFLOW": "E2E", "CONCLUSION": "success", "SHA": "abc", "RUN_URL": URL}
        with mock.patch.object(triage.subprocess, "run", return_value=ok), \
                mock.patch.dict(triage.os.environ, env, clear=True), \
                mock.patch("builtins.print") as printed:
            self.assertEqual(triage.main(), 0)
        self.assertEqual(printed.call_args.args[0], "passed; no open issue for this workflow")


class DeadlineTests(unittest.TestCase):
    def test_overdue_boundary_on_weekdays(self):
        created = at(15, 3)  # Tuesday
        self.assertEqual([triage.is_overdue(created, now) for now in (at(16, 2, 59), at(16, 3), at(16, 3, 1))],
                         [False, False, True])

    def test_overdue_skips_the_weekend(self):
        created = at(11, 3)  # Friday
        self.assertEqual([triage.is_overdue(created, now) for now in (at(12, 23), at(13, 23), at(14, 3), at(14, 3, 1))],
                         [False, False, False, True])

    def test_an_issue_opened_on_saturday_starts_counting_on_monday(self):
        created = at(12, 10)  # Saturday
        self.assertEqual([triage.is_overdue(created, now) for now in (at(15, 0), at(15, 0, 1))], [False, True])


class SweepTests(unittest.TestCase):
    OLD = "2026-12-14T03:00:00Z"  # Monday: overdue at NOW (Wednesday 10:00)

    def test_sweep_flags_unowned_or_unclassified_once(self):
        cases = (
            (("nightly-failure", "triage: test"), ("anita",), []),
            (("nightly-failure", "triage: test"), (), ["owner (assignee)"]),
            (("nightly-failure",), ("anita",), ["`triage:` label"]),
            (("nightly-failure",), (), ["owner (assignee)", "`triage:` label"]),
            (("nightly-failure", "triage-overdue"), (), None),
        )
        for labels, assignees, missing in cases:
            with self.subTest(labels=labels, assignees=assignees):
                gh = FakeGh([issue(number=112, workflow="Flaky tests", labels=labels, assignees=assignees,
                                   created=self.OLD)])
                run(gh)
                expected = [] if not missing else [("comment", 112, triage.overdue_text(missing)),
                                                   ("label", 112, "triage-overdue")]
                self.assertEqual(gh.calls, expected)

    def test_overdue_text(self):
        self.assertEqual(triage.overdue_text(["owner (assignee)", "`triage:` label"]), (
            "Triage overdue (QUALITY_GATES §3): this issue is older than 1 working day and has no owner (assignee) "
            "and no `triage:` label. Classify it with one `triage:` label and assign an owner. This reminder is posted "
            "once; the label `triage-overdue` marks it.\n"))

    def test_a_new_issue_is_not_flagged(self):
        # Positive control: test_sweep_flags_unowned_or_unclassified_once, with an older issue.
        gh = FakeGh([issue(created="2026-12-16T03:00:00Z")], {91: [FAILED, PASSED]})
        run(gh)
        self.assertEqual(gh.calls, [])

    def test_sweep_from_codeql_run_flags_other_workflows_issue(self):
        gh = FakeGh([issue(number=91, workflow="E2E", created=self.OLD)])
        run(gh, workflow="CodeQL")
        self.assertEqual([(call[0], call[1]) for call in gh.calls], [("comment", 91), ("label", 91)])


if __name__ == "__main__":
    unittest.main()
