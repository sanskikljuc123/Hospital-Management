# Testing — Hospital Management

This folder describes how the Hospital Management platform is tested. The test suite is a **regular,
deterministic test project** (xUnit, Reqnroll, Playwright) that runs in GitHub Actions. AI agents
**assist the people** who design, write and review tests. Nothing in the pipeline depends on AI: if every
agent were removed tomorrow, every test and every quality gate would still run the same way.

## Start here

New to the project? Read [docs/README.md](../README.md) first: what the system does, the words it uses and your first day.
This section is the next step, for your first change. Everything under [Reference](#reference) is there for when you
need it.

1. **Run the platform.** [Getting Started](../../Readme.md#getting-started) in the root Readme: Docker or .NET
   Aspire, and the eight sample users ([SAMPLE_DATA.md](../SAMPLE_DATA.md)).
2. **Run the tests.** The commands are in [Test projects](#test-projects). Before every push, run
   `scripts/verify.ps1` (or `scripts/verify.sh`): it runs the gates that can run on your machine, and its summary
   says which ran and which run only on the pull request.
3. **Follow the ten steps.** A new feature, endpoint or fix goes through [How the work flows](#how-the-work-flows):
   it is analysed, and a person decides the expected behaviour and the risks, before any code is written.
4. **Open a pull request** from a feature branch, never from `master`. Answer every item of the
   [PR template](../../.github/pull_request_template.md); a person reviews and merges it.
5. **Open a document only when your task needs it.** The *Open it when* column under [Documents](#documents)
   says which one.

Three rules that are never broken:

- **A test is never weakened to make it pass** ([AI rules](#ai-rules), rule 4). A skip needs `Known gap R-xxx`
  or an issue (gate G5, [QUALITY_GATES §1](QUALITY_GATES.md#1-gates)).
- **A Question is answered by a person,** never assumed: the product owner for business behaviour, the test owner
  for risk and process ([Roles](#roles)).
- **Every test names the risk it proves:** `[Trait("Risk", "R-xxx")]` in C#, `@R-xxx` in a frontend test title
  or a Gherkin tag ([How the IDs link](#how-the-ids-link)).

The marks you will meet first. Each is defined once, in the document [Identifiers](#identifiers) names for it:

| You see | It is |
|---|---|
| `R-xxx` | A risk: something that could go wrong, with a rating a person sets; once `Covered`, a passing test proves it. |
| `F-xx.y` | A flow scenario: what a real user does and the expected result. |
| `Q-0nn` | A question only a person answers; the answer decides what a test expects. |
| `G9` | A quality gate: one row of [QUALITY_GATES §1](QUALITY_GATES.md#1-gates), which says when it runs and when it passes. |
| `Covered` | A risk status: a passing test proves the risk, and gate G4 fails if that test disappears. |

## Testing philosophy

| Principle | What it means here |
|---|---|
| **Confidence over coverage** | There is no coverage-percentage gate. The gate is: every Critical and High risk has a passing test that would fail if the risk happened. |
| **Risk over quantity** | Every test must name a valid risk ID (`[Trait("Risk", "R-001")]`). Gate G4 (h) enforces the tag; review checks that the test actually proves the risk. |
| **Reliability over speed** | No automatic retries, no `Thread.Sleep` / fixed waits, isolated test data. Every test arranges its own data and passes alone and in any order ([TEST_STRATEGY §8](TEST_STRATEGY.md#test-independence)). A flaky test is quarantined with an owner and a ticket — never silently skipped. |
| **Evidence over assumptions** | A claim cites code (`file:line`), a test, or a test run. Anything unproven is recorded as an assumption with an owner and a review date. |

**Operating principle: production-like, with synthetic data.** Everything is built, configured and tested
as close to real life and production as possible — real-life flows, health-data security with no leakage,
reliability, and every important scenario and edge case — while all data is fake. Details in
[BUSINESS_FLOWS.md](BUSINESS_FLOWS.md#operating-principle).

## Documents

| Document | Answers | Open it when |
|---|---|---|
| [BUSINESS_FLOWS.md](BUSINESS_FLOWS.md) | The real-life flows of each actor, their edge cases, the synthetic data rules and the leakage checklist. | You need the expected behaviour of a user journey or the flow scenario a test traces to, or you change what a response, error or log shows. |
| [TEST_STRATEGY.md](TEST_STRATEGY.md) | What we test at which level, with which tools, data and environments, and how tests are written. | You write or change a test: which level and tool, its test data, and the assertion rules it must follow. |
| [RISK_REGISTER.md](RISK_REGISTER.md) | How risks are rated, the current risks, the open assumptions, and which test covers which risk. | A test needs its risk ID, an agent proposes a risk, or you meet an assumption or a question by its ID. |
| [SECURITY_TESTING.md](SECURITY_TESTING.md) | Who may call which endpoint, per-record access rules, token and leakage checks. | You add or change an endpoint, a role or ownership check, or token handling. |
| [UI_TEST_DESIGN.md](UI_TEST_DESIGN.md) | Tests for `frontend-web`: defects found, proposed risks, the test catalogue by category, open questions and automation approach. Which tests are implemented is stated at the top of the document. | You change `frontend-web` or its tests, or you meet a web test case or a web defect by its ID. |
| [QUALITY_GATES.md](QUALITY_GATES.md) | What must pass before merge and release, the flaky-test and skip policy, and how failures and findings are handled. | A check fails on your branch or pull request, or you need the skip, flaky-test or finding rules. |
| [RED_EVIDENCE.md](RED_EVIDENCE.md) | For each risk set to `Covered` before the red-evidence rule: which deliberate break made its tests fail. | You want an example of red evidence before you prove a risk `Covered` in your pull request. |

These documents are the **single source of truth**. Agents and skills point to them; they do not copy them.
This table says what each document *answers*, never what state it is in: a state written in two places goes
stale in one of them.

## Test projects

```
backend/tests/HospitalManagement.UnitTests/   business rules of every service, access policy,
                                               outbox delivery, architecture rules (fixed clock)
backend/tests/HospitalManagement.ApiTests/    authorization matrix, tokens, BOLA, record author,
                                               catalogue, transactions, outbox — real PostgreSQL
frontend-web/src/**/*.test.ts(x)               forms, tables and slices of the web frontend —
                                               Vitest in jsdom, API mocked with MSW
e2e/HospitalManagement.E2E/                    sign-in and clinical journeys — real Keycloak,
                                               API, PostgreSQL and the production frontend build
```

Mutation testing checks that the tests notice broken rules: on every pull request for the lines it
changes (G9), and nightly for whole files — see [TEST_STRATEGY.md §11](TEST_STRATEGY.md#11-mutation-testing).

Risk/skip and documentation-reference checks run on every push to a non-`master` branch. All unit and API tests
run when backend code changes, and the frontend build and component tests run when `frontend-web/` changes. These provide early
feedback before a pull request exists and do not replace the required PR checks.

Run the E2E journeys against a running stack (`docker compose up -d --build`, then
`npm run build` and `npx vite preview --port 3000` in `frontend-web`), with the passwords from `.env`:

```bash
set -a; . ./.env; set +a; dotnet test e2e/HospitalManagement.E2E
```

Install Chromium once with `pwsh e2e/HospitalManagement.E2E/bin/Debug/net10.0/playwright.ps1 install chromium`.

Run them (Docker must be running for the API tests):

```bash
dotnet test backend/tests/HospitalManagement.UnitTests
dotnet test backend/tests/HospitalManagement.ApiTests
python3 -I scripts/check_test_gates.py
```

The API and every test project target .NET 10. Which workflow runs which gate: [QUALITY_GATES.md §1](QUALITY_GATES.md#1-gates). See [TEST_STRATEGY.md](TEST_STRATEGY.md)
for what belongs where.

## How the work flows

![The ten steps of the testing flow at a glance](../images/testing-flow-overview.png)

The same steps as three lanes, by who acts:

![The testing flow as three lanes: AI agents advise, people decide, CI checks automatically](../images/testing-flow-lanes.png)

The pictures are drawn by `docs/images/make_testing_flow.py` from one list of steps, which also draws the detailed
picture in the root [Readme](../../Readme.md), with what each step is responsible for; change a step there and run the
script again. The agents are named `qa-` for
quality assurance.

| # | Step | Who | What happens |
|---|---|---|---|
| 1 | Input | A person | A requirement, a code change, a new endpoint or a finding (QUALITY_GATES §6 has the finding template). |
| 2 | Analyse | `qa-analyst` | Explains the change in plain language and proposes acceptance criteria, risks with ratings, assumptions, abuse cases and security gaps, each with its evidence; crosses each new thing with what already exists, and lists what is left out and the smaller combinations to confirm in one answer; asks only the questions that need a person. Advice only. |
| 3 | Decide | Product owner, test owner | The product owner confirms or corrects the acceptance criteria and answers each blocking question about business behaviour; the test owner accepts or edits the risks and their ratings in [RISK_REGISTER.md](RISK_REGISTER.md). Each answer is a dated row in [RISK_REGISTER §4](RISK_REGISTER.md#4-open-questions), and confirmed behaviour is a scenario in [BUSINESS_FLOWS §3](BUSINESS_FLOWS.md#3-flows). **Implementation does not start while a criterion is unconfirmed or a blocking question is open**; nobody assumes an answer. Answers given earlier may need a short check before the work starts ([Re-checking earlier decisions](#re-checking-earlier-decisions)). |
| 4 | Design tests | `qa-test-designer` | Picks the lowest level that can prove each risk (unit, API or E2E) and says why, states in one plain sentence what each test proves and which risk and scenario it traces to, and drafts test cases, Gherkin and code as text for the developer. **The product owner reads each new or substantially changed Gherkin scenario and accepts its wording before its step code is written**; unit, component and API tests do not need this ([TEST_STRATEGY §9](TEST_STRATEGY.md#9-end-to-end-approach)). **A case the design finds undecided goes back to step 3 before any code that depends on it is written**; smaller questions go together, each with a recommendation, so the person can confirm them in one answer. |
| 5 | Implement | Developer | Writes the code and the tests, each tagged `[Trait("Risk", "R-xxx")]`, following [Making a change](#making-a-change). `scripts/verify.sh` runs the CI gates locally; branch smoke checks run on every push. |
| 6 | Review | `qa-reviewer` | Looks for removed, skipped or weakened tests, missing risk tags and auth changes without security tests, and checks the other agents' output. Reports a plain summary, required fixes apart from optional suggestions, the decisions left to a person and the exact commands it ran. Advice only. The [PR template](../../.github/pull_request_template.md) asks for the plain summary, the accepted behaviour, the evidence, the exact validation results and what is still open. |
| 7 | Pull request gates | CI | Every gate in [QUALITY_GATES.md §1](QUALITY_GATES.md#1-gates) (the list is kept there only): build, lint and audits, unit, component and API tests, risk coverage, skips, secrets, E2E, mutation of the changed lines, static analysis. |
| 8 | Merge | Code owner | Reviews the change, for a user-facing function also the pictures and findings from trying it ([The implementer](#the-implementer), rule 8), and merges it once every required check is green and the template is answered (G8; which checks GitHub requires is in [QUALITY_GATES §1](QUALITY_GATES.md#1-gates), *Enforcement on GitHub*). |
| 9 | Covered | Test owner | Sets the risk to `Covered` when a passing test proves it; from then on G4 fails if that test disappears. The implementer asks for it in the pull request that solves the risk, whatever its rating ([The implementer](#the-implementer), rule 7). |
| 10 | Monitor | CI | Nightly mutation testing of whole files (score at least 90 %), repeated runs that find flaky tests, nightly E2E, weekly CodeQL; Dependabot proposes updates weekly. |

A failure in step 7 or 10 starts the loop again at step 2. The reviewer also validates the analyst's and the test
designer's output, so no agent checks its own work, and no CI gate calls an AI agent.

**A claim the reviewer finds wrong or unsupported goes back to the agent that wrote it.** That agent corrects it, adds
the evidence or labels it an *Assumption*, and `qa-reviewer` checks that claim again, not the whole output. Until then
no test design or code relies on it. When the two still disagree, or the answer is a decision about behaviour, risk or
process, it goes to a person as a Question (step 3).

### Re-checking earlier decisions

Decided by the test owner on 2026-12-24. Before work starts on a package (a part of the work planned as one unit)
whose questions were answered earlier, `qa-analyst` checks what has changed since and whether the decisions still
hold. It is a short check, not a new analysis.

- **When:** the answers are from an earlier day, something merged since touches the package or what its decisions
  rest on, or an answer differs from what was recommended.
- **Not needed:** the work starts right after the answers and every answer follows the recommendation, because the
  analysis already worked out what each option brings.
- **What the implementer passes on:** the package, its `Q-xxx` decisions with their dates, the earlier analysis if
  it is still available, and the list of changes merged since (`git log` and the diff of the files concerned),
  because the agent cannot run git.
- **Nothing new:** the work starts, and the person is not asked anything. The pull request says that the check ran.
- **Something new:** only that goes to the person: a Question with options and a recommendation, or a plain note
  when only the size of the work changed. A blocking question stops the work as in step 3. The answer is a new dated
  row in [RISK_REGISTER §4](RISK_REGISTER.md#4-open-questions), and a row it replaces is marked with the new one. An
  earlier decision holds until the person changes it.

### Making a change

Step 5 follows these rules, whether a person or an AI session makes the change. This is the only place they are
written; other files link here.

1. **Read before editing.** Inspect the code the change touches, its API contract (`contracts/openapi.json`,
   [API_ENDPOINTS](../API_ENDPOINTS.md)), the confirmed scenarios and answered questions it depends on, and the
   decisions already recorded ([ARCHITECTURE §11](../../ARCHITECTURE.md#11-decision-log)).
2. **Ask, do not guess.** When the expected behaviour, or the order in which validations apply, is not decided, it
   is a Question for a person ([The implementer](#the-implementer), rule 3), and the change waits for the answer.
3. **The smallest complete change.** Change only what the request needs, but all of it: the tests, documents, API
   contract and database migrations it directly requires go in the same pull request. Existing behaviour stays as it
   is unless the request changes it; a deliberate change to what a caller, a client or a stored record sees is named
   in the pull request with its compatibility impact.
4. **One home for each fact, updated in place.** Before adding to a document, search the document that owns the
   topic ([Documents](#documents), [Identifiers](#identifiers)) and update its existing entry when there is one,
   rather than adding a second. A decision is written only in its designated document — a person's answer in
   [RISK_REGISTER §4](RISK_REGISTER.md#4-open-questions), confirmed behaviour in
   [BUSINESS_FLOWS §3](BUSINESS_FLOWS.md#3-flows), an architecture decision in ARCHITECTURE §11, a gate in
   [QUALITY_GATES §1](QUALITY_GATES.md#1-gates) — and linked, never copied, everywhere else.
5. **How it is checked.** The *Documentation* section of the [PR template](../../.github/pull_request_template.md)
   names each document the pull request changes, with its section and whether the entry is existing or new, or
   says "Not applicable" with the reason. `Pull request template (G8)` fails when that is missing, when a file named
   is not changed, or when a changed document is not named. `scripts/check_ids.py` (G4 e) fails when an ID is defined
   twice or a reference does not resolve. Neither can see the same rule written twice in different words: the
   reviewer checks that (step 6, G8).

## Reference

The sections below are reference: open one when your task needs it.

## Identifiers

Every item in these documents has an ID. An ID is **defined once**, as a row or a heading in the document
that owns it; everywhere else it is only referenced. When you meet an ID, open the document in the second
column. Its state (rating, status, answer) lives in that row only, and is changed in the same pull request
that changes it.

| ID, example | What it is | Defined in | Who raises it | Who decides | States |
|---|---|---|---|---|---|
| **F**-02, scenario F-02.6 | A business flow: what a real user does and the expected result. This is the requirement a test checks. | [BUSINESS_FLOWS §3](BUSINESS_FLOWS.md#3-flows) | Product owner, test owner | Product owner | A scenario is expected behaviour, or **Gap**: not handled yet, pointing to its risk |
| **R**-069 | A risk: something that *could* go wrong, rated Impact × Likelihood. | [RISK_REGISTER §2](RISK_REGISTER.md#2-risks); a web risk is first proposed in [UI_TEST_DESIGN §4](UI_TEST_DESIGN.md#4-proposed-risks) | Anyone; agents propose | Test owner: rating and status | `Proposed` → `Accepted` → `Covered` → `Closed`, or accepted for now in [§5](RISK_REGISTER.md#5-accepted-risks) |
| **A**-006 | An assumption: treated as true without proof, with an owner and a date to re-check. | [RISK_REGISTER §3](RISK_REGISTER.md#3-assumptions) | Anyone | Test owner | Open, Verified, Closed |
| **Q**-017 | A question no code or document answers. Its answer decides the expected result of a test. | [RISK_REGISTER §4](RISK_REGISTER.md#4-open-questions) | Anyone | A person: the product owner for business behaviour, the test owner for risk and process; never an agent or the implementer | Open, or the answer with its date |
| **Q**-a … Q-l | A question raised while designing the web tests. One that went to the test owner got a Q-0nn row, which names its letter (Q-012 is Q-i). | [UI_TEST_DESIGN §7](UI_TEST_DESIGN.md#7-gaps-and-missing-requirements) | Test designer | As Q-0nn | Question (open), Answered |
| **D**-2 | A defect in the web frontend: something that *is* wrong now, with evidence. | [UI_TEST_DESIGN §3](UI_TEST_DESIGN.md#3-defects-found-while-designing) | Whoever finds it | Fixed in code; the risk it proves is decided as R | Fact (open), Fact, fixed |
| **UI**-HP-05 | A web test case. The middle part is its category: HP happy path, NEG negative, BND boundary, ST state, CON concurrency, DI data integrity, A11Y accessibility, RSP responsive, REL reliability, SEC security. | [UI_TEST_DESIGN §6](UI_TEST_DESIGN.md#6-test-catalogue) | Test designer | Test owner accepts it | Design, or implemented (listed at the top of UI_TEST_DESIGN) |
| **G**9 | A quality gate: a check every pull request must pass. | [QUALITY_GATES §1](QUALITY_GATES.md#1-gates) | – | A person: what is required in the repository settings | – |
| **C**-2 | A step of the architecture refactor, cited in a risk's "Fixed in". | Its commit message (`git log --grep "(C-2)"`) | – | – | – |

**One prefix, two series.** [ARCHITECTURE §11](../../ARCHITECTURE.md#11-decision-log) numbers its *decisions*
with D as well: ARCHITECTURE D-2 is "Keycloak owns identities", UI_TEST_DESIGN D-2 is a lost email. The rule:
inside ARCHITECTURE.md a D-number is one of its decisions; everywhere else a bare D-number is a web defect, and
a decision is written with the word right before it, `ARCHITECTURE D-9`. Gate G4 (e) checks it.

**Labels on statements.** Every finding is a *Fact* (with a citation someone else can open), an *Assumption*
(says what would prove it) or a *Question* (for a person). The rules are in
[evidence-rules](../../.claude/skills/evidence-rules/SKILL.md).

**Columns that recur.**

| Column | Meaning | Defined in |
|---|---|---|
| I, L, Severity | Impact and Likelihood (1–4); Severity = I × L: Low 1–3, Medium 4–6, High 8–9, Critical 12–16 | [RISK_REGISTER §1](RISK_REGISTER.md#1-risk-model) |
| STRIDE | Threat category: Spoofing, Tampering, Repudiation, Information disclosure, Denial of service, Elevation of privilege | [RISK_REGISTER §1](RISK_REGISTER.md#1-risk-model) |
| Level, Lvl | The lowest test level that can prove it: Unit, API, Component (Comp), E2E | [TEST_STRATEGY §2](TEST_STRATEGY.md#2-test-levels) |
| Sev | In the web test catalogue: the proposed severity of the risk the test proves | [UI_TEST_DESIGN §6](UI_TEST_DESIGN.md#6-test-catalogue) |
| Auto | Automation order: P1 first, then P2, then P3 | [UI_TEST_DESIGN §6](UI_TEST_DESIGN.md#6-test-catalogue) |

### How the IDs link

```
 Q  answers ──┐                         A  is assumed about it
              ▼                         ▼
 F  flow  ──► R  risk  ──► test  ──► G  gate
 what must    what could   names R     runs the test and checks the link
 happen       go wrong     and F
                ▲
 D  proves it ──┘
```

A test names its risk with `[Trait("Risk", "R-xxx")]` (`@R-xxx` in a frontend test title) and its flow
scenario with `[Trait("Scenario", "F-xx.y")]` (`@F-xx.y` in Gherkin). Gate G4 checks the right half of the
chain: every `Covered` risk keeps a test at its level, and every `Risk` trait names a risk that exists. G4 (e)
checks the IDs themselves: each is defined once in the section this legend names, and every ID mentioned in the
documents, agent and skill files and tests, scenario traits included, is defined
([QUALITY_GATES §1](QUALITY_GATES.md#1-gates)).

**Example.** The API let a doctor register patients, but flow F-02 says a nurse or an administrator does.
That contradiction became question **Q-017**; the test owner answered "follow F-02". The answer became risk
**R-069**, rated Critical (12). The fix was proven by `PatientWriteAccessTests`, which carries
`[Trait("Risk", "R-069")]` and `[Trait("Scenario", "F-02.6")]`, and G4 keeps that link from breaking.

## AI rules

1. **Agents do not change anything.** They read code and documents. They never edit files, commit, push, approve a
   pull request, change a risk rating or run in CI. One exception, decided by the test owner on 2026-11-27:
   `qa-reviewer` may run commands to check a claim, and only these: the .NET test projects (`dotnet test`, also
   for one class or test), the component tests, the gate scripts with `-I` and their unit tests, and the hook's own
   tests. A hook denies every other Bash command, and has limits of its own:
   [How these limits are enforced](#how-these-limits-are-enforced).
2. **People decide.** A person accepts every risk rating, every test and every merge. Code owners review and merge
   pull requests ([.github/CODEOWNERS](../../.github/CODEOWNERS)).
3. **Agent output is a proposal.** Every statement is labelled *Fact* (with a citation), *Assumption* or
   *Question*. Uncited statements are not used.
4. **Agents never weaken a test.** They never propose retries, skips, longer timeouts, broader assertions
   or deleting a failing test as a fix.
5. **No secrets or real patient data** are given to an agent. Test data is synthetic. This is enforced, not
   only asked for: a session cannot read the local `.env` and key files with the Read tool, and a hook denies a shell
   command that names one. What the hook cannot catch: [How these limits are enforced](#how-these-limits-are-enforced).
6. **The implementer is governed too.** The rules above cover the three agents. The session that
   changes code — a person, or an AI coding session such as Claude Code — follows
   [The implementer](#the-implementer) below.

## The implementer

The implementer is whoever turns a design into a change: a person, or an AI coding session working for a
person. It is the one role that writes, so its limits are explicit.

| The implementer may | Only a person may |
|---|---|
| Edit code, tests and documents on a feature branch | Answer a **Question** (business rule, expected result, status code) |
| Run builds, tests and the gate scripts locally | Set a risk's rating or status in RISK_REGISTER (`Accepted`, `Covered`, `Closed`) |
| Run the agents and pass their output on | Confirm the PR template answers — above all "tests removed, skipped or loosened?" |
| Commit on the feature branch and push it (an AI session asks first) | Merge into `master` |
| Draft the PR description and the PR template answers | Change repository, GitHub or Keycloak settings |

Rules for an AI implementer:

1. **Hand-offs are verbatim.** Agent output, diffs and test output are passed to the next agent whole,
   never summarized (a diff as a file the reviewer reads). In the first full run of the workflow (R-053,
   2026-11-15/16) a summary in between produced a false format failure.
2. **One step at a time.** No implementation while a design is still being validated; no change review
   until the diff is final, because a reviewer reading code that changes under it reports noise. Docs are updated
   after the change review, because the reviewer reads the register. Each agent reads its own definition first
   (`.claude/agents/<name>.md`), so the brief stays short and the rules are the ones in the repo.
3. **Decisions are asked, not made.** Every Question goes to the person in business language, with the
   options and their consequences. A recommendation is allowed, but it is labelled as one, and the person's
   answer is recorded in RISK_REGISTER §4 with the date.
4. **Results are reported as they are.** Failing tests, skipped steps and anything not verified are stated
   in the PR; a test is never weakened to make it pass (AI rule 4 applies to the implementer too). The proof that the
   tests catch a mistake is written in plain words, with the raw output collapsed below it
   ([QUALITY_GATES §2](QUALITY_GATES.md#2-pull-request-checklist), *Red evidence*).
5. **Work is visible.** The PR says which agents ran and what they found.
6. **Limits are enforced where possible.** [.claude/settings.json](../../.claude/settings.json) denies
   force pushes, direct pushes to `master` and `git reset --hard`, and asks the person before every commit,
   push, merge and rebase, in the Bash and the PowerShell tool alike.
   What these rules cannot stop: [How these limits are enforced](#how-these-limits-are-enforced).
7. **The status is asked at once.** Decided by the test owner on 2026-12-24, because solved Medium and Low risks had
   stayed `Proposed` and no gate reports that. When a pull request adds the control or the last missing test of a risk,
   whatever its rating, the implementer asks the test owner in that pull request, before it is merged, whether the risk
   becomes `Covered`, `Closed` or accepted in §5 of the register, with the red evidence and a recommendation. The
   answer is written in the risk's row in the same pull request. When only part of the risk is solved, the row's
   Evidence cell says what is still open, and nothing is asked.
8. **A new or changed user-facing function is tried before the merge.** Decided on 2026-12-29. An AI session goes
   through one to three situations in a real browser, as the user would, choosing what tests rarely catch: an unclear
   text, a confusing step, a user who cannot reach the goal. It gives the person who merges the pictures and short
   findings, and that person judges them. Trying it proves nothing and replaces no test. It does not apply to tests,
   documents or a change the user cannot see.

## How these limits are enforced

Details of three rules above; open this when a command is refused or you change a hook.

**The commands of `qa-reviewer` (AI rule 1).** A hook in its frontmatter denies every other Bash command
(`.claude/hooks/restrict-agent-bash.mjs`, list in `.claude/hooks/agent-bash-policy.mjs`, tests in
`.claude/hooks/restrict-agent-bash.test.mjs`).

- **What it does not change:** the allowed commands still pass through the session's own permission rules.
  That is a prompt, unless an allow rule or the permission mode skips it. The hook never approves anything.
- **What the commands write:** they build the code (`bin/`, `obj/`, test results), but they do not change
  source files. They run the code and scripts of the branch under review, including the hook's own list.
- **When the hook does not protect:** the hook is skipped if the folder is not trusted in Claude Code, and it
  cannot block if `node` does not start. The permission rules are then the only check. In every other failure
  (unreadable input, a missing list, an error in the check) it blocks the command.

**Secret files (AI rule 5).** [.claude/settings.json](../../.claude/settings.json) denies the Read tool on the local
`.env` files and key files and the Edit tool on the two `.env` files, and a PreToolUse hook
(`.claude/hooks/deny-secret-files.mjs`, rules in `.claude/hooks/secret-files-policy.mjs`, tests in
`.claude/hooks/secret-files.test.mjs`, run in G4 f) denies any Bash or PowerShell command that names one (`cat`,
`head`, `Get-Content`, `grep`, a copy), for every Claude session in this repository (risk R-078).

- The hook blocks when it cannot check; it cannot block if `node` does not start.
- It sees file *names*: a command that reads a secret file without naming it (a recursive `grep`, `cat *`,
  `docker compose config`, which prints the resolved `.env` values) is not caught.
- A commit message or pull request text that names `.env` is refused too (use `-F <file>` or `--body-file`).

**Git commands (The implementer, rule 6).** A test in `.claude/hooks/secret-files.test.mjs` fails when a Bash rule has
no PowerShell twin. These rules match command prefixes, so they guard against mistakes, not against a session that
sets out to get around them; branch protection on GitHub is the control that holds.

## Agents and skills

| Item | File | Purpose |
|---|---|---|
| Agent `qa-analyst` | [.claude/agents/qa-analyst.md](../../.claude/agents/qa-analyst.md) | Requirements → acceptance criteria, gaps, risks, abuse cases, security gaps |
| Agent `qa-test-designer` | [.claude/agents/qa-test-designer.md](../../.claude/agents/qa-test-designer.md) | Criteria and risks → test cases at the right level, Gherkin, draft code |
| Agent `qa-reviewer` | [.claude/agents/qa-reviewer.md](../../.claude/agents/qa-reviewer.md) | Change review, failure triage, validation of other agents' output |
| Skill `risk-model` | [.claude/skills/risk-model/SKILL.md](../../.claude/skills/risk-model/SKILL.md) | How an agent applies the risk model |
| Skill `evidence-rules` | [.claude/skills/evidence-rules/SKILL.md](../../.claude/skills/evidence-rules/SKILL.md) | How every agent cites evidence and formats its output |

Examples of use in Claude Code:

```
Use qa-analyst on POST /api/Appointment.
Use qa-test-designer for R-001 and R-004.
Use qa-reviewer on the current diff.
Use qa-reviewer to triage this failing test: <paste output>.
```

## Roles

| Role | Who | Responsibility |
|---|---|---|
| Product owner | Repository owner | Decides expected business behaviour: confirms or corrects acceptance criteria and answers the Questions about it before implementation starts. |
| Test owner | Repository owner | Accepts risk ratings, statuses and assumptions, answers the Questions about risk and process, owns this folder and the repository settings, decides on quarantine and accepted risks. |
| Author (developer) | Whoever changes code | Writes the code and the tests, including the C# test code, for the risks their change touches. |
| Implementer | A person, or an AI coding session working for one | Writes the change within the limits in [The implementer](#the-implementer). An AI implementer is never the author of record: the person it works for is, and that person confirms the PR template. |
| Code owner | Listed in CODEOWNERS | Reviews and merges pull requests. Cannot be an agent. |

One person may hold several roles; today the repository owner holds all of them. The agents (`qa-analyst`,
`qa-test-designer`, `qa-reviewer`) and CI only propose, explain and check: none of them confirms behaviour, rates
a risk, sets a status or merges.
