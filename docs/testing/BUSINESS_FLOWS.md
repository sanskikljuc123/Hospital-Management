# Business Flows and Scenarios

The real-life journeys through the hospital, each with the edge cases and negative scenarios that must not
be missed. This is the source for E2E scenarios and for the "what could go wrong" step of every
change. Risks are in [RISK_REGISTER.md](RISK_REGISTER.md); access rules in
[SECURITY_TESTING.md](SECURITY_TESTING.md).

## Operating principle

**Production-like, with synthetic data** (decision of 2026-11-15, Q-007):

- The system is built, configured and tested **as if it held real patients**: same flows, same security,
  same reliability expectations, same data volumes and variety.
- **All data is synthetic.** No real person can ever be identified: identifiers use formats that cannot
  belong to a real person (§4).
- **Health data rules apply as if the data were real**: no leakage through responses, errors, logs or
  telemetry; least privilege; every change to clinical data is traceable. Only the legal paperwork that
  exists solely for real patients (DPIA, data protection officer, processor contracts) is out of scope.

## 1. Actors

| Actor | Role | Linked to |
|---|---|---|
| Administrator | `Admin` | – (no clinical access) |
| Doctor | `Doctor` | A doctor profile (required to write records) |
| Nurse | `Nurse` | A nurse profile in a department (required to read records, Q-139 1) |
| Patient | `Patient` | A patient record (required to see own data) |
| Unprivileged user | none | – (valid Keycloak account without a hospital role) |

## 2. How to read a flow

Each flow lists its steps, where it can be done today (**API** / **UI** in `frontend-web`), and its
scenarios. Scenario IDs (`F-04.3`) are used in test names and Gherkin tags (`@F-04.3`). The **Expected**
column is the required behavior. A row marked **Gap** describes a scenario the system does not handle yet;
it points to the risk that tracks it.

## 3. Flows

### F-01 Staff and patient account onboarding

Steps: an administrator creates the Keycloak account and role → the person signs in for the first time and
the API creates a local profile → a patient account is linked to its patient record at sign-in by email (Q-105);
a doctor or nurse account is linked to the profile with its official email at the first request of a new sign-in
(F-17, F-18); the administrator links any account the sign-in does not link.
API ✅ · UI ❌ (accounts in the Keycloak console, admin linking only through Swagger)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-01.1 | First sign-in | Local profile created, `User.Provisioned` and `User.Login` audited | R-013 |
| F-01.2 | Doctor signs in before being linked, tries to write a record | 403 "not linked to a doctor profile", nothing written | R-021 |
| F-01.3 | Patient signs in before being linked (no patient with the account's email yet, or linking at sign-in not allowed, F-01.9) | Empty lists; 403 on any ID | R-001 – R-004 |
| F-01.4 | Link to a doctor or patient record already linked to another account | 409, existing link unchanged | R-008 |
| F-01.5 | Link the wrong patient by mistake, then correct it | Remove the link, correct the wrong patient's email, register or correct the right patient, link again (Q-080): link replaced, the person sees only the right patient, every change audited (`User.Linked`) | R-008 |
| F-01.6 | Account without a hospital role signs in | UI shows "No access"; every `/api/*` call 403 | R-015, R-024 |
| F-01.7 | Role removed or changed in Keycloak while the person is signed in | The old role works until the access token runs out, at most 5 minutes (and the 30 seconds of clock skew the API allows); the token renewed then no longer carries it, and the API answers 403 | R-052 |
| F-01.8 | Link an account to a patient whose email differs from the account's email, or an account with no email | 409 "The account's email does not match the patient's email.", no email in the answer, nothing changed, no audit entry (Q-065 … Q-069) | R-008 |
| F-01.9 | A patient signs in for the first time (or in a new session) and one active, unlinked patient carries the account's email | The account is linked to that patient (email compared trimmed and in lower case) and `User.AutoLinked` is audited with the patient id and no email; the person sees their own data at once. Nothing is linked when the email is not verified, the token has a role besides Patient, the account already has a patient link, or the patient is archived or linked to another account (Q-105) | R-091, R-092, R-093, R-094, R-008 |
| F-01.10 | An admin removes an account's patient link (F-01.5 or by mistake, R-083), and the person signs in again before the wrong patient's email is corrected | No new link at sign-in: the account stays unlinked until an admin links a patient again (Q-105 A) | R-091 |
| F-01.11 | A sample account (local development, the seed ran on an empty database) signs in for the first time | The seeded profile with the same Keycloak id is used, no second one is created; only `User.Login` is audited (no `User.Provisioned`, no `User.AutoLinked`); a sample patient sees their own appointments and a sample doctor writes records at once, with no admin link (Q-128) | R-013, R-008, R-099 |
| F-01.12 | The browser sends several first requests of one new sign-in at the same moment; the sign-in's audit entry cannot be saved; the account is deactivated while a request waits; a new account signs in on two devices at once | One `User.Login` per sign-in, and every request that waited is let in and already shows the link made at sign-in. Without its audit entry the sign-in is refused with an error, nothing is saved (a new account's profile neither) and the next request tries again. A deactivated account gets 403 and no `User.Login`. Two devices: one profile, one `User.Login` for each. Switching between two devices still adds an entry at every switch (Q-189) | R-164, R-013, R-093, R-007 |

### F-02 Patient registration

Steps: a nurse or administrator registers the patient → optionally links an account (F-01). A doctor may not
register or edit patients; when no nurse or administrator is available, the patient waits (RISK_REGISTER Q-017,
Q-029).
API ✅ · UI ✅ (patients list and form)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-02.1 | Register a new patient | 201, patient visible to staff only | R-003, R-069 |
| F-02.2 | Required data missing or invalid (the email is required, RISK_REGISTER Q-053; first and last name, date of birth and an E.164 phone are required, Q-094, Q-095, Q-016) | 400 with field errors, nothing saved | R-044 |
| F-02.3 | Same person registered twice: an email another patient has, in any letter case or with spaces around it | 409 ProblemDetails with a generic message, no id, name or email in it; nothing saved, no audit entry (Q-053, Q-054) | R-049 |
| F-02.4 | Patient tries to register or edit patients | 403 with an empty body, nothing saved or changed | R-069 |
| F-02.5 | Delete (archive) a patient: with a future `Scheduled` or `Confirmed` appointment, or with only past, cancelled or closed appointments and records | Future appointment: 409 "The patient has future appointments. Cancel them before archiving the patient.", nothing changed; an open stay is 409 too (F-22.15). Otherwise 204: the patient is archived, appointments and records stay, `Patient.Archived` audited (Q-094, changed from "409 for any appointment or record") | R-019, R-044 |
| F-02.6 | Doctor tries to register or edit a patient (an existing or a missing id) | 403 with an empty body, nothing saved or changed | R-069 |
| F-02.7 | Staff edit a patient: keeping the patient's own email (any letter case or spaces around it), or an Admin giving an unlinked patient another patient's email | Own email: 200, Admin or Nurse. Another patient's email: 409 as in F-02.3, the patient unchanged (Q-053) | R-049 |
| F-02.8 | The same person is registered twice at the same moment (two requests, or a double click on "Create Patient") | Exactly one patient saved; every other request 409; the form sends one request per click (UI-CON-01) (Q-054) | R-049 |
| F-02.9 | A doctor, a patient or a user without a hospital role sends an email that is already registered | 403 with an empty body, the same as for a new email, so the answer does not tell whether the person is registered | R-049, R-069 |
| F-02.10 | A Nurse changes a patient's email (an email that differs from the stored one after trimming and lower-casing) | 403 with an empty body, nothing changed, no audit entry; checked after 404 and 400 and before both 409s, so the answer tells nothing about a link or another patient's email (Q-073). An account that also holds Admin may change it (Q-081) | R-082, R-069 |
| F-02.11 | The email of a patient linked to an account is changed | 409 "The email of a patient who is linked to an account cannot be changed. Remove the link first.", checked before the duplicate-email 409; nothing changed, no audit entry (Q-074, Q-079). Renaming a linked patient with their own email is still 200 | R-008, R-082, R-017 |
| F-02.12 | An archived patient: staff list patients, read the patient, edit them, book them, add a new medical record, link a new account | Left out of the list (an Admin lists them with `?archived=true`, others get 403); read with `archivedAt`; edit, booking, new record, new link and reopening a cancelled appointment get 409 "The patient is archived."; an existing link stays (Q-095 C–E, J, Q-096) | R-085, R-084 |
| F-02.13 | An Admin restores an archived patient | 200 with the patient, listed and bookable again, `Patient.Restored` audited; 409 "The patient is not archived." for an active one; 404 for a missing one (Q-095 A) | R-044 |
| F-02.14 | An archive and a booking of the same patient at the same moment, or an archive and the reopening of their cancelled appointment | Never both: either archived with no future appointment, or booked (reopened) and still active (Q-096) | R-084 |
| F-02.15 | Staff enter a date of birth after today, or more than 130 years before it, in the patient form; today is the UTC date, not the browser's | Refused at the field with "The date of birth cannot be in the future" or "…more than 130 years ago", before any request; today and exactly 130 years back are saved (Q-137, Q-095 F) | R-044, R-060, R-061 |
| F-02.16 | Staff open the Patients page or a patient's View panel | The "Service" column and "Service:" line show the service name from the patient's own data, never the id; "Unknown service" when the name is missing; the panel shows only that patient's service (Q-153 … Q-155) | R-065, R-063 |
| F-02.17 | A Nurse archives a patient: the Patients page offers no Delete, and a forced `DELETE /api/Patient/{id}` sent with her own token | 403 with an empty body; the patient stays active (UI_TEST_DESIGN Q-m) | R-067, R-005 |
| F-02.18 | Staff open the Patients page, or an Admin its Archived view, and the list cannot be loaded (no connection, a refusal or a server error) | The reason stays in the page with "Try again" instead of an empty table and "Total Patients number : 0"; Try again loads the list of the same view; a late failure of an older request never covers a newer list (UI_TEST_DESIGN D-23) | R-064, R-085 |
| F-02.19 | A patient's first or last name holds HTML or script (`<img src=x onerror=…>`, `<script>`) and staff open the Patients page and the patient's View panel | Shown exactly as typed; nothing runs, no message box opens, no image loads | R-023 |
| F-02.20 | Staff register a patient, and the second email is missing or differs from the first | Refused at the second field, no request is sent and the input stays; emails that differ only in capitals match; the second email cannot be pasted (Q-217) | R-092 |
| F-02.21 | An administrator edits a patient | A changed email is typed twice, as in F-02.20; an unchanged email is not asked for again (Q-217) | R-092 |

