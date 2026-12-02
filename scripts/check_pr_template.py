#!/usr/bin/env python3
"""Gate G8 (the part a script can check), docs/testing/QUALITY_GATES.md §1 and §2: the pull request template is filled
in, so a person can follow the change without reading the code or the CI logs.

Fails when the description
  - lacks one of the template's sections (## What and why, ## Risks and tests, ## Validation, ## Open decisions and
    known limitations, ## Security, ## Documentation);
  - leaves one of the questions in ANSWERS empty, as the template's own text, or still offering "No / Yes";
  - answers one with "Not applicable" (or "N/A") without a reason after a dash, hyphen or colon (Q-049);
  - answers "None" on a question other than "Not run, and why", "Decisions still needed from a person" and "Known
    limitations" (Q-049);
  - gives validation results that name no command: "Commands run, with their results" needs a command in `backticks` or
    a fenced block, or a link to a GitHub Actions run, and is never "not applicable" (Q-049);
  - answers the `Covered` question with anything but a plain "No" without red evidence: a link to a GitHub Actions run
    or a fenced block of pasted output (QUALITY_GATES §2, TEST_STRATEGY §10);
  - names no file and section under "Documents updated" (a path such as docs/testing/RISK_REGISTER.md and a section:
    "§4", "#anchor", "→ Heading" or the word "section"), unless it is "Not applicable" with a reason;
  - answers "Searched the owning document for an existing entry before adding one?" with anything but "Yes …" or
    "Not applicable" with a reason (docs/testing/README.md, Making a change).

It checks that the questions are answered, not that the answers are true: that stays with the person who merges (G8).
In particular it cannot tell whether a rule was written twice in different words; scripts/check_ids.py (G4 e) catches
only an ID defined twice or a reference that does not resolve, and the reviewer checks the rest.
It prints a Markdown report for the job summary: each item passed, failed or not applicable, and the next step when
one failed. Dependabot's pull requests carry no template and are not checked (the workflow skips them).

The description is read from the environment variable PR_BODY, never from the command line, so its text is never
parsed by a shell. Besides it, the script reads only .github/pull_request_template.md. Exit code 1 when the template is
incomplete. Usage: PR_BODY="$(cat body.md)" python3 -I scripts/check_pr_template.py
"""
import os
import pathlib
import re
import sys

TEMPLATE = pathlib.Path(__file__).resolve().parent.parent / ".github" / "pull_request_template.md"
SECTIONS = ("## What and why", "## Risks and tests", "## Validation", "## Open decisions and known limitations",
            "## Security", "## Documentation")
ANSWERS = ("In plain language", "Risks this change touches", "Accepted behaviour", "Flow scenarios",
           "Tests that prove them", "Tests removed, skipped or loosened?", "Risk set to `Covered`?",
           "Commands run, with their results", "Not run, and why", "Decisions still needed from a person",
           "Known limitations", "Documents updated",
           "Searched the owning document for an existing entry before adding one?")
COVERED = "Risk set to `Covered`?"
DOCUMENTS = "Documents updated"
SEARCHED = "Searched the owning document for an existing entry before adding one?"
DOC_FILE = re.compile(r"[\w./-]*\w\.(?:md|json|ya?ml|cs|csproj|props|py|mjs|tsx?|feature|sql)\b")
DOC_SECTION = re.compile(r"§\s*\d|#[\w-]+|→|->|(?i:\bsections?\b)")
YES = re.compile(r"(?i)^[*_`\s]*yes\b")
COMMANDS = "Commands run, with their results"
RED_EVIDENCE = re.compile(r"https://github\.com/[\w.-]+/[\w.-]+/actions/runs/\d+|^\s*```", re.M)
# A command in backticks (not empty), a fenced block, or a GitHub Actions run.
COMMAND = re.compile(r"`[^`\n]+`|^\s*```|https://github\.com/[\w.-]+/[\w.-]+/actions/runs/\d+", re.M)
GUIDANCE = re.compile(r"^\([^)]*\)\s*:?")  # the template's "(IDs from docs/testing/RISK_REGISTER.md):"
CHOICE = re.compile(r"No\s*/\s*Yes\b")
NOT_APPLICABLE = re.compile(r"(?i)^(?:not applicable|n/a)(?![\w/])\s*(?P<separator>[–—:-])?\s*(?P<reason>.*)$", re.S)
# "None" says nothing was left out or is still open; on any other question it hides whether the item was considered.
NONE_ALLOWED = ("Not run, and why", "Decisions still needed from a person", "Known limitations")
NONE = re.compile(r"(?i)^[*_`\s]*none[*_`\W]*$")  # also *None*, **None**, `None`, _None_
NEXT_STEP = "Next step: edit the pull request description; this check runs again on every edit."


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


