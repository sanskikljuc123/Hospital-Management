# Quality Gates

What must be true before code is merged or released, and what happens when it is not. Gates are run by
GitHub Actions and decided by people. **No gate calls an AI agent.**

## 1. Gates

A pull request that is red failed one of these gates. Find it here, do what the last column says, and open the details
only if that is not enough.

| # | Gate | Runs on | Passes when | If it fails, first |
|---|---|---|---|---|
| G1 | [Build](#g1-build) | every PR | everything builds, and lint, analyzers, formatting and the package audit report nothing | Run the step named in the log; for formatting, run the formatter |
| G2 | [Unit and component tests](#g2-unit-and-component-tests) | every PR | every unit test and frontend component test passes | Run the failing test alone and fix the cause; never weaken the test to make it pass |
| G3 | [API tests](#g3-api-tests) | every PR | every API test passes against a real PostgreSQL, and `contracts/openapi.json` matches the API | Run the failing test (Docker must run); for the contract, see TEST_STRATEGY §2 |
| G4 | [Risk coverage](#g4-risk-coverage) | every PR | checks (a)–(k) pass: risks have their tests, and documents and IDs are consistent | Read which letter failed, then its row in [G4 checks](#g4-checks) |
| G5 | [No silent skips](#g5-no-silent-skips) | every PR | every skipped test names an open risk or a GitHub issue | Fix the test, or name the risk or issue in the skip |
| G6 | [Secret scan](#g6-secret-scan) | every PR | no secret in the files or in any commit of the pull request | Treat the secret as leaked and change it: [SECURITY_TESTING §8](SECURITY_TESTING.md#8-secrets-r-012) |
| G7 | [E2E](#g7-e2e) | PRs that change what the E2E stack runs, merge to `master`, nightly | every journey passes in a real browser, without retries | Open the Playwright trace of the failed run |
| G8 | [Review](#g8-review) | every PR | a person reviewed the change, and the PR template is filled in | Read the job summary: it names each missing answer |
| G9 | [Mutation of changed code](#g9-mutation-of-changed-code) | every PR | a test fails for every small fault put into the changed lines | Add the missing test the summary points to, or accept a truly equivalent mutant with a reason |
| G10 | [Static analysis](#g10-static-analysis) | every PR, merge to `master`, weekly | CodeQL finds no new problem of high severity | Fix it; a person may dismiss a false positive, with a reason |
| G11 | Red evidence | retired | see [G11](#g11-red-evidence) | – |

The short table is a summary; the rule is the section below. Which gates block a merge on GitHub: [Enforcement on GitHub](#what-blocks-a-merge-on-github).

### The gates in detail

#### G1 Build

- `dotnet build backend/backend.sln` has 0 errors; `npm run build` in `frontend-web` succeeds and `npm run lint`
  (ESLint, `frontend-web/eslint.config.js`: TypeScript rules and the React hook rules) reports no error.
- The .NET code has no analyzer warning: `Directory.Build.props` turns on the `10.0-recommended` rules and makes every
  warning an error, for every .NET project and in the IDE alike, except NuGet audit findings of low and moderate
  severity (NU1901, NU1902), audit data that could not be fetched (NU1900) and ASPIRE010 in the AppHost, which stay
  warnings.
- A rule is switched off only in `.editorconfig` or with `[SuppressMessage]`, scoped to a file or type, with its
  reason, and a person approves it in review (CA1848 and CA1873, logging performance, are the one repository-wide
  exception).
- Raising the rule set to a newer version is a pull request of its own.
- The code follows the formatting rules: `dotnet format whitespace --verify-no-changes` for the backend and the E2E
  project (rules in `.editorconfig`) and `npm run format:check` (Prettier, `frontend-web/.prettierrc.json`) report
  nothing to change, and a failure is fixed by running the formatter, not by loosening a rule.
- No package with a known high or critical vulnerability: NuGet audit at restore for every .NET project, including
  transitive packages (`Directory.Build.props`), and `npm audit --omit=dev` for what ships to the browser.
- Build-tool (dev) vulnerabilities are reported as a warning, not gated.
- A vulnerable package is fixed by pinning a patched version, never by silencing the warning.
- **Evidence:** CI log.

#### G2 Unit and component tests

- All pass; none skipped without a ticket (G5).
- Backend unit tests in the backend job; frontend component tests (`npm test`, Vitest) in the `Frontend build (G1)`
  job, which keeps its name because the ruleset requires that check by name.
- **Evidence:** test results (TRX), Vitest output.

#### G3 API tests

- All pass against real PostgreSQL; none skipped without a ticket.
- Includes the API contract check: `contracts/openapi.json` equals what the API offers (TEST_STRATEGY §2).
- **Evidence:** test results (TRX).

#### G4 Risk coverage

- Every check (a)–(k) in [G4 checks](#g4-checks) passes (`Risk coverage and skips (G4, G5)` job).
- **Evidence:** script output.

#### G5 No silent skips

- Every skip names either an open risk (`Known gap R-054`) or a GitHub issue (`#123`):
  - a C# `Skip = "…"` (a string literal, on the attribute's line or a later one);
  - the title of a skipped component test (`.skip`, `.todo`, `.skipIf`, `.runIf`);
  - a Gherkin `@ignore` (any letter case, on a feature, rule, scenario or `Examples` block), with `@knowngap:R-054` or
    `@issue:123` next to it.
- A component test with any other modifier (`.only`, `.fails`, …) and `xit` / `xdescribe` / `fit` fail.
- **Evidence:** script output.

#### G6 Secret scan

- Gitleaks finds nothing in the files, nor in any commit of the pull request (a secret added and deleted again inside
  one PR stays in the history once merged).
- **Evidence:** gitleaks report.

#### G7 E2E

- **Runs on:** every PR that changes something the E2E stack runs: anything except docs and Markdown, `.claude/`,
  tests of other levels (`backend/tests/`, frontend component tests), gate scripts and tool manifests (`scripts/`,
  `dotnet-tools.json`), the other workflows, the Aspire AppHost and repository housekeeping; PR label `e2e`, merge to
  `master`, nightly.
- All scenarios pass, no retries.
- **Evidence:** Reqnroll report, Playwright trace on failure.

#### G8 Review

- A code owner approved.
- The [PR template](../../.github/pull_request_template.md) is filled in: every section is there and every question is
  answered — the plain-language summary, the risks, the accepted behaviour and flow scenarios, the proving tests,
  "removed, skipped or loosened?", the red evidence per test (TEST_STRATEGY §4, rule 21), "set to `Covered`?", the
  commands run with their results (at least one command in backticks or a fenced block, or a GitHub Actions run link),
  the checks not run, the decisions still needed and the known limitations, and the documents updated: each with its
  section and whether the entry is existing or new (README, [Making a change](README.md#making-a-change)), every
  document the pull request changes named (Markdown at the root or under `docs/`, and `contracts/openapi.json`) and
  every file named changed.
- "Not applicable" counts only with its reason, and "None" only for the checks not run, the decisions and the known
  limitations.
- A risk set to `Covered` links its red evidence (a GitHub Actions run, or pasted output in a fenced block).
- The template part is checked by `Pull request template (G8)` (`.github/workflows/pr-template.yml`,
  `scripts/check_pr_template.py`, tests in `scripts/tests/test_check_pr_template.py` and
  `scripts/tests/test_pr_template_workflow.py`) on every edit of the description, with a passed / failed / not
  applicable / not checked line per item in the job summary.
- Apart from the documents, which it compares with `git diff --name-only` of the pull request, it checks that the
  questions are answered, not that the answers are true.
- A rule or decision written twice in different words is not caught by any script (`scripts/check_ids.py`, G4 e,
  catches only an ID defined twice or a reference that does not resolve): the reviewer checks it.
- Dependabot's pull requests are skipped.
- **Evidence:** GitHub review, script output, job summary.

#### G9 Mutation of changed code

- **Runs on:** every PR; it mutates only what the PR changed, in the nine areas of TEST_STRATEGY §11 (services, the
  access policy, `backend/api/Auth/`, `frontend-web/src/`, the controllers and `Program.cs`, the `[Authorize]`
  attributes of changed controllers, `backend/api/Infrastructure/`, the row locks of `backend/Data/`, the validation
  attributes of changed DTOs).
- No mutant on a line the PR changed goes undetected by the tests, no mutant of an authorization or validation
  attribute in a changed controller or DTO survives, and no rule mutant (an operand dropped, a constant moved by one,
  a row lock taken out) on a changed line of `backend/Services/` or `backend/Domain/Constants/` survives.
- A truly equivalent one is accepted in the code, reviewed in the diff, with one of:
  - `// Stryker disable once <Mutator> : <reason>`
  - `// Authorization mutant accepted: <id> : <reason>`
  - `// Validation mutant accepted: <id> : <reason>`
  - ``// Rule mutant accepted: <kind> `<text>` : <reason>``
- The file's overall score does not count, so old survivors never block an unrelated change (TEST_STRATEGY §11).
- **Evidence:** summary and Stryker report artifact of each changed area's job.

#### G10 Static analysis

- **Runs on:** every PR, merge to `master`, weekly.
- CodeQL (`security-and-quality` queries, C# and TypeScript, `.github/workflows/codeql.yml`) reports no new alert of
  severity high or above.
- A false positive is dismissed in the Security tab by a person, with a reason.
- **Evidence:** code scanning alerts.

#### G11 Red evidence

- Retired on 2026-12-30 (Q-220); the number is not used again.
- The break catalog `tests/breaks/` and its check `Red evidence (G11)` are gone. G9 checks the changed code of a pull
  request, and the nightly job *Tests that caught no mutant* the tests (TEST_STRATEGY §10).

### G4 checks

A gate-script or hook test that names a risk in a `Risk: R-xxx` line near its top counts as a test of
level CI (and a Config risk is proven at that level), so a risk such as R-070 can be `Covered` by the test of its own
check.

| | Fails when | Script (tests) |
|---|---|---|
| (a) | a risk with status `Covered` in [RISK_REGISTER.md](RISK_REGISTER.md) is not named by a test that is not skipped (`[Trait("Risk", "R-xxx")]`) **at the risk's level**: a Unit risk by a unit test, an API risk by an API test, a Component risk by a frontend component test (tag `@R-xxx` in its title or `describe`), an E2E risk by an E2E scenario. An E2E scenario (not run on every PR) cannot keep a Unit or API risk Covered | `scripts/check_test_gates.py` |
| (b) | a `Risk` trait names a risk that does not exist | `scripts/check_test_gates.py` |
| (c) | a path, `file:line` or code name cited in `backticks` in the agent and skill files, the testing documents, docs/README, SAMPLE_DATA, ARCHITECTURE or API_ENDPOINTS no longer exists (code names: agent and skill files only) | `scripts/check_doc_references.py` |
| (d) | a required check named in §1 is not a job in `.github/workflows/`, or a job with a gate number in its name is not named in this document | `scripts/check_gate_names.py` |
| (e) | an ID is not defined exactly once in the section that owns it, or a reference to it does not resolve | `scripts/check_ids.py` |
| (f) | the hook that limits `qa-reviewer` to the listed Bash commands lets another command through, or does not block when the input cannot be read or the list cannot be loaded (README AI rule 1, R-073) | `.claude/hooks/restrict-agent-bash.test.mjs` |
| (g) | a test breaks one of the assertion rules a script can see in the text (TEST_STRATEGY §4, *Assertion rules*): rules 7, 12, 15, 16 and 19, the simplest case of 13 (no assertion), and in the API and E2E tests the simplest cases of 21, 5, 18 and 16, and in the API tests a new `GetProperty("detail")` beyond the file's count of 2026-12-21 (rule 21, R-061). The exact patterns and known limits are at the top of the script. A finding stands unless the assertion carries an `// Assertion rule N exception: <reason>` comment on its line or directly above it | `scripts/check_assertion_rules.py` (`scripts/tests/test_check_assertion_rules.py`) |
| (h) | a test names no risk: on the test, its class, a `describe` title in its file (any of them: a known limit), its Gherkin rule or its feature | `scripts/check_test_gates.py` |
| (i) | a `Critical` or `High` risk is not `Covered`, `Closed` or accepted in RISK_REGISTER §5. Exempt: the risks open when this became a gate (Q-045), a baseline in the script that may only shrink: a baseline risk that is Covered, Closed or accepted is taken off the list in the same pull request, and a test pins the original list, so adding to it shows in the diff. A §5 acceptance counts only with its Reason, Accepted by and Until cells filled in. The script also **lists**, without failing, every `Critical`/`High` risk of level API, Unit or CI that is not `Covered` yet, and every flow scenario no test names (Gap rows left out) | `scripts/check_test_gates.py` |
| (j) | a test that a `Covered` risk names in its Tests column does not carry that risk | `scripts/check_test_gates.py` |
| (k) | a configuration fix is undone: a client with the password grant (R-027), password reset without SMTP (R-043), sample data or Swagger in `docker-compose.yml` (R-029), an image of the compose files, the Dockerfiles or the gitleaks step not pinned to a digest, or an action not pinned to a commit SHA (R-040; not the API tests' Testcontainers image, which cannot take a digest) | `scripts/check_config.py` (`scripts/tests/test_check_config.py`) |

The tests of (a), (b), (h), (i) and G5 are in `scripts/tests/test_check_test_gates.py`.

### What blocks a merge on GitHub

**Enforcement on GitHub.** The ruleset *Protect master* (repository settings → Rulesets) makes G1–G7, G9 and
the template part of G8 binding, not advisory: changes reach `master` only through a pull request, the four CI checks
(`Backend build and tests (G1, G2, G3)`, `Frontend build (G1)`, `Risk coverage and skips (G4, G5)`,
`Secret scan (G6)`), the E2E check `End-to-end journeys (G7)`, the mutation check
`Mutation testing of changed code` (G9) and the template check `Pull request template (G8)` must pass, and force
pushes and deleting `master` are blocked. The ruleset requires no approving review (0 approvals, code owner review
off), so the review part of G8 is the code owner's merge, not a GitHub setting. Read from the ruleset on
2026-12-30. The bypass list is empty. Renaming a CI job changes its check name, so the ruleset must
be updated in the same pull request, or every later pull request waits for a check that never runs;
`scripts/check_gate_names.py` (in the G4 job) fails when a check named here is not a job in `.github/workflows/`.

**Not in the ruleset yet** (added 2026-11-24; the test owner changes the ruleset, an implementer never does):

- **Branches must be up to date before merging** (*Require branches to be up to date*): off on purpose for now,
  see *Accepted exception — branches not kept up to date* below.
- **G10:** the checks `CodeQL (G10) csharp` and `CodeQL (G10) javascript-typescript`, or a code scanning rule for
  alerts of severity high and above. Until then an alert shows on the pull request but does not block the merge.

**G9 in the ruleset** (since 2026-11-23). A pull request cannot merge while a mutant on one of its changed lines
goes undetected. Since 2026-11-24 the check runs on every pull request and covers its areas (G9 above),
each only when the pull request changes it and each in jobs of its own; the required check is the last job, which passes
only when every one of them passed (Q-203). A pull request that changes none of the areas passes at once; if the change
detection itself fails, the check fails rather than pass unchecked.

### How the checks report

**G7 on pull requests.** API tests sign tokens with a test key, so only the E2E journeys exercise the real
Keycloak sign-in, and they are the only tests that run the API, the database, Keycloak and the production
frontend together. Since 2026-11-23 they run on **every pull request that changes something that stack runs**. The job `Does this change reach the E2E stack?` (plain
`git diff`) lists what may be **skipped**, not what must run: docs, tests of other levels, gate scripts, the other
workflows, the AppHost and housekeeping. Any other path, including one added later, runs the journeys, and the
pull request cannot merge until they pass. A pull request that changes only skippable files reports the E2E
check as *Skipped*, which GitHub counts as passed. If the detection step fails, the journeys run anyway. A label added
to the pull request starts its own run, which never cancels the push's run: a run cancelled before it had a
job left the required check waiting as *Expected* on Dependabot's #58. The
job took 115–148 s on GitHub after the speed-up (*E2E job duration* below) and runs in parallel with CI, so it adds little
waiting.

**What a summary says (R-079, Q-049).** A check that did not run is never shown as passed. GitHub shows a skipped
required check as *Skipped* and counts it as passed, so the job that decided writes why to its job summary:
`Does this change reach the E2E stack?` says "not run (not applicable)" with the reason and how to run the journeys
anyway (the label `e2e`), or which changed files make them run; `Mutation testing of changed code` says "not
applicable" when no mutation-tested code changed, "not run again" with the pull request's run when a merge holds exactly the content that passed there (Q-222), and the job of an area that ran but left no report says so. When the jobs run
is unchanged. `Pull request template (G8)` lists each item as passed, failed, not applicable or not checked, with the next
step when one failed. `scripts/verify.sh` ends with every local step as passed, failed or not run with the reason, says
"Partially verified" after `--no-frontend`, names G7–G10 as not run locally, and gives one next step on a failure.
Tests: `scripts/tests/test_change_summaries_workflow.py`, `test_mutation_parts_workflow.py`, `test_checked_content.py`, `test_pr_template_workflow.py`, `test_verify_script.py`.

### Accepted exceptions

**Accepted exception — single maintainer (since 2026-11-20).** The repository has one code owner, and
GitHub does not let authors approve their own pull requests, so the ruleset requires **0 approvals** and
G8 is met by the code owner reviewing and merging the pull request themselves. Changes written by an AI
implementer still need that person's review and merge (README → *The implementer*). The exception ends
when a second maintainer joins: then the ruleset requires 1 approval and review from code owners, and
`/backend/api/Auth/` and `/keycloak/` get a second reviewer in CODEOWNERS.

**Accepted exception — branches not kept up to date (since 2026-11-24, decided by the test owner).** The ruleset
does not require a pull request to be up to date with `master` before it merges. With one maintainer, keeping every
open pull request up to date after each merge (a new CI round each time, E2E included) costs more than it finds.
**What is accepted:** two pull requests that each pass every gate can still break `master` together, because nobody
tests their combination before the second one merges. Dependabot opens several pull requests at once, so this
happens even with one maintainer. **What still catches it:** CI, E2E and mutation run again on every merge commit on
`master` (mutation only when the content differs from what the pull request passed with, Q-222; each in a concurrency group of its own, so none is cancelled), and a failure there is handled as in §4.
**To lower the risk without the setting:** merge pull requests that change the same files one after another, and
update the second one before merging it. **The exception ends** when a second maintainer joins, or when a failure on
`master` comes from two pull requests that were green on their own; then *Require branches to be up to date* is
switched on again.

### More about G4 and known gaps

G4 and G5 are small scripts in `scripts/`. They read the register and the test source; they do not judge
test quality — that is G8.

**G4 (c) — citations still resolve** (`scripts/check_doc_references.py`, in the same CI job). Agents and people
act on what the documents cite; when code moves, a citation can quietly point at nothing. The check fails when a cited path or file is gone, a cited line is past the end of
the file, or a code name in an agent or skill file no longer appears in the code. It proves that a citation
resolves, **not** that the cited line still says the same thing: that stays with the reviewer and qa-reviewer's
check V3. Cite pull requests, not branch names: a branch is gone after merge. Format examples, routes such as
`/health`, git-ignored build output and `.env`, and the two legacy folders deleted on purpose are not checked.

**G4 (e) — every ID is defined once and every reference resolves** (`scripts/check_ids.py`, in the same CI job;
its own tests are in `scripts/tests/`). The legend in [README.md → Identifiers](README.md#identifiers) says which
section owns each kind of ID, and how a D-number is read (Q-037). The check reads the testing documents, ARCHITECTURE,
API_ENDPOINTS, docs/README, SAMPLE_DATA, the root Readme, CLAUDE.md, the agent and skill files and every line of the tests (frontend test helpers
included), so test data must not look like an ID (BUSINESS_FLOWS §4, Q-039); it fails when a file it reads is missing,
so a rename cannot take a file out of the check. A row elsewhere, such as an accepted risk in RISK_REGISTER §5, is a
reference, not a definition. It checks that an ID *exists*, not that its state is the same everywhere: a state is
written in its own row only. Production code comments and the pull request template are not read; the other known
limits are listed at the top of the script. Risk R-070.

**G4 is a ratchet.** A risk enters the gate when the test owner sets it to `Covered` after its tests pass;
from then on it can never lose its tests unnoticed. A risk of level *Config* is proven by its
check in (k); a risk of level *Ops* joins when its procedure exists (wave 3, §7). The list of uncovered Critical/High risks is printed on every
run so the gap stays visible without keeping CI permanently red.

**Known gaps.** A test for a risk that is still open is written now, for the *correct* behavior, and skipped
until the fix lands:

```csharp
[Fact(Skip = "Known gap R-054")]
[Trait("Risk", "R-054")]
[Trait("KnownGap", "R-054")]
public async Task GetDoctor_DoesNotExposeAccountLink() { ... }
```

The fix removes the `Skip` and the `KnownGap` trait in the same pull request, and the test must pass. A
known-gap test never asserts the current, wrong behavior. It does not count for G4 (a).

### Outside the merge gates

**Branch smoke (early feedback, not a merge gate):** `.github/workflows/smoke.yml` runs the risk/skip,
documentation-reference, check-name, ID, assertion-rule and configuration checks and the hook tests (G4, G5) on every push to branches other than `master`. All unit and API tests run
when backend code or its build configuration changes; the frontend build runs when `frontend-web/` changes.
It does not replace the checks required on every PR.

**E2E job duration.** The journeys themselves take about 20 s; the job's time is preparation. The stack starts in
the background while the frontend, the E2E project and Chromium are prepared; the Chromium build is cached by
Playwright version, and system packages are installed only if the browser reports a missing library.

**What does not gate:** coverage percentage, number of tests, test duration (tracked, not gated), and for now what the
changed tests of a pull request no longer catch (*Changed tests still catch*, TEST_STRATEGY §10, Q-224).

**Mutation score of whole files (nightly; per pull request only the changed lines count, G9):**
`.github/workflows/mutation.yml` fails when the Stryker score of the core services or of the patient access
policy drops below 90 %, when that of `backend/api/Auth/`, `backend/api/Infrastructure/` or the row locks of
`backend/Data/` drops below 80 %, and when a mutant of an authorization attribute in any controller or of a validation
attribute in any DTO survives (jobs *Authorization attribute mutants* and *Validation attribute mutants*,
TEST_STRATEGY §11). The whole frontend and the rule mutants (services, constants, `backend/api/`) are mutated nightly too, report only: a score
or a survivor there never fails the run (Q-143; TEST_STRATEGY §11, *Rule mutants*). A failure there means tests stopped noticing broken
rules; it is handled like a failure on `master` (§4).

### Run the gates locally

**Run the gates locally:** `scripts/verify.sh` (Git Bash, Linux, macOS) or `scripts/verify.ps1` (PowerShell, runs
the same script) runs every step of `ci.yml` (G1–G6: builds including the E2E project, audits, lint, formatting, unit,
component and API tests, gate scripts, gitleaks) in the CI order and stops at the first failure, so a full green
run locally means `ci.yml` green. G7, G9 and G10 run on the pull request. It needs the .NET 10 SDK, Node 24 (as CI),
Docker and Python 3; `--no-frontend` skips the frontend part, and the run then ends "Partially verified", not
green for `Frontend build (G1)`.

**Dependencies:** `.github/dependabot.yml` proposes NuGet, npm, GitHub Actions and container image updates weekly,
and only versions published at least 14 days earlier (cooldown, since 2026-11-24): a hijacked or broken release is
usually found and pulled within days. Security updates for a known vulnerability are not delayed. Actions are
pinned to a commit SHA and images to a digest, with the version as a comment or tag, so a moved tag cannot change
what runs. Each update is an
ordinary pull request through all the gates and a person's merge. Dependabot proposes no major versions of NuGet or
npm packages: a major upgrade is a deliberate change made and tested by a person, and for .NET the
`Microsoft.EntityFrameworkCore.*`, `Microsoft.Extensions.*` and `Microsoft.AspNetCore.*` majors follow the .NET
runtime, so they move only with it. A known vulnerability in a skipped major is still caught by the G1 audit.

## 2. Pull request checklist

The questions are in the [PR template](../../.github/pull_request_template.md), and only there; G8 (§1) says
which answers `Pull request template (G8)` checks. Three rules behind them:

- **Red evidence.** A risk is set to `Covered` only with a CI run (link) or pasted output where its test failed on
  the old or deliberately broken code, then passed with the change. Without it the risk stays below `Covered` — a
  test that has never been seen failing has not proven anything (TEST_STRATEGY §10). Every new or changed test also
  has been seen failing, Covered or not: on a break of the control it names, or for a fixed bug on the code before the fix
  (TEST_STRATEGY §4, rule 21).
- **Red evidence is written for a person who does not read code** (decided 2026-12-31, for new pull requests). The
  answer has three parts, in this order; the template holds the form to copy:
  1. **The conclusion, in one sentence:** do the tests catch a mistake? When a break was not caught, it says so first.
  2. **A table with one row per deliberate break** (for a fixed bug, the code before the fix): what we broke, what would
     go wrong for the user or the team, and whether a test failed, with the number. No test names and no tool output
     such as `not ok` here. Every new or changed test belongs to a row.
  3. **The raw output, unchanged, in a collapsed `<details>` block at the bottom of the answer:** for each row, the
     tests that failed and their failure messages in a fenced block, or the link to the GitHub Actions run.
- **Results as they are.** The validation answers quote the exact commands and results, and name every check that
  did not run and why (README, *The implementer*, rule 4). "Passed" is never written for a check that was skipped
  or not run (§1, *What a summary says*).

`qa-reviewer` can draft answers to these questions; the author confirms them.

**Register changes are shown, not hidden in the diff.** On every pull request the job *Risk coverage and skips*
writes a table of each Impact, Likelihood, Severity, Level and Status change in the register, and each added or
removed risk, to its job summary (`scripts/register_changes.py`). It never fails; it makes sure the person who
merges sees every rating decision before it lands. The same job lists every assertion-rule exception, `Stryker
disable`, `eslint-disable`, analyzer suppression, rule switched off in `.editorconfig` and skipped test the pull request
adds (`scripts/suppression_changes.py`), so each reason is read before it lands. It also lists every C# test, Gherkin scenario and component
test the pull request removes, and every test left with fewer data rows (`InlineData`, `Examples`, `.each`), with the
totals before and after (`scripts/removed_tests.py`; R-080, Q-145): a moved test is not listed, a renamed one is listed
with the tests the pull request adds next to it, and the person who merges checks the answer to "removed, skipped or
loosened?" against it. It never fails, and says so when it could not compare.

## 3. Flaky tests

A test is **flaky** when it fails and passes on the same code.

**Found before it blocks someone:** `.github/workflows/flaky.yml` runs the unit and API tests three times on the
same commit every night (and on demand) and lists every test whose outcome changed (`scripts/flaky_report.py`).
It only detects: nothing is re-run to green, and it is not a required check. A test it lists starts at step 1.
The three runs use the same order, so they do not find a test that depends on the order of the tests. A job of its
own does: it runs the unit and API tests three times each in a seeded shuffled order (TEST_STRATEGY §8, *Test
independence*; R-072, Q-044, Q-048), and the component tests run three more times in a shuffled order (R-071, Q-042),
each seed and result in the job summary. The job `property-seeds` runs the property tests once with a new `HM_PROPERTY_SEED` (TEST_STRATEGY §4, *Property tests*; Q-141); its failure repeats with that seed, so it is **not** flaky: it is filled in with the incident template, and the shrunk world from the log becomes an example test. A failed or cancelled scheduled run of the flaky, E2E, mutation, red-evidence or CodeQL
workflow opens a GitHub issue labelled `nightly-failure`, or comments on the open one
(`.github/workflows/nightly-failure.yml`, `scripts/nightly_triage.py`, no AI): that issue is the ticket the flaky-test or
incident template is filled in on, with its owner. Cancelled counts because GitHub gives that conclusion to a job over
its time limit: its checks did not finish, so they are not verified (R-121).

**Triage of a nightly failure (R-123, Q-145).** Within 1 working day (24 hours of Monday to Friday, UTC) of the issue
being opened, a person classifies it with one label, `triage: product`, `triage: test`, `triage: environment` or
`triage: unknown` (§4, step 2), and assigns an owner (the GitHub assignee). An issue still without either after that
gets one reminder comment and the label `triage-overdue`; nothing more is posted. The first scheduled run of the same
workflow that passes after a failure comments "the next scheduled run passed" on the issue, once. A re-run (attempt 2
or later) counts only on an issue labelled `triage: environment`: re-running a failure to green is not a pass (step 1).
The comment says only that the workflow passed once; for the flaky tests, one pass does not show the test is fixed.
Nothing closes the issue: a person does, once the cause is fixed or the classification says why it is closed.

1. **Do not re-run to green.** Record the failure with the flaky-test template (§6).
2. Reproduce: run the test alone and in its collection, 20 times. A test that passes alone and fails only after
   certain other tests breaks the independence rule (TEST_STRATEGY §8): find the test that left the state
   behind. Use `qa-reviewer` to triage.
3. If the cause is not fixed within 2 working days, the test owner may **quarantine** it:
   `[Trait("Quarantine", "#123")]` plus `Skip = "Quarantined #123"`. The ticket names an owner.
4. A quarantined test covering a Critical risk blocks the merge (G4 still requires a passing test).
5. Quarantine is reviewed weekly; after 14 days the test is fixed or the risk is re-assessed.

Never acceptable as a fix: retries, longer timeouts without a measured cause, broader assertions,
deleting the test.

## 4. Failures on `master`

1. The person who merged last looks first; they may ask `qa-reviewer` to triage the failure output. A failed or
   cancelled scheduled run has an issue already (`nightly-failure`, §3); the classification and the template go there, within 1 working day
   (§3, *Triage of a nightly failure*).
2. Classify: **product defect**, **test defect**, **environment**, or **unknown**. On a `nightly-failure` issue the
   classification is its `triage:` label (§3).
3. Product defect → fix forward or revert; the failing test stays as it is.
4. Test defect → fix the test in a PR that explains why the old assertion was wrong.
5. Environment → fix the environment; the test is not changed.
6. Severity follows the affected risk. A Critical-risk failure on `master` stops merges until resolved.

## 5. Definition of done for a change

- Every gate in §1 passes on the pull request (the required ones block the merge), and G8: a code owner merged it.
- Every new or changed line in the areas of G9 has a test that fails when the line breaks.
- Every new or changed test follows the assertion rules (TEST_STRATEGY §4); each exception has its comment.
- Risks touched by the change are in the register with a status; new Critical/High risks are `Covered`.
- Open questions the change answers are closed in the register.

## 6. Templates

### Finding

```markdown
**Finding:** <one sentence>
**Found by:** <person | qa-analyst | qa-reviewer | test name>
**Evidence:** <file:line, request/response, test output>
**Expected:** <what the docs or the matrix say>
**Actual:** <what happens>
**Proposed risk:** <existing R-xxx or new> — rating: unrated (set by test owner)
**Next step:** <test to add / question to answer>
```

### Flaky test

```markdown
**Test:** <fully qualified name>
**First seen:** <date, CI run link>
**Failure output:** <message and stack, trimmed>
**Reproduced:** <x of 20 runs alone / in collection>
**Suspected cause:** <ranked, with evidence>
**Owner / ticket:** <name, #123>
**Quarantined:** <yes/no, date>
```

### Incident (failure on `master` or in a deployed environment)

```markdown
**What failed:** <gate, test or behavior>
**Since:** <commit, date>
**Classification:** product defect | test defect | environment | unknown
**Affected risk:** <R-xxx and severity>
**Evidence:** <logs, traces, test output>
**Resolution:** <fix PR / revert / environment change>
**Follow-up:** <missing test, register update>
```

## 7. Production readiness

### Release gate

The system may hold real patient data only when **every Critical and High risk** in
[RISK_REGISTER.md §2.1](RISK_REGISTER.md#21-production-readiness) is `Covered` or `Closed` — proven by a test,
a CI check of the deployment configuration (level *Config*) or a rehearsed procedure (level *Ops*). Accepting
such a risk instead needs the test owner's written reason and an end date in RISK_REGISTER §5. Medium risks
in §2.1 follow the normal rule: covered when the related code or configuration changes.

**Current decision (Q-006, 2026-11-20): the system runs locally only**, with tests in GitHub Actions (possibly
Jenkins later). No deployment is planned, so this gate is not reached: the deployment risks are accepted for
local use in RISK_REGISTER §5 until a deployment is planned, and real patient data stays excluded (Q-007).

### Proposed order

Waves are ordered by "public exposure today" first, then by what each wave unblocks. Waves 1, 2 and 4 need
no further decision (Q-007 is answered: synthetic data). Waves 3 and 5 are **not planned** while the system runs
locally only (Q-006, Q-008); they stay here as the plan for the day a deployment is decided.

| Wave | Goal | Risks | Needs |
|---|---|---|---|
| **1 — Clean the repository and the dev defaults** ✅ done 2026-11-15 | Nothing secret or dev-only is public or on by default | R-030 (legacy projects deleted, build output ignored; rotate the old password wherever it is used), R-027 (password grant off on `hospital-web`, no replacement test client), R-029 (sample data and Swagger only in `docker-compose.override.yml`), R-043 (password reset off until SMTP exists) | Q-009 answered: delete |
| **2 — Tests and CI** ✅ built | Every change is checked automatically | R-035: API test project (role matrix, BOLA, tokens, deactivation, record author/editor, known gaps), unit tests for the appointment rules (R-009, R-014, R-018, R-022), `TimeProvider` in the services (A-004), GitHub Actions with gates G1–G6, CODEOWNERS and the PR template; R-012 (gitleaks); R-040 (pinned image tags in CI). The remaining unit tests and the E2E journeys followed | – |
| **3 — Production deployment** ⏸ not planned (local only, Q-006) | A deployable, encrypted, least-privilege stack | R-025 (TLS everywhere, HSTS), R-026 (Keycloak `start` with a production realm, no sample users), R-033 (static frontend image behind a web server), R-034 (hostnames, issuer, CORS and redirect URIs from configuration), R-031 (separate database users, least privilege), R-032 (backups and a restore drill), R-036 (security headers, rate limiting), R-038 (migrations as a release step), R-039 (shared cache or short expiry) | Q-006, Q-008 |
| **4a — Real-life flows: data and API** ✅ built, except what the row of R-042 names | Every flow in [BUSINESS_FLOWS.md](BUSINESS_FLOWS.md) works end to end on realistic synthetic data, without leakage | R-054 (DTOs instead of entities), R-051 (time zones), R-049 (duplicate patients), R-044 (patient model and the deterministic data generator, BUSINESS_FLOWS §4), R-048 (concurrent booking), R-056 (record version check), R-053 (records only for completed appointments), R-050 (closing past appointments), R-055 (offboarded doctors' appointments), R-042 (no personal data in logs) | – |
| **4b — Real-life flows: frontend** — partly built | Each actor can do their flows in `frontend-web`, not only through Swagger | Built: appointments, records and history, the patient's own data, status correction. Still without a screen, as BUSINESS_FLOWS marks them: linking and deactivating accounts (F-01, F-12) and the audit trail (F-14) | 4a |
| **4c — Health-data security** | Security as if the data were real | R-028 (MFA and password policy for staff), R-041 (append-only audit store, retention), R-045 (retention and export mechanisms), R-052 (shorter token lifetime or role re-check) | – |
| **5 — Operate** ⏸ not planned (local only, Q-006), except R-037, which is code | Problems are seen and handled | R-046 (telemetry export, alerts, central logs including Keycloak events), R-047 (runbooks for deploy, rollback, secret rotation, restore), R-037 (paging) | Wave 3 |

The state of each risk is in its row of RISK_REGISTER, not here. Wave 2 is the foundation for the others: from then on
every fix in waves 3–5 lands with the test or configuration check that proves it.
