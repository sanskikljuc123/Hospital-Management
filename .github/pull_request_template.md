## What and why

<!-- One or two sentences a person who does not read code can follow: what changes for the users, and why. -->
- **In plain language**:

## Risks and tests (docs/testing/QUALITY_GATES.md §2)

<!-- An item that does not apply is answered "Not applicable – <why>"; without the reason it is not an answer.
"None" answers only "Not run, and why", "Decisions still needed from a person" and "Known limitations". -->
- **Risks this change touches** (IDs from docs/testing/RISK_REGISTER.md):
- **Accepted behaviour** (risk and flow IDs):
  <!-- What the product owner confirmed before implementation: F-xx.y scenarios and dated Q-0nn answers
  (README, How the work flows, step 3). "Not applicable – <why>" when no behaviour changes. -->
- **Flow scenarios** (IDs from docs/testing/BUSINESS_FLOWS.md):
- **Tests that prove them** (names):
- **Tests removed, skipped or loosened?** No / Yes — why:
- **Assertion rules** (TEST_STRATEGY §4): the new and changed tests follow them — exceptions, each with its
  `// Assertion rule N exception` comment, and why:
- **Red evidence per test** (rule 21, TEST_STRATEGY §4):
  <!-- Plain words first, raw output last (QUALITY_GATES §2, Red evidence). Copy this form out of the comment:

  **Do the tests catch a mistake?** Yes: we broke the code on purpose, and the tests failed each time.

  | What we broke | What would go wrong | Did a test fail? |
  |---|---|---|
  | Accepted a missing report | A failed check would look like a pass | Yes, 1 of 11 |

  After restoring the code, all tests pass.

  <details><summary>Raw output</summary>

  Row 1, `name of the test that failed`:

  ```
  the failure message as printed, or a GitHub Actions run link instead of this block
  ```

  </details>

  One row per break: the control the test names or, for a fixed bug, the code before the fix. Every new or changed test
  belongs to a row. Break it by hand and restore it; nothing is stored. The nightly job "Tests that caught no mutant" keeps checking the unit tests. For a
  refusal, the reason it asserts (detail, field or empty body) and what shows that nothing changed. "Not applicable –
  <why>" when no test changes. -->
- **New or changed lines without a test that fails when they break?** No / Yes — which (G9 checks the nine areas of
  TEST_STRATEGY §11: services, `backend/api/Auth/`, `frontend-web/src`, controllers and `Program.cs`, `[Authorize]` attributes, `backend/api/Infrastructure/`,
  row locks in `backend/Data/`, DTO validation attributes; a `Stryker disable` or `eslint-disable` needs its reason here):
- **Known gaps closed?** (removed `Skip = "Known gap R-xxx"`): No / Yes — which:
- **Risk set to `Covered`?** No / Yes — **red evidence** for each: link to a CI run (or pasted output) where its
  test failed on the old or deliberately broken code, then passed with the change. No red evidence, no `Covered`.
  <!-- A risk of any rating that this change solves: ask the test owner for its status before the merge (README, The
  implementer, rule 7). -->

## Validation

<!-- Results as they are: the exact commands and what they printed (a summary line such as "212 passed, 0 failed"),
or a link to the GitHub Actions run. A check that was skipped or not run is never written as passed. -->
- **Commands run, with their results**:
- **Not run, and why**:

## Open decisions and known limitations

<!-- What a person still has to decide (who: product owner or test owner, and the options), and what this change
knowingly does not cover. "None" when there is nothing. -->
- **Decisions still needed from a person**:
- **Known limitations**:

## Security

- [ ] Touches `[Authorize]`, `backend/api/Auth/`, ownership checks or token validation → which security tests changed:
- [ ] New or changed endpoint → row added in `AuthorizationMatrix.cs` and SECURITY_TESTING §2
- [ ] Leakage checklist (BUSINESS_FLOWS §5) applied to changed responses, errors and logs
- [ ] No secrets, no real personal data (synthetic data rules, BUSINESS_FLOWS §4)
- [ ] No new CodeQL alert of severity high or above (G10), or each one explained here

## Documentation

<!-- README, How the work flows, Making a change: search the document that owns the topic and update its existing
entry in place; a decision goes only to its designated document. Name each document the pull request changes, with
its section and whether the entry is existing or new, e.g. "docs/testing/RISK_REGISTER.md §2, R-049 (existing entry
updated)", or "Not applicable – <why>" when it changes none. The check compares the files named with the files changed.
check_ids.py (G4) catches an ID defined twice; the same rule written twice in other words is for the reviewer. -->
- **Documents updated** (file, section, existing entry or new):