### F-03 Booking an appointment

Steps: patient (for self) or staff (for any patient) picks doctor, service, time and duration.
API ✅ · UI ✅ (Appointments page, Q-102); a patient picks doctor, service, time and reason, for a fixed 30 minutes (Q-102)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-03.1 | Book a free future slot | 201, status `Scheduled`, audited, patient notified | R-009 |
| F-03.2 | Slot in the past, or exactly now | 400 | R-018 |
| F-03.3 | Doctor already busy, overlapping slot | 409 | R-009 |
| F-03.4 | Back-to-back slots (09:00–09:30 and 09:30–10:00) | Both accepted (touching is not overlapping) | R-009 |
| F-03.5 | Overlap with a **cancelled** appointment | Accepted (cancelled slots are free) | R-009 |
| F-03.6 | Duration below 5 or above 480 minutes | 400 | R-061, R-017 (Q-061) |
| F-03.7 | Unknown doctor or service | 400 | – |
| F-03.8 | Patient books for another patient, or an unknown patient ID | 403 in both cases, empty body, nothing created (Q-176) | R-002, R-004 |
| F-03.9 | Two or more bookings for the same or overlapping slot of one doctor at the same moment | Exactly one is saved (201); every other gets 409 and nothing is saved. Decided by the database, not by timing | R-048 |
| F-03.10 | Time sent without a time zone, or with an offset (e.g. across a daylight-saving change) | Without a time zone: 400, nothing booked or changed (also on `PUT`). With `Z` or an offset: stored as the same instant in UTC (`09:00+01:00` → `08:00Z`) | R-051 |
| F-03.11 | Web page: Book is double-clicked | Exactly one booking request (Q-103 1); component tests, no scenario test (Q-103 5) | R-122, R-062 |
| F-03.12 | Web page: 09:00 local is picked, on either side of a daylight-saving change | Sent with that day's offset and shown as 09:00 again (Q-102); component tests, no scenario test (Q-103 5) | R-060, R-065 |
| F-03.13 | A patient books a length other than 30 minutes | 400 "A patient can book only 30-minute appointments", nothing booked; without a length the visit is 30 minutes. Checked after the time zone and "in the past", before "archived"; staff, and a patient who also has a staff role, book any length | R-089 |
| F-03.14 | A patient with 3 upcoming visits (Scheduled or Confirmed, start still ahead) books another | 409 "You already have 3 upcoming appointments. Cancel one before booking another.", nothing booked. A cancelled visit, or one that starts now or has started, frees a place; only the patient's own visits count; checked after "archived" and before "doctor busy"; staff are not limited | R-089 |
| F-03.15 | One patient at 2 upcoming visits sends two bookings at the same moment | Exactly one is saved (201), the other gets the 409 of F-03.14; counted under the patient's row lock, so decided by the database, not by timing | R-089 |
| F-03.16 | Web page: staff choose one of two patients with the same name, in the filter or the booking form | Each is offered with the date of birth; the list and the booking are for the chosen one; component tests, no scenario test (Q-103 5) | R-166 |
| F-03.17 | Anyone books a service the chosen doctor does not offer | 409 "This doctor does not offer this service. Choose another service or another doctor."; nothing stored, audited or sent. The form offers only the chosen doctor's services, and none before a doctor is chosen; without a service the booking goes through (Q-221) | R-139 |

### F-04 Confirmation

Steps: staff confirm a scheduled appointment. API ✅ · UI ✅ (Appointments page, Q-102)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-04.1 | Confirm a scheduled appointment | 200, `Confirmed` | R-014 |
| F-04.2 | Patient tries to confirm | 403 (patients cannot `PUT`) | R-014 |
| F-04.3 | Confirm a final appointment | 409 | R-014 |
| F-04.4 | Web page: staff change only the status or the notes | The `PUT` sends back every stored field and the exact `scheduledAt` the API returned, so it is not a move; the API keeps the chosen status (Q-102); component tests, no scenario test (Q-103 5) and the API test `AppointmentRoundTripTests` | R-087, R-059 |
| F-04.5 | `PUT` with the current version, another version, or none | Current: 200 and the version goes up by one (as on every stored change: `PUT`, cancel, status correction). Another version, older or newer: 409 "Someone else changed this appointment in the meantime. Reload it and try again.", nothing stored, audited or sent. None: 400 naming `Version`. An unknown id is still 404; a patient still gets the empty 403. Appointments stored before versions existed have version 1 | R-088 |
| F-04.6 | Two staff save the same appointment, from the same version, at the same moment | Exactly one is stored (200, version 2); the other gets the 409 of F-04.5. Compared under the appointment's row lock | R-088 |
| F-04.7 | Web page: the edit form is saved after a colleague changed the appointment | The form sends the version of the appointment as loaded when it opened; on 409 it shows the reason, keeps the input and reloads the list; on any other refusal it does not reload; component tests, no scenario test (Q-103 5) | R-088, R-062 |

### F-05 Rescheduling

Steps: staff change time, doctor, service or duration. API ✅ · UI ✅ (Appointments page, Q-102)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-05.1 | Move a confirmed appointment to a free future slot | 200, back to `Scheduled` | R-014 |
| F-05.2 | Move into the past | 400 | R-018 |
| F-05.3 | Move onto a busy slot of the new doctor | 409 | R-009 |
| F-05.4 | Move and set a final status in one request | 409 | R-014 |
| F-05.5 | Move a final appointment, or change its reason | 409 | R-014 |
| F-05.6 | Patient tries to reschedule | 403 | R-014 |
| F-05.7 | Move an appointment (time, doctor, service or duration) at or after its start | 409, unchanged; close it with `Completed` / `NoShow` instead. Otherwise a documented visit could be moved back into the future and cancelled | R-014, R-053 |
| F-05.8 | Staff change an appointment to a service its doctor does not offer, or give it to a doctor who does not offer its service | 409 as in F-03.17, unchanged. In the form another doctor clears a service they do not offer and the field says why (Q-221) | R-139 |
| F-05.9 | The doctor stops offering the service of an existing appointment | The appointment keeps it, also in the edit form; its notes, status and time can still be changed and it can be reopened (Q-221) | R-139, R-179 |

### F-06 Cancellation

Steps: patient (own) or staff cancel before the start. API ✅ · UI ✅ (Appointments page, Q-102)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-06.1 | Cancel before the start | 200, `Cancelled`, audited, slot free again | R-014 |
| F-06.2 | Cancel after the start | 409 (use `Completed` / `NoShow`) | R-014 |
| F-06.3 | Cancel twice, also at the same moment | 409 the second time; audited and notified once | R-014 |
| F-06.4 | Patient cancels another patient's appointment, or an unknown ID | 403 in both cases; target unchanged | R-002, R-004 |

### F-07 The visit

