# Governance enforcement audit — 2026-11-27

**Status (same day):** branch `quality/p1-enforcement-gaps` addresses GA-01 (G4 i, Q-045), GA-04 (G5), GA-05 (G4 h,
rule 13), GA-07 (G9 over `backend/api/Auth/`) and GA-09 (`Pull request template (G8)`, not yet in the ruleset). GA-15
(R-017 tests) is designed and validated and waits for the test owner's answers. GA-02 and GA-03b were set aside by the
test owner. GA-15 was merged in #77. P2 (branch `quality/p2-enforcement-gaps`): GA-03 (workflow claim corrected; the
ruleset rule stays the test owner's), GA-06, GA-08, GA-10, GA-11, GA-12, GA-12b, GA-13, GA-14, GA-19 and GA-25.
The findings below describe the state before those branches.

Scope: every rule, gate, duty and process in `CLAUDE.md`, `docs/testing/*.md`, `ARCHITECTURE.md`, `.claude/agents`,
`.claude/skills`, `.claude/hooks`, `.claude/settings.json`, `.github/` (workflows, ruleset, CODEOWNERS, PR template,
Dependabot) and `scripts/`. The method was to assume no rule works until something shows it running.

Evidence used: the workflow and script source; the live GitHub ruleset (`gh api …/rulesets/27710691`); workflow run
history; merged pull request bodies and diffs (#1–#75); repository security settings; and two read-only scripts run over
the register and the tests (the gate's own parsers, imported from `scripts/check_test_gates.py`).

Branch at audit time: `quality/assertion-enforcement-fixes` (8001fa2). Master was at the merge of #75.

---

## 1. Summary

Most of what this repository says it enforces, it really does enforce. Before writing any finding, these were checked
and hold:

- **The ruleset matches the docs exactly.** *Protect master* is active, the bypass list is empty, and the six required
  checks have the names QUALITY_GATES gives. Deletion and non-fast-forward are blocked, and 0 approvals are required
  (the documented single-maintainer exception).
- **Nothing reaches master without a pull request.** All 54 first-parent commits on `master` since the ruleset was
  created (2026-11-20 09:06) are PR merges.
- **The gates really run.** CI, E2E, CodeQL and mutation ran green on every recent PR and on every merge to master.
  Nightly E2E ran every day 11-18 → 11-27, nightly mutation every day since 11-24, and the flaky run nightly since 11-24.
- **Fail-closed design where it matters.** G7 and G9 change detection fail closed. The agent Bash hook blocks when it
  cannot check. Required checks never hang as skipped.

The gaps sit in four places:

1. **Rules about the risk register and traceability are mostly not enforced.** "Critical/High must be Covered",
   "every test names a risk", "every scenario has a test" and "red evidence before Covered" are only written down or
   only printed.
2. **The ratchet only protects risks that are already `Covered`.** Eleven Critical/High risks with tests (R-059 is
   Critical) sit in `Proposed`, so deleting their tests fails no gate.
3. **Some "enforced" controls are off or never ran.** The AI assertion review has never reviewed anything (no API key
   is set). Dependabot alerts and security updates are disabled. G10 does not block, although `codeql.yml` says it
   does.
4. **Documents contradict each other or the configuration in about ten places.** Example: mutation is said to run on
   every merge to master; it does not.

| Classification | Count |
|---|---|
| Fully Enforced | 17 |
| Partially Enforced | 17 |
| Documentation Only | 17 |
| Unused | 5 |
| Unenforceable (as written) | 4 |

---

## 2. Enforcement matrix

Columns: **Where** = the enforcing artifact; **Mechanism**; **Meas.** = can compliance be measured; **Bypass** = how it
can be bypassed; **Auto** = are violations detected automatically; **Exec.** = evidence that it actually runs.

### 2.1 Fully Enforced

| # | Rule (source) | Where / mechanism | Meas. | Bypass | Auto | Exec. |
|---|---|---|---|---|---|---|
| E1 | Changes reach `master` only by PR; no force push or deletion (QUALITY_GATES §1) | Ruleset *Protect master*, bypass list empty | Yes | Repo admin edits the ruleset | Yes | 54/54 first-parent commits are PRs |
| E2 | G1 .NET build, analyzers as errors (`Directory.Build.props`) | `ci.yml` backend job, required | Yes | `.editorconfig` / `[SuppressMessage]` (reviewed) | Yes | Green on every PR |
| E3 | G1 formatting (`dotnet format`, Prettier) | `ci.yml`, required | Yes | Rule change in `.editorconfig`/`.prettierrc.json` | Yes | Same |
| E4 | G1 ESLint, frontend build | `ci.yml` frontend job, required | Yes | `eslint-disable` (1 in tree) | Yes | Same |
| E5 | G1 NuGet audit high/critical, `npm audit --omit=dev` | restore / `npm audit`, required | Yes | Dev deps only warn (by design) | Yes | Same |
| E6 | G2 unit tests | `ci.yml`, required | Yes | Skips (see P1) | Yes | Same |
| E7 | G2 component tests (Vitest; `.only` fails in CI because `allowOnly` is off when `CI` is set) | `ci.yml`, required | Yes | Skips (see P1) | Yes | Same |
| E8 | G3 API tests on real PostgreSQL + OpenAPI contract | `ci.yml`, required; `OpenApiContractTests` | Yes | `UPDATE_OPENAPI_CONTRACT` fails on purpose | Yes | Same |
| E9 | G4 (b) every `Risk` trait names an existing risk | `check_test_gates.py`, required | Yes | — | Yes | Same |
| E10 | G4 (c) citations resolve; (d) check names = jobs; (e) IDs defined once | `check_doc_references.py`, `check_gate_names.py`, `check_ids.py` (+ unit tests) | Yes | Known limits listed in QUALITY_GATES | Yes | Same |
| E11 | G4 (f) agent Bash hook denies off-list commands (unit level) | `node --test restrict-agent-bash.test.mjs`, required | Yes | — | Yes | Same |
| E12 | G6 gitleaks on files + PR commits | `ci.yml` secrets job, required | Yes | History before the PR is out of scope (documented) | Yes | Same |
| E13 | G7 E2E on every PR that reaches the stack; fail-safe | `e2e.yml`, required | Yes | `docs/`, `*.md`, `.claude/` etc. are skip-listed | Yes | PR + push + nightly runs |
| E14 | G9 no surviving mutant on a changed line (in scope) | `mutation.yml` `changed-code`, required; fails closed | Yes | `// Stryker disable once` (0 in tree) | Yes | Green on every PR |
| E15 | qe-analyst / qe-test-designer are read-only | `tools: Read, Grep, Glob` frontmatter | Yes | Editing the agent file (CODEOWNERS) | n/a | — |
| E16 | No secrets in the AI review comment (R-075) | two-job design + `post` grep + `test_assertion_review_workflow.py` | Yes | — | Yes | Unit-tested only (see U1) |
| E17 | Actions pinned to commit SHA, images to digest | Present in every workflow; Dependabot keeps them current | Partly | New unpinned `uses:` is not caught (see GA-20) | No | All current refs pinned |

### 2.2 Partially Enforced

| # | Rule (source) | What is enforced | What is not | Finding |
|---|---|---|---|---|
| P1 | G5 no silent skips (QUALITY_GATES §1) | C# `Skip = "…"` on one line; Vitest `.skip`/`.todo` | Gherkin `@ignore`; multi-line `[Fact(\n Skip=…)]`; `it.skipIf`/`runIf`; whether `#123` exists | GA-04 |
| P2 | G4 (a) Covered risk keeps a test at its level | That a test *tagged* with the risk exists at one of its levels | That the test asserts anything; multi-level risks need only one level; CI-level risks can never be Covered | GA-05, GA-11 |
| P3 | G4 (g) assertion rules | Rules 7, 12, 15, 16, 19 by text heuristics | Rules 1–6, 8–11, 13, 14, 17, 18, 20 (review only); exception comment is self-certifying | GA-06 |
| P4 | G8 code-owner review + template filled (QUALITY_GATES §1) | A person merges (ruleset requires a PR) | Template completeness: 11 human PRs (#48–#57, #63) have no template section | GA-09 |
| P5 | G10 CodeQL no new high alert | Runs on PR/push/weekly; alerts shown | Not in the ruleset, no code-scanning rule; the doc header says it blocks | GA-03 |
| P6 | Dependency updates (QUALITY_GATES §1 *Dependencies*) | Weekly version PRs (Dependabot PRs #25–#62 merged) | Alerts and security updates disabled | GA-02 |
| P7 | Implementer limits (README → The implementer, rule 6) | `settings.json` deny/ask on `Bash(git …)` prefixes | The `PowerShell` tool in this Windows session is not covered; prefix rules bypassable | GA-08 |
| P8 | AI rule 5: no secrets to agents, "enforced" | `Read(./.env)` and similar; `Bash(cat .env*)` | `head`, `type`, `Get-Content`, `grep` of `.env`; the PowerShell tool | GA-08 |
| P9 | AI rule 1: qe-reviewer Bash limited by a hook | Hook logic unit-tested in CI | Never exercised in a live agent run (R-073 evidence); `dotnet test` runs branch code | GA-17 |
| P10 | Flaky detection (QUALITY_GATES §3) | Nightly 3× unit/API, fails when an outcome changes | Component and E2E never repeated; fixed order (Q-042, Q-044 open) | GA-13 |
| P11 | Nightly mutation ≥ 90 % (TEST_STRATEGY §11) | 4 services + access policy, `break: 90` | Frontend whole-file score never measured; other services outside the nightly scope | GA-12 |
| P12 | G9 scope (CLAUDE.md, QUALITY_GATES G9) | `backend/Services/`, `PatientAccessPolicy.cs`, `frontend-web/src` | The rest of `backend/api/Auth/`, controllers, middleware, exception handler, `TransactionalWriteFilter` | GA-07 |
| P13 | Register changes shown to the merger (QUALITY_GATES §2) | `register_changes.py` writes the job summary | Never fails; no check that a status change has red evidence | GA-10 |
| P14 | ARCHITECTURE D-9 / D-16 | `ArchitectureRulesTests` (ownership in controllers; entities in service interfaces) | D-8 (outbox for side effects; `LogAsync` on every write) only by review | GA-19 |
| P15 | Security matrix mirrors code (SECURITY_TESTING §2) | `EveryEndpoint_HasAMatrixRow` ties `AuthorizationMatrix.cs` to controllers | The doc table is not compared with `AuthorizationMatrix.cs` | GA-16 |
| P16 | Branch smoke (README, QUALITY_GATES) | Runs on every non-master push | Omits G4 (f) and (g) although "G4" is claimed | GA-21 |
| P17 | "Production-like" E2E (BUSINESS_FLOWS operating principle) | Real Keycloak, API, PostgreSQL, prod frontend build | `docker compose up` merges `docker-compose.override.yml` (Swagger, seeding): the prod compose (R-029) is never what is tested | GA-18 |

### 2.3 Documentation Only

| # | Rule (source) | Evidence of non-enforcement | Finding |
|---|---|---|---|
| D1 | Critical must be Covered before merge, no exceptions; High Covered or accepted in §5 (RISK_REGISTER §1; README philosophy; QUALITY_GATES §5) | G4 only *prints* them. 11 Critical/High risks are open and not in §5 | GA-01 |
| D2 | Every test traces to a risk (README philosophy; TEST_STRATEGY §4 rule 2) | 25 of 242 tests detected by the gate's own parser carry no `Risk` tag (Unit 19, API 4, Component 2) | GA-05 |
| D3 | Every flow scenario covered at the lowest level, with a `Scenario` trait (TEST_STRATEGY §6) | 13 non-Gap scenarios of 72 are named by no test: F-01.3, F-02.5, F-03.6, F-04.2, F-05.5, F-05.6, F-08.5, F-11.4, F-11.5, F-13.2, F-13.4, F-14.1, F-14.2 | GA-14 |
| D4 | Red evidence before `Covered` (QUALITY_GATES §2, TEST_STRATEGY §10) | Only a PR-template question. 28 risks were set Covered in #12, #14, #15, #21 before the rule existed (2026-11-23) and never back-filled | GA-10 |
| D5 | Ratings and statuses change only by the test owner (RISK_REGISTER §1) | No check; the AI implementer edits the register on the same branch | GA-10 |
| D6 | Register "Tests" column names the proving tests | Not checked. R-013 (Covered) names `AppointmentRulesTests`, which carries no R-013 trait | GA-11 |
| D7 | Test naming `Method_Condition_Expected` (TEST_STRATEGY §4 rule 1) | No check | GA-22 |
| D8 | Security tests tagged `Category=Security` (SECURITY_TESTING intro) | No check (8 files carry it) | GA-22 |
| D9 | Data exposure: error bodies and logs contain no token or other patient's data (SECURITY_TESTING §6, R-017) | R-017 is Proposed with no test; no log assertion exists | GA-15 |
| D10 | Workflow steps 2, 4, 6: analyst → designer → reviewer (README → How the work flows) | No artifact kept; 15 of 57 human PRs mention a `qe-` agent (11 of them from #64 on) | GA-09 |
| D11 | Implementer rule 5: "The PR says which agents ran" | As D10 | GA-09 |
| D12 | Assumptions re-checked by their date (RISK_REGISTER §3) | No check; A-007 has a condition ("Wave 3"), not a date | GA-23 |
| D13 | Analyzer suppressions carry a reason, scoped (QUALITY_GATES G1) | Not checked; `#pragma warning disable` in `AppHost.cs:10` is outside the two allowed mechanisms | GA-22 |
| D14 | Fixed Config risks stay fixed: R-027 (password grant off), R-029 (Swagger/seed off in prod compose), R-043 (reset off) | No Config-level check exists. Only R-043 has a UI assertion (`SignIn.feature`) | GA-12b |
| D15 | Leaked secret is rotated (SECURITY_TESTING §8, R-030) | No record that the old `sa` password was rotated | GA-24 |
| D16 | Security finding handling (SECURITY_TESTING §9) | Template-based, no tracking | — (covered by GA-09) |
| D17 | Agent output labelled Fact/Assumption/Question (evidence-rules) | Checked only by another agent (qe-reviewer V1–V2) when someone asks | Unenforceable for automation; accept |

### 2.4 Unused

| # | Rule or mechanism | Evidence | Finding |
|---|---|---|---|
| U1 | Advisory assertion review (`assertion-review.yml`) | `ANTHROPIC_API_KEY` is not set (`actions/secrets` total_count 0). Both runs (#74, #75) took the "No API key" step; review and post were skipped | GA-03b |
| U2 | Flaky quarantine with owner and ticket, 2-day / weekly / 14-day review (QUALITY_GATES §3) | The issue tracker has no issues at all | GA-13 |
| U3 | Skip by GitHub issue (`#123`) (G5) | No issues; no skips in the tree (0 found) | GA-04 |
| U4 | Config and Ops test levels (RISK_REGISTER §2.1) | No Config check and no Ops procedure exists; level used by 23 risks | GA-12b |
| U5 | Incident template / failures on master (QUALITY_GATES §4, §6) | No master failure in the last 200 runs, so it was never needed. Note: the mutation failures of 11-16 and 11-23 left no incident record | — |

### 2.5 Unenforceable (as written)

| # | Rule | Why | Suggestion |
|---|---|---|---|
| X1 | Hand-offs are verbatim (implementer rule 1) | No artifact of the hand-off exists | Make it auditable: GA-09 (store agent output) |
| X2 | One step at a time (implementer rule 2) | A process ordering inside a session | Keep as guidance |
| X3 | Agents never propose weakening a test (AI rule 4) | Proposals are text in a chat | G4/G5 catch the result, not the proposal; accept |
| X4 | "Uncited statements are not used" (AI rule 3) | Use is a human act | Accept |

---

## 3. Findings

Severity is the impact if the gap is exploited or simply happens. Priority: **P1** = do next, **P2** = this month,
**P3** = when convenient.

### GA-01 — The Critical/High "must be Covered" rule is informational only
- **Source:** RISK_REGISTER §1 (severity table); README *Testing philosophy*; QUALITY_GATES §5 (DoD).
- **Finding:** The register says Critical risks must be Covered "before merge; no exceptions", and High risks must be
  Covered or accepted in §5 with an end date. `check_test_gates.py` only lists such risks and still exits 0. Open today
  and not in §5: R-059 Critical (12); R-008, R-012, R-028, R-044, R-049, R-050, R-060, R-061, R-062, R-074 (High).
- **Risk:** The headline rule ("the gate is: every Critical and High risk has a passing test") is not a gate. A new
  Critical risk can be added and left uncovered indefinitely.
- **Severity:** High.
- **Fix:** Decide the real rule. Either (a) make it a gate, or (b) reword it as "before release", which the local-only
  decision (Q-006) already implies.
- **Automate:** In `check_test_gates.py`, fail when a risk is Critical/High, its status is not Covered/Closed, and it
  has no §5 row with an `Until`. Allow a time-boxed grace (`Proposed` younger than N days, read from the `git log` of
  the row). Exempt Config/Ops levels until wave 3.
- **Priority:** P1.

### GA-02 — Dependabot alerts and security updates are disabled
- **Source:** QUALITY_GATES §1 *Dependencies* ("Security updates for a known vulnerability are not delayed").
- **Finding:** `GET /repos/…/vulnerability-alerts` returns 404 (disabled). `automated-security-fixes` is
  `enabled: false`. Only version updates run, behind a 14-day cooldown. G1's audit catches a vulnerable package only
  when CI runs, and `npm audit` never runs on a schedule.
- **Risk:** A newly disclosed vulnerability in an unchanged dependency is not seen until the next PR. It then blocks
  that unrelated PR, and the fix PR waits up to 14 days.
- **Severity:** Medium.
- **Fix:** Turn on Dependabot alerts and security updates (Settings → Code security). This is a repository setting, so
  only the person changes it.
- **Automate:** Add a scheduled `ci.yml` trigger, or a small weekly job running `dotnet list package --vulnerable
  --include-transitive` and `npm audit --omit=dev`.
- **Priority:** P1.

### GA-03 — G10 does not block, but `codeql.yml` says it does
- **Source:** `codeql.yml` header ("A finding fails the check through the ruleset's code scanning rule"), versus
  QUALITY_GATES *Not in the ruleset yet*.
- **Finding:** The live ruleset has no `code_scanning` rule, and the CodeQL checks are not required. There are 32 open
  alerts (2 medium, 18 warning, 12 note), with no recorded triage.
- **Risk:** A high alert can merge. A reader of the workflow believes it cannot.
- **Severity:** Medium.
- **Fix:** Either add the code-scanning rule (high+) to the ruleset, or correct the workflow comment. Triage the 2
  medium alerts.
- **Automate:** Add `codeql.yml` to the paragraphs that `check_gate_names.py` reads, or add a docs-vs-workflow check
  for "blocks" claims (see GA-25).
- **Priority:** P2.

### GA-03b — The AI assertion review has never reviewed anything
- **Source:** QUALITY_GATES *Advisory, not a gate*; TEST_STRATEGY §4 (review covers rules 1–6, 8–11, 13, 14, 17, 18, 20);
  R-074 evidence.
- **Finding:** No repository secrets exist. Both runs passed on the "No API key" notice, and the review and post jobs
  were skipped. 15 of the 20 mandatory assertion rules therefore depend only on the person at merge.
- **Risk:** R-074 (High, false-positive tests) relies on a control that does not run. A green check suggests coverage.
- **Severity:** Medium.
- **Fix:** Either set the key (with a spend-limited workspace, as recommended), or say in QUALITY_GATES and R-074 that the
  review is not active.
- **Automate:** Make the no-key path emit `::warning` rather than `::notice`. Count review runs in the weekly summary
  (GA-25).
- **Priority:** P2.

### GA-04 — G5 misses several ways to skip a test
- **Source:** QUALITY_GATES G5; `check_test_gates.py`.
- **Finding (read from the code):**
  1. Gherkin `@ignore` is recorded as a skip for G4 (a), but it is never added to the `skips` list, so G5 never asks
     for a reason.
  2. A multi-line attribute (`[Fact(` then `Skip = "x")]` on the next line) resets `pending`, so the test is neither
     counted nor checked.
  3. Vitest `it.skipIf(…)`, `it.runIf(…)` and `describe.skipIf(…)` match neither regex, so the test is invisible.
  4. `#123` is accepted without checking that the issue exists or is open, and no issues exist.
- **Risk:** A test can be silently disabled, including the last test of a Covered risk in case 2 (G4 (a) would then
  fail, but with a misleading message) or case 3.
- **Severity:** Medium.
- **Fix:** Treat `@ignore` as a skip that needs a reason in the tag line (`@ignore @R-054` or `@issue-123`). Join
  attribute lines until the bracket closes. Add `skipIf|runIf|fails` to the Vitest regexes, and fail on any unknown
  `it.`/`test.` modifier. Add test cases to `scripts/tests/`.
- **Automate:** Optionally check that the issue exists with `gh api` in CI (the read token suffices).
- **Priority:** P1.

### GA-05 — "Every test traces to a risk" is not checked; a tagged test can assert nothing
- **Source:** README *Risk over quantity*; TEST_STRATEGY §4 rule 2.
- **Finding:** 25 of 242 tests have no `Risk` tag, for example `AppointmentBoundaryTests.cs:82`, `CatalogTests.cs:148`,
  `OutboxTests.cs:110`, `AuthorizationMatrixTests.cs:90` and `PrivateRoutes.test.tsx:19`. G4 (a) counts a tagged test
  whether or not it has an assertion.
- **Risk:** The traceability chain silently weakens. A Covered risk can be held by an empty test.
- **Severity:** Medium.
- **Fix:** Tag the 25 tests, or mark deliberate helpers with an exception.
- **Automate:** In `check_test_gates.py`, fail on a test with no risk tag (class tag counts). In
  `check_assertion_rules.py`, fail on a test method with no assertion call (allow `Assert.Throws*`, `expect`, and
  Reqnroll `Then` steps).
- **Priority:** P1.

### GA-06 — The assertion-rule exception comment is self-certifying
- **Source:** TEST_STRATEGY §4 *Assertion rules*.
- **Finding:** Any `// Assertion rule N exception: <10+ chars>` silences G4 (g). There is 1 today. Nothing lists new
  exceptions to the person who merges.
- **Risk:** The gate can be satisfied by a comment, unnoticed.
- **Severity:** Low (only 1 today).
- **Fix / automate:** Have `register_changes.py`, or a sibling script, write every exception comment, `Stryker disable`,
  `eslint-disable`, `SuppressMessage` and `Skip` added in the PR to the job summary, the way rating changes are shown.
- **Priority:** P2.

### GA-07 — The authorization pipeline is outside mutation testing
- **Source:** CLAUDE.md (G9); QUALITY_GATES G9; TEST_STRATEGY §11.
- **Finding:** G9 and the nightly run mutate `backend/Services/`, `PatientAccessPolicy.cs` and `frontend-web/src`.
  These are not mutated: `Policies.cs` (R-005, R-015, R-069 Critical), `AuthenticationExtensions.cs` (R-006),
  `UserSyncMiddleware.cs` (R-007), controllers (`[Authorize]` attributes, doctor resolution for R-010),
  `DbUpdateExceptionHandler.cs` (R-017, R-019, R-048) and `TransactionalWriteFilter`. The R-069 proof relied on four
  manual "deliberate breaks".
- **Risk:** The highest-impact code (Critical, I=4) has the weakest automated check that its tests notice a break.
- **Severity:** High.
- **Fix:** Add `backend/api/Auth/**` to G9 (unit tests where they exist). Add a nightly Stryker run of `backend/api`
  against the API tests (slow, so nightly only, not per PR).
- **Automate:** Extend the `api` regex in `mutation.yml` `changes` and `stryker-config.api.json` `mutate`.
- **Priority:** P1.

### GA-08 — The local AI guardrails cover only the Bash tool
- **Source:** README AI rule 5 ("enforced, not only asked for"); implementer rule 6; `.claude/settings.json`.
- **Finding:** Every deny/ask rule is `Bash(…)` or `Read/Edit(…)`. This session also has a `PowerShell` tool, which
  no rule names. So `git commit`/`push` through PowerShell is not asked, and `Get-Content .env` is not denied. In Bash
  only `cat .env*` is denied, not `head`, `less` or `grep … .env`. (Assumption to verify: whether this version of
  Claude Code applies `Read(...)` deny rules to shell reads. Test it with one harmless command.)
- **Risk:** AI rule 5 is stated as enforced but holds only on one path. Commits and pushes can happen without the
  person's confirmation. Master stays protected by the ruleset.
- **Severity:** Medium.
- **Fix:** Mirror the rules for `PowerShell(git push*)`, `PowerShell(git commit*)` and so on. Add `Bash(head .env*)`,
  `Bash(grep * .env*)` and `PowerShell(Get-Content *.env*)`, or better, a PreToolUse hook (like the agent hook) that
  denies any shell command mentioning `.env`, `.pfx`, `.pem` or `.key`.
- **Automate:** A unit test over `settings.json` asserting that every `Bash(` rule has a `PowerShell(` twin, added to
  G4 (f).
- **Priority:** P2.

### GA-09 — Workflow steps 2/4/6 and "work is visible" leave no record
- **Source:** README *How the work flows*; implementer rules 1 and 5; G8 ("template's test section is filled in").
- **Finding:** Agent output is never stored. 15 of 57 human PRs mention a `qe-` agent, 11 of them from #64 on.
  11 human PRs (#48–#57, #63) have no template section at all, and nothing caught that.
- **Risk:** A required process cannot be proven to have happened. Audit and traceability rely on memory.
- **Severity:** Medium.
- **Fix:** Commit the agent outputs with the change (for example `docs/reviews/<PR>/<agent>.md`), or paste them into
  the PR body under a fixed heading.
- **Automate:** A non-AI PR job (`pull_request` types opened/edited/synchronize, reading `github.event.pull_request.body`)
  that fails when the template headings are missing or the risk / removed-tests answers are empty. Dependabot is
  exempt. Make it required.
- **Priority:** P1 (template check); P3 (archiving agent output).

### GA-10 — "Covered" has no mechanical link to red evidence or to the test owner
- **Source:** QUALITY_GATES §2; TEST_STRATEGY §10; RISK_REGISTER §1 ("A rating changes only when the test owner changes
  it").
- **Finding:** `register_changes.py` shows status changes but never fails. 28 risks became Covered in #12/#14/#15/#21
  (2026-11-20), before the red-evidence rule (73ac935, 2026-11-23), and were never back-filled. Nightly mutation gives
  indirect red evidence only for the four services and the access policy.
- **Risk:** The register can claim Covered for a test that has never failed.
- **Severity:** Medium.
- **Fix:** Back-fill red evidence for the 28 (a mutation run or a deliberate break per risk). Record a link in a new
  register column, or in a `docs/testing/evidence/` file.
- **Automate:** When the PR diff sets any row to `Covered`, require the PR body (GA-09 job) to contain a run URL or a
  fenced output block per risk ID.
- **Priority:** P2.

### GA-11 — Traceability columns are not checked; CI-level risks can never be Covered
- **Source:** RISK_REGISTER §2 "Tests" column; G4 (a).
- **Finding:** (a) The "Tests" column is never compared with the traits. R-013 (Covered) names `AppointmentRulesTests`,
  which has no R-013 trait. (b) R-070, R-073, R-074 and R-075 name Python/Node tests, which G4 does not read, and a
  risk at level `CI` needs a Unit or API test. So setting them Covered would fail G4. The level model and the gate
  disagree. (c) A multi-level risk (`Unit, API`) is satisfied by one level, contrary to "at the risk's level".
- **Risk:** Stale proof claims. Gate-script risks stay `Proposed` forever.
- **Severity:** Low–Medium.
- **Fix:** Teach `check_test_gates.py` to read `scripts/tests/*.py` and `*.test.mjs` for `R-xxx` markers as level CI.
  Fail when a Covered row's Tests column names a class with no matching trait. Decide whether a multi-level risk needs
  all of its levels.
- **Priority:** P2.

### GA-12 — Mutation on master is claimed but does not run
- **Source:** QUALITY_GATES *Accepted exception — branches not kept up to date* ("CI, E2E and mutation run again on
  every merge commit on `master`"); concurrency comments in `mutation.yml`.
- **Finding:** `mutation.yml` triggers on `schedule`, `workflow_dispatch` and `pull_request` only. The nightly
  whole-file run covers the four services and the policy, never the frontend.
- **Risk:** The compensating control for the "branches not up to date" exception is weaker than documented. Two green
  PRs that together leave a surviving mutant are seen at the next night at the earliest, and never for the frontend.
- **Severity:** Medium.
- **Fix:** Add `push: branches: [master]`, running `changed-code` against `github.event.before`. Or correct the doc.
- **Priority:** P2.

### GA-12b — Fixed configuration risks have no regression check
- **Source:** RISK_REGISTER §2.1 (levels Config/Ops); QUALITY_GATES §7.
- **Finding:** R-027 (`directAccessGrantsEnabled: false`), R-029 (Swagger and seeding off in `docker-compose.yml`) and
  R-043 (`resetPasswordAllowed: false`) are fixed, but no check keeps them fixed. Only R-043 has a UI assertion. Config
  checks were deferred to wave 3, but these are cheap file checks that matter locally too.
- **Risk:** Reverting a realm flag or a compose variable passes every gate.
- **Severity:** Medium.
- **Fix / automate:** Add `scripts/check_config.py`, run in the G4 job. It parses the realm JSON (no client with
  `directAccessGrantsEnabled: true`, `resetPasswordAllowed: false`) and `docker-compose.yml` (no Swagger or seed
  variables, images pinned by digest for R-040). Tag it so R-027/R-029/R-043/R-040 can be Covered at level Config (with
  GA-11).
- **Priority:** P2.

### GA-13 — Flaky detection is partial and quarantine was never exercised
- **Source:** QUALITY_GATES §3; TEST_STRATEGY §8.
- **Finding:** `flaky.yml` repeats only unit and API tests, in a fixed order. Component (R-071) and E2E are never
  repeated. Quarantine needs a ticket with an owner, but the issue tracker is empty, and a scheduled-run failure only
  emails the workflow's author.
- **Risk:** Order and state dependence (R-072, R-071) stays latent, and a nightly failure can go unnoticed.
- **Severity:** Medium.
- **Fix:** Add `vitest run --sequence.shuffle --sequence.seed=$RANDOM` ×3 to `flaky.yml`, and an E2E repeat weekly.
  Settle Q-042/Q-044. Have scheduled failures open an issue automatically with plain `gh issue create`, no AI.
- **Priority:** P2.

### GA-14 — Flow scenarios without a test are not visible
- **Source:** TEST_STRATEGY §6; BUSINESS_FLOWS §3.
- **Finding:** 13 non-Gap scenarios have no test that names them (listed in D3). G4 (e) checks only that a referenced
  scenario exists.
- **Risk:** Behaviour the product owner specified is assumed tested.
- **Severity:** Medium.
- **Fix / automate:** Have `check_ids.py` print scenarios that no test names. Later, fail on non-Gap scenarios unless
  they are marked `manual` or `not automated: <reason>`.
- **Priority:** P2.

### GA-15 — Data-exposure checks (R-017) are not tested
- **Source:** SECURITY_TESTING §6; BUSINESS_FLOWS §5 leakage checklist.
- **Finding:** R-017 is `Proposed`, with no test. No test asserts that logs written during security tests contain no
  token. The leakage checklist exists only as a PR-template tick box.
- **Risk:** Health data or tokens in error bodies or logs. This is I=3 today and touches the core operating principle
  ("no leakage").
- **Severity:** Medium–High.
- **Fix / automate:** Add an API test with a capturing `ILoggerProvider`. Run the matrix and BOLA requests, then assert
  that no `Bearer`/JWT pattern and no other patient's ID or name appears in the logs. Add a test that error bodies for
  400/404/409/500 contain no stack trace or SQL.
- **Priority:** P1.

### GA-16 — The SECURITY_TESTING §2 table can drift from `AuthorizationMatrix.cs`
- **Source:** SECURITY_TESTING §2 ("a single table in code that mirrors this matrix").
- **Finding:** The code matrix is tied to the controllers, but nothing compares the document with it.
- **Risk:** Agents and people read the document (qe-analyst step 3) and act on a wrong rule.
- **Severity:** Low–Medium.
- **Fix / automate:** A script, or a unit test, that parses the Markdown table and `AuthorizationMatrix.cs` and compares
  endpoint × role → expected. Add it to G4.
- **Priority:** P3.

### GA-17 — The qe-reviewer Bash hook has never run in a live agent session
- **Source:** README AI rule 1; R-073.
- **Finding:** The hook is unit-tested, but R-073 records "Not yet tried in a live agent run". Allowed commands
  (`dotnet test`, gate scripts) execute the branch's own code. That is documented, but it means the allowlist limits
  commands, not effects.
- **Risk:** The control may not load in practice (frontmatter hook support, folder trust). It also offers no protection
  against a malicious branch.
- **Severity:** Low (local, single user).
- **Fix:** Run one live smoke: ask qe-reviewer to run `git status`, expect a deny, and record the result in R-073.
- **Priority:** P3.

### GA-18 — E2E does not exercise the production compose file
- **Source:** BUSINESS_FLOWS operating principle ("production-like"); R-029.
- **Finding:** `e2e.yml` runs `docker compose up`, which merges `docker-compose.override.yml` automatically (Swagger
  and seeding on).
- **Risk:** The configuration R-029 protects is never what the journeys run against.
- **Severity:** Low.
- **Fix:** Use `docker compose -f docker-compose.yml up` in `e2e.yml`, if the journeys need nothing from the override.
  The scenarios create their own data, so they should not.
- **Priority:** P3.

### GA-19 — ARCHITECTURE D-8 (outbox, audit on every write) is review-only
- **Source:** ARCHITECTURE §11 D-8, D-16; qe-reviewer mode 1 item 5.
- **Finding:** `ArchitectureRulesTests` enforces D-9 and part of D-16. Nothing fails when a service calls a gateway
  directly or changes data without `LogAsync`.
- **Severity:** Medium.
- **Fix / automate:** Add architecture tests: no reference to `IEmailGateway`/`ISmsGateway` outside the outbox
  handlers, and every public mutating service method calls `IAuditService.LogAsync`. The second is a reflection or
  Roslyn check, or a unit test per service using a recording audit fake.
- **Priority:** P2.

### GA-20 — Action pinning and `-I` are conventions, not checks
- **Source:** QUALITY_GATES *Dependencies* ("Actions are pinned to a commit SHA"); README AI rule 1 ("gate scripts
  with `-I`").
- **Finding:** Nothing fails on a new `uses: owner/action@v1`. `check_test_gates.py` runs without `-I` in `ci.yml`,
  `smoke.yml` and `verify.sh`, while every other gate script uses it.
- **Severity:** Low.
- **Fix / automate:** Make `check_gate_names.py`, or a new check, fail on any `uses:` without a 40-hex SHA and on any
  `python3 scripts/…` without `-I`.
- **Priority:** P3.

### GA-21 — Branch smoke claims G4 but skips (f) and (g)
- **Source:** README *Test projects*; QUALITY_GATES *Branch smoke*.
- **Finding:** `smoke.yml` `quick-checks` does not run `check_assertion_rules.py` or the hook tests.
- **Severity:** Low (the PR gate runs them).
- **Fix:** Add both steps. They take seconds.
- **Priority:** P3.

### GA-22 — Conventions with no check
- **Source:** TEST_STRATEGY §4 rules 1 and 6; SECURITY_TESTING intro; QUALITY_GATES G1 (suppression reasons).
- **Finding:** Test names, `Category=Security`, the "no `if` in a test body" rule (only around assertions) and
  "suppression with its reason" are unchecked. `AppHost.cs:10` uses `#pragma warning disable`, which G1 does not list
  as an allowed mechanism.
- **Severity:** Low.
- **Fix / automate:** Add checks to `check_assertion_rules.py`: names match `^\w+_\w+_\w+$`; any test under
  `ApiTests/Security/` carries `Category=Security`; every `SuppressMessage` has `Justification =`. Either allow
  `#pragma` with a reason comment or move it to `.editorconfig`.
- **Priority:** P3.

### GA-23 — Assumption re-check dates are not tracked
- **Source:** RISK_REGISTER §3; README *Evidence over assumptions*.
- **Finding:** A-001 and A-005 are due 2027-01-31, and A-007 is due "Wave 3". No check warns when a date passes.
- **Severity:** Low.
- **Fix / automate:** Have `check_ids.py` print, or warn about, Open assumptions whose date is past.
- **Priority:** P3.

### GA-24 — Rotation of the historic `sa` password is unrecorded
- **Source:** SECURITY_TESTING §8; R-030 ("rotate it where still used").
- **Finding:** There is no record of rotation, or of confirmation that it is used nowhere.
- **Severity:** Low (the legacy projects were deleted).
- **Fix:** Have the person confirm and record it in R-030.
- **Priority:** P3.

### GA-25 — Documents contradict each other or the configuration
- **Source:** several (listed below).
- **Finding:**

  | # | Statement | Contradicted by |
  |---|---|---|
  | a | README AI rule 1: agents never "run in CI" | `assertion-review.yml` runs qe-reviewer in CI |
  | b | QUALITY_GATES: mutation runs on every merge commit on master | `mutation.yml` triggers (GA-12) |
  | c | `codeql.yml`: the ruleset blocks high alerts | Ruleset, QUALITY_GATES (GA-03) |
  | d | ARCHITECTURE D-6 and D-7 **Open** (Q-008, Q-006) | Q-006 and Q-008 answered 2026-11-20 |
  | e | ARCHITECTURE D-10 **Open** (ProblemDetails only) | TEST_STRATEGY §2: every error is ProblemDetails, pinned by `ErrorContractTests` |
  | f | ARCHITECTURE D-13 **Open**; TEST_STRATEGY §11 survivor table: `ToUtc` "open decision … known-gap test" | R-051 fixed and Covered (offset required, 400); no skipped test exists |
  | g | R-012 evidence: "no automated scan yet"; status Proposed | G6 gitleaks is a required check |
  | h | R-040 evidence: "floating image tags and no … scanning" | Digests pinned in CI, Dependabot, NuGet/npm audit |
  | i | Status `Accepted` = "rating agreed" (§1) and = "accepted risk" (§5) | R-027, R-029, R-030, R-043 are `Accepted` but fixed and not in §5 |
  | j | TEST_STRATEGY §2: "The 12 tests run in about 30 s" | 42 component tests today |

- **Risk:** People and agents act on stale rules. R-070 describes exactly this, but G4 (c)/(e) check only that things
  exist, not that they agree.
- **Severity:** Medium (as a group).
- **Fix:** Correct each one (only the person changes D-decision statuses and risk statuses). Split `Accepted` into
  `Rated` and `Accepted (§5)`.
- **Automate:** A small "consistency" script: an ARCHITECTURE decision citing a Q whose answer has a date must not be
  `Open`; a register row whose evidence says "no … yet" while its status is Covered is flagged; workflow header claims
  are compared with triggers. Some judgement stays with qe-reviewer V7.
- **Priority:** P2.

---

## 4. Implementation order

| Priority | Findings | Effort |
|---|---|---|
| **P1** | GA-01 (Critical/High rule as a gate or reworded), GA-02 (Dependabot alerts on: a setting), GA-04 (G5 holes), GA-05 (untagged and assertion-free tests), GA-07 (mutate `backend/api/Auth`), GA-09 (PR-template check job), GA-15 (leakage tests) | about 1–2 days in all; GA-02 is minutes |
| **P2** | GA-03, GA-03b, GA-06, GA-08, GA-10, GA-11, GA-12, GA-12b, GA-13, GA-14, GA-19, GA-25 | about 2–3 days |
| **P3** | GA-16, GA-17, GA-18, GA-20, GA-21, GA-22, GA-23, GA-24 | about 1 day |

Decisions for the person, not the implementer: GA-01 (which rule is true), GA-02 and GA-03 (repository settings), the
status changes in GA-25 and GA-10, and whether to set the API key (GA-03b).

## 5. Not covered

- The content of `BUSINESS_FLOWS.md`, `UI_TEST_DESIGN.md` §6–§10 and `ARCHITECTURE.md` was read selectively, for rules
  and statuses, not line by line.
- No test was run, and no gate script was run except two read-only counting scripts that reuse the gate's own parsers.
- Whether each tagged test actually proves its risk was not judged (that is G8 / qe-reviewer work).
- GA-08's claim about shell reads of `.env` is an Assumption until tested in this Claude Code version.
- Keycloak realm settings beyond the three flags in GA-12b, and the `frontend-web` runtime, were not audited.
