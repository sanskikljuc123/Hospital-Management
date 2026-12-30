# Working in this repository

This file is loaded by every Claude Code session here. It only points at the rules; it does not copy them.

- **You are the implementer.** Follow [docs/testing/README.md → The implementer](docs/testing/README.md#the-implementer):
  what you may do, what only a person decides (Questions, risk ratings and statuses, merges, repository settings),
  verbatim hand-offs, one step at a time, results reported as they are.
- **The workflow** for a new feature, endpoint or fix is the ten steps in
  [docs/testing/README.md → How the work flows](docs/testing/README.md#how-the-work-flows): `qe-analyst` →
  product owner and test owner decide → `qe-test-designer` → implement → `qe-reviewer` → CI gates → merge. No
  implementation while an acceptance criterion is unconfirmed or a blocking question is open.
- **Making a change** (read first, ask rather than guess, smallest complete change, update the owning document in
  place): [docs/testing/README.md → Making a change](docs/testing/README.md#making-a-change).
- **The gates** are listed once, with which of them GitHub requires, in
  [docs/testing/QUALITY_GATES.md §1](docs/testing/QUALITY_GATES.md#1-gates). Run `scripts/verify.sh` (or
  `scripts/verify.ps1`) before pushing; a changed line in any of the nine G9 areas
  ([TEST_STRATEGY §11](docs/testing/TEST_STRATEGY.md#mutation-testing-of-changed-code-g9): services, `backend/api/Auth/`,
  `frontend-web/src/`, controllers and `Program.cs`, their `[Authorize]` attributes, `backend/api/Infrastructure/`, row locks in
  `backend/Data/`, validation attributes of DTOs) needs a test that would fail if the line broke.
- **Look for what is missing, and show what was not checked:** the three questions at the top of
  [evidence-rules](.claude/skills/evidence-rules/SKILL.md#evidence-rules) apply to your analyses, tests and pull requests too.
- **Never weaken a test** to make it pass: no skips without `Known gap R-xxx` or `#issue`, no retries, no broader
  assertions (AI rule 4).
- **Assertion rules:** every new or changed test follows the 21 mandatory rules in
  [docs/testing/TEST_STRATEGY.md §4 → Assertion rules](docs/testing/TEST_STRATEGY.md#assertion-rules); an exception
  needs an `// Assertion rule N exception: <reason>` comment.
- **Branches:** work on a feature branch from `origin/master`, never on `master`; a person merges.