Steps: at or after the start, the doctor marks `Completed`, or staff mark `NoShow`. API ✅ · UI ✅ (Appointments page, Q-102)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-07.1 | Doctor completes after the start | 200, `Completed` | R-014 |
| F-07.2 | Nurse or admin tries to complete | 403 | R-014 |
| F-07.3 | Complete or no-show before the start | 409 | R-014 |
| F-07.4 | Nobody closes the appointment | Nothing changes by itself. From the next day staff find it under "Unclosed appointments" on the Appointments page, which shows how many there are, until a doctor sets `Completed` or staff set `NoShow`; a patient sees neither the button nor the count (Q-218) | R-050, R-172 |
| F-07.5 | Staff mark `NoShow` on a started visit that already has a medical record — also when the doctor saves the record at the same moment | 409, unchanged (the visit is documented). At the same moment exactly one wins: the record (201, `NoShow` gets 409) or `NoShow` (200, the record gets 409), never both | R-014, R-053 |

### F-08 Writing a medical record

Steps: the doctor writes diagnosis, treatment and notes for one of their appointments (required since Q-131); the record starts as a draft (F-16). API ✅ · UI ✅ (Medical records page, Q-106 … Q-113)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-08.1 | Linked doctor writes a record | 201, author = that doctor, status `Draft`, revision 1, audited without clinical content | R-010, R-011, R-100 |
| F-08.2 | Request names another doctor as author | Ignored; author = caller | R-010 |
| F-08.3 | Attach to another doctor's or another patient's appointment | 400, nothing written | R-010 |
| F-08.4 | Attach to an own appointment that cannot have taken place (not started yet, `Cancelled`, `NoShow`) | 409, nothing written. Allowed: started and `Scheduled`, `Confirmed` or `Completed` (the doctor may write during the visit) | R-053 |
| F-08.5 | Nurse, admin or patient tries to write | 403 | R-010, R-020 (Q-063) |
| F-08.6 | Diagnosis, treatment or notes over the length limit; no appointment (Q-131) | 400. A missing diagnosis is allowed on a draft (F-16.1) | – |
| F-08.7 | Web page: a doctor whose account is not linked to a doctor profile opens Medical records | Reads the chosen patient's records; "Your account is not linked to a doctor profile. Ask an administrator to link it."; no Create or Edit (Q-108); component tests, no scenario test (as Q-103 5) | R-067 |
| F-08.8 | Web page: the doctor picks the appointment of a new record | Only this doctor's appointments with this patient that have started and are not `Cancelled` or `NoShow` are offered (Q-111, Q-114 1); component tests | R-053 |

### F-09 Amending a record

Steps: any doctor of the patient's care team (F-17) edits a draft (a signed record never changes, F-16.6); every change becomes a revision. API ✅ · UI ✅ (Medical records page, Q-109, Q-110, Q-112)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-09.1 | Another doctor amends the record | 200, `lastEditedBy` = editor, new revision with changed fields | R-011 |
| F-09.2 | Edit that changes nothing | 200, no revision, no audit entry | R-011 |
| F-09.3 | Two doctors edit the same draft; the second saves after the first | 409 "Someone else saved this medical record in the meantime. Reload it and try again." (Q-136); the first save stays. Saves at the very same moment: one is stored, the other gets 409 (F-16.3) | R-056 |
| F-09.4 | A doctor or nurse of the patient's care team reads the history | All revisions in order with editors; outside the team an empty 403 (F-17.6) | R-011, R-107 |
| F-09.5 | Patient or admin reads the history | 403 | R-020 |
| F-09.6 | Web page: a doctor or nurse opens Medical records | No record request until a patient is chosen; then one request with that patient's id, never an unfiltered list (Q-107); component tests | R-095 |
| F-09.7 | Web page: a doctor or nurse opens a record's history | Every version, newest first, with its changed fields, its editor and the local time (Q-110); component tests | R-065 |
| F-09.8 | Web page: a doctor edits one text of a record | The form opens with the record as stored now (Q-109); the texts not touched are sent back unchanged, a cleared one as `null`, an untouched `null` stays `null` (Q-112); component tests | R-059, R-056 |

### F-10 Patient views own data

Steps: the patient signs in and opens appointments and records. API ✅ · UI: appointments ✅ (Q-102), records ✅ (Q-106)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-10.1 | List own appointments / records | Only own items; `patientId` in the query is ignored | R-001, R-002 |
| F-10.2 | Open another patient's item, or an ID that does not exist | 403 in both cases | R-004 |
| F-10.3 | Unlinked patient | Empty lists, 403 on IDs | R-001 |
| F-10.4 | Response content | Nothing about other patients; no internal fields (account IDs, links) | R-054 |
| F-10.5 | Web page: a patient without a linked patient record opens Appointments | "Your account is not linked to a patient record yet. Ask the clinic to link it.", no list request (Q-103 3); component tests, no scenario test (Q-103 5) | R-067 |
| F-10.6 | Web page: a patient opens Medical records | Own records with diagnosis, treatment and notes, no patient picker, no `patientId` in the request, no history (Q-106); without a linked patient record the explanation of F-10.5 and no record request; component tests | R-067, R-065 |
| F-10.7 | Web page: a linked patient opens every page they can reach (Home, Doctors, Services, Appointments, Admissions, Medical records, and the Patients page by its address) | No fetch or XHR response names another patient: every `patientId` and `patientName` is the patient's own, and no other patient's name, email address or diagnosis appears (UI_TEST_DESIGN UI-SEC-04) | R-001, R-002, R-162 |
| F-10.8 | A patient lists, opens or cancels an own appointment on which staff wrote notes; staff read the same one | `notes` is null for the patient and everything else is unchanged; the stored notes stay, and staff read them, also a staff member who is a patient (Q-214) | R-169 |

### F-11 Status correction

Steps: an administrator corrects a final status set by mistake, with a reason. API ✅ · UI ✅ (Appointments page, Q-102)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-11.1 | `NoShow` → `Completed` with a reason; sent twice at the same moment | 200, audited with old, new and reason; the second gets 409 and nothing more is audited | R-022 |
| F-11.2 | Reopen a cancelled appointment before its start, slot still free | 200, `Scheduled` | R-022 |
| F-11.3 | Reopen after the start, or the slot is taken now | 409 | R-022 |
| F-11.4 | Reason missing or shorter than 10 characters, counted as typed (Q-062) | 400 | R-022 |
| F-11.5 | Non-admin tries | 403 | R-005 |
| F-11.6 | `Completed` → `NoShow` while a medical record is linked to the appointment | 409, stays `Completed`, no audit entry, no notification. Without a linked record the correction is applied | R-022, R-053 |
| F-11.7 | Web page: Correct is double-clicked | Exactly one correction request (Q-144); component tests, no scenario test | R-122, R-062 |

### F-12 Offboarding

Steps: a staff member leaves; the administrator deactivates the account, and staff move or cancel the future appointments. API ✅ · UI: the appointments only (Appointments page); the account itself through the API

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-12.1 | Deactivated user calls the API, also when one of their requests was still being checked at that moment | 403 "Account deactivated", for that request too (other instances within 5 min) | R-007, R-039 |
| F-12.2 | Deactivated doctor still has future appointments | The administrator's answer says how many; none changes by itself. Staff find them under "Appointments to reassign" on the Appointments page, with their number, and move them to another doctor or cancel them; the patient is notified of each. Booking, moving, reopening or confirming one with that doctor: 409 "This doctor takes no new appointments. Choose another doctor.", nothing changed. Closing it, its reason and its notes work as before (Q-219) | R-055 |
| F-12.3 | Delete a doctor with appointments or records | 409 | R-019 |
| F-12.4 | A doctor who takes no appointments, in the lists | Not offered for booking or as another doctor; still in the directory, in the filter and for a stay. Every role reads only `acceptsAppointments`, never the reason; a patient sees neither the list nor its number (Q-219) | R-055, R-175 |
| F-12.5 | The doctor link of a deactivated account is removed, replaced or added | 409 "Reactivate the account before changing its doctor link.", nothing changed; the other links can still change (Q-219) | R-173 |
| F-12.6 | A booking and the deactivation at the same moment | Either the booking is saved and counted, or it gets the 409 of F-12.2 and nothing is saved; decided by the account's row lock | R-174 |

### F-13 Session

Steps: sign in, work, token refresh, sign out. API ✅ · UI ✅

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-13.1 | Work longer than the access-token lifetime | Token refreshed silently before the call | R-181 |
| F-13.2 | Refresh token expired or revoked | Back to the login page, no data shown | R-181 |
| F-13.3 | Sign out | Keycloak session ended; back button shows no data | R-006 |
| F-13.4 | Password grant attempted against the token endpoint | 400 `unauthorized_client` | R-027 |
| F-13.5 | Signed in, a script on the page reads `localStorage`, `sessionStorage` and `document.cookie` | No access, refresh or ID token and nothing shaped like a token in any of them; keycloak-js keeps them in memory | R-023 |

### F-14 Audit review

Steps: the administrator reads the audit trail. API ✅ · UI ❌

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-14.1 | Every flow above leaves the expected audit entries | Who, what, when; no clinical content; emergency access adds `EmergencyAccess.Granted`, `EmergencyAccess.Read` and `EmergencyAccess.Ended` on the patient (F-21.10), an admission its own seven (F-22) | R-013, R-041, R-152 |
| F-14.2 | Non-admin reads the audit log | 403 | R-005 |