def without_reason(text):
    """True for "Not applicable" or "N/A" with no reason after a dash, hyphen or colon."""
    match = NOT_APPLICABLE.match(normalized(text))
    return match is not None and not (match.group("separator") and re.search(r"\w", match.group("reason")))


def prepared(body):
    return strip_comments(body or "").replace("\r\n", "\n")


def check(body, template=None):
    template = (TEMPLATE.read_text(encoding="utf-8") if template is None else template).replace("\r\n", "\n")
    body = prepared(body)
    failures = [f"the section '{section}' of the pull request template is missing"
                for section in SECTIONS if not re.search(rf"^{re.escape(section)}\b", body, re.M)]
    for label in ANSWERS:
        text = answer(body, label)
        if text is None:
            failures.append(f"the question '{label}' of the template is missing")
        elif unanswered(text, answer(template, label)):
            failures.append(f"'{label}' is not answered")
        elif label == COMMANDS:
            if not COMMAND.search(text) or NOT_APPLICABLE.match(normalized(text)):
                failures.append(f"'{label}' names no command: put each command in `backticks` or a fenced block, or "
                                "link the GitHub Actions run")
        elif label != COVERED and without_reason(text):
            failures.append(f"'{label}' says Not applicable without a reason: answer \"Not applicable – <why>\"")
        elif label not in NONE_ALLOWED and label != COVERED and NONE.match(normalized(text)):
            failures.append(f"'{label}' says None, which answers only 'Not run, and why', 'Decisions still needed from "
                            "a person' and 'Known limitations': name what applies, or answer \"Not applicable – <why>\"")
        elif NOT_APPLICABLE.match(normalized(text)):
            pass  # "Not applicable" with its reason answers the two documentation questions too
        elif label == DOCUMENTS and not (DOC_FILE.search(normalized(text)) and DOC_SECTION.search(normalized(text))):
            failures.append(f"'{label}' names no file and section: write the path and the section, e.g. "
                            "\"docs/testing/RISK_REGISTER.md §4\", or answer \"Not applicable – <why>\"")
        elif label == SEARCHED and not YES.match(normalized(text)):
            failures.append(f"'{label}' is not Yes: search the document that owns the topic and update its existing "
                            "entry before adding one (README, Making a change), or answer \"Not applicable – <why>\"")
    covered = answer(body, COVERED) or ""
    # Anything but a plain "No" claims a Covered risk ("Yes", "R-076: yes", "R-076"), so it needs the evidence.
    if covered and not re.match(r"(?i)\s*no\b", covered) and not RED_EVIDENCE.search(covered):
        failures.append("a risk is set to Covered without red evidence: link the GitHub Actions run, or paste the "
                        "output in a fenced block, where its test failed before the change (QUALITY_GATES §2)")
    return failures


def report(failures, body):
    """The job summary: one line per section and question, passed or failed with the reason, the red evidence passed,
    failed, not applicable (no risk set to Covered) or not checked, and one next step when anything failed."""
    body = prepared(body)
    lines = [f"### Pull request template (G8): {'failed' if failures else 'passed'}",
             "",
             "Checks that every section is there and every question is answered, not that the answers are true.",
             ""]
    for section in SECTIONS:
        message = f"the section '{section}' of the pull request template is missing"
        lines.append(f"- {section}: failed: {message}" if message in failures else f"- {section}: passed")
    for label in ANSWERS:
        own = [f for f in failures if f.startswith(f"'{label}' ") or f == f"the question '{label}' of the template is missing"]
        lines.append(f"- {label}: failed: {'; '.join(own)}" if own else f"- {label}: passed")
    covered = answer(body, COVERED)
    evidence = [f for f in failures if f.startswith("a risk is set to Covered without red evidence")]
    if covered is None or any(f.startswith(f"'{COVERED}' ") for f in failures):
        lines.append("- Red evidence for `Covered`: not checked: the `Covered` question is not answered")
    elif re.match(r"(?i)\s*no\b", covered):
        lines.append("- Red evidence for `Covered`: not applicable: no risk is set to Covered")
    elif evidence:
        lines.append(f"- Red evidence for `Covered`: failed: {evidence[0]}")
    else:
        lines.append("- Red evidence for `Covered`: passed")
    if failures:
        lines += ["", NEXT_STEP]
    return "\n".join(lines) + "\n"


def main():
    body = os.environ.get("PR_BODY", "")
    failures = check(body)
    sys.stdout.write(report(failures, body))
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
