# Security Testing

What the API must allow and refuse, and how we prove it. Risks referenced here are in
[RISK_REGISTER.md](RISK_REGISTER.md); identities and tooling in [TEST_STRATEGY.md](TEST_STRATEGY.md#5-test-identities).
Security tests are API-level tests tagged `[Trait("Category", "Security")]`.

## 1. Expected responses

| Situation | Status | Body must not contain |
|---|---|---|
| No token, or a token that fails validation | **401** | anything from the database |
| Valid token, role not allowed for the endpoint | **403** | anything from the database |
| Valid token, account deactivated | **403** (`title: "Account deactivated"`) | anything from the database |
| Patient asks for an ID that is not theirs — whether it exists or not | **403** | anything from the database |
| Staff asks for an ID that does not exist (patient registry, appointments, stays, catalogue) | **404** | stack trace, SQL, connection details |
| Doctor or nurse asks for a medical record outside their care team — whether it exists or not | **403**, empty body (Q-140 4, R-111) | anything from the database |
| Doctor or nurse writes (save, sign, delete, addendum, decide a correction) with an active emergency access | **403**, empty body, the same as outside the team (R-151) | anything from the database |
| Allowed | **2xx** | another patient's data (for patient callers) |

## 2. Role-by-endpoint matrix

Legend: **Yes** — allowed. **Own** — allowed only for the patient record linked to the caller; 403 for any
other ID, existing or not. **Own, signed only** — as Own, and a draft medical record does not exist for the
patient: their own draft gets the same 403 as any other id (R-101, Q-131). **Linked** — allowed only for a Doctor
account linked to a doctor profile; 403 otherwise. **Team** — allowed only for a record of a patient in the caller's
care team (Q-139, Q-140): the doctors of the patient's counting appointments and the doctors and nurses of the
departments they were booked in, and in the same way of the patient's stays that were not cancelled, with the former departments and responsible doctors (Q-178, Q-187), except of a corrected transfer (Q-196), and every doctor who has a draft or signed record on
the stay that is not deleted (Q-177, Q-186, Q-194); outside it, and for an unknown id, an empty 403, and a list leaves the record out
(R-107, R-111). Signing also needs the doctor of the record's appointment, or the doctor named on a stay's record (R-159), and
deleting a draft its author: another linked doctor gets 403 with the reason (R-100, R-105). **Team or emergency** — as
Team, or for a patient to whom the caller holds an active emergency access (Q-170): read only, for 24 hours, each read
audited on the patient (Q-172); it never counts as Team for a write or for deciding a correction request (R-151); a doctor reads the patient's open
correction requests under it (Q-170, 2026-12-23).
**Linked, outside the team** — a linked doctor or nurse, for a patient who is not in their care team (409 inside it).
**Holder** — only the holder of that emergency access; anyone else, and an unknown id, an empty 403 (R-156).
**Own department** — a linked doctor or nurse, only for a department they work in, a nurse also for her active
assignment's; 403 with the reason otherwise (R-157, R-163). **403** — refused. Every endpoint returns **401** for anonymous callers, and **403** for
deactivated accounts and for tokens without a hospital role (R-015: `DefaultPolicy` and `FallbackPolicy` in
`backend/api/Auth/Policies.cs`). Source: the `[Authorize]` attributes in `backend/api/Controllers/` and
`backend/api/Auth/Policies.cs`.

| Endpoint | Admin | Doctor | Nurse | Patient | No role | Risks |
|---|---|---|---|---|---|---|
| `GET /api/Appointment` | Yes | Yes | Yes | Own (filtered list) | 403 | R-002, R-169, R-175 |
| `GET /api/Appointment/{id}` | Yes | Yes | Yes | Own | 403 | R-002, R-004, R-169 |
| `POST /api/Appointment` | Yes | Yes | Yes | Own (`patientId` must be theirs) | 403 | R-002, R-089 |
| `PUT /api/Appointment/{id}` | Yes | Yes | Yes | 403 | 403 | R-014, R-088 |
| `PUT /api/Appointment/{id}` with `status: Completed` | 403 | Yes (once started) | 403 | 403 | 403 | R-014 |
| `POST /api/Appointment/{id}/cancel` | Yes | Yes | Yes | Own | 403 | R-002, R-004, R-169 |
| `POST /api/Appointment/{id}/correct-status` | Yes | 403 | 403 | 403 | 403 | R-005, R-022 |
| `DELETE /api/Appointment/{id}` | Yes | 403 | 403 | 403 | 403 | R-005 |
| `GET /api/Admission`, `GET /api/Admission/{id}` | Yes | Yes | Yes | Own, not cancelled (filtered list) | 403 | R-004, R-162 |
| `POST /api/Admission` | 403 | Own department | Own department | 403 | 403 | R-157, R-160 |
| `POST /api/Admission/{id}/transfer` | 403 | Own department | 403 | 403 | 403 | R-160, R-163 |
| `POST /api/Admission/{id}/responsible-doctor` | 403 | Own department | 403 | 403 | 403 | R-163 |
| `POST /api/Admission/{id}/discharge` | 403 | Own department | 403 | 403 | 403 | R-163 |
| `POST /api/Admission/{id}/cancel` | 403 | Own department | Own department, own admission only | 403 | 403 | R-163 |
| `POST /api/Admission/{id}/correct-discharge` | Yes | 403 | 403 | 403 | 403 | R-005, R-163 |
| `POST /api/Admission/{id}/correct-transfer` | Yes | 403 | 403 | 403 | 403 | R-005, R-163, R-165 |
| `GET /api/AuditLog` | Yes | 403 | 403 | 403 | 403 | R-005 |
| `GET /api/Department`, `GET /api/Department/{id}` | Yes | Yes | Yes | Yes | 403 | R-015 |
| `POST/PUT/DELETE /api/Department…` | Yes | 403 | 403 | 403 | 403 | R-005 |
| `GET /api/Doctor`, `GET /api/Doctor/{id}` | Yes | Yes | Yes | Yes | 403 | R-015, R-132, R-068 |
| `POST/PUT/DELETE /api/Doctor…` | Yes | 403 | 403 | 403 | 403 | R-005 |
| `GET /api/MedicalRecord` | 403 | Team or emergency (filtered list) | Team or emergency (filtered list) | Own, signed only (filtered list) | 403 | R-001, R-020, R-101, R-107 |
| `GET /api/MedicalRecord/{id}` | 403 | Team or emergency | Team or emergency | Own, signed only | 403 | R-001, R-004, R-020, R-101, R-107, R-111, R-152 |
| `POST /api/MedicalRecord` | 403 | Linked, own visit or stay's department | Linked, visit's or stay's department | 403 | 403 | R-010, R-021, R-122, R-140, R-144, R-159, R-161 |
| `PUT /api/MedicalRecord/{id}` | 403 | Linked, Team | Linked, Team, the record's department (visit's or stay's) | 403 | 403 | R-011, R-021, R-100, R-107, R-140, R-141, R-144, R-159 |
| `POST /api/MedicalRecord/{id}/sign` | 403 | Linked, Team | 403 | 403 | 403 | R-100, R-107, R-159 |
| `DELETE /api/MedicalRecord/{id}` | 403 | Linked, Team | Linked, Team, own draft | 403 | 403 | R-105, R-107, R-144, R-159 |
| `GET /api/MedicalRecord/{id}/history` | 403 | Team or emergency | Team or emergency | 403 | 403 | R-011, R-020, R-107, R-152 |
| `POST /api/MedicalRecord/{id}/addenda` | 403 | Linked, Team | Linked, Team, the record's department (visit's or stay's) | 403 | 403 | R-145, R-146, R-150, R-159 |
| `POST /api/MedicalRecord/{id}/correction-requests` | 403 | 403 | 403 | Own, signed only | 403 | R-147, R-148, R-150 |
| `GET /api/MedicalRecord/correction-requests` | 403 | Team or emergency (filtered list) | 403 | Own (filtered list) | 403 | R-147, R-148, R-156 |
| `POST /api/MedicalRecord/correction-requests/{id}/accept`, `POST /api/MedicalRecord/correction-requests/{id}/refuse` | 403 | Linked, Team | 403 | 403 | 403 | R-146, R-149 |
| `POST /api/MedicalRecord/correction-requests/{id}/withdraw` | 403 | 403 | 403 | Own | 403 | R-147, R-149 |
| `POST /api/EmergencyAccess` | 403 | Linked, outside the team | Linked, outside the team | 403 | 403 | R-151, R-152, R-153, R-154, R-155 |
| `GET /api/EmergencyAccess/patient/{id}` | 403 | Yes | Yes | 403 | 403 | R-156 |
| `POST /api/EmergencyAccess/{id}/end` | Yes | Holder | Holder | 403 | 403 | R-153, R-155, R-156 |
| `GET /api/Nurse`, `GET /api/Nurse/{id}`, `POST /api/Nurse`, `PUT /api/Nurse/{id}` | Yes | 403 | 403 | 403 | 403 | R-005, R-112 |
| `POST /api/Nurse/{id}/assignment`, `DELETE /api/Nurse/{id}/assignment` | Yes | 403 | 403 | 403 | 403 | R-005, R-109 |
| `GET /api/Patient` | Yes | Yes | Yes | 403 | 403 | R-003 |
| `GET /api/Patient/{id}` | Yes | Yes | Yes | Own | 403 | R-003 |
| `POST /api/Patient`, `PUT /api/Patient/{id}` | Yes | 403 | Yes | 403 | 403 | R-069 |
| `PUT /api/Patient/{id}` with a changed `email` | Yes (409 while the patient is linked to an account) | 403 | 403 (empty) | 403 | 403 | R-082, R-008 |
| `DELETE /api/Patient/{id}`, `POST /api/Patient/{id}/restore` | Yes | 403 | 403 | 403 | 403 | R-005, R-044 (DELETE archives the patient, Q-094) |
| `GET /api/Patient?archived=true` | Yes | 403 (empty) | 403 (empty) | 403 | 403 | R-085 |
| `GET /api/Service`, `GET /api/Service/{id}` | Yes | Yes | Yes | Yes | 403 | R-015 |
| `POST/PUT/DELETE /api/Service…` | Yes | 403 | 403 | 403 | 403 | R-005, R-016 |
| `GET /api/User/me` | Yes | Yes | Yes | Yes | 403 | R-007, R-015, R-157, R-162 |
| `GET /api/User`, `GET /api/User/{id}` | Yes | 403 | 403 | 403 | 403 | R-005 |
| `PUT /api/User/{id}/status`, `PUT /api/User/{id}/link` | Yes | 403 | 403 | 403 | 403 | R-005, R-008 |
| `GET /health`, `GET /alive` | anonymous allowed | | | | | – |

**How it is tested:** one data-driven test (`[Theory]`) generates a row per endpoint × identity from a
single table in code that mirrors this matrix. A new endpoint without a row fails the test, so the matrix
cannot silently fall behind the controllers. For the **Team** rows read by id the matrix checks only the refused
roles: with a missing id, an outsider gets the same empty 403 as a refused role, so the allowed doctors and nurses are
checked with members of a care team (§3, Care team).

## 3. Object-level access (BOLA)

Every **Own** and **Team** decision is made by one component, `IPatientAccessPolicy` (ARCHITECTURE.md §3). It is tested on
three levels:

- **Rules:** `PatientAccessPolicyTests` (unit) — each role and scope against own, foreign and missing ids.
- **Use:** `ArchitectureRulesTests` (unit) — fails when a controller decides ownership itself instead of asking
  the policy.
- **Behavior:** `BolaTests` (API) — the cases below, end to end.

For every endpoint marked **Own**, test with two linked patients A and B and one unlinked patient:

| Case | Expected |
|---|---|
| A requests A's record | 2xx, body contains only A's data |
| A requests B's record | 403 |
| A requests an ID that does not exist | 403 (same as B's — no ID probing, R-004) |
| A lists appointments / medical records / stays | Only A's items; none of B's IDs appear |
| A books an appointment with `patientId` = B | 403, and no appointment is created |
| A cancels B's appointment | 403, and B's appointment is unchanged |
| Unlinked patient lists | Empty list |
| Unlinked patient requests any ID | 403 |
| A Patient-only account with a verified email signs in, one active, unlinked patient has its email | Linked to that patient only (`UserAutoLinkTests`, Q-105); not with an unverified email, another role as well, or after an admin removed the link |
| A Nurse-only account with a verified email signs in, one unlinked nurse profile has its email | Linked to that profile only, `User.AutoLinked` audited with the nurse id (`UserAutoLinkTests`, `UserServiceTests`, Q-146); not with an unverified email, another role as well, a profile or account already linked, or after an admin removed the nurse link; an admin link to a profile with another email, or of an account whose role is not Nurse, is 409 |
| A Doctor-only account with a verified email signs in, one unlinked doctor profile has its email | Linked to that profile only, `User.AutoLinked` audited with the doctor id (`UserAutoLinkTests`, `UserServiceTests`, Q-147); not with an unverified email, another role as well, a doctor or nurse link already, a profile linked to another account, or after an admin removed the doctor link; a new admin link to a profile with another email, or of an account whose role is not Doctor, is 409 |
| A doctor, nurse or patient reads `GET /api/Doctor` or `GET /api/Doctor/{id}` | Only `id`, `firstName`, `lastName`, `departmentId`, `serviceIds` and `acceptsAppointments`: no `email`, `employeeNumber`, `linkedUserName`, `birthday` or `address`; only Admin gets them (`DoctorAdministrationTests`, Q-147, Q-148, Q-151, R-132, R-068) |
| A asks for their own cancelled stay (F-22.13) | 403 by id, the same as an unknown one, and not listed; staff see it (`AdmissionTests`, Q-181, R-162) |
| Staff requests an ID that does not exist | 404 |

"Unchanged" and "not created" are checked by reading the database or by a follow-up request as staff,
not assumed from the status code.

### Record author and editor (R-010, R-011)

Use two doctors D1 and D2, each linked to a doctor profile in the same department, so both are in the patient's care
team, and one unlinked doctor account:

| Case | Expected |
|---|---|
| D1 creates a record and sends `doctorId` = D2 in the body | 201, record `doctorId` = D1 |
| D1 attaches a record to D2's appointment for the same patient | 400, no record created |
| Unlinked doctor creates a record | 403, nothing created |
| Unlinked doctor edits, signs or deletes a record | 403 with an empty body (no care team, Q-140 4), nothing changed |
| D2 edits D1's draft | 200; `lastEditedByDoctorId` = D2; a new revision with editor D2 and the changed fields |
| Edit that changes nothing | 200; no new revision; no audit entry |
| History after one edit | 2 revisions: revision 1 = original content by the author, revision 2 = new content by the editor |
| Patient or Admin reads history | 403 |

### Drafts and signed records (R-100, R-101, R-105; RISK_REGISTER Q-131 … Q-136)

D1 writes the record on D1's own started visit; D2 is another linked doctor of the same department, so in the care
team (`RecordSigningTests`):

| Case | Expected |
|---|---|
| D1 creates a record without `appointmentId` | 400, nothing created |
| The patient reads their own draft, by id | 403 with an empty body, as for an unknown id; their list holds only signed records |
| D1 signs at the current revision | 200; `status` Signed, signer D1; `MedicalRecord.Signed` audited without clinical content |
| D2 signs D1's draft | 403 "Only the doctor of the record's appointment can sign it"; still a draft |
| Nurse, admin or patient signs or deletes | 403 with an empty body; nothing changes |
| Anyone edits or deletes a signed record | 409; content, history and audit unchanged |
| D1 saves with a revision someone else has replaced | 409 "Someone else saved this medical record in the meantime. Reload it and try again." |
| D2 deletes D1's draft | 403 "Only the doctor who wrote the draft can delete it" |
| D1 deletes D1's draft | 204; gone from list and by id (404), history kept, `MedicalRecord.DraftDeleted` audited |
| Admin deletes an appointment a record points to (signed or deleted draft) | 409; appointment and record stay |
| Admin deletes a completed appointment without a record, also while the doctor completes it | 409; the appointment stays (R-170) |

### Care team (R-107 … R-112; RISK_REGISTER Q-139, Q-140)

Two departments X and Y: doctor D1 and nurse NX work in X, doctor D2 and nurse NY in Y. Patient P was seen by D1
(a signed record and a draft), patient Q by D2 (`CareTeamAccessTests`, `NurseAdministrationTests`; the rules in
`PatientAccessPolicyTests` and `CareTeamServiceTests`):

| Case | Expected |
|---|---|
| D1 or NX lists, reads and reads the history of P's records | 200, drafts included |
| D2 or NY does the same | The list leaves P's records out (Q's are listed); by id and history an empty 403 |
| D1 asks for an unknown id; D2 for P's draft (read, history, save, sign, delete) | The same empty 403 |
| D2 saves, signs or deletes P's draft, signed record or deleted draft | An empty 403 for each; content, history and audit unchanged |
| P's deleted draft: D1 reads it, NX its history; D2 and NY the same | 404 and 200; an empty 403 |
| A nurse account without a profile, a nurse without a department, a doctor account linked only to a nurse profile | No record listed; an empty 403 by id and history |
| A doctor without a department | Their own patients only |
| A doctor of X without an own appointment with P amends P's draft | 200, a new revision with that doctor as editor |
| A doctor books an appointment for P, then cancels it | P's records open while it is booked; the booking is audited with the doctor; an empty 403 after the cancel |
| D1 moves to Y; a booking after the move | P's earlier visits stay in X (NX reads, NY does not); the new booking is in Y |
| A department is deleted, after its staff were moved (Q-223) | Its former nurses have no access; its former doctors keep their own patients |
| NY is assigned to X, then the assignment is ended early | NY reads P's records while assigned; an empty 403 at once after the end; `Nurse.Assigned`, `Nurse.AssignmentEnded` audited |
| An assignment without a department or end, an end without a time zone, in the past or 15 days away, a second while one is active | 400 with the field or reason; 409; nothing stored |
| The patient and P's appointments, read by NY | 200: the patient registry and appointments stay open to all staff (Q-139 5) |

**Through a stay** (R-158; RISK_REGISTER Q-177, Q-186). Patient P was seen only by D1 in X. Doctors D2 and D3 and nurse NY work in
Y, where P is admitted under D2; doctor DZ and nurse NZ work in Z (`StayAccessTests`, `CareTeamPropertyTests`; the rules in
`CareTeamServiceTests`):

| Case | Expected |
|---|---|
| D2, D3 or NY lists, reads and reads the history of P's records, before the admission; while P is admitted; after the discharge | The list without them and an empty 403; then 200, drafts included, and P's open correction requests for the doctors, in both |
| The admission is cancelled; the same with an earlier discharged stay or a booked visit in Y | D2, D3 and NY are outside again; they keep the access |
| DZ or NZ lists; reads, saves, deletes or adds an addendum, DZ also signs, on P's draft, signed record or an unknown id | The list leaves them out; the same empty 403 for each; nothing changes |
| D2 transfers P to Z under DZ; the admission is then cancelled (F-22.6) | DZ and NZ gain the access, D2, D3 and NY keep it; then all are outside (Q-178) |
| An administrator corrects the transfer to Z, also after a change of doctor there; the same when Z also has a visit, an earlier stay, or had this stay before (F-22.16) | DZ, NZ and the other doctors of Z are outside, D2, D3 and NY keep the access; Z keeps it too (Q-196) |
| D2 enters a missed transfer of P to Z after the discharge; the same after a wrong transfer to another department was corrected (F-22.23) | DZ and NZ are outside before it and in from the entry on, D2, D3 and NY keep the access, the wrong department stays outside (Q-209) |
| DZ enters that transfer to their own department, to read a former patient's history (F-22.23) | 403 with the reason; the stay, its audit and the access of Z are unchanged (R-168) |
| A nurse of Z started a draft for DZ before that correction (`StayRecordTests`) | The nurse gets an empty 403; DZ saves and signs it, starts no other (403 with the reason); after deleting the only draft DZ is outside (Q-198) |
| D2 hands P to another doctor of Y, then moves to another department (`CareTeamPropertyTests`) | D2 keeps the access (Q-186, Q-187) |
| P's draft on the stay was started before the transfer to Z: NY saves it; a nurse of Z saves it; the doctor named on it signs; Z's responsible doctor signs (`StayRecordTests`) | 200; 403 with the reason; 200; 403 with the reason (Q-179) |
| D2 moves to Z; the admission is then cancelled | D2 and Y keep the access, DZ gets none; then D2 has none |
| A doctor with an own draft or signed record on the stay moves to another department; with only a deleted draft (`StayRecordTests`) | They read and sign their own record, never a colleague's; no access (Q-194) |
| A doctor or nurse of another department, also with an emergency access, starts a record on the stay (`StayRecordTests`) | 403 with the reason; nothing stored (R-151, R-159) |
| D3 and NY save P's draft of the visit in X | 200; 403 "A nurse can write only records of visits in her department" |
| D2, holding an emergency access, admits P; the admission is cancelled within, or after, the 24 hours | Reads and writes as the team, nothing audited as an emergency read, the access still counts toward three; reads only, audited again; an empty 403 (`EmergencyAccessTests`, `EmergencyAccessHostTests`) |

### Emergency access (R-151 … R-156; RISK_REGISTER Q-170 … Q-174)

Department X: doctor D1, who wrote patient P's records. Department Y: doctor D2 and nurse NY, who hold an emergency
access to P in the cases below, and doctor D3 and nurse NY2, who never do (`EmergencyAccessTests`,
`EmergencyAccessHostTests`, `EmergencyAccessLimitTests`, `RecordAnswerPropertyTests` P3 and P7; the rules in
`EmergencyAccessServiceTests` and `PatientAccessPolicyTests`):

| Case | Expected |
|---|---|
| D2 or NY saves, signs or deletes P's draft, adds an addendum, accepts or refuses P's correction request | The empty 403 that D3 and NY2 get; content, history, requests and audit unchanged |
| D2 or NY creates a record for P's visit | The same answer, with its reason, that D3 and NY2 get; nothing stored |
| D2 lists P's records, reads one by id and its history | 200, drafts and addenda included; each read audited `EmergencyAccess.Read` on the patient, with ids only |
| D2 lists the open correction requests naming P (`patientId` does not narrow a team doctor's list) | 200, P's open requests only, oldest first, with their text; audited `EmergencyAccess.Read` (`CorrectionRequests`) without the text, an empty list too (Q-170, 2026-12-23) |
| D2 lists without a patient, or the open correction requests without a patient or naming another patient | The team's only: none of P's; nothing audited |
| NY lists the open correction requests naming P | An empty 403: a nurse sees no correction requests (Q-167) |
| D2 reads another patient's record; D3 reads P's, even with a body naming D2 as holder | An empty 403; D3's own grant is D3's |
| A reason missing or not listed; Other with fewer than 10 or more than 200 characters other than spaces; a description with a listed reason; more than 500 characters in all | 400 with the field or the rule; nothing stored, nothing audited |
| An administrator or a patient opens one; an unlinked doctor or nurse | An empty 403; 403 with the not-linked reason |
| D1 (in the team); an archived patient; an unknown patient; a second one to P; a fourth active one, also two at once | 409, 409, 404, 409, 409 with the reason; nothing stored |
| A nurse without a department | 201, then she reads P's records |
| 1 µs before 24 hours; at 24 hours; a new one after the end | 200; an empty 403; a new grant with its own reason and audit entry |
| The holder ends it; an administrator ends it; D3, NY or the patient ends it, or an unknown id | 204 and an empty 403 on the next read, `EmergencyAccess.Ended` audited; the same with the administrator; an empty 403, the access stays |
| The former holder asks again for P: within 24 hours of the administrator's end, also from a new account on the same profile, or while the administrator ends it; after exactly 24 hours; after their own end | 409 with the reason, nothing stored (R-155); 201; 201 |
| The audit store fails for a read; for the grant | 500 without content, the team still reads; 500 and nothing stored |
| The status endpoint for D2, D3, D1 and the patient | `Emergency` with its end; `None`; `CareTeam`; an empty 403 |
| A deactivated holder | 403 "Account deactivated" on the next read |
| The description given with Other | In the audit entry, never in a log entry |
| The patient's own list and record | Unchanged (Q-174 A) |

## 4. Token validation (R-006)

Each case must return **401** on a protected endpoint:

- No `Authorization` header; `Bearer` with an empty value; a non-JWT string
- Expired token (beyond the 30 s clock skew)
- Wrong issuer; wrong audience
- Signed with a different key; signature removed; `alg: none`
- Token that is not yet valid (`nbf` in the future)

## 5. Deactivated accounts (R-007)

A user deactivated through `PUT /api/User/{id}/status` gets **403 "Account deactivated"** on every
`/api/*` endpoint on their next request, including `GET /api/User/me`, with a token that is otherwise valid. A request whose
account check is still running at that moment is refused too (F-12.1). A deactivated doctor takes no new appointments (F-12.2).

## 6. Data exposure (R-017)

- Error responses for 400, 404, 409 and 500 contain no stack trace, SQL, connection string or token.
- A patient's responses never contain another patient's ID, name or medical content.
- Logs written during a security test contain no access tokens or passwords.

**How it is tested** (`DataExposureTests`, decisions in RISK_REGISTER Q-047):

- Every error body `ErrorContractTests` and `DataExposureTests` read holds only the ProblemDetails members
  `type`, `title`, `status`, `detail`, `instance`, `traceId` and `errors`, and none of the patterns in `Leaks.cs`
  (a JWT or `Bearer` value, token claims, a password, a stack frame or source line, an exception type, SQL, a
  database error, a connection string), nor the test run's connection string or database password. Error bodies read
  by other test classes (e.g. the 403 "Account deactivated" in `AccountStateTests`) are not checked this way. A 500 is produced
  twice without changing production code: an audit store that throws, and a database that cannot be reached.
- A patient calls every endpoint the matrix lets a patient use (own data, filtered lists, the catalogue lists and
  items, booking and cancelling their own appointment) and another patient's items and writes; the joined bodies
  contain their own name, e-mail and diagnosis (the positive control) and none of another patient's. The ownership
  403s are empty. Not checked: another patient's numeric ID in a body (an ID can equal an unrelated record's ID), and
  F-10.4's "no internal fields" (R-054's DTO tests).