### F-15 Catalogue administration

Steps: the administrator adds, edits and deletes doctors and services and sets their department; departments themselves
change only through Swagger (Q-117). API ✅ · UI ✅ (Doctors and Services pages, Q-116 … Q-125)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-15.1 | Admin picks a department for a doctor or service | That department's id is sent; the column and the drawer show its name | R-059, R-065 |
| F-15.2 | Admin clears the department | `departmentId: null` is sent; "No department" is shown (Q-116) | R-059 |
| F-15.3 | Admin changes another field only | The stored department is sent back unchanged | R-059 |
| F-15.4 | The department list cannot be loaded | "Department unavailable" in the column (a row without a department still says "No department"); the picker is locked with "Departments could not be loaded. The department is kept as it is."; a save sends the stored id (Q-118) | R-059, R-064 |
| F-15.5 | The stored department no longer exists | "Unknown department"; a save sends the same id, and the API's 400 is shown with the form open (Q-120) | R-059, R-062 |
| F-15.6 | Any role opens the Doctors or Services page | The department column is shown (Q-119); only Admin sees Add, Edit and Delete | R-067 |
| F-15.7 | Admin deletes a department through Swagger | 409 "The department still has doctors, nurses or services. Move them to another department, and end temporary assignments to it, before deleting it." while a doctor, a nurse, a service or an active temporary assignment is in it, or is moved into it first at the same moment; nothing changes. Once everyone is moved to another department or to none: 204, the moved ones keep their new department, ended assignments stay without one. A save into it after the deletion: 409, nothing stored. With an open stay in it: that 409 first (F-22.15, Q-223) | R-096 |
| F-15.8 | A non-admin creates, changes or deletes a department | 403 | R-005 |
| F-15.9 | The department list is still loading | The column cell is empty (a row without a department says "No department"); the picker is locked and a save sends the stored id (Q-125, Q-127) | R-059 |
| F-15.10 | Admin saves a doctor with only first and last name, or a service with only a name; or clears a doctor's address or a service's description, or leaves only spaces in it | Saved: address, birthday and description sent as `null`, services as none; every other field unchanged (Q-137) | R-059, R-106 |
| F-15.11 | Admin types a doctor name over 100 characters or only spaces, an address over 300, a service name over 200 or only spaces, or a description over 1000 | Refused at that field with its message, before any request; at exactly the limit the save goes through (Q-137) | R-061 |
| F-15.12 | A Doctor, Nurse or Patient creates, changes or deletes a doctor or a service: the page offers no such action, and a forced request is sent with their own token | 403 with an empty body; nothing added or changed (UI_TEST_DESIGN Q-m) | R-067, R-005 |
| F-15.13 | Admin deletes a service a patient or doctor still uses | 409 "The service is still used by patients or doctors" shown on the page; the row stays, and the service is unchanged | R-019, R-062 |
| F-15.14 | Any role opens the Doctors or Services page and the list cannot be loaded (no connection, a refusal or a server error) | The reason stays in the page with "Try again" instead of an empty table and "Total … : 0"; Try again loads the list; a refused save while the list is down does not replace the list's reason (UI_TEST_DESIGN D-23) | R-064 |
| F-15.15 | A service's name or description, or a doctor's first or last name or address, holds HTML or script, and staff open the Doctors and Services pages and their View panels | Shown exactly as typed; nothing runs, no message box opens, no image loads, no site is called but the app, the API, Keycloak and the app's font stylesheet | R-023 |
| F-15.16 | 500 services exist and staff open the Services page | All 500 in one table, without pages; scrolling the table reaches the last one. No time limit is set yet (UI_TEST_DESIGN UI-BND-09) | R-037 |
| F-15.17 | Create Service is clicked again before the API answers, or while the saved form still closes; the save is refused; the form is opened again at once | One request and one service; after a refusal the input is kept and a new click sends it again; the reopened form is empty and works (Q-214); component tests, no scenario test | R-122, R-062 |

### F-16 Signing a medical record

Steps: a doctor writes a draft on a visit of theirs; doctors edit it, naming the revision they saw; the doctor of the visit
signs it; from then on it never changes, and only then does the patient see it (RISK_REGISTER Q-129 … Q-136). API ✅ ·
UI ✅ (Medical records page: status column, Sign and Delete draft for the draft's own doctor)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-16.1 | A linked doctor writes a record on a started visit of theirs, with or without a diagnosis; without an appointment | Draft, revision 1, no signer; without an appointment 400 and nothing stored | R-100, R-053 |
| F-16.2 | The patient lists their records and reads their own draft by id | Only signed records are listed; the draft gets the same empty 403 as an unknown id | R-101 |
| F-16.3 | A doctor saves a draft with the revision they saw; with an older or newer one; two saves at once | 200 and the next revision; otherwise 409 "Someone else saved this medical record in the meantime. Reload it and try again." and nothing changes; at once: exactly one stored | R-056 |
| F-16.4 | The doctor of the visit signs at the current revision | 200, `Signed`, signer and time stored, `MedicalRecord.Signed` audited without clinical content; no new revision | R-100 |
| F-16.5 | Another linked doctor signs; a nurse, admin or patient signs; signing twice, at a stale revision or without a diagnosis | 403 with "Only the doctor of the record's appointment can sign it"; empty 403; 409 "This medical record is already signed"; 409 (stale); 400 "A diagnosis is required to sign the medical record". Still a draft | R-100 |
| F-16.6 | Anyone saves a signed record | 409 "A signed medical record cannot be changed; corrections are added as an addendum"; content, history and audit unchanged | R-100 |
| F-16.7 | The author deletes their draft | 204; gone from lists and reads (404 for the care team), history still readable for the doctors and nurses of the care team, `MedicalRecord.DraftDeleted` audited (Q-135) | R-105 |
| F-16.8 | Another doctor deletes the draft; a nurse, admin or patient deletes; anyone deletes a signed record; a deleted draft is saved, signed or deleted again | 403 "Only the doctor who wrote the draft can delete it"; empty 403; 409 "A signed medical record cannot be deleted"; 404. Nothing changes | R-105, R-100 |
| F-16.9 | The administrator deletes an appointment a record points to (signed or deleted draft) | 409 "This appointment has medical records and cannot be deleted; cancel it instead if it has not started"; both stay (Q-134) | R-058, R-100 |
| F-16.10 | Web page: Create is double-clicked | Exactly one record request, so no second draft for the visit (Q-144); component tests, no scenario test | R-122, R-062 |
| F-16.11 | The administrator deletes a completed appointment, without a record or while the doctor completes it at the same moment; a confirmed, cancelled or missed one | 409 "A completed appointment cannot be deleted; it is part of the patient's history.", it stays and nothing is audited (with a record the text of F-16.9); the others are deleted (204, `Appointment.Deleted`) (Q-215) | R-170 |

### F-17 Care team access to medical records

Steps: an administrator keeps the nurse profiles, each in a department, and links each to the nurse's account; a
patient's care team is the doctor of each counting appointment (`Scheduled`, `Confirmed` or `Completed`) and the doctors
and nurses of the department stored on it, the one its doctor worked in when it was booked; only the care team reaches
the patient's records; a stay in a department counts too (F-22.5); an administrator may assign a nurse to another department for at most 14 days (RISK_REGISTER
Q-139, Q-140). The administrator acts as HR and creates the profile with the nurse's name, employee number and
official email; IT creates the Keycloak account with the same email and the Nurse role; at the nurse's first request of
a new sign-in the account is linked to the profile with that email (Q-146). API ✅ · UI ✅ (Nurses page, Admin only, Q-146)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-17.1 | The administrator creates or edits a nurse profile, with or without a department; a name blank or over 100 characters; an unknown department | 201 / 200, names stored trimmed, `Nurse.Created` / `Nurse.Updated` audited with the department only; 400 at the field; 400 "Department with ID … not found" and nothing stored | R-112 |
| F-17.2 | The administrator links a nurse account to a nurse profile; an unknown profile; one linked to another account | 200, `nurseId` on the account, the old nurse link dropped, `User.Linked` audited with the ids; 400 "Nurse with ID … not found"; 409 "… is already linked to another user" | R-112 |
| F-17.3 | The administrator lists the nurses or reads one | Each with their department and, while one is active, the department and end of their assignment | R-109 |
| F-17.4 | A doctor reads the records of a patient they have a counting appointment with, or one booked in their department | The list holds that patient's records, drafts included; reads by id and the history answer 200 | R-107 |
| F-17.5 | A nurse reads the records of a patient with a counting appointment booked in her department | As F-17.4 | R-107 |
| F-17.6 | A doctor or nurse outside the care team, or without a profile of their role or a department, lists or reads a patient's records | The list leaves them out; by id and history an empty 403, the same as for an unknown id; the patient and their appointments stay readable | R-107, R-111, R-112 |
| F-17.7 | A doctor of the department, without an own appointment with the patient, amends a draft | 200 and a new revision with that doctor as editor | R-107 |
| F-17.8 | The administrator assigns a nurse to another department until an end at most 14 days away | 201; it starts at once; the nurse reaches the other department's patients until just before the end; `Nurse.Assigned` audited with the ids and the end | R-109 |
| F-17.9 | An assignment without a department or end, an end without a time zone, in the past or more than 14 × 24 hours away, to the nurse's own department, or while one is active | 400 with the field or the reason; 409 "The nurse already has an active assignment; end it before making a new one"; nothing stored | R-109 |
| F-17.10 | The administrator ends an assignment early; ends one when none is active | 204, the access ends at once, `Nurse.AssignmentEnded` audited; 404 "The nurse has no active assignment" | R-109 |
| F-17.11 | A doctor outside the care team saves, signs or deletes a record: a draft, a signed record, a deleted draft or an unknown id | The same empty 403 for each; nothing changes, nothing is audited | R-107, R-111 |
| F-17.12 | A deleted draft is read by the care team and by others | 404 by id and the history still readable for the team; an empty 403 for others | R-105, R-107 |
| F-17.13 | Staff book an appointment for a patient, and later cancel it | The booking puts the patient in the booker's team and is audited with who booked; a cancelled or missed appointment no longer counts (Q-140 1, accepted) | R-108 |
| F-17.14 | A doctor moves to another department; a department is deleted; an appointment is given to another doctor | Appointments keep the department they were booked in; a department is deleted only after its staff left it (F-15.7): its former nurses have no access and its former doctors keep their own patients; an appointment given to another doctor takes that doctor's department | R-110 |
| F-17.15 | An administrator opens Nurses from the menu; a doctor, nurse or patient opens `/nurse` | The page and the menu item only for Admin; others get neither | R-067 |
| F-17.16 | The administrator opens the Nurses page; the list cannot be loaded | Every nurse in the API's order with her department, assignment and its end in the browser's time zone; a deleted department as "Unknown department"; on failure the reason instead of an empty table | R-064, R-125 |
| F-17.17 | The administrator creates a nurse or edits one; a name, email or employee number outside the API rules; the API refuses | Exactly the save body is sent; Edit reloads the nurse first and sends the stored values unchanged; a field outside the rules is refused at the field; a refusal shows its reason and keeps the form | R-059, R-061, R-062 |
| F-17.18 | The administrator assigns a nurse to another department with a date and a time; an end not after now or more than 14 × 24 hours away | The picker offers every department except the home one; the end is sent with the offset of that moment, across DST too; an end outside the window is refused at the field and nothing is sent | R-109, R-124 |
| F-17.19 | The administrator ends an assignment; cancels the confirmation; the assignment already ended | DELETE only after the confirmation, then no assignment shown; cancelled sends nothing; a 404 shows the reason and reloads the list | R-109, R-125 |
| F-17.20 | The administrator reads the Account column; edits a linked nurse | "Linked: <user name>" for a linked profile, "Waiting for first sign-in" before the first sign-in, without calling the user API; the email of a linked nurse is read-only; a 409 for a used email or number is shown at its field | R-112, R-127, R-129 |
| F-17.21 | A nurse signs in for the first time after her profile was created; her email is not verified, she has another role too, her account or the profile is already linked, or it is the same sign-in | Linked at the first request of a new sign-in to the unlinked profile with her email (trimmed, any letter case), audited as `User.AutoLinked` with the nurse id only, and reaches her care team's records; otherwise nothing is linked and nothing changes | R-112, R-128 |
| F-17.22 | An administrator removes a nurse link; the nurse signs in again; an administrator links a nurse again | The link stays removed at every later sign-in until an administrator links a nurse again; removing a patient link blocks only the patient link | R-126 |
| F-17.23 | An administrator links a nurse account to a profile with another email, or with none; links an account of another role (Doctor, Admin, Patient or none) to a nurse profile | 409 "The account's email does not match the nurse's email.", nothing linked; emails that differ only in letter case or outer spaces link; another role: 409 "Only an account with the Nurse role can be linked to a nurse.", nothing linked | R-112 |
| F-17.24 | The administrator creates a nurse without an email or employee number, with a malformed or too long one, or with one another nurse or a doctor uses | 400 naming the field; 409 "An employee with this email already exists." or "An employee with this employee number already exists.", naming no one; the email is stored trimmed in lower case and the number trimmed as typed | R-127 |
| F-17.25 | The administrator changes the email of a linked nurse, or another field of one | 409 "The email of a nurse who is linked to an account cannot be changed. Remove the link first.", nothing changes; other changes save, and `Nurse.Updated` lists which fields changed, never their values | R-128, R-112 |

