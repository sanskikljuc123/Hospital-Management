# UI Test Design — `frontend-web`

A risk-based design for testing the web frontend: what can go wrong for a user, which test would catch it,
at which level, and what is still unknown. It follows [TEST_STRATEGY.md](TEST_STRATEGY.md) and the
evidence rules (every statement is a **Fact**, an **Assumption** or a **Question**). Implemented so far:
UI-HP-04, UI-HP-05, UI-HP-06 and UI-BND-07 in `CatalogueEditing.feature`, UI-NEG-04, UI-NEG-06 and UI-SEC-03 in
`CatalogueRoleActions.feature`, UI-NEG-02 and UI-NEG-03 in `CatalogueRefusals.feature` (2026-12-24, Q-m), UI-ST-05 and
the sign-in half of UI-ST-06 in `SessionExpiry.feature` (2026-12-31); as component tests (§5) UI-DI-02,
UI-BND-07, part of UI-NEG-01 and the component halves of UI-NEG-02, UI-NEG-03, UI-DI-03, UI-NEG-09 and UI-REL-01
(`catalogueErrors.test.tsx`); the rest is design. Every rating is a
**proposal** for the test owner ([RISK_REGISTER.md](RISK_REGISTER.md) §1).

Written 2026-11-23 from the code at `frontend-web/src/` and a replay of the frontend's own requests against a
running stack (Aspire, sample users, synthetic data); refreshed 2026-11-24 at commit ea2e6f0. Later fixes are dated
in their rows.

## 1. Task

Design UI tests for the Doctors, Patients and Services pages, sign-in, navigation and session of
`frontend-web`, so that defects, edge cases and regressions are found before they reach `master`. The tests
must cover happy paths and negative, boundary, state, concurrency, data-integrity, accessibility,
responsive, reliability and security cases.

## 2. Sources read

`frontend-web/src/` and `index.html`; the patient, doctor and service services and DTOs; `e2e/HospitalManagement.E2E/`;
the testing documents and `docs/API_ENDPOINTS.md`; a live run of every role through Keycloak (28 endpoints per role)
and the probes in §3.

## 3. Defects found while designing

How each defect was found or confirmed is in its Evidence column. In short: D-1 to D-5 by sending the
frontend's exact requests to the API as `admin.user` and then in a real browser; D-7, D-11 and D-12 by
requests to the API; D-13 by ESLint; D-17 by a Playwright trace; D-8, D-18 and D-20 to D-22 by a component
probe; the rest by reading the code. Each open defect has a test in §6 that fails while it is open, except
D-10, whose expected behaviour waits for Q-h. D-13 is fixed and tested in `PatientDetails.test.tsx`, outside §6.

**D-1 to D-5 were fixed on 2026-11-23** and are proven by the E2E scenarios in `CatalogueEditing.feature` (R-059,
R-060), run in the time zones Europe/Sarajevo and America/New_York. Red evidence: with the frontend fix reverted, all
five scenarios failed, each on the defect it targets; with the fix, three full runs in a row passed.