- A log capture of every level (`LogCapture.cs`) records what the API host writes while it handles the token cases,
  the whole authorization matrix and the patient's requests; no entry holds a token, its claims, a password or the
  connection string. A control line written at Debug proves that the capture and the patterns see such a value.

### Other websites in the browser (R-178)

Only the web application's address (`Cors:AllowedOrigins`) gets `Access-Control-Allow-Origin`, on an answer and on the
browser's preflight request. Another site, port or scheme, an address that only starts like the allowed one, and `null` get
no such header (`CorsTests`).

## 7. Over-posting (R-016)

For endpoints that bind an entity directly (`POST/PUT /api/Service`), send extra properties
(`id`, `patients`, `doctorServices`) and assert that only the documented fields change.

## 8. Secrets (R-012)

gitleaks runs on every pull request. A finding blocks the merge. A leaked secret is rotated, not just
deleted — git history keeps it.

## 9. Handling a security finding

1. A failing security test, or an agent finding, is recorded as **unrated** using the finding template in
   [QUALITY_GATES.md](QUALITY_GATES.md#6-templates).
2. `qe-analyst` may propose an Impact and Likelihood; the **test owner** sets the rating.
3. The fix and the test that proves it land in the same pull request.
4. The test is never changed to match the insecure behavior.