### F-18 Doctor profiles and their accounts

Steps: the administrator acts as HR and creates the doctor profile with the doctor's name, department, services,
employee number and official email; IT creates the Keycloak account with the same email and the Doctor role; at the
doctor's first request of a new sign-in the account is linked to the profile with that email, as for nurses (F-17.21).
Only an administrator sees a doctor's email, employee number, linked account, birthday and home address (Q-147, Q-148). API ✅ · UI ✅ (Doctors page)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-18.1 | The administrator creates or edits a doctor without an email or employee number, with a malformed one, an email over 320 or a number over 20 characters | 400 naming the field, nothing stored; at the limits 201; the email is stored trimmed in lower case and the number trimmed as typed; `Doctor.Created` holds neither | R-130, R-133 |
| F-18.2 | The email or employee number is already used by another doctor or by a nurse; the email of a patient; the doctor's own values sent again | 409 "An employee with this email already exists." or "An employee with this employee number already exists.", naming no one, nothing stored; a patient's email is allowed; the own values save | R-133 |
| F-18.3 | The administrator changes the email of a linked doctor; gives a linked doctor without an email one; changes another field | 409 "The email of a doctor who is linked to an account cannot be changed. Remove the link first.", nothing changes; a doctor without an email may take only the account's email; other changes save and `Doctor.Updated` lists which fields changed, never their values | R-130, R-134, R-135 |
| F-18.4 | An administrator links a doctor account to a profile with another email or none; links an account of another role (Nurse, Patient or Admin); a link made before these rules is sent again | 409 "The account's email does not match the doctor's email." or "Only an account with the Doctor role can be linked to a doctor.", nothing linked; emails that differ only in letter case or outer spaces link and `User.Linked` is audited; the older link is kept | R-130 |
| F-18.5 | An administrator removes a doctor link; the doctor signs in again; an administrator links a doctor again | The link stays removed at every later sign-in until an administrator links a doctor again; removing a patient or nurse link blocks only that kind | R-131 |
| F-18.6 | A doctor signs in for the first time after the profile was created; the email is not verified, the account has another role too or a doctor or nurse link already, the profile is linked to another account, or it is the same sign-in; the audit entry cannot be saved | Linked at the first request of a new sign-in to the unlinked profile with that email (any letter case), audited as `User.AutoLinked` with the doctor id only, and reaches the department's records; a patient link does not stop it; otherwise nothing is linked; a failed save leaves the account unlinked until the next sign-in | R-130, R-134 |
| F-18.7 | A doctor, nurse or patient lists the doctors or reads one; an administrator does | Non-administrators get no email, employee number or linked user name in the JSON; the administrator gets all three, the user name left out before the first sign-in | R-132, R-136 |
| F-18.8 | The administrator opens the Doctors page, reads the Account column, edits a doctor, or gets a 409 | The Account column only for Admin: "Linked: <user name>" or "Waiting for first sign-in", without calling the user API; Edit reloads the doctor first; the email of a linked doctor with an email is read-only; a 409 shows its reason at the field and keeps the form | R-135, R-136 |
| F-18.9 | The database is migrated with doctors linked before these rules | Each linked doctor gets the account's email, trimmed in lower case, unless it is blank, used by a nurse or shared with another linked doctor's account; unlinked doctors stay without one | R-133, R-135 |
| F-18.10 | A doctor (also on their own profile), nurse or patient lists the doctors, reads one, opens the Doctors page or a doctor's View panel; an administrator does the same and edits a doctor | Every role but Admin gets only `id`, `firstName`, `lastName`, `departmentId` and `serviceIds` and sees no birthday or address column or line; the administrator gets and sees both, and an edit sends them back unchanged; no endpoint but `/api/Doctor` answers with a doctor's birthday or address; nurses store neither (Q-148 … Q-152) | R-068, R-137, R-059 |
| F-18.11 | Any role opens the Doctors page or a doctor's View panel; the service list is loading, fails or lacks a service; a service read or save fails elsewhere; an administrator edits a doctor while the list fails | The "Services" column and "Services:" line show the names, alphabetical and comma-separated; "No services", "Unknown service", "Services unavailable", nothing while loading; the same text in row and panel; never ids; an edit sends `serviceIds` unchanged; the API answer for doctors is unchanged (Q-150, Q-153 … Q-156) | R-065, R-138, R-064, R-059 |

