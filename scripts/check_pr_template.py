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
  - answers "Documents updated" without a file, a section ("§4", "#anchor", "→ Heading" or the word "section") and
    whether the entry is an existing one or new, unless it is "Not applicable" with a reason (docs/testing/README.md,
    Making a change: search the owning document and update its existing entry first);
  - given the list of files the pull request changes (CHANGED_FILES, the path of a file with one path per line, as
    `git diff --name-only` prints it): names under "Documents updated" a file the pull request does not change, leaves
    out a document it does change (a .md file at the root or under docs/, or contracts/openapi.json), or says "Not
    applicable" while it changes one. A file may be named by its path or by its file name.

Apart from the documents against the changed files, it checks that the questions are answered, not that the answers
are true: that stays with the person who merges (G8).
In particular it cannot tell whether a rule was written twice in different words; scripts/check_ids.py (G4 e) catches
only an ID defined twice or a reference that does not resolve, and the reviewer checks the rest.
It prints a Markdown report for the job summary: each item passed, failed or not applicable, and the next step when
one failed. Dependabot's pull requests carry no template and are not checked (the workflow skips them).

The description is read from the environment variable PR_BODY, never from the command line, so its text is never
parsed by a shell. Besides it, the script reads only .github/pull_request_template.md and the file CHANGED_FILES names;
without CHANGED_FILES (a local run) the documents are reported as not checked against the changed files. Exit code 1
when the template is incomplete. Usage: PR_BODY="$(cat body.md)" [CHANGED_FILES=files.txt] python3 -I
scripts/check_pr_template.py
"""
import os
import pathlib
import re
import sys

TEMPLATE = pathlib.Path(__file__).resolve().parent.parent / ".github" / "pull_request_template.md"
SECTIONS = ("## What and why", "## Risks and tests", "## Validation", "## Open decisions and known limitations",
            "## Security", "## Documentation")
ANSWERS = ("In plain language", "Risks this change touches", "Accepted behaviour", "Flow scenarios",
           "Tests that prove them", "Tests removed, skipped or loosened?", "Red evidence per test", "Risk set to `Covered`?",
           "Commands run, with their results", "Not run, and why", "Decisions still needed from a person",
           "Known limitations", "Documents updated")
COVERED = "Risk set to `Covered`?"
DOCUMENTS = "Documents updated"
DOC_FILE = re.compile(r"[\w./-]*\w\.(?:md|json|ya?ml|cs|csproj|props|py|mjs|tsx?|feature|sql)\b")
DOC_SECTION = re.compile(r"§\s*\d|#[\w-]+|→|->|(?i:\bsections?\b)")
ENTRY = re.compile(r"(?i)\b(?:existing|new)\b")
DIFF = "Documents against the changed files"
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


def is_document(path):
    """A document whose change the pull request must name: Markdown at the root or under docs/, or the API contract."""
    return path == "contracts/openapi.json" or path.endswith(".md") and ("/" not in path or path.startswith("docs/"))


def same_file(named, path):
    return path == named or path.endswith("/" + named)


def against_changed_files(text, changed):
    """The failures of an answered "Documents updated" held against the files the pull request changes."""
    documents = [path for path in changed if is_document(path)]
    if NOT_APPLICABLE.match(normalized(text)):
        return [f"{DIFF}: 'Documents updated' says Not applicable, but the pull request changes {path}"
                for path in documents]
    named = list(dict.fromkeys(DOC_FILE.findall(normalized(text))))
    return ([f"{DIFF}: 'Documents updated' names {name}, which the pull request does not change"
             for name in named if not any(same_file(name, path) for path in changed)]
            + [f"{DIFF}: 'Documents updated' leaves out {path}, which the pull request changes"
               for path in documents if not any(same_file(name, path) for name in named)])


def check(body, template=None, changed=None):
    """The failures; `changed` is the list of files the pull request changes, or None when it is not known."""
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
        elif label == DOCUMENTS and not NOT_APPLICABLE.match(normalized(text)) and not all(
                pattern.search(normalized(text)) for pattern in (DOC_FILE, DOC_SECTION, ENTRY)):
            failures.append(f"'{label}' names no file, section and existing or new entry: write e.g. "
                            "\"docs/testing/RISK_REGISTER.md §2, R-049 (existing entry updated)\", or answer "
                            "\"Not applicable – <why>\"")
    documents = answer(body, DOCUMENTS)
    if changed is not None and documents is not None and not any(f.startswith(f"'{DOCUMENTS}' ") for f in failures):
        failures += against_changed_files(documents, changed)
    covered = answer(body, COVERED) or ""
    # Anything but a plain "No" claims a Covered risk ("Yes", "R-076: yes", "R-076"), so it needs the evidence.
    if covered and not re.match(r"(?i)\s*no\b", covered) and not RED_EVIDENCE.search(covered):
        failures.append("a risk is set to Covered without red evidence: link the GitHub Actions run, or paste the "
                        "output in a fenced block, where its test failed before the change (QUALITY_GATES §2)")
    return failures


def report(failures, body, changed=None):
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
    documents = answer(body, DOCUMENTS)
    diff = [f[len(DIFF) + 2:] for f in failures if f.startswith(f"{DIFF}: ")]
    if changed is None:
        lines.append(f"- {DIFF}: not checked: no list of changed files (a local run)")
    elif documents is None or any(f.startswith(f"'{DOCUMENTS}' ") for f in failures):
        lines.append(f"- {DIFF}: not checked: 'Documents updated' is not answered")
    elif diff:
        lines.append(f"- {DIFF}: failed: {'; '.join(diff)}")
    else:
        lines.append(f"- {DIFF}: passed")
    if failures:
        lines += ["", NEXT_STEP]
    return "\n".join(lines) + "\n"


def main():
    body = os.environ.get("PR_BODY", "")
    listing = os.environ.get("CHANGED_FILES")
    # A list that cannot be read stops the check with an error, never a pass.
    changed = None if not listing else [line.strip() for line in
                                        pathlib.Path(listing).read_text(encoding="utf-8").splitlines() if line.strip()]
    failures = check(body, changed=changed)
    sys.stdout.write(report(failures, body, changed))
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