| # | Label | Defect | Evidence |
|---|---|---|---|
| D-1 | Fact, fixed | **Editing a doctor never worked**: the frontend sent `PATCH`, the API has only `PUT` (405, nothing shown) | `doctorSlice.ts:70` |
| D-2 | Fact, fixed | **Editing a patient erased their email**: no email field, the table row passed to Edit lacked it, and `PUT` replaces every field | `PatientForm.tsx:53`, `Patients.tsx:27`, `PatientServiceImp.cs:75` |
| D-3 | Fact, fixed | **Editing a service erased its department** (same two causes); the department picker since 2026-12-08 (Q-116) | `ServiceForm.tsx:20`, `:43`, `Services.tsx:26`, `ServiceServiceImp.cs:52` |
| D-4 | Fact, fixed | With `PUT`, **editing a doctor would have erased birthday and department** (hidden or missing fields); the department picker since 2026-12-08 (Q-116) | `DoctorForm.tsx:34`, `:72`, `:91`; `Doctors.tsx:27`; `DoctorServiceImp.cs:89, 91` |
| D-5 | Fact, fixed | **A doctor's birthday could be saved one day early**: the picker sent local midnight as UTC and the API keeps the UTC date. Now the form sends `YYYY-MM-DD` | `DoctorForm.tsx:24`, `:29` |
| D-6 | Fact, fixed | **No failed request was ever shown to the user**: 400, 403, 405, 409, 500 and network errors looked like "nothing happened". Fixed 2026-11-23: the API's message is shown, the drawer stays open, a refused delete keeps its row (R-062, `catalogueErrors.test.tsx`) | `doctorSlice.ts:141`, `patientSlice.ts:151`, `serviceSlice.ts:170`; `Doctor.tsx:71-82` |
| D-7 | Fact, fixed | **Every role saw every action**. Fixed 2026-12-07: each catalogue page shows only the actions of the token's roles, from `access.ts`, which `accessMatrix.test.ts` compares with SECURITY_TESTING §2 (Q-022); a patient on `/patient` gets an explanation (Q-051) | `access.ts`, `Doctors.tsx`, `Patients.tsx`, `Services.tsx`, `PrivateRoutes.tsx` |
| D-8 | Fact, fixed | Doctor details showed the **first name as the last name** (fixed 2026-12-08, Q-121) | `DoctorDetails.tsx:21`, `DoctorDetails.test.tsx` |
| D-9 | Fact | The last-name column of the doctors table is titled "Phone Last name" | `Doctors.tsx:46` |
| D-10 | Fact | The **search boxes do nothing** (they only log to the console) | `Doctors.tsx:19` |
| D-11 | Fact, fixed | A phone number with 10 or more digits could not be saved (an `int`). Fixed 2026-12-07 with R-044 (Q-094): E.164 text (Q-016), checked by form, API and database (UI-BND-04) | `PhoneNumber.cs`, `PatientForm.tsx` |
| D-12 | Fact, fixed | Form rules and API rules disagreed (no length limits, a description the API does not require). Fixed 2026-12-09 (RISK_REGISTER Q-137); UI-BND-01, UI-BND-02, UI-BND-10 | `DoctorForm.tsx`, `ServiceForm.tsx`, `DoctorForm.test.tsx`, `ServiceForm.test.tsx` |
| D-13 | Fact | Patient details called React hooks inside an `if` and wrote into the `patient` prop, so the drawer could show the service of the patient opened before. Fixed on 2026-11-24 (R-063); ESLint now fails the build on this class of defect | `PatientDetails.tsx:9-18`, `PatientDetails.test.tsx` |
| D-14 | Fact | An unknown URL shows an empty page instead of "not found" | `PrivateRoutes.tsx:36-42` (no catch-all route) |
| D-15 | Fact | API calls have no timeout: a request that never answers leaves the page loading forever | `AxiosConfig.ts:4-6` |
| D-16 | Fact | The browser tab title is misspelled: "Hopital managment" | `index.html:8` |
| D-17 | Fact | **Typing a service name in the service selects finds nothing** ("No data"): antd filters options on their value, which is the numeric id, not the shown name. Found while writing the E2E scenarios. *Assumption:* the patient form's single select (`PatientForm.tsx:67`, no `showSearch`) cannot be typed into at all, a different problem; *would be proven by* a component test typing into its "Select Service" | Playwright trace of the first run of `CatalogueEditing.feature`; `DoctorForm.tsx:83` (`<Select mode='multiple'>` without `optionFilterProp`) |
| D-18 | Fact, fixed | **A doctor with services 1 and 2 showed "12" in the Service ID column**, the same as a doctor with service 12: the array is rendered without a separator. The column showed ids, not names. Fixed 2026-12-16 (RISK_REGISTER Q-150, Q-153 … Q-156): a "Services" column and drawer line with the names, sorted and comma-separated | `serviceLabel.ts`, `doctors.test.tsx`, `DoctorDetails.test.tsx`; probe: `serviceIds: [1, 2]` → row text `"7AB1980-01-02Probe St12"` |
| D-19 | Fact, partly fixed | The Patients table showed the service **id**, although the API sends `serviceName` (fixed 2026-12-16, Q-153 … Q-155: the table and the drawer show the name); patient details show neither phone nor email, so the email that D-2 protects can only be seen by opening Edit. The delete confirmation ("Sure to delete?") does not name the record. Found by reading the code (tests: UI-HP-08, UI-DI-07) | `Patients.tsx:50-54`, `Patient.ts:9`, `PatientDto` in `PatientCreationDto.cs:25`; `PatientDetails.tsx:22-27`; `Patients.tsx:73` |
| D-20 | Fact, no longer applies | Clearing a patient's email did not remove it. Since 2026-12-01 the email is required (RISK_REGISTER Q-053), so clearing is refused at the field (UI-NEG-11); R-066 is closed (Q-057) | `PatientForm.tsx`, `PatientCreationDto.cs` |
| D-21 | Fact (form) / Assumption (requests) | **A double click on Create submits the form twice.** Submit buttons have no `loading` or `disabled` state, the page handlers have no guard, and since the D-6 fix the drawer stays open until the API answers, so the window for a second click is the whole request. *Assumption:* this sends two `POST`s and creates two records (R-049); *would be proven by* UI-CON-01. Fixed for the patient form (2026-12-01) and the service form (2026-12-29, Q-214); the doctor form locks its button too since 2026-12-15 (`DoctorForm.tsx`), without a double-click test, and the API refuses a second save (409) | probe on the service form only: `dblClick` on "Create Service" → `onSubmit` called 2 times; `DoctorForm.tsx:92`, `PatientForm.tsx:76`, `ServiceForm.tsx:48`; `Service.tsx:71-82`, `Patient.tsx:71-82` |
| D-22 | Fact, fixed | Whitespace-only text passed the forms. Fixed 2026-12-09 (Q-137): names have `whitespace: true`, a spaces-only address or description is sent as `null` (R-106); UI-BND-06 | `DoctorForm.tsx`, `ServiceForm.tsx`, `optionalText.ts` |
| D-23 | Fact, fixed 2026-12-25 (R-064) | **A list that fails to load reads as empty once the toast is gone**: status `failed` was not rendered; the page kept "Total Doctors number : 0" and an empty table, with no retry button (leaving the page and coming back loads it again). Found by reading the code. Errors and confirmations are only toasts (antd `message`) that disappear by themselves and are not tied to a field | `Doctors.tsx:95`, `:117` (only `loading` is used); `Doctor.tsx:29`, `:80`; `apiError.ts:18-20` joins field errors into one sentence; **fixed:** the Doctors, Services and Patients pages (active and archived) show the reason in the page with "Try again" instead of the table and the count (`Doctors.tsx`, `Services.tsx`, `Patients.tsx`; the list's reason is kept apart from saves in `doctorSlice.ts`, `serviceSlice.ts`, `patientSlice.ts`) |

## 4. Proposed risks

The risks this design found are now rows of [RISK_REGISTER §2.3](RISK_REGISTER.md#23-web-frontend), which owns their
ratings and status: R-059 (D-2 … D-4), R-060 (D-5), R-062 (D-6), R-064 (D-23), R-065 (D-8, D-18, D-19), R-066 (D-20,
closed), R-067 (D-7); and the existing R-023, R-044 (D-11) and R-049 (D-21). Two proposals have no row:

| Proposal | STRIDE | I | L | Severity (proposed) | Reason | Evidence |
|---|---|---|---|---|---|---|
| A UI feature is broken for every user and nothing notices | D | 3 | 3 | High (9) | D-1 shipped with every gate green. Addressed by the component test level on every PR (Q-a) | D-1 |
| Work in a form is lost when the session ends | D | 1 | 2 | Low (2) | `getAccessToken` redirects to the login page without saving input; waits for Q-e | `keycloak.ts:30-38` |

**Abuse case (new, Critical):** As a nurse I open a patient whose email is on file, correct a typo in the
name and click "Update Patient", so that the patient's email is deleted and appointment notifications stop.
**Must result in:** the email is unchanged after the save; only the name changed.

**Abuse case (new, High, failed write):** As a doctor I click "Add a new Doctor", fill the form and submit,
so that I believe the doctor exists. **Must result in:** a visible message that I am not allowed (or no
such button at all), and no new row in the table.

## 5. Test levels and approach

Per TEST_STRATEGY §2, a check belongs at the lowest level that can prove it. When this design was first
written the frontend had no test level below E2E; the component level below was proposed then and has
existed since 2026-11-23 (`"test": "vitest run"` in `frontend-web/package.json`, Q-a):

| Level | Tool | Proves | Real dependencies | Status |
|---|---|---|---|---|
| **Component** | Vitest + React Testing Library + MSW (mocked HTTP) | A form sends the right payload; an error response is shown; a role sees the right buttons; loading and empty states | none | Exists since 2026-11-23 (Q-a answered): runs on every PR (G2) and on branch pushes that change `frontend-web/` |
| **E2E** (exists) | Reqnroll + Playwright for .NET, `e2e/HospitalManagement.E2E` | A journey works through real Keycloak, API and database; data in the UI equals data in the API | Compose stack, production build | Add scenarios below |
| **E2E with fault injection** | Playwright `RouteAsync` on API calls | What the UI does when the API is slow, down or returns 500 | as E2E | New pattern; only for §6.9 |

Every row marked **Comp** in §6 runs on every pull request through this level; rows marked E2E run under G7,
which does not run on every pull request.

## 6. Test catalogue

Columns: **Sev** is the proposed severity of the risk the test proves; **Lvl** is Comp (component)
or E2E; **Auto** is the automation priority (P1 first). Tests marked **fails today** reproduce a defect
from §3.

### 6.1 Happy paths — the main jobs work and are saved

Business value: the catalogue (doctors, services, patients) is the data every booking depends on.

| ID | Sev | Test | Preconditions → Steps | Expected | Failure modes detected | Lvl | Auto |
|---|---|---|---|---|---|---|---|
| UI-HP-01 | High | Admin adds a doctor with services | Admin signed in; a service the test created → Doctors → Add → fill names, address, birthday, pick the service → Create | Row appears; after reload still there; `GET /api/Doctor/{id}` has the same values and service | Empty service dropdown (redirect/CORS), wrong payload, row only in local state | E2E | P1 |
| UI-HP-02 | High | A new service is offered in the doctor and patient forms without reload | Admin → Services → Add → open Doctors → Add | New service is an option | Stale cached service list | E2E | P2 |
| UI-HP-03 | High | Nurse registers a patient (F-02.1) | Nurse signed in → Patients → Add → name, phone, service → Create | Row appears; API record equal | Payload mismatch, 400 swallowed | E2E | P1 |
| UI-HP-04 | High | Admin edits a doctor's name — fixed (D-1), tested in `CatalogueEditing.feature` | Doctor created via API → Edit → change first name → Update | Table and API show the new name; birthday, department, services unchanged | 405 on PATCH; fields erased (D-4) | E2E | P1 |
| UI-HP-05 | Critical | Staff edits a patient's name — fixed (D-2), tested in `CatalogueEditing.feature` | Patient with email created via API → Edit → change name → Update | Name changed; **email, phone, service unchanged** in the API | Silent field erasure | E2E | P1 |
| UI-HP-06 | Critical | Admin edits a service description — fixed (D-3), tested in `CatalogueEditing.feature` | Service with department created via API → Edit → change description → Update | Description changed; **department unchanged** | Silent field erasure | E2E | P1 |
| UI-HP-07 | Medium | Admin deletes an unused service | Service created via API → Delete → confirm | Row gone; reload: still gone; API 404 | Row removed only locally | E2E | P2 |
| UI-HP-08 | Medium | Details drawer shows what the API holds — **fails today (D-8, D-19)** | Doctor, patient, service created via API → View each | Every shown value equals the API value; patient details include phone and email | Wrong field bound, field missing | Comp | P1 |
| UI-HP-09 | Low | Navigation: every menu item opens its page | Signed in → click each menu item; open `/patient` directly | Right page, header title and highlighted item | Broken route, wrong title | E2E | P3 |
| UI-HP-10 | Low | Table column headers name their column — **fails today (D-9)** | Doctors, Patients, Services tables | Each header matches the field shown ("Last name", not "Phone Last name") | Copy-paste header | Comp | P3 |
| UI-HP-11 | Medium | Typing a service name in a service select finds it — **fails today (D-17)** | Doctor form and patient form → type part of an existing service name into "Select Service" | The matching service is offered and can be picked | Filter on the numeric value (doctor form, Fact); patient select not searchable (*Assumption*, D-17) | Comp | P2 |

### 6.2 Negative — wrong input and forbidden actions are refused visibly

| ID | Sev | Test | Preconditions → Steps | Expected | Failure modes detected | Lvl | Auto |
|---|---|---|---|---|---|---|---|
| UI-NEG-01 | Medium | Required fields empty | Any form → submit empty | Field messages; **no request sent** | Request sent with empty body | Comp | P2 |
| UI-NEG-02 | High | Delete a service still in use (R-019, F-15.13) — fixed (D-6); component half in `catalogueErrors.test.tsx` ("shows why a service cannot be deleted and keeps its row (409)"), E2E in `CatalogueRefusals.feature` ("Deleting a service a patient still uses shows the API's reason, and the service stays", Q-m) | Service used by a patient → Delete → confirm | Message "still used…"; row stays | 409 swallowed | Comp + E2E | P1 |
| UI-NEG-03 | High | Archive a patient who has a future `Scheduled` or `Confirmed` appointment (Q-094; a past one allows the archive, Q-m) — fixed (D-6); component half in `catalogueErrors.test.tsx` ("shows why a patient cannot be deleted and keeps the row (409)", 2026-12-02, with the doctor delete beside it); the API's 409 for it is pinned by `CatalogTests` (F-02.5); E2E in `CatalogueRefusals.feature` ("Archiving a patient with a future appointment shows the API's reason, and the patient stays active", Q-m) | Patient with a future appointment → Delete | Message; row stays | 409 swallowed | Comp + E2E | P2 |
| UI-NEG-04 | Medium | Doctor, nurse, patient cannot change doctors or services — fixed (D-7); component half in `roleVisibility.test.tsx`; the forced request is tested for a refused service save (`catalogueErrors.test.tsx`), and for a refused doctor save ("keeps the new-doctor form open when the save is refused with an empty 403", Q-m); E2E in `CatalogueRoleActions.feature` (the actions each role sees, and the forced requests of a doctor, nurse and patient with the administrator's accepted ones as control, Q-m) | Each role → Doctors and Services pages | Add/Edit/Delete not shown (Q-015); a forced request sent with the role's own browser token is refused with an empty 403 and changes nothing (F-15.12); the "not allowed" message is a component test, as the browser never sends a hidden action (Q-m) | Actions shown to wrong roles; 403 swallowed | Comp + E2E | P1 |
| UI-NEG-05 | Critical | A patient sees no other patient (R-003). **Known limitation:** the E2E signs in as Patient and Nurse only (the nurse is the positive control, Q-050); a Doctor's real Keycloak sign-in on this page is not covered E2E. Doctor is covered by the component tests (`patientListAccess.test.tsx`) and the API matrix (`AuthorizationMatrix.cs`). This is a deliberate choice, not evidence that every staff role passes E2E | A linked patient account → Patients page | No patient data in the page **or in any fetch or XHR response** (the HTML, JavaScript and CSS come from the static build and carry no patient data; RISK_REGISTER Q-093); a short explanation instead of an empty table (Q-015) | Data leak through UI; confusing empty page | Comp + E2E (Q-050) | P1 |
| UI-NEG-06 | Medium | Nurse cannot delete a patient (F-02.17) — fixed (D-7); Delete not shown in `roleVisibility.test.tsx`; the API refuses the forced request (`AuthorizationMatrixTests`); E2E in `CatalogueRoleActions.feature` ("The server refuses a nurse who archives a patient", Q-m) | Nurse → Patients | Delete not shown (Q-015); a forced request with her own browser token is refused with an empty 403; the patient stays active | Wrong role mapping in UI | Comp + E2E | P2 |
| UI-NEG-07 | Low | Unknown URL — **fails today (D-14)** | Signed in → `/does-not-exist` | "Page not found" with a link home | Blank page | Comp | P3 |
| UI-NEG-08 | Medium | Account without a hospital role (R-015) | Covered by `SignIn.feature` | "No access", token gets 403 | — | E2E | exists |
| UI-NEG-09 | High | API down when a page opens — component half **passes** (`CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount`, network rows, and `CataloguePage_TryAgainAfterAFailedList_…` in `catalogueErrors.test.tsx`, 2026-12-25); the E2E fault half is not written | API stopped / route aborted → open Doctors | Error state with "Try again" that stays; **not** "Total Doctors number : 0" | Error shown as empty data | Comp + E2E fault | P2 |
| UI-NEG-10 | Medium | Keycloak unreachable at start | Keycloak URL unreachable → open app | "Sign-in is unavailable" with Try again (`AuthGate.tsx:40-48`) | Endless spinner | E2E fault | P3 |
| UI-NEG-11 | Medium | Clear a patient's email — the email is required since RISK_REGISTER Q-053 (Q-012 superseded; rewritten by Q-057) | Patient with email created via API → Edit → clear email → Update | "Please enter the patient email" at the field; no request sent; the stored email is kept | The empty email is sent, or the form closes as if saved | Comp + E2E | P2 |
| UI-NEG-12 | Medium | A field error from the API is shown at its field | Mock 400 with `errors: { Name: [...] }` on create service | Message under "Name", form stays open | Field errors joined into one toast (`apiError.ts:19-20`) | Comp | P3 (after Q-b) |
| UI-NEG-13 | Medium | A nurse cannot change a patient's email (RISK_REGISTER Q-073, Q-078, Q-082, Q-087); component tests in `PatientForm.test.tsx`, `patientEmailAccess.test.tsx`, `access.test.ts` | Nurse → Patients → Edit | The form loads the patient as stored; the email is shown read-only and the save sends it unchanged; an Admin can edit it; on create both type it; when the load fails the reason is shown and the form stays closed | Email editable for a nurse (the save is refused with 403); a stale email from the list sent; the form opened without the stored patient | Comp | P1 (done) |
| UI-NEG-14 | Medium | A mistyped patient email is caught before it is saved (RISK_REGISTER R-092, Q-217); component tests in `PatientForm.test.tsx` | Add a new Patient, or an Admin changes the email on Edit → type two different emails → save | "The two email addresses do not match" at the second field; no request sent; the input stays; the second field takes no paste; an unchanged email is not asked for again | A mistyped email saved, or the check bypassed by copying the first field | Comp | P1 (done) |

### 6.3 Boundary — limits, empty values, special characters

| ID | Sev | Test | Preconditions → Steps | Expected | Failure modes detected | Lvl | Auto |
|---|---|---|---|---|---|---|---|
| UI-BND-01 | Medium | Service name 200 vs 201, description 1000 vs 1001 — written (`ServiceForm.test.tsx`, Q-137) | Service form | 200 and 1000 saved; 201 and 1001 refused at the field with a message | UI and API limits disagree | Comp | P2 |
| UI-BND-02 | Medium | Doctor names 100/101, address 300/301 — written (`DoctorForm.test.tsx`, Q-137) | Doctor form | Limit enforced in the form with the API's numbers | Same | Comp | P3 |
| UI-BND-03 | Medium | Patient name 100/101 (Q-095 G); email format | Patient form | Limit and email format checked in the form | Same | Comp | P3 |
| UI-BND-04 | High | Phone numbers in E.164 (Q-016) — built with R-044 (Q-094); the form checks the rule (`PatientForm.test.tsx`), the API and the database too | Patient form and API | Accepted and returned unchanged as text: `+38761123456`, `+12025550123`; 8 and 15 digits after `+` (boundaries). Refused with a message: 7 and 16 digits, no `+`, `+0…`, letters, spaces or dashes inside, `1e5`, negative, empty | Overflow, lost leading zero, number notation, too-loose or too-strict pattern | Comp + E2E | P2 (after the remodel in R-044) |
| UI-BND-05 | Medium | Unicode round trip: `Đorđe Šćepanović`, `Zoë`, Arabic, emoji | Create doctor and patient with these names | Shown and stored exactly as typed | Encoding loss | E2E | P2 |
| UI-BND-06 | Medium | Whitespace-only text `"   "` — written (`DoctorForm.test.tsx`, `ServiceForm.test.tsx`, Q-137) | Doctor and service forms | A spaces-only name is refused in the form (`whitespace: true`); a spaces-only address or description is sent as `null`; other text is sent as typed | antd `required` passes spaces | Comp | P2 |
| UI-BND-07 | High | Birthday in UTC+1, UTC−5 and on a DST change — fixed (D-5), tested in `CatalogueEditing.feature` (UTC+1, UTC−5, and a DST change: America/Sao_Paulo, 2018-11-04, a day without a local midnight, Q-m) | Playwright context with `TimezoneId` → pick 2 Jan 1980 (4 Nov 2018 in São Paulo) | API and form show the picked day in every zone | Off-by-one day | E2E | P1 |
| UI-BND-08 | Low | Empty lists | No services exist (fresh stack) | Empty-state text and working "Add" | Broken layout, wrong count | Comp | P3 |
| UI-BND-09 | Medium | 500 rows (R-037) | 500 services created via API → open page | Renders in < 2 s on CI hardware (time unconfirmed: the test writes it to its output and asserts no limit until the product owner sets one, RISK_REGISTER Q-199); scroll reaches the last row | Freeze; table with `pagination={false}` (`Doctors.tsx:121`) | E2E (`LongServiceList.feature`) | P3 |
| UI-BND-10 | Low | Doctor with no service — written (`DoctorEdit_AllServicesRemoved_SendsAnEmptyList`, Q-137) | Doctor form | Saved with no services (Q-d) | Form and API disagree | Comp | P3 |

### 6.4 State transitions — reload, navigation, session

| ID | Sev | Test | Preconditions → Steps | Expected | Failure modes detected | Lvl | Auto |
|---|---|---|---|---|---|---|---|
| UI-ST-01 | Medium | Reload keeps the user signed in | Signed in on each page → reload | Same page, data reloaded, no login prompt | Session lost, double init | E2E | P2 |
| UI-ST-02 | Low | Back and forward keep the menu in step | Doctors → Patients → Back | Menu highlights Doctors | `defaultSelectedKeys` set only once (`SideMenu.tsx:36`) — *Assumption* | E2E | P3 |
| UI-ST-03 | Low | Two tabs | Tab A adds a service; tab B already open | Behavior per Q-f (stale until reload is acceptable if documented); no crash | Crash, duplicate rows | E2E | P3 |
| UI-ST-04 | High | Signed out, Back shows no data (F-13.3) | Partly in `SignIn.feature` → extend: after sign-out press Back | Login page; no table data in the DOM | Cached data after logout | E2E | P2 |
| UI-ST-05 | High | Work past the access-token lifetime (F-13.1) | Open a service's edit form → move the browser's clock past the token's lifetime → save | Save succeeds; token refreshed silently | Expired token sent; 401 | E2E (`SessionExpiry.feature`) | P2 |
| UI-ST-06 | Low | Session ends while a form is filled (F-13.2) | Fill form → end the Keycloak session → move the browser's clock past the token's lifetime → submit | Sign-in page, nothing sent or saved, no data shown (tested); per Q-e: input kept or a warning before redirect (not tested) | Silent loss of input (`keycloak.ts:35`) | E2E (`SessionExpiry.feature`, without Q-e) | P3 |
| UI-ST-07 | Medium | Close a half-edited form and reopen | Edit → change field → close → Edit again | Original values, not the abandoned edit | Stale form state | Comp | P2 |
| UI-ST-08 | Medium | Create after Edit starts empty | Edit doctor A → close → Add | Empty form | Values from A leak into the new record | Comp | P2 |
| UI-ST-09 | Medium | Role removed in Keycloak while signed in (R-052) | Remove role via Keycloak admin → keep working | Documented behavior: access until token expiry (≤ 300 s, realm file) | Access longer than the token lifetime | E2E | P3 |

### 6.5 Concurrency — double clicks and parallel edits

| ID | Sev | Test | Preconditions → Steps | Expected | Failure modes detected | Lvl | Auto |
|---|---|---|---|---|---|---|---|
| UI-CON-01 | High | Double-click "Create Patient" (R-049) — fixed 2026-12-01 for the patient form and 2026-12-29 for the service form (Q-214; the doctor form locks its button too, untested, D-21) | Fill form → double-click submit; component: slow MSW handler + `dblClick` | Exactly one `POST` (count requests) and one patient in the API; button shows loading and is disabled while saving | Duplicate records | Comp + E2E | P1 |
| UI-CON-06 | Medium | Confirm a delete twice | Slow MSW handler → Delete → confirm → Delete again → confirm while the first is pending | One `DELETE`, or the second answered without an error toast that contradicts the success | Two requests, a 404 toast after "deleted" | Comp | P3 |
| UI-CON-02 | Medium | Two deletes in quick succession | Two unused services → delete both quickly | Both gone; table equals API | Lost update in list state | E2E | P3 |
| UI-CON-03 | Medium | Two admins edit the same service | Two contexts load the service → both save different descriptions | Per Q-f: conflict shown, or last write wins as documented | Silent overwrite (no concurrency token, ARCHITECTURE §9) | E2E | P3 |
| UI-CON-04 | Low | Leave the page before a save answers | Slow API (fault injection) → save → navigate away → return | No crash; saved record shown | Update to unmounted state | E2E fault | P3 |
| UI-CON-05 | Low | List and details share one loading flag | Open patient details while the Services list loads | Each part shows its own loading state | Shared `status` in `serviceSlice.ts` | Comp | P3 |

### 6.6 Data integrity — the UI shows what is stored

| ID | Sev | Test | Preconditions → Steps | Expected | Failure modes detected | Lvl | Auto |
|---|---|---|---|---|---|---|---|
| UI-DI-01 | High | After every create, edit and delete, the table equals the API | Each CRUD step in §6.1 → compare table rows with `GET` | Same ids and values | Local state drift | E2E | P1 (part of §6.1) |
| UI-DI-02 | Critical | **Edit forms send every field `PUT` replaces** — catches D-2, D-3, D-4 as a class. Written: `DoctorForm.test.tsx`, `PatientForm.test.tsx`, `ServiceForm.test.tsx`, `catalogueTables.test.tsx` | Render each edit form with a full record → submit unchanged | Payload contains every DTO field with the original values | Field erasure on edit | Comp | P1 |
| UI-DI-03 | Medium | A failed write leaves the row unchanged — written in `catalogueErrors.test.tsx`: 409 on delete (service, doctor, patient), a refused service update (400) and a refused service create (empty 403). Not yet: a refused doctor or patient update, and 500 | Mock 409/500 on delete and update | Row and values unchanged; message shown | Optimistic change not rolled back | Comp | P2 |
| UI-DI-06 | Medium | Multi-value cells are readable — **passes since 2026-12-16 (D-18 fixed)** | Doctor with services 1 and 2 → Doctors table | Two distinguishable services (names, not ids) | Array rendered as "12" | Comp | P2 |
| UI-DI-07 | Low | Patients table and delete confirmation name what they mean — **the service column passes since 2026-12-16; the confirmation still fails (D-19)** | Patient with a service → Patients table → Delete | Service column shows the service name; the confirmation names the patient | Ids shown instead of names; deleting the wrong row unnoticed | Comp | P3 |
| UI-DI-04 | Low | Renamed service shows its new name on patients after reload | Rename via UI → Patients | New `serviceName` | Stale denormalized name | E2E | P3 |
| UI-DI-05 | Medium | A UI change is audited with the signed-in user (R-013) | Admin edits a service in the UI → `GET /api/AuditLog` | `Service.Updated` by the signed-in admin (e.g. `amelia.hart`) | Writes outside the audited path | E2E | P3 |

### 6.7 Accessibility — keyboard, screen reader, contrast

Target standard is not defined (Q-g); WCAG 2.1 AA is assumed below. Automated scans use axe-core through the Playwright
page (the `Deque.AxeCore.Playwright` package for .NET).

| ID | Sev | Test | Preconditions → Steps | Expected | Failure modes detected | Lvl | Auto |
|---|---|---|---|---|---|---|---|
| UI-A11Y-01 | Medium | axe scan of every page and every open drawer | Signed in as admin | No `serious` or `critical` violations | Missing labels, roles, contrast | E2E | P2 |
| UI-A11Y-02 | Medium | Icon-only View, Edit, Delete buttons have names | Tables | Each button has an accessible name ("Edit Dr. …") | Fixed in part on 2026-11-23: the buttons are named View, Edit, Delete (`Doctors.tsx:72`); the name does not yet say which row | E2E | P2 |
| UI-A11Y-03 | Medium | Keyboard only: add a patient | Tab through menu → Add → fill → submit → Esc | Every step reachable; focus returns to "Add" when the drawer closes | Keyboard traps, lost focus | E2E | P2 |
| UI-A11Y-04 | Low | Delete confirmation by keyboard | Focus Delete → Enter → confirm with keyboard | Works; focus moves sensibly | Popconfirm unreachable | E2E | P3 |
| UI-A11Y-05 | Medium | Form errors are announced and linked to fields | Submit empty form | Errors have `aria-describedby` / live region | Silent errors for screen readers | Comp | P3 |
| UI-A11Y-06 | Low | Visible focus and contrast | Tab through each page | Visible focus ring everywhere; text contrast ≥ 4.5:1 | Low-contrast header and avatar colors | E2E | P3 |
| UI-A11Y-07 | Low | Headings and page title — **title fails today (D-16)** | Each page | One `h1` naming the page; tab title names page and app | `h4` page title, misspelled static title | Comp | P3 |
| UI-A11Y-08 | Medium | Errors and confirmations reach a screen reader and stay long enough to read (WCAG 2.2.1, 4.1.3) | Mock a 409 on delete | Message in a live region (`role="alert"` or `status`); not gone before it can be read, or repeated in the page | Toast removed by a timer (D-23); *Assumption*: antd `message` has no live region — the test proves or disproves it | Comp | P2 |

### 6.8 Responsive and cross-browser

TEST_STRATEGY §1 puts visual and layout testing out of scope; these are proposed only if Q-g changes that.

| ID | Sev | Test | Preconditions → Steps | Expected | Failure modes detected | Lvl | Auto |
|---|---|---|---|---|---|---|---|
| UI-RSP-01 | Low | 1280×800 and 1920×1080 | Each page and drawer | No horizontal page scroll; table and actions usable | Clipped actions column | E2E | P3 |
| UI-RSP-02 | Low | Tablet 768×1024 portrait and landscape | Open each form | Drawer wide enough to use (it is 40% wide: `DrawerComponent.tsx:8`) | Unusable narrow form | E2E | P3 |
| UI-RSP-03 | Low | 200% zoom (WCAG reflow) | Each page | Content reflows, nothing hidden | Fixed heights (`scroll={{ y: 380 }}`) | E2E | P3 |
| UI-RSP-04 | Medium | Firefox and WebKit smoke | Sign in + UI-HP-03 | Pass in all three engines | Engine-specific breakage (date picker, PKCE) | E2E | P3 |

### 6.9 Reliability — slow, failing and partial backends

All use Playwright route interception on API requests; the stack itself stays real.

| ID | Sev | Test | Preconditions → Steps | Expected | Failure modes detected | Lvl | Auto |
|---|---|---|---|---|---|---|---|
| UI-REL-01 | High | List request returns 500 — component half **passes** (the 500 rows of `CataloguePage_ListFails_…` in `catalogueErrors.test.tsx`, 2026-12-25); the E2E fault half is not written | Fault on `GET /api/Doctor` | Error state with retry; no "0 doctors" | Error shown as empty data | Comp + E2E fault | P2 |
| UI-REL-02 | Medium | Slow API (5 s) | Delay all API calls | Loading state; submit disabled; one request only | Double submit, no feedback | E2E fault | P2 |
| UI-REL-03 | High | Network drops during save | Abort `POST` | Message; form stays open with the entered values | Data lost, drawer already closed (before the D-6 fix; now `Doctor.tsx:71`) | E2E fault | P2 |
| UI-REL-04 | Medium | Request never answers — **fails today (D-15)** | Hang `GET /api/Service` | Timeout message after an agreed time | Spinner forever | E2E fault | P3 |
| UI-REL-05 | High | Services list fails while the doctor form is open — the defect class seen on 2026-11-23 | Fault on `GET /api/Service` → open Add doctor | Dropdown shows an error, submit blocked with a reason | Empty dropdown, no explanation | Comp + E2E | P1 |
| UI-REL-06 | Medium | Token refresh fails mid-session | Keycloak token endpoint aborted → save | Clear path back to sign-in; no loop | Redirect loop, silent failure | E2E fault | P3 |
| UI-REL-07 | High | Every way of starting the stack serves the API without a redirect | Compose and AppHost → `GET {VITE_API_URL}` from the browser origin | 2xx, CORS allowed, **no 3xx** | The https-profile redirect fixed in #49 | E2E smoke | P2 |

### 6.10 Security in the UI

| ID | Sev | Test | Preconditions → Steps | Expected | Failure modes detected | Lvl | Auto |
|---|---|---|---|---|---|---|---|
| UI-SEC-01 | Medium | Stored XSS (R-023) | Create service, doctor, patient with `<img src=x onerror=alert(1)>` and `<script>` in every text field → view list and details | Shown as text; no dialog, no extra request (the app's own Google Fonts stylesheet is the one other site, `headings.css`; see UI-SEC-06). Written for the service's name and description, the doctor's first and last name and address, and the patient's first and last name; email, phone and employee number are validated or not shown | Script execution, token theft | E2E (`StoredMarkupShownAsText.feature`) | P1 |
| UI-SEC-02 | Medium | Token not reachable from storage (R-023) | Signed in → read `localStorage`, `sessionStorage`, `document.cookie` | No access or refresh token | Token persisted where XSS can read it | E2E (`TokenNotInBrowserStorage.feature`) | P2 |
| UI-SEC-03 | High | Visible actions match the role matrix (D-7) | Each of the four roles → each page | Only actions in SECURITY_TESTING §2 are shown; the others are not in the page at all (Q-015). Fixed (D-7): `roleVisibility.test.tsx` for the actions, `accessMatrix.test.ts` for the role table against §2; E2E for the Doctors, Services and Patients pages in `CatalogueRoleActions.feature` (each role, with the administrator as control, Q-m) | Wrong role mapping | Comp + E2E | P1 |
| UI-SEC-04 | Critical | A patient's browser never receives another patient's data (R-001–R-003, R-162) | Linked patient → every page | No other patient's id, name, email address or diagnosis in any fetch or XHR response (Q-093); R-003 through UI-NEG-05, since no patient page requests a profile | Leak through a list endpoint | E2E (`PatientDataIsolation.feature`, F-10.7) | P1 |
| UI-SEC-05 | Medium | Sign-in redirect cannot be bent to another site | Auth URL with `redirect_uri=https://example.org/` | Keycloak refuses ("Invalid redirect uri") | Open redirect via realm config | E2E | P3 |
| UI-SEC-06 | Low | No request leaves the known origins | Record all requests during a full journey | Only frontend, API, Keycloak | Third-party calls (the unused users slice that called a public placeholder API was removed on 2026-11-24). Finding 2026-12-25 (UI-SEC-01 run): `styles/typography/headings.css` imports Google Fonts, so every page calls `fonts.googleapis.com` and `fonts.gstatic.com`; open for the product owner (RISK_REGISTER Q-200) | E2E | P3 |
| UI-SEC-07 | Low | Nothing sensitive in the console | Full journey | No token, patient data or config in console output (`App.tsx:4` logs config today) | Leaks via logs | E2E | P3 |
| UI-SEC-08 | Low | CSRF does not apply | Request with cookies but no `Authorization` | 401 | Cookie-based auth added by mistake | E2E | P3 |

## 7. Gaps and missing requirements

| # | Label | Gap | Affects |
|---|---|---|---|
| Q-a | Answered | Add a **component test level** for `frontend-web` (Vitest + Testing Library + MSW) and run it on every PR? | Every **Comp** row; the "no frontend tests" risk — **Yes** (2026-11-23): Vitest, Testing Library, MSW; on every PR in the frontend job |
| Q-b | Answered | How must an action the role may not use look? — **Hidden**; a page the role may not open shows a short explanation (2026-11-24, RISK_REGISTER Q-015). An action the API refuses for another reason (409, 400) keeps showing the API's message (D-6) | UI-NEG-04 … 06, UI-SEC-03, R-067 |
| Q-c | Answered | What is a valid phone number? — **International, as text, E.164**: `+`, country code, 8 to 15 digits in all (2026-11-24, RISK_REGISTER Q-016). Needs the API, database and form change of R-044 | UI-BND-04 |
| Q-d | Answered | May a doctor have no services, and is a service description required? — **A doctor may have no services; the description is optional** (2026-12-09, RISK_REGISTER Q-137) | UI-BND-10, UI-BND-01 |
| Q-e | Question | When the session ends during editing, must input be kept? | UI-ST-06 |
| Q-f | Question | Two people editing the same record: must the second see a conflict? Must other tabs refresh? | UI-CON-03, UI-ST-03 |
| Q-g | Question | Which accessibility standard, which browsers and which screen sizes are supported? TEST_STRATEGY §1 excludes layout testing today | §6.7, §6.8 |
| Q-h | Question | What should the search box search, and the Home page show? Both are empty today (D-10) | — |
| Q-i | Answered | Must staff be able to remove a patient's email (clear the field), or only replace it? — **Removable** (2026-11-24, RISK_REGISTER Q-012); **superseded 2026-12-01 by Q-053**: the email is required | UI-NEG-11, R-066 |
| Q-j | Answered | How long must an error stay visible: until dismissed, or a few seconds? Must a failed list show a retry? (D-23) — **A failed list's reason stays in the page until the list loads, with a "Try again" button** (product owner, 2026-12-24; R-064). The texts follow the Appointments page: "The doctors could not be loaded.", "The services could not be loaded.", "The patients could not be loaded.", "The archived patients could not be loaded.", the button "Try again", and the headings without a count while the list has failed (product owner, 2026-12-28). Toasts for other outcomes are unchanged | UI-NEG-09, UI-REL-01, UI-A11Y-08 |
| Q-k | Answered | Is "a list that fails to load looks empty" part of R-062 or a risk of its own? — **Its own risk, R-064, Medium (6)** (2026-11-24, RISK_REGISTER Q-013) | §4, UI-NEG-09, UI-REL-01 |
| Q-l | Answered | Do D-8 and D-18 belong under R-063 or a new risk, and where does D-19 belong? — **A new risk, R-065, Medium (6), for D-8, D-18 and D-19; UI-DI-07 stays rated Low** (2026-11-24, RISK_REGISTER Q-014) | §4, UI-HP-08, UI-DI-06, UI-DI-07, UI-NEG-11 |
| Q-m | Answered | How are T1 and T2 tested end to end (`qa-analyst` and `qa-test-designer`, 2026-12-24)? — **As recommended** (product owner and test owner, 2026-12-24): (1) a forced request is sent to the API with the role's own browser token, and the "not allowed" message stays a component test, with one added for doctors; (2) only a future `Scheduled` or `Confirmed` appointment blocks the archive (Q-094); (3) the daylight-saving scenario is kept, with the read-side break as its red evidence; (4) flow scenarios F-15.12, F-15.13 and F-02.17 are added; (5) E2E scenario titles stay sentences, the rule-1 name is given in the design table; (6) the shared Keycloak sign-in step moves to a `SignedInUser` support class, with no change in behaviour. Archiving with an open admission waits for phase F | UI-NEG-02, UI-NEG-03, UI-NEG-04, UI-NEG-06, UI-SEC-03, UI-BND-07 |
| 1 | Fact | No acceptance criteria exist for any UI page; BUSINESS_FLOWS marked F-02 "UI ✅" while editing a patient still lost data (D-2, fixed 2026-11-23) | BUSINESS_FLOWS F-02 |
| 2 | Fact | Appointments, admissions, medical records and nurses have pages (component tests `appointments.test.tsx`, `admissions.test.tsx`, `medicalRecords.test.tsx`, `nurses.test.tsx`) but are not designed in this catalogue (the nurse page's cases are BUSINESS_FLOWS F-17.15 … F-17.20, those of the Admissions page F-22.18 … F-22.22); departments, users and audit have no pages | F-03 … F-22 |
| 3 | Fact | No error, loading-timeout or empty-state designs exist (D-6, D-15) | §6.9 |
| 4 | Fact | No `data-testid` or accessible names on table actions; locators depend on CSS classes and visible text | §8 |

## 8. Automation reliability

**Risks in this codebase**

| Risk | Where | Mitigation |
|---|---|---|
| CSS-class and text locators | `BrowserSession.cs:44` (`.header--user-name`), `:46` ("Logout") | Locate by role and accessible name first; add `data-testid` only where no role fits (table rows, action buttons) |
| antd renders dropdowns, popconfirms and drawers in portals at `body`, and virtualizes long option lists | Select, Popconfirm, Drawer | Open the control, then locate the option by role `option` and name; type to filter instead of scrolling |
| Drawer animation and `destroyOnClose` | `DrawerComponent.tsx:11` | Wait until the drawer is visible and its form is enabled; never wait a fixed time |
| A save closes the drawer only after the API answered (D-6, fixed) | `Doctor.tsx:71-82` | Assert on the network response (`RunAndWaitForResponseAsync`) and then on the table, not on the drawer closing |
| Loading spinners on tables | `Doctors.tsx:116` | Wait for the list response, then the row |
| One shared stack and shared sample users, scenarios run in sequence | `xunit.runner.json` | Each scenario creates its own records with a unique prefix and asserts only on them; never on totals or seed rows (`Blood test`) |
| Time-zone-dependent dates | D-5 | Set `TimezoneId` on the browser context per scenario |
| Aspire is not covered by any test | TEST_STRATEGY §7 | UI-REL-07 as a smoke check of both start-up paths |
| Toasts remove themselves on a timer | `message.error` in `Doctor.tsx:29`, `:80` (D-23) | Assert on the toast right after the awaited response, and assert the lasting state (row kept, drawer open) separately; never wait for the toast to go |
| A double submit is invisible in the UI if both requests succeed | D-21 | Count requests (MSW handler counter; Playwright `Request` event filtered on method and path) and assert exactly one |

**Strategy**

- **Locators:** `GetByRole` with accessible names → `GetByLabel` for form fields → `data-testid` for table
  rows (`onRow` can add it) and icon buttons. No CSS classes, no XPath, no indexes.
- **Page objects:** one per page and per drawer (Doctors page, Doctor form, Patients page, …) next to
  `BrowserSession.cs`; steps call page objects, page objects never assert business rules.
- **Isolation:** data created through the API as admin (`HospitalApi.cs`) with a unique suffix, and assertions only
  on that data (TEST_STRATEGY §8, *Test independence*). Clean-up today: `CatalogueEditing.feature` deletes the
  records it created after each scenario (`CatalogueEditingSteps.cs:239`), and `SignIn.feature` deletes the
  role-less Keycloak account it creates (`SignInSteps.cs:96`). `ClinicalJourney.feature` deletes nothing. Its patients, doctor profiles and records stay,
  but the temporary doctor and patient accounts of each scenario are deleted at its end (`ScenarioAccounts`), their
  local profiles stay; no sample account's link is changed (Q-128). This is safe because every scenario links its
  own accounts in its `Background` and asserts only on its own records.
- **Retries:** none (TEST_STRATEGY §8). A flaky test follows QUALITY_GATES §3.
- **Mocking:** only at the component level (MSW) and in the fault-injection rows (§6.9). Happy paths and
  security rows always use the real stack.
- **Data:** synthetic only (BUSINESS_FLOWS §4); no seed rows relied on.
- **CI:** component tests on every PR (G2, frontend job) and on branch pushes; the E2E scenarios under G7. Playwright trace
  on failure is already collected.

## 9. Coverage matrices

### A. Risk coverage

| Risk | Tests | Lvl | Today |
|---|---|---|---|
| R-059 — field erasure on edit (Critical) | UI-DI-02, UI-HP-04, UI-HP-05, UI-HP-06 | Comp, E2E | fixed; all four written and passing |
| R-062 — failed write looks successful (High) | UI-NEG-02, UI-NEG-03, UI-DI-03, UI-REL-03 | Comp, E2E | writes fixed, component tests pass; E2E for UI-NEG-02 and UI-NEG-03 passes locally (`CatalogueRefusals.feature`, 2026-12-24). Note: the gate also credits R-062 with the list-load tests (R-064: `CataloguePage_…` and `ServicesPage_ListFailedThenASaveIsRefused_KeepsTheListsReason`, in a `describe` of their own since 2026-12-25), because the `@R-062` tag on a `describe` in `catalogueErrors.test.tsx` applies to every test in the file; they must not count when R-062 is set to `Covered` |
| R-064 — failed list looks empty (Medium) | UI-NEG-09, UI-REL-01 | Comp, E2E | fixed 2026-12-25: the lasting error state and "Try again" pass at component level (`catalogueErrors.test.tsx`, `patientArchive.test.tsx`); E2E fault not written |
| R-060 — date saved as a different date (High) | UI-BND-07 | Comp, E2E | fixed; passes; the DST change passes locally (2026-12-24) |
| new — broken UI feature unnoticed (High) | everything in §6; specifically UI-HP-04 | Comp, E2E | component level runs on every PR (Q-a); D-8, D-18, D-20 … D-22 were still found only by a probe |
| R-065 — data reads as a different value (Medium) | UI-HP-08, UI-DI-06, UI-DI-07 | Comp (register level: Component, E2E; no E2E test designed yet) | **fails** (the rest of D-19; D-8 and D-18 fixed) |
| R-066 — stored value cannot be removed (Medium) | UI-NEG-11 | Comp, E2E | Closed (Q-057); UI-NEG-11 passes (`PatientForm.test.tsx`) |
| R-067 — actions offered to the wrong role (Medium) | UI-NEG-04, UI-NEG-05, UI-NEG-06, UI-SEC-03 | Comp, E2E | Component tests pass for every catalogue page (`roleVisibility.test.tsx`, `accessMatrix.test.ts`, `patientListAccess.test.tsx`); E2E passes locally for the Doctors, Services and Patients pages (`CatalogueRoleActions.feature`, 2026-12-24) and the patient's Patients page (`PatientRegistry.feature`) |
| R-181 — the sign-in runs out during work (Medium) | UI-ST-05, UI-ST-06, UI-REL-06 | E2E | UI-ST-05 and the sign-in half of UI-ST-06 pass (`SessionExpiry.feature`, 2026-12-31); UI-REL-06 is not written |
| new — input lost when the session ends (Low) | UI-ST-06 | E2E | unknown (Q-e) |
| R-001, R-002, R-003 | UI-NEG-05, UI-SEC-04 | E2E | UI-NEG-05 passes locally (`PatientRegistry.feature`, with a nurse as positive control, 2026-12-01; no Doctor scenario, see the UI-NEG-05 row); UI-SEC-04 passes locally (`PatientDataIsolation.feature`, 2026-12-24), and fails on an appointment list or a record list that is not narrowed to the patient (RED_EVIDENCE 2026-12-24) |
| R-015 | UI-NEG-08 (`SignIn.feature`) | E2E | passes |
| R-019 | UI-NEG-02, UI-NEG-03 | E2E | API passes; the UI shows the API's message, E2E passes locally (`CatalogueRefusals.feature`, 2026-12-24) |
| R-023 | UI-SEC-01, UI-SEC-02 | E2E | passes locally (`StoredMarkupShownAsText.feature`, `TokenNotInBrowserStorage.feature`, 2026-12-25); token refresh, the edit forms and the other pages that show names are not covered |
| R-037 | UI-BND-09 | Comp, E2E | E2E passes locally with 500 services (`LongServiceList.feature`, 2026-12-25; time written, no limit set); the component test `CatalogueTable_ElevenRows_ShowsAllInOneTableThatScrolls` shows that each catalogue table keeps every row in one scrolling table (`catalogueTables.test.tsx`) |
| R-044 | UI-BND-04 | Comp, E2E | passes (`PatientForm.test.tsx`; the API and database rule in `PatientModelTests`, `PatientModelMigrationTests`) |
| R-049 | UI-CON-01 | Comp, E2E | component test passes for the patient form since 2026-12-01 (`patientRegistration.test.tsx`, requests counted); `PatientRegistration.feature` written, not run yet (G7) |
| R-052 | UI-ST-09 | E2E | the API side passes locally (`RoleRemoval.feature`, 2026-12-31): old token 200, renewed token 403; what the open page shows then is not tested |

### B. Edge-case coverage by page

| Category | Sign-in / shell | Doctors | Patients | Services |
|---|---|---|---|---|
| Happy path | exists | HP-01, 04, 08, 10, 11 | HP-03, 05, 08, 10, 11 | HP-02, 06, 07, 08, 10 |
| Negative | NEG-07, 08, 10 | NEG-01, 04, 09 | NEG-01, 03, 05, 06, 11 | NEG-01, 02, 04, 12 |
| Boundary | – | BND-02, 05, 07, 10 | BND-03, 04, 05, 06 | BND-01, 06, 08, 09 |
| State | ST-01, 02, 04, 05, 06, 09 | ST-07, 08 | ST-07 | ST-03 |
| Concurrency | – | CON-06 | CON-01 | CON-02, 03, 05, 06 |
| Data integrity | – | DI-01, 02, 06 | DI-01, 02, 04, 07 | DI-01, 02, 03, 05 |
| Accessibility | A11Y-01, 06, 07, 08 | A11Y-02, 04 | A11Y-03, 05 | A11Y-02, 08 |
| Responsive | RSP-03, 04 | RSP-01, 02 | RSP-02 | RSP-01 |
| Reliability | REL-06, 07 | REL-01, 04 | REL-03 | REL-02, 05 |
| Security | SEC-02, 05, 06, 07, 08 | SEC-01, 03 | SEC-01, 04 | SEC-01, 03 |

### C. Missing test areas

- Component tests exist since 2026-11-23 for the edit forms, the tables, the doctor slice, error toasts (D-6) and
  patient details (D-13). Role-based actions (D-7) are tested in `roleVisibility.test.tsx` and `accessMatrix.test.ts` (2026-12-07). The
  details drawer of doctors has tests since 2026-12-08 (`DoctorDetails.test.tsx`). No component test opens the details drawer of
  services or sends a double click to the doctor form's submit button (D-21).
- The appointment and medical-record pages have component tests only; they are not designed in §6 (§7, gap 2).
- No performance budget for pages; only UI-BND-09 touches it.
- No test of the Aspire start-up path (UI-REL-07 proposes one).

### D. Defect leakage risks

1. **Silent data loss on edit** (D-2, D-3, D-4): users will not notice until a notification fails or a
   report is wrong. Highest leakage risk, because nothing in the UI hints at it.
2. **Silent failures** (D-6): every future API rule (409, 400) becomes invisible in the UI.
3. **Time zones** (D-5): passes on a CI machine in UTC, fails for every user in the clinic's zone. UI-BND-07
   must force the zone.
4. **Environment wiring** (redirects, CORS, base URLs): not visible to unit or API tests; the 2026-11-23
   redirect shows it happens.
5. **Role display** (D-7): fixed 2026-12-07; a new page must take its actions from `access.ts`, or it shows every action again.
6. **Duplicates from a double click** (D-21): both saves succeed, so nobody sees an error; the second record
   shows up only as a split patient history later (R-049).
7. **Values that read as other values** (D-18): "12" looks valid, so a reader has no reason to doubt it.

### E. Recommended additional tests (outside the UI)

| Test | Level | Why |
|---|---|---|
| `PATCH` on any `/api/*` resource returns 405, and the frontend uses no method the API lacks (compare `api.*` calls in `frontend-web/src` with the controllers) | static check in CI | Would have caught D-1 without a browser |
| `PUT` contract: every update DTO field is documented as "replaced" in `docs/API_ENDPOINTS.md`, so the UI knows to send it | API | Makes D-2 … D-4 a documented contract |
| `Birthday` keeps the calendar date of an offset time (`1980-01-02T00:00:00+01:00` → `1980-01-02`) | API | Fixes D-5 at the source; the UI test then confirms it |

### F. Confidence assessment

| State | Confidence that a UI defect is caught before `master` | Why |
|---|---|---|
| 2026-11-23, first written | ~15 % | Only sign-in ran in a browser; D-1 … D-16 all existed with every gate green |
| 2026-11-24, not estimated again since | **~40 %** | Field erasure, dates and failed writes have component and E2E tests on every PR or under G7; a short component probe still found five defects (D-8, D-18, D-20 … D-22) no test catches |
| After the open P1 tests (UI-HP-01, 03, 08, UI-NEG-02 E2E, 04, 05, UI-CON-01, UI-REL-05, UI-SEC-01, 03, 04) | **~65 %** | Adds double submit, details drawers, role display, XSS, patient leakage and the services dropdown |
| After all P1–P2 tests | **~85 %** | Remaining gaps: layout, browsers other than Chromium, performance, pages that do not exist yet |

These percentages are judgement, not measurement (*Assumption*); mutation testing of the frontend would be
the way to measure them.

## 10. Not covered

- D-1 to D-5 were checked in a real browser (§3). How every other defect was found or confirmed is listed
  in the §3 intro; D-17 was seen in a Playwright trace of an E2E run, none of the others was clicked through
  in a browser. Not sent to a running API: the
  API half of D-20 (`""` refused by `[EmailAddress]`) and of D-22 (whitespace name and description). D-21 was
  shown at form level only; the number of requests and records was not counted. The probe was not committed,
  so its checks have to be written again as the §6 tests. The accessibility assumptions (UI-A11Y-02, UI-A11Y-08) still need a browser run with axe.
- Keycloak's own login page (theme, accessibility) is out of scope (TEST_STRATEGY §1).
- `npm audit` and dependency risks are covered by G1, not here.
- The appointment and medical-record pages are not designed here (§7, gap 2).
