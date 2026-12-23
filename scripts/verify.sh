#!/usr/bin/env bash
# Runs the same steps as CI (.github/workflows/ci.yml), in the same order, on this machine: G1 (restore with
# package audit, build with every analyzer warning an error, the E2E project's build, formatting, frontend audit,
# build, lint and formatting), G2 (unit tests, frontend component tests), G3 (API tests on .NET 10), G4 and G5 (gate scripts), G6 (gitleaks on the files and on the commits since
# origin/master). A full green run here means ci.yml is green; E2E (G7), mutation of changed code (G9), CodeQL
# (G10) and red evidence (G11) run on the pull request. Stops at the first failing gate. Needs: .NET 10 SDK, Node 24 (as CI), Docker, Python 3.
# Ends with every step as passed, failed or not run with the reason, never a step it did not run as passed, and one
# next step after a failure (QUALITY_GATES §1, *What a summary says*; R-079). With --no-frontend it ends "Partially
# verified": the frontend steps of Frontend build (G1) did not run.
# On Windows run it from Git Bash, or through scripts/verify.ps1.
# Usage: scripts/verify.sh            all gates
#        scripts/verify.sh --no-frontend   skip the frontend (npm ci, audit, build, lint, formatting,
#                                          component tests)
#                                          when only backend code changed
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
FRONTEND=1
[ "${1:-}" = "--no-frontend" ] && FRONTEND=0

if command -v py >/dev/null 2>&1; then PYTHON=(py -3); else PYTHON=(python3); fi

STEPS=("Prerequisites" "G1 restore and package audit" "G1 build" "G1 formatting (.editorconfig)"
       "G1 frontend: install, audit, build, lint, formatting" "G2 frontend component tests" "G2 unit tests"
       "G3 API tests (.NET 10)" "G4 and G5 gate scripts" "G6 secret scan")
RESULTS=()   # one per step, in the same order; an empty entry is a step the run never reached
CURRENT=-1
SUMMARIZED=0
AGAIN="then run scripts/verify.sh again."
NEXT_STEPS=(
  "install or start what the message above names, $AGAIN"
  "pin a patched version of the vulnerable package named above (QUALITY_GATES G1), $AGAIN"
  "run dotnet build backend/backend.sln -c Release and fix the first error or analyzer warning, $AGAIN"
  "run the dotnet format whitespace command named above, $AGAIN"
  "run the npm command that failed above in frontend-web and fix what it reports, $AGAIN"
  "run npm test in frontend-web, fix the first failing test, $AGAIN"
  "run dotnet test backend/tests/HospitalManagement.UnitTests -c Release, fix the first failing test, $AGAIN"
  "run dotnet test backend/tests/HospitalManagement.ApiTests -c Release, fix the first failing test, $AGAIN"
  "run the gate script named above on its own, fix what it reports, $AGAIN"
  "remove the secret gitleaks found above from the files and from the branch's commits, $AGAIN"
)
if [ "$FRONTEND" = 0 ]; then RESULTS[4]="not run (--no-frontend)"; RESULTS[5]="not run (--no-frontend)"; fi

index_of() { local i; for i in "${!STEPS[@]}"; do [ "${STEPS[$i]}" = "$1" ] && { echo "$i"; return; }; done; echo -1; }
step() {
  if [ "$CURRENT" -ge 0 ]; then RESULTS[CURRENT]="passed"; fi
  CURRENT="$(index_of "$1")"
  printf '\n\033[1m== %s ==\033[0m\n' "$1"
}
# Every step and its result, what does not run locally, and after a failure the next step.
summary() {
  local i
  SUMMARIZED=1
  printf '\n\033[1m== Summary ==\033[0m\n'
  for i in "${!STEPS[@]}"; do
    printf -- '- %s: %s\n' "${STEPS[$i]}" "${RESULTS[$i]:-not run (stopped at the first failure)}"
  done
  if [ "${1:-}" = failed ]; then
    if [ "$CURRENT" -ge 0 ]; then printf 'Next step: %s\n' "${NEXT_STEPS[$CURRENT]}"
    else printf 'Next step: read the error above, fix it, %s\n' "$AGAIN"; fi
  elif [ "$FRONTEND" = 1 ]; then
    printf '\033[32mAll local gates passed (G1-G6).\033[0m\n'
  else
    printf '\033[33mPartially verified: the frontend steps did not run (--no-frontend).\033[0m\n'
  fi
  printf 'Not run locally: G7, G8, G9, G10, G11 (they run on the pull request).\n'
}
fail() {
  printf '\n\033[31mFAILED: %s\033[0m\n' "$1"
  if [ "$CURRENT" -ge 0 ]; then RESULTS[CURRENT]="failed"; fi
  summary failed
  exit 1
}
# A command that stops the script through set -e, outside fail(), still fails its step in the summary.
on_exit() {
  local code=$?
  if [ "$code" != 0 ] && [ "$SUMMARIZED" = 0 ]; then
    if [ "$CURRENT" -ge 0 ]; then RESULTS[CURRENT]="failed"; fi
    summary failed
  fi
  return "$code"
}
trap on_exit EXIT

step "Prerequisites"
dotnet --list-runtimes | grep -q '^Microsoft.AspNetCore.App 10\.' \
  || fail ".NET 10 runtime missing: install the .NET 10 SDK (Windows: winget install Microsoft.DotNet.SDK.10)."
