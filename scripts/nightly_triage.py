"""Keeps the `nightly-failure` issues triaged, as QUALITY_GATES §3 (*Triage of a nightly failure*) and §4 describe. Run
by .github/workflows/nightly-failure.yml after every completed scheduled run of the workflows it listens to. Plain gh,
no AI.

Usage: python3 -I scripts/nightly_triage.py
Reads REPO, WORKFLOW, RUN_URL, SHA, CONCLUSION and RUN_ATTEMPT from the environment. It reports the run on the
workflow's issue (opens it, or comments a failure or the first pass after one), then posts the one overdue reminder on
every open issue that needs it. It never closes an issue.

A failing gh call fails the step (exit 1): a report that was not written must not look written.
"""
import datetime
import json
import os
import subprocess
import sys

LABEL = "nightly-failure"
OVERDUE = "triage-overdue"
CLASSIFICATIONS = ("triage: product", "triage: test", "triage: environment", "triage: unknown")
DEADLINE = "1 working day"
FAILED_MARK = "<!-- nightly-failure: failed -->"
PASSED_MARK = "<!-- nightly-failure: passed -->"
# GitHub gives a job over its timeout-minutes the conclusion `cancelled`, the same as a cancel by a person (R-121).
CANCELLED_NOTE = ("\n`cancelled` means the run did not finish, so its checks are not verified. Possible causes: a job "
                  "reached its time limit (`timeout-minutes`), a person cancelled it, or a newer run on the same commit "
                  "replaced it. The run's annotations say which.\n")
WORKING_DAY = datetime.timedelta(hours=24)


def title(workflow):
    return f"Nightly failure: {workflow}"


def failure_text(workflow, conclusion, sha, url):
    labels = ", ".join(f"`{label}`" for label in CLASSIFICATIONS)
    return (f"{FAILED_MARK}\nThe scheduled run of **{workflow}** ended `{conclusion}` on `{sha}`: {url}\n\n"
            f"Next step (QUALITY_GATES §3, §4): do not re-run it to green. Within {DEADLINE}, classify the failure "
            f"with one label ({labels}) and assign an owner. Fill in the flaky-test or incident template (§6) here. "
            "A person closes this issue.\n" + (CANCELLED_NOTE if conclusion == "cancelled" else ""))


def pass_text(workflow, sha, url, attempt):
    text = (f"{PASSED_MARK}\nThe next scheduled run of **{workflow}** passed on `{sha}`: {url}\n\n"
            "This says only that the workflow passed once. It does not close the issue or prove the cause is fixed; "
            "a person closes it.")
    if workflow == "Flaky tests":
        text += (" One pass does not prove the flaky test is fixed: QUALITY_GATES §3 asks for it to be reproduced "
                 "and its cause found.")
    if attempt > 1:
        text += f" This was attempt {attempt}; it counts because the issue is labelled `triage: environment`."
    return text + "\n"


def overdue_text(missing):
    return (f"Triage overdue (QUALITY_GATES §3): this issue is older than {DEADLINE} and has no "
            f"{' and no '.join(missing)}. Classify it with one `triage:` label and assign an owner. "
            f"This reminder is posted once; the label `{OVERDUE}` marks it.\n")


def label_names(issue):
    return [label["name"] for label in issue.get("labels", [])]


def find_issue(issues, workflow):
    """The open issue for the workflow: exact title and the nightly-failure label, or None."""
    for issue in issues:
        if issue["title"] == title(workflow) and LABEL in label_names(issue):
            return issue
    return None


def passed_since_last_failure(comments):
    """True when a pass comment follows the latest failure comment. The issue's own body is the first failure, and
    comments written before the marks existed (#91, #112) are failures only, so they never end in a pass."""
    for body in reversed([comment["body"] for comment in comments]):
        if body.startswith(PASSED_MARK):
            return True
        if body.startswith(FAILED_MARK):
            return False
    return False


def should_report_pass(issue, comments, attempt):
    if attempt > 1 and "triage: environment" not in label_names(issue):
        return False
    return not passed_since_last_failure(comments)


