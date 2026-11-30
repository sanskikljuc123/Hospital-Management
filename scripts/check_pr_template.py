#!/usr/bin/env python3
"""Gate G8 (the part a script can check), docs/testing/QUALITY_GATES.md §1 and §2: the pull request template's test
section is filled in.

Fails when the description
  - lacks one of the template's sections (## Risks and tests, ## Security, ## Documentation);
  - leaves one of the required answers empty, as the template's own text, or still offering "No / Yes": the risks the
    change touches, the tests that prove them, whether tests were removed, skipped or loosened, whether a risk was set
    to `Covered`;
  - answers the `Covered` question with anything but a plain "No" without red evidence: a link to a GitHub Actions run or a fenced block of pasted
    output (QUALITY_GATES §2, TEST_STRATEGY §10).

It checks that the questions are answered, not that the answers are true: that stays with the person who merges (G8).
Dependabot's pull requests carry no template and are not checked (the workflow skips them).

The description is read from the environment variable PR_BODY, never from the command line, so its text is never
parsed by a shell. Besides it, the script reads only .github/pull_request_template.md. Exit code 1 when the template is
incomplete. Usage: PR_BODY="$(cat body.md)" python3 -I scripts/check_pr_template.py
"""
import os
import pathlib
import re
import sys

TEMPLATE = pathlib.Path(__file__).resolve().parent.parent / ".github" / "pull_request_template.md"
SECTIONS = ("## Risks and tests", "## Security", "## Documentation")
ANSWERS = ("Risks this change touches", "Tests that prove them", "Tests removed, skipped or loosened?",
           "Risk set to `Covered`?")
RED_EVIDENCE = re.compile(r"https://github\.com/[\w.-]+/[\w.-]+/actions/runs/\d+|^\s*```", re.M)
GUIDANCE = re.compile(r"^\([^)]*\)\s*:?")  # the template's "(IDs from docs/testing/RISK_REGISTER.md):"
CHOICE = re.compile(r"No\s*/\s*Yes\b")


def strip_comments(body):
    """Without HTML comments; an unclosed <!-- hides the rest of the text on GitHub, so it hides it here too."""
    return re.sub(r"<!--.*?(?:-->|\Z)", "", body, flags=re.S)


def answer(body, label):
    """The text after `**label**` up to the next bullet or heading, or None when the label is missing."""
    match = re.search(rf"\*\*{re.escape(label)}:?\*\*(?P<rest>.*?)(?=^\s*- \*\*|^\s*- \[|^##|\Z)", body, re.S | re.M)
    if not match:
        return None
    text = match.group("rest").strip()
    return text[1:].strip() if text.startswith(":") else text


def normalized(text):
    return " ".join(GUIDANCE.sub("", (text or "").strip()).split())


def unanswered(text, default):
    text = normalized(text)
    return not text or text == normalized(default) or CHOICE.match(text) is not None


def check(body, template=None):
    template = (TEMPLATE.read_text(encoding="utf-8") if template is None else template).replace("\r\n", "\n")
    body = strip_comments(body or "").replace("\r\n", "\n")
    failures = [f"the section '{section}' of the pull request template is missing"
                for section in SECTIONS if not re.search(rf"^{re.escape(section)}\b", body, re.M)]
    for label in ANSWERS:
        text = answer(body, label)
        if text is None:
            failures.append(f"the question '{label}' of the template is missing")
        elif unanswered(text, answer(template, label)):
            failures.append(f"'{label}' is not answered")
    covered = answer(body, "Risk set to `Covered`?") or ""
    # Anything but a plain "No" claims a Covered risk ("Yes", "R-076: yes", "R-076"), so it needs the evidence.
    if covered and not re.match(r"(?i)\s*no\b", covered) and not RED_EVIDENCE.search(covered):
        failures.append("a risk is set to Covered without red evidence: link the GitHub Actions run, or paste the "
                        "output in a fenced block, where its test failed before the change (QUALITY_GATES §2)")
    return failures


def main():
    failures = check(os.environ.get("PR_BODY", ""))
    if failures:
        print("G8 failed: the pull request template is not filled in (QUALITY_GATES §2):")
        print("\n".join(f"  - {f}" for f in failures))
        print("Edit the pull request description; this check runs again on every edit.")
        return 1
    print("G8 (template) passed: every section is present and the test questions are answered.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
