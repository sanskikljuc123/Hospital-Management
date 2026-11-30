"""Support for the gate-script tests that run Bash: Bash as CI and scripts/verify.ps1 find it, stub commands first on
PATH, and the `run: |` script of one workflow step. Not a test file (no test_ prefix), so unittest does not collect it
and G4 reads no risk from it. Everything a run writes goes to the test's own temporary folder (TEST_STRATEGY §8).

Safety: the stubs stand in for every command that builds, tests, starts a container or reaches the network. Commands
that must never run from these tests (npx, pwsh, curl, wget, gitleaks) get a stub that fails with 99, so a later edit
that calls one fails loudly instead of running it. Core tools (tar, grep, sed, mktemp, rm, tee) still run for real.
"""
import collections
import os
import pathlib
import re
import shutil
import subprocess
import sys
import textwrap

ROOT = pathlib.Path(__file__).resolve().parents[2]
ANSI = re.compile(r"\x1b\[[0-9;]*m")
NO_FAILURE = "__no_stub_failure__"
Run = collections.namedtuple("Run", "code stdout stderr calls output summary")

# A stub records "<name> <arguments>" in $STUB_LOG and exits 1 when that text contains $STUB_FAIL. The default never
# matches: an empty STUB_FAIL would match every call.
STUB = r'''#!/usr/bin/env bash
name="$(basename "$0")"
if [ "${1:-}" = --stub-probe ]; then echo stub; exit 0; fi
printf '%s %s\n' "$name" "$*" >> "$STUB_LOG"
case "$name $*" in *"${STUB_FAIL:-__no_stub_failure__}"*) exit 1 ;; esac
'''
REPLIES = {
    "dotnet": 'case "${1:-}" in --list-runtimes) echo "Microsoft.AspNetCore.App 10.0.0 [/stub]" ;; esac\n',
    "node": 'case "${1:-}" in --version) echo v24.0.0 ;; esac\n',
    "git": ('case "${1:-}" in\n'
            '  merge-base) echo 0123456789abcdef0123456789abcdef01234567 ;;\n'
            '  ls-files) printf "Readme.md\\0" ;;\n'
            '  diff) printf "%s" "${STUB_CHANGED:-}" ;;\n'
            'esac\n'),
}
STUBBED = ("dotnet", "docker", "node", "npm", "py", "python3", "git")
FORBIDDEN = ("npx", "pwsh", "curl", "wget", "gitleaks")
# Git Bash's bin/bash.exe may put its own folders (with git.exe) first on PATH, so the stubs go first again inside Bash.
# A run whose stubs are not the commands found stops with 97 before a real build, test or container can start.
WRAPPER = r'''stubs="$STUB_BIN"
if command -v cygpath >/dev/null 2>&1; then stubs="$(cygpath -u "$stubs")"; fi
export PATH="$stubs:$PATH"
for c in dotnet docker node npm py python3 git npx pwsh curl wget gitleaks; do
  [ "$("$c" --stub-probe 2>/dev/null)" = stub ] || { echo "the stub for $c is not first on PATH" >&2; exit 97; }
done
exec bash "$@"
'''


def bash():
    """Bash as CI has it; on Windows the Git Bash of Git for Windows (never WSL's bash.exe), as verify.ps1 finds it."""
    if os.name != "nt":
        return shutil.which("bash") or "/bin/bash"
    git = shutil.which("git")
    assert git, "git not found: these tests run Git Bash, which comes with Git for Windows"
    # Git/cmd/git.exe from PowerShell, Git/mingw64/bin/git.exe inside Git Bash (scripts/verify.sh runs these tests).
    found = [p / "bin" / "bash.exe" for p in pathlib.Path(git).resolve().parents if (p / "bin" / "bash.exe").is_file()]
    assert found, f"Git Bash not found above {git}"
    return str(found[0])


def write(path, text):
    """LF endings (Bash reads a CR as part of a command), executable."""
    path.write_text(text, encoding="utf-8", newline="\n")
    path.chmod(0o755)
    return path


def make_stubs(folder, real_python=False):
    """Stub commands in <folder>/bin. With real_python, python3 runs this interpreter in UTF-8 mode instead."""
    bin_dir = pathlib.Path(folder) / "bin"
    bin_dir.mkdir()
    for name in STUBBED:
        write(bin_dir / name, STUB + REPLIES.get(name, "") + "exit 0\n")
    for name in FORBIDDEN:
        write(bin_dir / name, STUB + 'echo "unexpected call: $name $*" >&2\nexit 99\n')
    if real_python:
        write(bin_dir / "python3", '#!/usr/bin/env bash\n[ "${1:-}" = --stub-probe ] && { echo stub; exit 0; }\n'
                                   f'exec "{pathlib.Path(sys.executable).as_posix()}" -X utf8 "$@"\n')
    return bin_dir


def step_script(workflow, marker):
    """The `run: |` script of the step whose first line is `marker` (e.g. '- id: diff'), dedented as GitHub runs it.
    Only that step is searched: a step without a `run: |` block fails here instead of yielding the next step's script."""
    lines = workflow.splitlines()
    start = next(i for i, line in enumerate(lines) if line.strip() == marker)
    step_indent = len(lines[start]) - len(lines[start].lstrip())
    end_of_step = next((i for i in range(start + 1, len(lines)) if lines[i].strip()
                        and len(lines[i]) - len(lines[i].lstrip()) <= step_indent), len(lines))
    run = next((i for i in range(start, end_of_step) if lines[i].strip() == "run: |"), None)
    assert run is not None, f"the step {marker!r} has no `run: |` block"
    indent = len(lines[run]) - len(lines[run].lstrip())
    end = next((i for i in range(run + 1, end_of_step)
                if lines[i].strip() and len(lines[i]) - len(lines[i].lstrip()) <= indent), end_of_step)
    return textwrap.dedent("\n".join(lines[run + 1:end])) + "\n"


def run_bash(args, folder, cwd, **env):
    """Bash with the stubs first on PATH. Every GitHub file is this test's own, so a CI job running these tests never
    gets their output in its summary, outputs, environment or PATH."""
    folder = pathlib.Path(folder)
    files = {"STUB_LOG": folder / "calls.log", "GITHUB_OUTPUT": folder / "output",
             "GITHUB_STEP_SUMMARY": folder / "summary.md", "GITHUB_ENV": folder / "env",
             "GITHUB_PATH": folder / "path", "GITHUB_STATE": folder / "state"}
    for path in files.values():
        path.write_text("", encoding="utf-8")
    environment = dict(os.environ, STUB_BIN=str(folder / "bin"), STUB_FAIL=NO_FAILURE, TMPDIR=folder.as_posix(),
                       **{name: path.as_posix() for name, path in files.items()})
    environment.update(env)
    result = subprocess.run([bash(), "-c", WRAPPER, "stubbed", *args], cwd=cwd, env=environment,
                            stdin=subprocess.DEVNULL, capture_output=True, encoding="utf-8", errors="replace",
                            timeout=180)
    read = lambda name: files[name].read_text(encoding="utf-8")  # noqa: E731
    return Run(result.returncode, ANSI.sub("", result.stdout), ANSI.sub("", result.stderr),
               read("STUB_LOG").splitlines(), read("GITHUB_OUTPUT"), read("GITHUB_STEP_SUMMARY"))
