"""Lists every exception, suppression and skip a pull request adds, for the person who merges (QUALITY_GATES G8).

Usage: python3 -I scripts/suppression_changes.py <base commit>

The gates accept a finding when the code says why: an `// Assertion rule N exception:` comment (G4 g), a
`// Stryker disable` comment (G9), an `eslint-disable` comment, a `[SuppressMessage]` or `#pragma warning disable`
(G1), a rule switched off in `.editorconfig`, a `Skip =` / `.skip(` / `@ignore` with a reason (G5). Such a line is a
decision a person approves; this script makes each one visible in the job summary instead of hidden in the diff.
It reads `git diff <base>` (added lines only) and never fails the build. Exit code 0 unless the arguments are wrong.
"""
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

KINDS = (
    ("assertion-rule exception", re.compile(r"Assertion rule \d+ exception:")),
    ("Stryker disable", re.compile(r"Stryker disable")),
    ("eslint-disable", re.compile(r"eslint-disable")),
    ("analyzer suppression", re.compile(r"\[(?:[\w.]*\.)?SuppressMessage\(|#pragma warning disable")),
    ("analyzer rule off", re.compile(r"^\s*dotnet_diagnostic\.\w+\.severity\s*=\s*(?:none|silent|suggestion)\b")),
    ("skipped test", re.compile(r"\bSkip\s*=|\b(?:it|test|describe)\.(?:skip|todo|skipIf|runIf)\b|@ignore\b", re.I)),
)
HUNK = re.compile(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@")


def added_lines(diff):
    """[(path, line number, text)] of every added line in a unified diff."""
    found, path, number = [], None, 0
    for line in diff.splitlines():
        if line.startswith("+++ "):
            path = line[6:] if line.startswith("+++ b/") else None
        elif line.startswith("@@"):
            match = HUNK.match(line)
            number = int(match.group(1)) if match else 0
        elif path and line.startswith("+"):
            found.append((path, number, line[1:]))
            number += 1
        elif path and not line.startswith("-"):
            number += 1
    return found


def findings(diff):
    """[(kind, path, line, text)] for each added line that holds an exception, a suppression or a skip."""
    rows = []
    for path, number, text in added_lines(diff):
        if path.startswith(("scripts/", "docs/", ".claude/")) or path.endswith(".md"):
            continue  # the gate scripts, agent files and documents name these markers without using them
        for kind, pattern in KINDS:
            if pattern.search(text):
                rows.append((kind, path, number, text.strip()))
                break
    return rows


def main():
    if len(sys.argv) != 2:
        print(__doc__.strip().splitlines()[2], file=sys.stderr)
        return 2
    sys.stdout.reconfigure(encoding="utf-8")
    result = subprocess.run(["git", "diff", "--unified=0", sys.argv[1], "--"], cwd=ROOT, capture_output=True,
                            text=True, encoding="utf-8")
    print("### Exceptions, suppressions and skips added")
    print()
    if result.returncode != 0:
        print(f"Could not compare with `{sys.argv[1]}` (git diff failed), so nothing could be listed: "
              f"{result.stderr.strip()[:200]}")
        return 0
    rows = findings(result.stdout)
    if not rows:
        print("None: this pull request adds no assertion-rule exception, Stryker or eslint disable, analyzer")
        print("suppression or skipped test.")
        return 0
    print("Each line below lets a gate pass on a stated reason. The person who merges checks the reason (G8).")
    print()
    print("| Kind | Where | Line |")
    print("|---|---|---|")
    for kind, path, number, text in rows:
        print(f"| {kind} | `{path}:{number}` | `{text.replace('|', '\\|').replace('`', '')[:160]}` |")
    return 0


if __name__ == "__main__":
    sys.exit(main())