### F-19 Vital signs and the nurse's draft

Steps: a nurse of the visit's department starts the draft or opens the doctor's, enters the vital signs and notes; the
doctor of the visit adds the diagnosis and treatment and signs. Both save the draft at the revision they saw; every
version names its editor with the role (Q-158 … Q-162). API ✅ · UI ✅ (Medical records page)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-19.1 | A linked nurse starts a draft for a started visit of her department (her own or her active assignment's); an unlinked nurse tries | 201; the record's doctor is the visit's doctor, revision 1 names the nurse, `MedicalRecord.Created` holds ids only (`CreatedByNurseId`); an unlinked nurse gets 403 "This account is not linked to a nurse profile" | R-142, R-112 |
| F-19.2 | A second draft is started for a visit that has a live draft, by the doctor or a nurse; the earlier draft was deleted or signed, or belongs to another visit | 409 "This visit already has a draft medical record", exactly one draft stays (also when two requests pass the check at once: the index `IX_MedicalRecords_AppointmentId_LiveDraft` refuses one with the same text); a deleted draft or a signed record does not block a new draft | R-122 |
| F-19.3 | A nurse saves vital signs and notes on a draft, sending the diagnosis and treatment back unchanged; the doctor saves any field, vital signs included | 200, a new revision naming the editor and the changed fields; "last edited" names only the latest editor; nothing changed gives no revision and no audit entry; the audit holds field names and ids, never a value | R-140, R-141, R-142 |
| F-19.4 | A nurse's save or new draft writes, changes or clears the diagnosis or the treatment | 403 "A nurse can change only vital signs and notes", nothing stored (vital signs in the same request neither) | R-140, R-141 |
| F-19.5 | A vital sign outside its limits (systolic 50–300, diastolic 20–200 mmHg, pulse 20–300 bpm, temperature 30.0–45.0 °C, SpO2 50–100 %, weight 0.2–500.0 kg), with a second decimal, one blood pressure value without the other, or the diastolic not below the systolic | 400 naming the field, nothing stored; at the limits stored as sent; every vital sign is optional, also to sign | R-143 |
| F-19.6 | A nurse in the patient's team through a visit of another department starts or saves a draft of a visit outside her departments; her assignment to that department starts or ends | 403 "A nurse can write only records of visits in her department", nothing changes; while the assignment is active she writes, after its end she does not | R-144, R-109 |
| F-19.7 | The nurse who started a draft deletes it; another nurse, or the nurse once the visit is outside her departments, tries; a nurse signs | 204, hidden and audited with `DeletedByNurseId`; otherwise 403 "Only the nurse who started the draft or the record's doctor can delete it"; signing stays the visit's doctor's (403 for a nurse) | R-105, R-144 |
| F-19.8 | Staff open a record's history; the patient reads a signed record a nurse edited | History shows "Doctor <name>" or "Nurse <name>" per version with the vital signs; the patient sees the vital signs with units but no nurse's name or id, and never a draft | R-142, R-101 |
| F-19.9 | The Medical records page as a linked nurse, an unlinked nurse and a doctor | The nurse gets Create and Edit (diagnosis and treatment read-only, sent back as loaded), never Sign or Delete; an unlinked nurse reads with the explanation; every form checks the API's limits; the table shows the vital signs with units | R-140, R-141, R-143, R-067 |
| F-19.10 | The database is migrated | Existing revisions keep their doctor; every revision names exactly one editor (`CK_MedicalRecordRevisions_OneEditor`); a database with two live drafts of one visit stops the migration with the visit's id | R-142, R-122 |

### F-20 Addenda and correction requests

Steps: a signed record is never edited. A doctor or nurse of the care team adds an addendum to it; the patient reads
the record with its addenda and may ask for a correction; a doctor of the care team accepts the request by writing the
addendum that corrects the record, or refuses it with a reason; the patient may withdraw an open request (Q-133,
Q-163 … Q-169). API ✅ · UI ✅ (Medical records page)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-20.1 | A doctor of the care team, not the record's author, adds an addendum to a signed record | 201; the addendum names the doctor, the field and the time; the signed content, revision and history stay as they were; `MedicalRecord.AddendumAdded` holds ids and the field only; the record lists its addenda oldest first | R-145, R-146 |
| F-20.2 | An addendum is sent for a draft | 409 "An addendum can be added only to a signed medical record", nothing stored | R-145 |
| F-20.3 | A doctor or nurse outside the care team, or anyone for an unknown record id, sends an addendum | 403 with an empty body, nothing stored | R-145, R-147 |
| F-20.4 | A patient or an administrator sends an addendum; anyone sends PUT or DELETE to an addendum | 403; PUT and DELETE are not routed, addenda never change | R-145, R-146 |
| F-20.5 | A nurse adds an addendum to a vital sign or the notes of a visit of her department; to the diagnosis or treatment; to a visit outside her departments; an unknown field | 201 with the nurse as author; 403 "A nurse can change only vital signs and notes"; 403 "A nurse can write only records of visits in her department"; 400 naming the fields; nothing stored on a refusal | R-145 |
| F-20.6 | The patient reads an own signed record with a nurse's addendum | The addendum's field, text, role and time, without the nurse's name or id | R-148 |
| F-20.7 | An addendum is added to an archived patient's signed record | 201, stored: the record stays correctable | R-146 |
| F-20.8 | A patient asks for a correction of an own signed record | 201, `Open`, the responsible doctor named; `MedicalRecord.CorrectionRequested` holds ids only, never the text | R-147, R-150 |
| F-20.9 | A patient asks for a correction of another patient's record, of an own draft, or of an unknown id; staff try | 403 with an empty body, nothing stored; a draft is never revealed | R-147, R-148 |
| F-20.10 | A second request is sent for a record with an open request, also two at once | 409 "This medical record already has an open correction request", one request stays (index `IX_CorrectionRequests_MedicalRecordId_Open`); after a decision or withdrawal a new one is allowed | R-149 |
| F-20.11 | A patient with 5 open requests sends a sixth; a text over 2000 characters, empty or blank; an archived patient asks | 409 "You already have 5 open correction requests"; 400; 409 for the archived patient; nothing stored | R-150 |
| F-20.12 | A doctor of the care team accepts an open request with an addendum | 200, `Accepted`, the addendum is written and linked to the request in one transaction; `MedicalRecord.CorrectionAccepted` holds ids only | R-149, R-146 |
| F-20.13 | A doctor of the care team refuses an open request with a reason; without one | 200, `Refused` with the reason, the record unchanged; 400 "A reason is required to refuse a correction request", the request stays open | R-149 |
| F-20.14 | A request already decided or withdrawn is accepted, refused or withdrawn; a doctor outside the team, a nurse, a patient or an administrator decides; an unknown request id | 409 "This correction request has already been decided", nothing changes; 403 for the others; two accepts at once write one addendum | R-147, R-149 |
| F-20.15 | The patient withdraws an own open request; another patient's | 200, `Withdrawn`, audited; 403 for another patient's | R-147 |
| F-20.16 | The patient lists their requests | Only their own, newest first, with the outcome ("Accepted by …", "Refused by …: reason") | R-147, R-148 |
| F-20.17 | A doctor lists requests; the Medical records page as a doctor | Only open requests of the care team's patients, oldest first, with Accept and Refuse; signed rows offer "Add addendum", the patient's rows "Request correction" | R-147, R-149 |
| F-20.18 | Add addendum is clicked again before the API answers, or while the saved dialog still closes; the save is refused; the dialog is opened again at once | One request and one addendum, which can never be deleted; after a refusal the input is kept and a new click sends it again; the reopened dialog is empty and works (Q-214); component tests, no scenario test | R-122, R-062 |

### F-21 Emergency access

Steps: a linked doctor or nurse outside a patient's care team opens emergency access to that patient with a reason;
for 24 hours they read what the team reads, without changing anything; every read is audited; the holder or an
administrator may end it early (Q-132, Q-170 … Q-174). API ✅ · UI ✅ (Medical records page)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-21.1 | A linked doctor or nurse outside the team opens access with a listed reason; a nurse without a department | 201; it starts now and ends exactly 24 hours later; `EmergencyAccess.Granted` on the patient with the grant's id, the reason and the end | R-152, R-153 |
| F-21.2 | The reason is missing or unknown; Other without a description, blank, under 10 or over 200 characters other than spaces, over 500 in all; a listed reason with a description | 400 naming the field or "With the reason Other, describe it in 10 to 200 characters other than spaces" / "A description is given only with the reason Other"; nothing stored, no audit | R-152 |
| F-21.3 | The holder reads the patient's list, a record by id and its history | 200, drafts and addenda included, a doctor also reads the patient's open correction requests, read only and labelled as reported by the patient, not confirmed, a nurse none (2026-12-23); each read audited as `EmergencyAccess.Read` with ids only; a team read is not an emergency read | R-152, R-153, R-156 |
| F-21.4 | The holder edits, signs or deletes a draft, creates a record, adds an addendum or decides a correction request | The same answer as without the access (the empty 403, or the create's own refusal); nothing changes | R-151 |
| F-21.5 | A read 1 µs before the 24 hours; at 24 hours; a second grant for the same patient while one is active; a new grant after the end | 200; the empty 403; 409 "You already have emergency access to this patient"; a new grant with a new reason and a new audit entry | R-153, R-155 |
| F-21.6 | The holder or an administrator ends the access; anyone else, or an unknown id; it is ended again; the former holder asks for a new one to the same patient | 204, the next read is the empty 403, `EmergencyAccess.Ended` says whether an administrator ended it; the same empty 403 for the others, the access stays; 409 "This emergency access has already ended"; after an administrator's end 409 "An administrator ended your emergency access to this patient. You can open a new one 24 hours after it was ended." until exactly 24 hours later, also from a new account on the same profile; after the holder's own end a new grant at once; another patient or person is not affected (Q-215) | R-153, R-155, R-156 |
| F-21.7 | An administrator or a patient opens one; an unlinked doctor or nurse; a patient in the caller's team, archived, unknown; a deactivated holder reads | 403 empty; 403 with "not linked"; 409 "This patient is already in your care team"; 409 "The patient is archived."; 404 "Patient with ID … not found"; 403 for the deactivated account and the empty 403 for a holder whose profile was unlinked (reads again once linked, within the 24 hours); nothing stored | R-153, R-154 |
| F-21.8 | A fourth active grant; two grants at the same moment while two are active | 409 "You already have 3 active emergency accesses"; exactly one is accepted, three stay active | R-155 |
| F-21.9 | A grant for one patient and another patient; another person asks for the status or ends it; the patient reads their own records | Nothing opens for the other patient or person; the status shows only the caller's own access; the patient's view is unchanged (Q-174) | R-153, R-156 |
| F-21.10 | The audit of an emergency read or of the grant fails; the administrator filters the audit log | 500 with no content and nothing stored, while the team still reads; the entries filter by patient and action, never with record content | R-152, R-154, R-155 |
| F-21.11 | The reason is sent | It is in the request body only: never in a log, a URL, the browser's storage or the page title | R-152 |
| F-21.12 | The Medical records page outside the team, during the access, at its end | "You are not in this patient's care team" with an "Emergency access" button; the dialog with the warning "Do not enter clinical information", disabled until a reason is chosen, one request per double click, a refusal keeps the input; the banner "Emergency access until <local time>, read only" with no write action; the records leave the screen at the end; patients and administrators are not offered it | R-151, R-153, R-154, R-155 |
| F-21.13 | The sample data | Nurse Carter holds an active access to Henry Walsh; Dr Holloway's access to Lucy Fletcher has ended | R-098, R-153 |
### F-22 Admission to a department

Steps: a doctor or nurse admits a patient to their own department under a responsible doctor of that department; a
doctor of the department discharges the patient, transfers them to another department or hands them to another doctor
(Q-178, Q-187, Q-188), and enters a transfer that was missed until after the discharge (Q-209). A mistaken admission is cancelled, a mistaken discharge is reopened and a
transfer to the wrong department undone by an administrator (Q-177, Q-180 … Q-185, Q-196). Until it is cancelled, a stay puts the patient in the care team
of its department, of its responsible doctor, of its former ones (Q-178), except through a corrected transfer (Q-196), and of every doctor with a draft or signed record on it that is not deleted (Q-177, Q-186, Q-194). A medical record may be written on
the stay instead of a visit (Q-179). API ✅ · UI ✅ (Admissions page, and the source of a record on the Medical records
page, Q-204 … Q-208)

| ID | Scenario | Expected | Risks |
|---|---|---|---|
| F-22.1 | A linked doctor or nurse of department X (a nurse also through her active assignment) admits a patient to X, under a responsible doctor of X with or without an account; now, or at a time up to exactly 24 hours back | 201; the stay is open from that time, stored in UTC; `Admission.Created` with ids, the department and the time only | R-157, R-160, R-163 |
| F-22.2 | An administrator, a patient; staff of another department, without a department or with an ended assignment; an unlinked account; a responsible doctor of another department; an unknown patient, department or type; a missing field; a time in the future, more than 24 hours back or without a time zone | Empty 403; 403 "You can admit a patient only to your own department"; 403 with "not linked"; 400 with the reason or naming the field; nothing stored, nothing audited | R-005, R-157, R-160 |
| F-22.3 | A second admission while one is open, also at the same moment; an admission before the end of the last stay, and exactly at its end; after a cancelled stay | 409 "The patient already has an open admission", exactly one stays open; 409 "The admission must not start before the end of the patient's last stay", and accepted; accepted (Q-182) | R-160 |
| F-22.4 | An open stay is cancelled by a doctor of its department, or by the nurse who admitted while the department is hers; by anyone else; the stay has a draft, a signed record or a deleted draft, also when a record is being written at that moment | 200, `Admission.Cancelled`; 403 "Only a doctor of the current department or the nurse who admitted the patient can cancel the admission", nothing changes (Q-183); 409 "The admission has a medical record and cannot be cancelled", the first of two requests wins (Q-180) | R-161, R-163 |
| F-22.5 | After an admission to X, and after the discharge, staff of X and the responsible doctor, also once that doctor works in another department, use the patient's records; staff elsewhere, also of that doctor's new department, do the same; the admission is cancelled | The list, the record, its history and, for doctors, the open correction requests all hold the patient's records, drafts included; a doctor of X edits a draft of an earlier visit elsewhere, a nurse of X gets 403 with the reason (Q-159); for the others the list leaves them out and every other call is the empty 403 of an unknown id; after the cancellation everybody whose only link was the stay is outside again, another stay or visit keeps the access. A doctor with an own draft or signed record on the stay keeps the access after changing department, with only a deleted draft they do not (Q-186, Q-194) | R-107, R-111, R-158, R-159 |
| F-22.6 | A doctor of the current department transfers the patient to department Y under a doctor of Y, now or up to exactly 24 hours back; hands the patient to another doctor of the same department; staff of another department, also of Y, a doctor who left or a nurse tries; the same department, the same doctor, an unknown department, a doctor who works elsewhere, a missing field; a time in the future, more than 24 hours back, without a time zone, or not after the admission, the last transfer, the last change of doctor and the last record of the stay that is not deleted (Q-197); without a time a stay that is over (with one see F-22.23), also when a discharge or the deletion of Y arrives together with the transfer | 200, the stay is in Y and shows the move with its time, `Admission.Transferred`; 200, no move is shown, `Admission.ResponsibleDoctorChanged` with both doctors (Q-187); 403 with the reason, empty for a nurse; 400 with the reason or naming the field; 409 "This admission is already discharged or cancelled", the first of two requests wins; a refusal changes nothing. From then on only Y's doctors act on the stay. Staff of Y gain the patient's records when the transfer is entered; staff of the former departments and former responsible doctors, also after changing department, keep them until the stay is cancelled (Q-178, Q-186, Q-188) | R-158, R-160, R-162, R-163 |
| F-22.7 | On a stay, from the admission on and also after the discharge, a doctor of its department starts a record; a nurse of the department starts one; staff of another department, also the responsible doctor who moved away; with both a visit and a stay, or neither; on another patient's, an unknown or a cancelled stay | 201, a draft of that doctor; 201, a draft of the doctor responsible at that moment, also when another becomes responsible later; 403 with the reason; 400 "A medical record needs exactly one source: an appointment or an admission"; 400; 409 "A medical record cannot be written on a cancelled admission"; nothing stored (Q-179). Records from before stay as they are | R-159, R-161 |
| F-22.8 | A doctor who has an open draft on the stay starts another, or a nurse starts one for them, also at the same moment; beside another doctor's draft, a deleted draft, a signed record, or a draft of a visit or another stay | 409 "The doctor already has a draft medical record for this admission", exactly one stays; 201 | R-161 |
| F-22.9 | The doctor named on the record signs it, also after the discharge, after the patient moved or after changing department; the responsible doctor of the moment, or a colleague, tries; a draft is saved after the discharge | 200; 403 "Only the doctor named on the record can sign it", it stays a draft; saved | R-100, R-159 |
| F-22.10 | The nurse whose department is stored on the record saves, deletes (her own draft) and adds an addendum, also after the patient moved; a nurse of the patient's new department tries; a nurse writes a diagnosis or a treatment | Accepted; 403 with the reason; 403 "A nurse can change only vital signs and notes"; nothing changes | R-140, R-159 |
| F-22.11 | A doctor of the stay's department discharges, now or at any past time after the admission; another doctor, also a responsible doctor who left the department; a time at or before the admission or the last transfer, or in the future; a stay that is already over, also when a discharge and a cancellation arrive together. An administrator reopens the latest discharge with a reason of 10 to 500 characters, also twice at the same moment (the second gets 409); reopens another state, an older stay, or a stay whose department was deleted | 200, `Admission.Discharged`; 403 with the reason; 400; 409 "This admission is already discharged or cancelled", the first end stays. 200, the stay is open again without a discharge time, `Admission.DischargeCorrected` with the earlier time and the reason; 409 with the reason | R-160, R-163 |
| F-22.12 | A nurse writes a draft on a stay, its doctor signs it, the patient reads | The draft is hidden from the patient (empty list, empty 403); the signed record shows the vital signs and the signing doctor, never the nurse (Q-161) | R-101 |
| F-22.13 | Staff read all stays; a patient reads their own; another patient's, a cancelled or an unknown one | Type, department, dates and responsible doctor, latest first; only their own, without cancelled ones; the same empty 403 for each, and none is listed | R-004, R-162 |
| F-22.14 | A doctor holding an emergency access admits the patient to their own department; the admission is cancelled before, or after, the 24 hours end | They read and write as the care team, no read audited as an emergency one; the access still counts toward the three; after the cancellation they only read, each read audited, until the 24 hours end; afterwards the empty 403 | R-151, R-155, R-157, R-158 |
| F-22.15 | Archiving a patient, deleting a department or a doctor with a stay; admitting or reopening for an archived patient; the same at the same moment | 409 while the stay is open, for a doctor named on it, also a former responsible one, always; 409 "The patient is archived."; the first of two requests wins, never both | R-019, R-044, R-160 |
| F-22.16 | An administrator corrects the last transfer, from X to the wrong department Y, naming Y, with a reason of 10 to 500 characters, on an open or a discharged stay; sends it twice, also at the same moment or together with another transfer; names a department where the patient is not; the stay never moved, is cancelled, or is open and X was deleted, also at the same moment; anyone else tries | 200, `Admission.TransferCorrected` with both departments and doctors, the time and the reason; the stay is back in X under its former responsible doctor with its status, and the move, with the changes of doctor made in Y, is no longer shown and limits no time. Staff of Y are outside at once unless another link keeps them (a visit, another stay, this stay earlier); a doctor of Y with a draft or signed record on the stay finishes it, and is outside once the only draft is deleted. The second request is 409 "The patient is not in this department"; 409 with the reason; 400 naming the field; empty 403; a refusal changes nothing. No record changes (Q-196, Q-198) | R-158, R-159, R-160, R-162, R-163, R-165 |
| F-22.17 | The sample data | Lucy Fletcher has an open stay in Cardiology, Henry Walsh a closed one in General Medicine | R-098 |
| F-22.18 | The Admissions page: every hospital role opens it, a person without one does not; the list, its filters, while it loads and when it fails | Patient with the date of birth, type, department, responsible doctor, status, local times and the transfers with their times; staff see the open stays of all departments first and filter by status, department and patient (Q-206); "The stays could not be loaded.", never an empty list; "Unknown department" for a deleted one | R-064, R-065, R-067, R-090 |
| F-22.19 | The actions offered on the page; `GET /api/User/me` and the stay as each role | A doctor transfers, changes the doctor, discharges and cancels open stays of their department and enters a missed transfer on a discharged one (Q-213); a nurse cancels only an admission of her own while the department is hers; an administrator reopens the patient's latest discharge and corrects a transfer; all others see none. `departmentIds` only in the caller's own profile, an active assignment included; `admittedByMe` only about the caller (Q-204, Q-205). The departments are asked again when a form or a dialog opens and after a refusal, so an ended assignment ends the actions | R-067, R-157, R-162, R-163 |
| F-22.20 | The forms of the page: admission, transfer, change of doctor, discharge, cancellation and the two corrections; two patients with the same name; a refusal; a double click; the stay changed meanwhile | Only the caller's departments and the doctors of the chosen one; no time means now (except a missed transfer, F-22.23), half a time is refused in the form; the dialog names patient, department and admission; the transfer dialog says that only an administrator corrects a wrong transfer (Q-208); one request; the API's reason, the input kept and the list reloaded; a discharge warns about unsigned drafts on this stay and never blocks | R-060, R-062, R-122, R-161, R-165, R-166 |
| F-22.21 | A patient opens the Admissions page, linked and unlinked | Their own stays without cancelled ones, no action, no filter and no request for other data; the explanation and no request for stays | R-067, R-162 |
| F-22.22 | The choice of the patient, also of two with the same name, and the source of a record on the Medical records page: a new record on a visit or a stay, also with equal ids; a stay with an open draft; the list; an edit | Each patient is offered with the date of birth (Q-208); one required field with the visits and the stays in the caller's departments, exactly the chosen source is sent; the stay with a draft of its doctor cannot be chosen and says why; the list names each record's own visit or stay, without its date when that cannot be loaded, "Not recorded" on an old one, never the stay's department; an edit does not change it | R-161, R-166, R-167 |
| F-22.23 | A transfer missed until after the discharge: a doctor of the stay's current department X enters the move to Y with its time, however late, also on an older stay, after a wrong transfer was corrected, and for a forgotten department in the middle; a doctor of Y, one who left X or a nurse tries; the same or an unknown department, a doctor who works elsewhere; a time not after the admission and the last transfer, at or after the discharge, in the future, without a time zone; a cancelled stay; an archived patient; twice at the same moment, or together with the discharge, the reopening, the archive or the deletion of Y; on the page, also when the stay changed meanwhile | 200, the stay is in Y and stays discharged with the same time, the move is shown at its time, `Admission.Transferred`; records and changes of doctor do not limit the time and no record changes. Staff of Y read the patient's records from the entry on and its doctors start new ones on the stay, staff of X only keep reading; staff of a corrected wrong department stay outside. 403 with the reason, empty for a nurse; 400 with the reason; 409 "This admission is already discharged or cancelled" or "The patient is archived."; a refusal changes nothing. Two entries store one move; with the discharge at the same moment it is kept only when its time is before the discharge; a transfer after the archive or the deletion is refused; before the archive both succeed, before the deletion the deletion is refused, because Y has a doctor (F-15.7). After a reopening Y's doctors act and the rules of an open stay apply (F-22.6). The dialog names the period, who will read the history and who corrects a mistake, and requires date and time (Q-209 … Q-213) | R-044, R-158, R-159, R-160, R-163, R-166, R-168 |

## 4. Synthetic data rules

| Rule | Why |
|---|---|
| Sample data is **deterministic**: the same seed day always gives the same data (dates are relative to the day the database is created, UTC). Automated tests do not use it: each test creates its own data with unique values (TEST_STRATEGY §6) | Bug reports against the sample data are reproducible |
| **Small and named, every case at least twice** (product owner, 2026-12-08, Q-128): 2 departments, 3 services, 2 doctors, 2 nurses, 2 patients and 2 admins, each patient with one appointment in every status over past and future days, and 2 medical records, one with a later revision. Lucy's signed record has one doctor's addendum and Henry has one open correction request (Q-133). Lucy has an open stay and Henry a closed one (F-22). Paging and performance need a separate, larger data set | Manual testers can tell the people apart and try every state; each case has a second one to compare with |
| **Identifiers that cannot be real**: record numbers `TEST-000123`, e-mail on the reserved `.test` domain, phone numbers from a reserved fictional range, no national ID numbers | No synthetic record can match a real person |
| Names and addresses come from a generator, never from a real list of people. Exception: the eight named sample accounts and their profiles are a fixed, hand-picked set of common English names (Q-128) | Same |
| No value has the form of a documentation ID (R, A or Q, a hyphen and three digits; Q, a hyphen and one letter; D, F or G with a number; UI-HP and the like): use `TEST-` numbers instead | Gate G4 (e) reads every line of the tests and would take it for a reference (Q-039) |
| The Keycloak sample users have fixed ids, one role each. Where the seed runs (local development, the E2E stack), it creates their local profiles with those ids and links each sample doctor and patient to their own account, a patient only to an account with the same email (Q-128, F-01.11). It writes only into an empty database and writes no audit entries. E2E scenarios never change a sample account's link: they create temporary accounts (TEST_STRATEGY §5) | R-008, R-097, R-098, R-099 |
| Production-like configuration loads **no** sample data; the generator runs only in development and test environments | R-029 |

## 5. Leakage checklist

Applied to every flow and every new endpoint. A "no" is a finding (SECURITY_TESTING §9).

| Channel | Check |
|---|---|
| Responses | Only fields the caller may see; no internal IDs or account links of others; lists filtered before paging |
| Errors | Same status for "missing" and "not yours"; no stack traces, SQL, connection strings or other patients' values |
| Logs | No clinical content, no tokens, no passwords, no names, e-mail addresses or phone numbers |
| Audit | Who and what, never clinical content |
| Telemetry | Traces and metrics carry IDs and routes, not personal data or query strings with personal data |
| Browser | Tokens in memory only; nothing clinical in `localStorage`, URLs or the page title |
| Configuration | No secrets in the repository; Swagger and sample data off outside development |