docker info >/dev/null 2>&1 || fail "Docker is not running: the API tests and gitleaks need it."
if [ "$FRONTEND" = 1 ]; then
  node --version | grep -q '^v24\.' || fail "Node 24 expected (CI uses Node 24), found $(node --version 2>/dev/null || echo none)."
fi

step "G1 restore and package audit"
dotnet restore backend/backend.sln || fail "G1 restore (a high or critical vulnerable package fails here)"
dotnet restore e2e/HospitalManagement.E2E || fail "G1 restore of the E2E project (package audit)"

step "G1 build"
dotnet build backend/backend.sln --no-restore -c Release || fail "G1 build"
# CI builds it in the E2E job; a compile error there would otherwise show only on the pull request.
dotnet build e2e/HospitalManagement.E2E --no-restore || fail "G1 build of the E2E project"

step "G1 formatting (.editorconfig)"
dotnet format whitespace backend/backend.sln --verify-no-changes \
  || fail "G1 formatting of the backend: run dotnet format whitespace backend/backend.sln"
dotnet format whitespace e2e/HospitalManagement.E2E/HospitalManagement.E2E.csproj --verify-no-changes \
  || fail "G1 formatting of the E2E project: run dotnet format whitespace e2e/HospitalManagement.E2E/HospitalManagement.E2E.csproj"

if [ "$FRONTEND" = 1 ]; then
  step "G1 frontend: install, audit, build, lint, formatting"
  (cd frontend-web && npm ci && npm audit --omit=dev --audit-level=high && npm run build && npm run lint && npm run format:check) \
    || fail "G1 frontend (on Windows an EPERM from npm ci means a running dev server, e.g. from the AppHost, holds node_modules: stop it first)"
  (cd frontend-web && npm audit --audit-level=high >/dev/null) \
    || printf '\033[33mWarning: build-tool (dev) dependencies have high or critical vulnerabilities (not gating).\033[0m\n'
  step "G2 frontend component tests"
  (cd frontend-web && npm test) || fail "G2 frontend component tests"
fi

# R-051, R-109 (test owner, 2026-12-21): as in CI, the unit and API tests run outside UTC, so a time that is relabelled
# instead of converted to UTC fails here too.
step "G2 unit tests"
TZ=Europe/Sarajevo dotnet test backend/tests/HospitalManagement.UnitTests --no-build -c Release || fail "G2 unit tests"

step "G3 API tests (.NET 10)"
TZ=Europe/Sarajevo dotnet test backend/tests/HospitalManagement.ApiTests --no-build -c Release || fail "G3 API tests"

step "G4 and G5 gate scripts"
"${PYTHON[@]}" -I scripts/check_test_gates.py || fail "G4/G5"
"${PYTHON[@]}" -I scripts/check_doc_references.py || fail "G4 (c) citations"
"${PYTHON[@]}" -I scripts/check_gate_names.py || fail "G4 (d) required check names"
"${PYTHON[@]}" -I -m unittest discover -s scripts/tests || fail "G4 (e, g) tests of the gate scripts"
"${PYTHON[@]}" -I scripts/check_ids.py || fail "G4 (e) IDs defined once and resolved"
node --test .claude/hooks/restrict-agent-bash.test.mjs .claude/hooks/secret-files.test.mjs || fail "G4 (f) tests of the agent Bash hook and the secret-file hook"
"${PYTHON[@]}" -I scripts/check_assertion_rules.py || fail "G4 (g) assertion rules"
"${PYTHON[@]}" -I scripts/check_config.py || fail "G4 (k) configuration fixes"

step "G6 secret scan"
# Files: what CI checks out plus what you would commit (tracked and untracked, not git-ignored), copied to a
# temporary folder, so git-ignored local files such as .env, node_modules and bin/ are not scanned.
FILES="$(mktemp -d)"
trap 'on_exit; rm -rf "$FILES"' EXIT  # on_exit first, while $? is still the script's exit code
git ls-files -z -co --exclude-standard | tar --null -T - -cf - 2>/dev/null | tar -xf - -C "$FILES"
REPO="$ROOT"; SCAN="$FILES"
command -v cygpath >/dev/null 2>&1 && { REPO="$(cygpath -w "$ROOT")"; SCAN="$(cygpath -w "$FILES")"; }
BASE="$(git merge-base origin/master HEAD)"
export MSYS_NO_PATHCONV=1
docker run --rm -v "$SCAN:/repo:ro" zricethezav/gitleaks:v8.21.2@sha256:0e99e8821643ea5b235718642b93bb32486af9c8162c8b8731f7cbdc951a7f46 \
  detect --no-git --source /repo --redact --no-banner || fail "G6 gitleaks, files"
docker run --rm -v "$REPO:/repo:ro" \
  -e GIT_CONFIG_COUNT=1 -e GIT_CONFIG_KEY_0=safe.directory -e GIT_CONFIG_VALUE_0='*' \
  zricethezav/gitleaks:v8.21.2@sha256:0e99e8821643ea5b235718642b93bb32486af9c8162c8b8731f7cbdc951a7f46 \
  detect --source /repo --log-opts="$BASE..HEAD" --redact --no-banner || fail "G6 gitleaks, commits since origin/master"

RESULTS[CURRENT]="passed"
summary