def working_time(start, end):
    """Time between start and end that falls on Monday to Friday (UTC)."""
    total = datetime.timedelta()
    cursor = start
    while cursor < end:
        next_midnight = datetime.datetime.combine(cursor.date() + datetime.timedelta(days=1), datetime.time(),
                                                  tzinfo=cursor.tzinfo)
        step_end = min(next_midnight, end)
        if cursor.weekday() < 5:
            total += step_end - cursor
        cursor = step_end
    return total


def is_overdue(created, now):
    return working_time(created, now) > WORKING_DAY


def missing_triage(issue):
    """What the issue still lacks: [] when it has an assignee and a classification label."""
    missing = []
    if not issue.get("assignees"):
        missing.append("owner (assignee)")
    if not any(name in CLASSIFICATIONS for name in label_names(issue)):
        missing.append("`triage:` label")
    return missing


def overdue_issues(issues, now):
    """[(issue, missing)] for each open nightly-failure issue that gets the one overdue reminder now."""
    found = []
    for issue in issues:
        names = label_names(issue)
        if LABEL not in names or OVERDUE in names:
            continue
        missing = missing_triage(issue)
        if missing and is_overdue(parse_time(issue["createdAt"]), now):
            found.append((issue, missing))
    return found


def parse_time(text):
    return datetime.datetime.fromisoformat(text.replace("Z", "+00:00"))


class Gh:
    """The only place that calls gh. Tests replace it with a fake that records the calls."""

    def __init__(self, repo):
        self.repo = repo

    def run(self, *args, input_text=None):
        result = subprocess.run(["gh", *args, "--repo", self.repo], capture_output=True, text=True,
                                encoding="utf-8", input=input_text)
        if result.returncode != 0:
            raise RuntimeError(f"gh {args[0]} {args[1]} failed: {result.stderr.strip()[:300]}")
        return result.stdout

    def ensure_labels(self):
        for name in (LABEL, OVERDUE, *CLASSIFICATIONS):
            # An existing label is not an error; any other failure shows on the next call.
            subprocess.run(["gh", "label", "create", name, "--repo", self.repo, "--color", "B60205"],
                           capture_output=True)

    def open_issues(self):
        return json.loads(self.run("issue", "list", "--state", "open", "--label", LABEL, "--limit", "100",
                                   "--json", "number,title,labels,assignees,createdAt"))

    def comments(self, number):
        return json.loads(self.run("issue", "view", str(number), "--json", "comments"))["comments"]

    def comment(self, number, body):
        self.run("issue", "comment", str(number), "--body-file", "-", input_text=body)

    def create(self, workflow, body):
        self.run("issue", "create", "--title", title(workflow), "--label", LABEL, "--body-file", "-", input_text=body)

    def add_label(self, number, name):
        self.run("issue", "edit", str(number), "--add-label", name)


def report(gh, workflow, conclusion, sha, url, attempt, now):
    """Reports the run on its issue, then posts the overdue reminders. Returns the lines it logs."""
    log = []
    issues = gh.open_issues()
    issue = find_issue(issues, workflow)
    if conclusion != "success":
        body = failure_text(workflow, conclusion, sha, url)
        if issue:
            gh.comment(issue["number"], body)
            log.append(f"commented the failure on #{issue['number']}")
        else:
            gh.create(workflow, body)
            log.append("opened a new issue")
    elif issue is None:
        log.append("passed; no open issue for this workflow")
    elif should_report_pass(issue, gh.comments(issue["number"]), attempt):
        gh.comment(issue["number"], pass_text(workflow, sha, url, attempt))
        log.append(f"commented the pass on #{issue['number']}")
    else:
        log.append(f"passed; nothing to add on #{issue['number']}")
    for overdue, missing in overdue_issues(issues, now):
        gh.comment(overdue["number"], overdue_text(missing))
        gh.add_label(overdue["number"], OVERDUE)
        log.append(f"triage overdue on #{overdue['number']}")
    return log


def main():
    env = os.environ
    gh = Gh(env["REPO"])
    gh.ensure_labels()
    try:
        log = report(gh, env["WORKFLOW"], env["CONCLUSION"], env["SHA"], env["RUN_URL"],
                     int(env.get("RUN_ATTEMPT") or "1"), datetime.datetime.now(datetime.timezone.utc))
    except (RuntimeError, ValueError, KeyError) as error:
        print(f"::error::Nightly triage failed: {error}")
        return 1
    print("\n".join(log))
    return 0


if __name__ == "__main__":
    sys.exit(main())
