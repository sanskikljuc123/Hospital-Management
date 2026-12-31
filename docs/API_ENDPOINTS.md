# API Endpoint Inventory

Base URL: `http://localhost:5117` (docker-compose and Aspire). Interactive version: `/swagger`. Machine-readable
contract: `contracts/openapi.json`, generated from the API and kept equal to it by the API tests; the frontend
tests check their requests and mocks against it (docs/testing/TEST_STRATEGY.md §2, R-061).

## Conventions

- **Authentication.** Every `/api/*` endpoint requires `Authorization: Bearer <access token>` issued by
  Keycloak realm `HospitalRealm` with audience `hospital-api`. Only `/health`, `/alive` and Swagger are anonymous.
- **Roles.** `Admin`, `Doctor`, `Nurse`, `Patient` (Keycloak realm roles). Every `/api/*` endpoint also
  requires **one of these roles**: a valid token without a hospital role gets 403 everywhere, including
  `/api/User/me`. "Any" below means any user with a hospital role. "Staff" means Admin, Doctor or Nurse.
- **Doctor profile.** Writing medical records needs a Doctor account linked to a doctor record, at its first
  sign-in by its official email or by an administrator (`PUT /api/User/{id}/link` with `doctorId`). An unlinked doctor gets 403. The author and editor of a record
  are always taken from that link, never from the request.
- **Own data.** A user with only the `Patient` role is limited to the patient record an admin linked to their
  account (`PUT /api/User/{id}/link`). Until linked, they see empty lists and get 403 on individual records.
  A patient gets 403 for any patient, appointment, stay or medical record id that is not theirs, whether or not it
  exists, so ids cannot be probed. Staff get 404 for an id that does not exist.
- **Common responses.** Since 2026-11-23 every error that has a reason to give is ProblemDetails
  (application/problem+json) with the message in `detail`; model validation adds `errors` per field. Which
  action returns which error is in `contracts/openapi.json`.

  | Status | Meaning | Body |
  |---|---|---|
  | 400 | Validation failed, or a business rule was violated | ProblemDetails (`errors` per field for validation) |
  | 401 | Missing, expired or invalid token | empty |
  | 403 | The role or ownership check failed, or a non-admin changes a patient's email (Q-073) | empty, on purpose: it reveals nothing about the record (R-004) |
  | 403 | Refused for a stated reason: account deactivated, account not linked to a doctor profile, only a doctor may mark an appointment `Completed` | ProblemDetails |
  | 404 | Record not found | ProblemDetails |
  | 409 | Conflict: double booking, duplicate name, the record is still referenced by other data, or the email of a patient linked to an account is changed | ProblemDetails |

- **Formats.** JSON, camelCase. Dates are ISO 8601 and stored in UTC. Enums are strings.
- **Time zones.** An appointment time (`scheduledAt`) must say which time zone it is in: end it with `Z`
  (`2027-03-01T08:00:00Z`) or an offset (`2027-03-01T09:00:00+01:00`). A time without one
  (`2027-03-01T09:00:00`) is refused with 400, because it could mean UTC or the clinic's local time. The
  response always returns the time in UTC (`…Z`); the client converts it for display.

## Health

| Method | Path | Purpose | Auth | Output |
|---|---|---|---|---|
| GET | `/health` | Readiness: process and database reachable; `Degraded` when notifications failed in the last 24 h or delivery has stopped (due > 10 min) | Anonymous | `Healthy` / `Degraded` (200), `Unhealthy` (503) |
| GET | `/alive` | Liveness: process responds | Anonymous | `Healthy` (200) |

## Doctors — `/api/Doctor`

The administrator acts as HR: a doctor profile carries the doctor's official email and employee number, and the
account with that email and the Doctor role alone is linked to it at the first request of a new sign-in (see Users,
Q-147). Only an administrator gets the whole `DoctorDto`; every other role gets the directory entry: `id`, `firstName`,
`lastName`, `departmentId`, `serviceIds` and `acceptsAppointments` (false while the doctor's account is deactivated, Q-219), without the HR data, the birthday and the address (Q-148, Q-151).

| Method | Path | Purpose | Roles | Input | Output |
|---|---|---|---|---|---|
| GET | `/api/Doctor` | List doctors; for Admin with the birthday, address, email, employee number and the user name of the linked account (left out until the first sign-in), for every other role the directory entry only | Any | – | `DoctorDto[]` |
| GET | `/api/Doctor/{id}` | Get one doctor, as in the list | Any | – | `DoctorDto` |
| POST | `/api/Doctor` | Create a doctor and assign services (400 for an unknown department or service, a missing, malformed or too long email, or a missing or too long employee number; 409 "An employee with this email already exists." or "An employee with this employee number already exists." when a doctor or a nurse has it) | Admin | `DoctorCreationDto` | 201 + `DoctorDto` |
| PUT | `/api/Doctor/{id}` | Update a doctor and replace their services (400 and 409 as for POST; 409 "The email of a doctor who is linked to an account cannot be changed. Remove the link first."; a linked doctor without an email may be given only the account's email) | Admin | `DoctorCreationDto` | `DoctorDto` |
| DELETE | `/api/Doctor/{id}` | Delete a doctor (409 if they have appointments or records, or are named on an admission) | Admin | – | 204 |

Create, update and delete are audited (`Doctor.*`) without the email or number; `Doctor.Updated` lists which fields
changed, never their values. The email is stored trimmed in lower case and the employee number trimmed; both are
unique across doctors and nurses, and a patient may have the same email.

```jsonc
// DoctorCreationDto (id is ignored; firstName, lastName, email and employeeNumber are required;
// email at most 320 characters, employeeNumber at most 20)
{ "firstName": "John", "lastName": "Doe", "birthday": "1980-01-01",
  "address": "123 Main St", "departmentId": 1, "serviceIds": [1, 2],
  "email": "john.doe@hospital.test", "employeeNumber": "TEST-D0001" }

// DoctorDto, for Admin; every other role gets { id, firstName, lastName, departmentId, serviceIds }
{ "id": 1, "firstName": "John", "lastName": "Doe", "birthday": "1980-01-01T00:00:00Z",
  "address": "123 Main St", "departmentId": 1, "serviceIds": [1, 2],
  "email": "john.doe@hospital.test", "employeeNumber": "TEST-D0001", "linkedUserName": "john.doe" }
```

## Patients — `/api/Patient`

| Method | Path | Purpose | Roles | Input | Output |
|---|---|---|---|---|---|
| GET | `/api/Patient` | List active patients, by last name, then first name. `?archived=true` lists the archived ones instead, for an Admin only (403 with an empty body for other staff, Q-095 C) | Staff | Query: `archived` (optional) | `PatientDto[]` |
| GET | `/api/Patient/{id}` | Get one patient, also an archived one (`archivedAt` set) | Staff; Patient (own record only) | – | `PatientDto` |
| POST | `/api/Patient` | Register a patient (400 for an unknown service, a missing email, a blank or too long name, a date of birth in the future or more than 130 years ago, or a phone that is not E.164; 409 if another patient, also an archived one, has the email) | Admin, Nurse | `PatientCreationDto` | 201 + `PatientDto` |
| PUT | `/api/Patient/{id}` | Update a patient (409 "The patient is archived." for an archived patient, Q-095 C; 400 as for POST; 403 with an empty body when a non-admin changes the email, Q-073; 409 "The email of a patient who is linked to an account cannot be changed. Remove the link first." when the patient is linked to an account and the email changes, Q-074; 409 if another patient has the email). A Nurse edits the other fields and sends the email unchanged | Admin, Nurse | `PatientCreationDto` | `PatientDto` |
| DELETE | `/api/Patient/{id}` | **Archive** the patient: they stay, with their appointments and records, and are left out of lists, bookings, new records and new account links (Q-094, ARCHITECTURE D-14). 404 for a missing or an already archived patient; 409 "The patient has future appointments. Cancel them before archiving the patient." while a Scheduled or Confirmed appointment starts later; 409 "The patient has an open admission. Discharge the patient before archiving." | Admin | – | 204 |
| POST | `/api/Patient/{id}/restore` | Restore an archived patient (404 for a missing patient; 409 "The patient is not archived." for an active one) | Admin | – | `PatientDto` |

Create, update, archive and restore are audited (`Patient.Created`, `Patient.Updated`, `Patient.Archived`,
`Patient.Restored`) with ids and changed field names only, never personal data.

The patient model (RISK_REGISTER Q-094, Q-095, Q-016): `firstName` and `lastName` are required, stored trimmed, at most
100 characters each after trimming; `dateOfBirth` is a date without time (`"YYYY-MM-DD"`), not after today's UTC date
and at most 130 years before it (both limits valid); `phone` is required international text in E.164 form: `+`, a
country code that does not start with 0, 8 to 15 digits in all. An archived patient cannot be booked (409 "The patient is
archived." on `POST /api/Appointment`), reopened by a status correction, given a new medical record or linked to a new
account; an existing link stays.

One patient per email (RISK_REGISTER Q-053, Q-054, Q-056): the email is required, stored without surrounding spaces and
in lower case, and compared the same way. A create, or an update to another patient's email, gets 409 with the detail
"A patient with this email is already registered." and nothing is saved or audited; an update that keeps the
patient's own email (in any case) is allowed. A unique index on the email decides between two requests at the same
moment, with the same detail.

```jsonc
// PatientCreationDto (every field is required)
{ "firstName": "Lucy", "lastName": "Fletcher", "dateOfBirth": "1988-04-12", "phone": "+447700900101",
  "email": "lucy.fletcher@hospital.test", "serviceId": 1 }

// PatientDto — archivedAt is null for an active patient
{ "id": 1, "firstName": "Lucy", "lastName": "Fletcher", "dateOfBirth": "1988-04-12", "phone": "+447700900101",
  "email": "lucy.fletcher@hospital.test", "serviceId": 1, "serviceName": "Cardiology consultation", "archivedAt": null }
```

## Services — `/api/Service`

| Method | Path | Purpose | Roles | Input | Output |
|---|---|---|---|---|---|
| GET | `/api/Service` | List medical services | Any | – | `ServiceDto[]` |
| GET | `/api/Service/{id}` | Get one service | Any | – | `ServiceDto` |
| POST | `/api/Service` | Create a service (400 for an unknown department) | Admin | `ServiceDto` | 201 + `ServiceDto` |
| PUT | `/api/Service/{id}` | Update a service (the route id wins over the body id) | Admin | `ServiceDto` | `ServiceDto` |
| DELETE | `/api/Service/{id}` | Delete a service; **409 while patients or doctors still use it** (it never deletes them) | Admin | – | 204 |

Only `name`, `description` and `departmentId` can be set; any other field in the body is ignored.
Create, update and delete are audited (`Service.*`).

```jsonc
// ServiceDto (id is ignored on input; name is required)
{ "id": 1, "name": "Cardiac consultation", "description": "...", "departmentId": 1 }
```

## Departments — `/api/Department`

| Method | Path | Purpose | Roles | Input | Output |
|---|---|---|---|---|---|
| GET | `/api/Department` | List departments | Any | – | `DepartmentDto[]` |
| GET | `/api/Department/{id}` | Get one department | Any | – | `DepartmentDto` |
| POST | `/api/Department` | Create a department (409 on duplicate name) | Admin | `DepartmentDto` | 201 + `DepartmentDto` |
| PUT | `/api/Department/{id}` | Update a department | Admin | `DepartmentDto` | `DepartmentDto` |
| DELETE | `/api/Department/{id}` | Delete a department. 409 "The department has an open admission and cannot be deleted" while a patient is admitted to it, then 409 "The department still has doctors, nurses or services. Move them to another department, and end temporary assignments to it, before deleting it." while it has a doctor, a nurse, a service or an active temporary assignment (Q-222) | Admin | – | 204 |

```jsonc
// DepartmentDto (id is ignored on input)
{ "id": 1, "name": "Cardiology", "description": "Heart and vascular care" }
```

The web application has no Departments page: it reads the list for the department column and picker of the Doctors
and Services pages. **New departments are added through Swagger** (`POST /api/Department`, Admin). `Seed.cs` adds
departments only to an empty database, so a department added there does not reach an existing one (RISK_REGISTER Q-117).

## Appointments — `/api/Appointment`

| Method | Path | Purpose | Roles | Input | Output |
|---|---|---|---|---|---|
| GET | `/api/Appointment` | List appointments | Staff (all); Patient (own only) | Query: `patientId`, `doctorId`, `from`, `to`, `open`, `doctorInactive` (all optional; `patientId` is forced for patients; `open=true` keeps only `Scheduled` and `Confirmed`; `doctorInactive=true` keeps only those of a doctor whose account is deactivated, and is ignored for patients) | `AppointmentDto[]` |
| GET | `/api/Appointment/{id}` | Get one appointment | Staff; Patient (own only) | – | `AppointmentDto` |
| POST | `/api/Appointment` | Book an appointment. Must be in the future; 409 if the doctor is busy in that slot or takes no new appointments ("This doctor takes no new appointments. Choose another doctor.", Q-219) or does not offer the chosen service ("This doctor does not offer this service. Choose another service or another doctor.", Q-221). A patient (without a staff role) books only 30 minutes (400 "A patient can book only 30-minute appointments") and at most 3 upcoming visits (409 "You already have 3 upcoming appointments. Cancel one before booking another.") | Staff (any patient); Patient (self only) | `AppointmentCreateDto` | 201 + `AppointmentDto` |
| PUT | `/api/Appointment/{id}` | Reschedule, reassign or change status, following the lifecycle below. `version` is required (400 without it) and must be the stored one (409 "Someone else changed this appointment in the meantime. Reload it and try again." otherwise) | Staff (`Completed`: Doctor only) | `AppointmentUpdateDto` | `AppointmentDto` |
| POST | `/api/Appointment/{id}/cancel` | Cancel; only a Scheduled or Confirmed appointment that has not started (409 otherwise) | Staff; Patient (own only) | – | `AppointmentDto` |
| POST | `/api/Appointment/{id}/correct-status` | Correct a final status set by mistake (see *Status corrections*) | Admin | `AppointmentStatusCorrectionDto` | `AppointmentDto` |
| DELETE | `/api/Appointment/{id}` | Hard delete; 409 for a completed appointment (Q-215) and for one with medical records (Q-134) | Admin | – | 204 |

Create, update, cancel and delete are audited. Create and update also notify the patient through `INotificationService`.

`notes` are for staff: in every answer to a patient without a staff role they are null, whatever is stored (Q-214).

Every `AppointmentDto` carries `version`: 1 when booked, one higher after every stored change (`PUT`, cancel, status
correction); a refused change keeps it. A `PUT` sends the version it was based on, so a save never overwrites a
colleague's change unseen (R-088). The version is compared under the appointment's row lock.

### Appointment lifecycle

```
 book ──▶ Scheduled ⇄ Confirmed ──┬──▶ Cancelled   (before the start; patient for own, or staff)
                                  ├──▶ Completed   (doctor, once it has started)
                                  └──▶ NoShow      (staff, once it has started)
```

| Rule | Response when broken |
|---|---|
| `Completed`, `NoShow` and `Cancelled` are final. Only `notes` can still change; any other field or status change is refused. | 409 |
| `Scheduled` ⇄ `Confirmed` at any time. | – |
| `Cancelled` only before `scheduledAt` (both through `PUT` and `/cancel`). | 409 |
| `Completed` only by a Doctor and only once `scheduledAt` has passed. | 403 (not a doctor), 409 (not started) |
| `NoShow` only once `scheduledAt` has passed, and never when a medical record is linked to the appointment (the visit is documented). | 409 |
| Changing `doctorId`, `serviceId`, `scheduledAt` or `durationMinutes` (moving) is allowed only while `Scheduled` or `Confirmed`, only **before** the current `scheduledAt` (a started visit is closed with `Completed` or `NoShow`, not moved), only into the future, and must not be combined with a final status. | 400 (new time in the past), 409 (already started, with final status, or doctor busy) |
| A doctor never has two overlapping appointments that are not cancelled, also when two bookings or moves arrive at the same moment: the database decides, and every request but one gets the same 409 as a busy slot. A rare 409 "another change … was saved at the same moment" means the same thing: reload and try again. | 409 |
| A doctor whose account is deactivated takes no new appointments: none is booked or moved with them, given to them, reopened or confirmed. What they have can be cancelled, closed or given to another doctor (Q-219). | 409 |
| An appointment with a service is booked with, or changed to, only a doctor who offers that service. An appointment keeps the doctor and service it already has when the doctor stops offering it, also when it is moved in time or reopened. The service stays optional (Q-221). | 409 |
| A moved appointment always goes back to `Scheduled` and has to be confirmed again. | – |

### Status corrections

A final status set by mistake is not changed with `PUT`. An admin corrects it with
`POST /api/Appointment/{id}/correct-status` and a reason (10–500 characters, 400 otherwise):

| From | To | Condition |
|---|---|---|
| `NoShow` | `Completed` | – (e.g. the patient arrived late and was seen) |
| `Completed` | `NoShow` | No medical record is linked to the appointment (e.g. the wrong appointment was marked as completed). A documented visit took place and stays `Completed` |
| `Cancelled` | `Scheduled` | The appointment has not started, the doctor is still free in that slot and still takes appointments |

Any other correction, or a correction of an appointment that is not final, returns 409. Each correction is
audited as `Appointment.StatusCorrected` with the old status, the new status and the reason, and the
patient is notified.

```jsonc
// AppointmentStatusCorrectionDto
{ "status": "Completed", "reason": "Patient arrived 10 minutes late, examination was done" }
```

```jsonc
// AppointmentCreateDto
{ "patientId": 1, "doctorId": 1, "serviceId": 1, "scheduledAt": "2027-03-01T09:00:00Z",
  "durationMinutes": 30, "reason": "Checkup" }

// AppointmentUpdateDto
{ "doctorId": 1, "serviceId": 1, "scheduledAt": "2027-03-01T10:00:00Z", "durationMinutes": 45,
  "status": "Confirmed", "reason": "Checkup", "notes": "Bring previous results" }

// AppointmentDto — status: Scheduled | Confirmed | Completed | Cancelled | NoShow
{ "id": 1, "patientId": 1, "patientName": "Lucy Fletcher", "doctorId": 1, "doctorName": "Oliver Bennett",
  "serviceId": 1, "serviceName": "Cardiology consultation", "scheduledAt": "2027-03-01T09:00:00Z",
  "durationMinutes": 30, "status": "Scheduled", "reason": "Checkup", "notes": null,
  "createdAt": "2026-11-12T12:45:43Z", "updatedAt": null }
```

## Medical records — `/api/MedicalRecord`

Admins have no access to clinical content. A doctor or nurse reaches only the records of patients in their **care
team** (RISK_REGISTER Q-139, Q-140): the doctor of each of the patient's `Scheduled`, `Confirmed` or `Completed`
appointments, and the doctors and nurses of the department stored on it (the doctor's department when it was booked;
a nurse's department includes an active temporary assignment, see Nurses); in the same way the responsible doctor and
the department of each of the patient's stays that was not cancelled, also the former ones after a transfer or a change of doctor
(Q-178, Q-187) unless an administrator corrected the transfer (Q-196), and every doctor with a draft or signed record on
the stay that is not deleted (Q-177, Q-186, Q-194). The care team is checked first on every
endpoint below: outside it, and for an id that does not exist, the answer is 403 with an empty body and nothing
changes; a list simply leaves the record out. A doctor or nurse without a linked profile, or a nurse without a
department, reaches no record.

| Method | Path | Purpose | Roles | Input | Output |
|---|---|---|---|---|---|
| GET | `/api/MedicalRecord` | List records, drafts included for the care team | Doctor, Nurse (care team; with `patientId`, also under an own emergency access); Patient (own signed records only) | Query: `patientId` (optional; forced for patients) | `MedicalRecordDto[]` |
| GET | `/api/MedicalRecord/{id}` | Get one record | Doctor, Nurse (care team or own emergency access); Patient (own signed records only) | – | `MedicalRecordDto` |
| POST | `/api/MedicalRecord` | Create a draft. A doctor writes for an own visit or on a stay in their department; a nurse writes vital signs and notes for a visit or a stay of her department (Q-158 … Q-162, Q-179) | Doctor (linked; stay's department); Nurse (linked, care team, visit's or stay's department) | `MedicalRecordCreateDto` | 201 + `MedicalRecordDto` |
| PUT | `/api/MedicalRecord/{id}` | Update diagnosis, treatment, notes and vital signs. Any doctor of the care team may edit a draft; a nurse of the visit's or stay's department changes only vital signs and notes; every change becomes a new revision | Doctor (linked, care team); Nurse (linked, care team, visit's or stay's department) | `MedicalRecordUpdateDto` | `MedicalRecordDto` |
| GET | `/api/MedicalRecord/{id}/history` | Every version of the record, oldest first, with who changed what and when, also of a deleted draft | Doctor, Nurse (care team or own emergency access) | – | `MedicalRecordRevisionDto[]` |
| POST | `/api/MedicalRecord/{id}/addenda` | Add an addendum to a signed record; the signed content never changes (Q-133, Q-163) | Doctor (linked, care team); Nurse (linked, care team, visit's or stay's department; vital signs and notes only) | `MedicalRecordAddendumCreateDto` | 201 + `MedicalRecordAddendumDto` |
| POST | `/api/MedicalRecord/{id}/correction-requests` | The patient asks for a correction of an own signed record | Patient (own signed records only) | `CorrectionRequestCreateDto` | 201 + `CorrectionRequestDto` |
| GET | `/api/MedicalRecord/correction-requests?patientId=` | A patient's own requests, newest first; a doctor's open requests of the care team's patients, oldest first; a doctor holding an emergency access to `patientId`: that patient's open requests, oldest first, audited (Q-170) | Doctor (linked); Patient (own only) | – | `CorrectionRequestDto[]` |
| POST | `/api/MedicalRecord/correction-requests/{id}/accept` | Accept an open request by writing the addendum that corrects the record | Doctor (linked, care team) | `MedicalRecordAddendumCreateDto` | `CorrectionRequestDto` |
| POST | `/api/MedicalRecord/correction-requests/{id}/refuse` | Refuse an open request with a reason | Doctor (linked, care team) | `CorrectionRequestRefuseDto` | `CorrectionRequestDto` |
| POST | `/api/MedicalRecord/correction-requests/{id}/withdraw` | The patient withdraws an own open request | Patient (own only) | – | `CorrectionRequestDto` |

- **Author.** The record's `doctorId` is the doctor linked to the caller's account (for a nurse's draft, the
  visit's doctor); a `doctorId` sent in the body is ignored. Exactly one of `appointmentId` and `admissionId` is
  sent (400 for both or neither, Q-131, Q-179; older records may have none). `appointmentId` must be an appointment of the same patient **and** the
  same doctor (400 otherwise, checked first). The appointment must also be a visit that can have taken
  place: it has started (`scheduledAt` ≤ now) and is `Scheduled`, `Confirmed` or `Completed` — 409 for a
  future, `Cancelled` or `NoShow` appointment, nothing written. An unlinked doctor gets 403.
- **Nurse's draft.** A nurse may create, edit and delete a draft only of a visit of her department or of her active
  temporary assignment (403 with a reason otherwise). She sends no diagnosis or treatment, and on an edit they must
  stay as they are (403 "A nurse can change only vital signs and notes"). The record's doctor is the appointment's
  doctor. Only the nurse who started a draft, or the record's doctor, may delete it. Only a doctor signs.
- **On a stay** (`admissionId`, Q-179). From the admission on, also after the discharge, a doctor of the stay's department
  writes their own record (403 for any other doctor); a nurse of that department starts one for the doctor responsible at
  that moment. 400 for another patient's stay, 409 for a cancelled one. Each doctor has at most one open draft per
  stay (409, also when two race: `IX_MedicalRecords_AdmissionId_DoctorId_LiveDraft`), counted apart from the drafts of visits.
  Only the doctor named on the record signs it, also after the discharge or a change of the responsible doctor. A nurse
  saves, deletes and adds to it by the department stored on the record when it was started.
- **One live draft per visit.** A visit has at most one draft that is not deleted: a second one is 409 "This visit
  already has a draft medical record", also when two saves race (unique index `IX_MedicalRecords_AppointmentId_LiveDraft`).
- **Vital signs** (all optional): systolic 50–300 and diastolic 20–200 mmHg, both or neither, diastolic below
  systolic; pulse 20–300 bpm; temperature 30.0–45.0 °C and weight 0.2–500.0 kg, one decimal; SpO2 50–100 %. 400 otherwise.
- **Last editor.** `lastEditedByName` and `lastEditedByRole` (`Doctor` or `Nurse`) name who saved last. A patient
  reading an own signed record sees the vital signs but never the nurse's name.
- **History.** Revision 1 is the record as created. Each edit that changes something stores the full new
  content, the changed fields, the editing doctor or nurse, the user name and the time, in the same transaction as
  the edit. An edit that changes nothing creates no revision. Revisions are never changed or deleted.
- **Audit.** Create and update are audited. The audit entry lists the revision number and which fields
  changed, never their content.
- **Delete.** Only a draft can be deleted: it leaves every list, and its history stays readable (Q-134). A signed record is
  never deleted.
- **Addenda** (Q-133, Q-163 … Q-165). A signed record is never edited; a doctor or nurse of the care team adds an
  addendum instead: one field (`Diagnosis`, `Treatment`, `Notes` or a vital sign; a nurse only vital signs and
  `Notes`, for a visit or a stay of her department) and a text of at most 2000 characters. A draft is 409 "An addendum can be
  added only to a signed medical record"; an unknown field is 400. The addendum stores the author and the time, and
  `MedicalRecordDto.addenda` lists them oldest first. A patient sees the addenda of an own signed record, but not a
  nurse's name. An archived patient's record still takes addenda. Addenda are never changed or deleted.
- **Correction requests** (Q-166 … Q-169). A patient asks for a correction of an own signed record (text of at most
  2000 characters). A record has at most one open request (409 "This medical record already has an open correction
  request", also when two requests race: unique index `IX_CorrectionRequests_MedicalRecordId_Open`), and a patient at
  most 5 open requests (409). An archived patient cannot ask (409). A doctor of the care team accepts by writing the
  addendum, linked to the request, in the same transaction, or refuses with a reason (400 without one, at most 2000
  characters). A decided or withdrawn request is 409 "This correction request has already been decided". The patient
  may withdraw an own open request. An unknown request id is 403 for a doctor or patient outside it.
- **Emergency access** (Q-132, Q-170 … Q-174; see below). A doctor or nurse outside the care team who holds an
  active emergency access to the patient reads the three endpoints above as the team does, drafts and addenda
  included; a doctor also reads the patient's open correction requests with `?patientId=`, read only, a nurse none
  (2026-12-23); every write stays the empty 403. The list without `patientId` shows the
  team only. Each such read is audited before it is returned: when the audit fails, the answer is 500 with no content.

```jsonc
// MedicalRecordCreateDto (no doctorId: the author comes from the caller's account)
{ "patientId": 1, "appointmentId": 1, "diagnosis": "Hypertension", // or "admissionId" instead of "appointmentId"
  "treatment": "Lisinopril 10mg", "notes": "Review in 3 months",
  "systolicMmHg": 120, "diastolicMmHg": 80, "pulseBpm": 72, "temperatureC": 37.2, "spO2Percent": 98, "weightKg": 70.5 }

// MedicalRecordUpdateDto
{ "diagnosis": "Hypertension", "treatment": "Lisinopril 20mg", "notes": "Dose increased" }

// MedicalRecordDto — revision is the current version number (1 = never edited)
{ "id": 1, "patientId": 1, "patientName": "Lucy Fletcher", "doctorId": 1, "doctorName": "Oliver Bennett",
  "appointmentId": 1, "admissionId": null, "diagnosis": "Hypertension", "treatment": "Lisinopril 20mg",
  "notes": "Dose increased", "createdAt": "2026-11-12T12:45:44Z", "updatedAt": "2026-11-14T09:10:00Z",
  "lastEditedByDoctorId": 2, "lastEditedByDoctorName": "Jane Smith", "lastEditedByNurseId": null,
  "lastEditedByName": "Jane Smith", "lastEditedByRole": "Doctor", "systolicMmHg": 120, "diastolicMmHg": 80,
  "pulseBpm": 72, "temperatureC": 37.2, "spO2Percent": 98, "weightKg": 70.5, "revision": 2 }

// MedicalRecordAddendumCreateDto — field: Diagnosis, Treatment, Notes, SystolicMmHg, DiastolicMmHg, PulseBpm, TemperatureC, SpO2Percent, WeightKg
{ "field": "Notes", "text": "Total cholesterol 6.8 mmol/L; recheck after three months on atorvastatin" }

// MedicalRecordAddendumDto (in MedicalRecordDto.addenda; correctionRequestId is set when it accepted a request)
{ "id": 1, "field": "Notes", "text": "Total cholesterol 6.8 mmol/L; recheck after three months on atorvastatin",
  "authorDoctorId": 1, "authorNurseId": null, "authorName": "Oliver Bennett", "authorRole": "Doctor",
  "createdAt": "2026-12-07T09:30:00Z", "correctionRequestId": null }

// CorrectionRequestCreateDto
{ "text": "I was told to take metformin once a day with dinner, not twice daily" }

// CorrectionRequestRefuseDto
{ "reason": "The note records what you told us at the visit." }

// CorrectionRequestDto — status: Open, Accepted, Refused or Withdrawn; addendum* is set once accepted
{ "id": 1, "medicalRecordId": 3, "patientId": 2, "patientName": "Henry Walsh", "text": "I was told to take metformin once a day with dinner, not twice daily",
  "status": "Open", "createdAt": "2026-12-15T18:00:00Z", "responsibleDoctorName": "Oliver Bennett",
  "decidedByDoctorId": null, "decidedByDoctorName": null, "decidedAt": null, "refusalReason": null,
  "addendumId": null, "addendumField": null, "addendumText": null }

// MedicalRecordRevisionDto
{ "revision": 2, "diagnosis": "Hypertension", "treatment": "Lisinopril 20mg", "notes": "Dose increased",
  "changedFields": ["Treatment", "Notes"], "editedByDoctorId": 2, "editedByDoctorName": "Jane Smith",
  "editedByNurseId": null, "editedByName": "Jane Smith", "editedByRole": "Doctor",
  "editedByUserName": "jane.smith", "editedAt": "2026-11-14T09:10:00Z" }
```

## Nurses — `/api/Nurse`

Nurse profiles and their temporary assignments to another department (RISK_REGISTER Q-139, Q-140). A nurse account
reaches medical records only once it is linked to a profile, and only for its care team. The administrator acts as HR:
a profile carries the nurse's official email and employee number, and the account with that email and the Nurse role
alone is linked to it at the first request of a new sign-in (see Users, Q-146); an administrator may also link it with
`PUT /api/User/{id}/link` and `nurseId`.

| Method | Path | Purpose | Roles | Input | Output |
|---|---|---|---|---|---|
| GET | `/api/Nurse` | List nurse profiles, each with the department and end of its active assignment and the user name of its linked account (`null` until the first sign-in) | Admin | – | `NurseDto[]` |
| GET | `/api/Nurse/{id}` | Get one nurse profile (404 if missing) | Admin | – | `NurseDto` |
| POST | `/api/Nurse` | Create a nurse profile (400 for a blank or too long name, a missing, malformed or too long email, a missing or too long employee number, or an unknown department; 409 "An employee with this email already exists." or "An employee with this employee number already exists." when a nurse or a doctor has it) | Admin | `NurseSaveDto` | 201 + `NurseDto` |
| PUT | `/api/Nurse/{id}` | Update a nurse profile (400 and 409 as for POST, 404 if missing; 409 "The email of a nurse who is linked to an account cannot be changed. Remove the link first.") | Admin | `NurseSaveDto` | `NurseDto` |
| POST | `/api/Nurse/{id}/assignment` | Assign the nurse to another department from now until `endsAt`, at most 14 × 24 hours away. 400 for a missing department or end, an end without a time zone, in the past or too far away, an unknown department or the nurse's own; 409 while an assignment is active; 404 for an unknown nurse | Admin | `NurseAssignmentCreateDto` | 201 + `NurseAssignmentDto` |
| DELETE | `/api/Nurse/{id}/assignment` | End the active assignment now (404 if there is none) | Admin | – | 204 |

Creating, editing, assigning and ending are audited (`Nurse.Created`, `Nurse.Updated`, `Nurse.Assigned`,
`Nurse.AssignmentEnded`) with ids, the department and the end only; `Nurse.Updated` also lists which fields changed,
never their values. The email is stored trimmed in lower case and the employee number trimmed; both are unique across
nurses and doctors.

```jsonc
// NurseSaveDto: names at most 100 characters, email at most 320, employeeNumber at most 20
{ "firstName": "Emily", "lastName": "Carter", "departmentId": 1,
  "email": "emily.carter@hospital.test", "employeeNumber": "TEST-N0001" }
// NurseDto
{ "id": 1, "firstName": "Emily", "lastName": "Carter", "departmentId": 1,
  "assignedDepartmentId": 2, "assignmentEndsAt": "2027-03-05T08:00:00Z",
  "email": "emily.carter@hospital.test", "employeeNumber": "TEST-N0001", "linkedUserName": "emily.carter" }
// NurseAssignmentCreateDto: endsAt must end with Z or an offset
{ "departmentId": 2, "endsAt": "2027-03-05T10:00:00+02:00" }
// NurseAssignmentDto
{ "id": 1, "nurseId": 1, "departmentId": 2, "startsAt": "2027-03-01T08:00:00Z", "endsAt": "2027-03-05T08:00:00Z" }
```

## Users — `/api/User`

Local profiles of Keycloak users. A profile is created automatically the first time a user calls the API.
Passwords and role assignments are managed in the Keycloak admin console, not here.

| Method | Path | Purpose | Roles | Input | Output |
|---|---|---|---|---|---|
| GET | `/api/User/me` | The caller's own profile. Like every request, the first one of a new sign-in links a Patient-only account with a verified email to the one active, unlinked patient with the same email (Q-105), unless an admin removed its patient link; a Nurse-only account with a verified email and no nurse link to the unlinked nurse profile with the same email, unless an admin removed its nurse link (Q-146); and a Doctor-only account with a verified email and no doctor or nurse link to the unlinked doctor profile with the same email, unless an admin removed its doctor link (Q-147). `departmentIds`, only here: where the caller works now, a doctor's department or a nurse's own and her active assignment's; empty for others (Q-204) | Any | – | `CurrentUserDto` (`UserDto` with `departmentIds`) |
| GET | `/api/User` | List users | Admin | – | `UserDto[]` |
| GET | `/api/User/{id}` | Get one user | Admin | – | `UserDto` |
| PUT | `/api/User/{id}/status` | Activate or deactivate. Deactivated users get 403 on every request. You cannot deactivate yourself. `futureAppointments`, only here: how many appointments of the linked doctor are Scheduled or Confirmed and have not started; staff move or cancel them (R-055) | Admin | `{ "isActive": false }` | `UserStatusResultDto` (`UserDto` with `futureAppointments`) |
| PUT | `/api/User/{id}/link` | Link the account to a doctor, nurse and/or patient record; `null` clears a link. Clearing a patient link stops the patient link at sign-in until a patient is linked here again (Q-105), clearing a nurse link the nurse link until a nurse is linked here again (Q-146), and clearing a doctor link the doctor link until a doctor is linked here again (Q-147). 409 if the record belongs to another user, or if a patient link names a patient whose email differs from the account's email ("The account's email does not match the patient's email.", Q-065), or a nurse link names a nurse whose email differs ("The account's email does not match the nurse's email.", Q-146) or is sent for an account whose role is not Nurse ("Only an account with the Nurse role can be linked to a nurse.", Q-146), or a new doctor link names a doctor whose email differs ("The account's email does not match the doctor's email.", Q-147) or is sent for an account whose role is not Doctor ("Only an account with the Doctor role can be linked to a doctor.", Q-147), or if the doctor link of a deactivated account would change ("Reactivate the account before changing its doctor link.", Q-219); emails are compared trimmed, in any letter case | Admin | `{ "doctorId": null, "nurseId": null, "patientId": 1 }` | `UserDto` |

Status changes and links are audited.

```jsonc
// UserDto
{ "id": 1, "keycloakId": "6f1c0a10-...", "userName": "lucy.fletcher", "email": "lucy.fletcher@hospital.test",
  "firstName": "Lucy", "lastName": "Fletcher", "role": "Patient", "isActive": true,
  "createdAt": "2026-11-12T12:45:19Z", "lastLoginAt": "2026-11-12T12:45:43Z",
  "doctorId": null, "nurseId": null, "patientId": 1 }
```

## Emergency access — `/api/EmergencyAccess`

A linked doctor or nurse opens read access to one patient outside their care team, with a reason (Q-132,
Q-170 … Q-174). It starts at once, ends exactly 24 hours later and is never extended; after the end a new one needs a
new reason. When an administrator ended it, the same person waits 24 hours for a new one to the same patient (Q-215).
It reads only while the holder stays linked to the doctor or nurse profile that opened it. A person holds at most 3 active accesses and one per patient; a doctor or nurse who ever held one cannot be deleted (409). Administrators and patients never hold one.

| Method | Path | Purpose | Roles | Input | Output |
|---|---|---|---|---|---|
| POST | `/api/EmergencyAccess` | Open emergency access to a patient outside the care team | Doctor, Nurse (linked) | `EmergencyAccessCreateDto` | 201 + `EmergencyAccessGrantDto` |
| GET | `/api/EmergencyAccess/patient/{id}` | How the caller reaches the patient's records: `CareTeam`, `Emergency` (with the grant and its end) or `None` | Doctor, Nurse | – | `EmergencyAccessStatusDto` |
| POST | `/api/EmergencyAccess/{id}/end` | End an access at once | Admin; Doctor, Nurse (own access only) | – | 204 |

- **Reason.** `PatientInEmergencyDepartment`, `PatientUnconscious`, `UrgentConsultation` or `Other`. Only `Other`
  takes a `reasonText`: 10 to 200 characters other than spaces, at most 500 in all (400 "With the reason Other,
  describe it in 10 to 200 characters other than spaces"); with a listed reason it is 400 "A description is given
  only with the reason Other". Do not enter clinical information.
- **Refusals.** An unlinked doctor or nurse: 403 with the reason. An unknown patient: 404 "Patient with ID {id} not
  found". 409 for a patient already in the caller's care team ("This patient is already in your care team"), an
  archived patient ("The patient is archived."), a second access to the same patient ("You already have emergency
  access to this patient"), a new one within 24 hours of an administrator's end ("An administrator ended your
  emergency access to this patient. You can open a new one 24 hours after it was ended.") and a fourth
  active access ("You already have 3 active emergency accesses"). Ending an access that is not the caller's own, or an unknown id, is 403 with an empty body; ending it again is 409 "This
  emergency access has already ended".
- **Audit.** `EmergencyAccess.Granted` (grant id, reason, description, end), `EmergencyAccess.Read` (grant id, `List`,
  `Record` or `History`, record id) and `EmergencyAccess.Ended` (grant id, whether an administrator ended it), each
  on the patient (`entityType` `Patient`), never with record content.

```jsonc
// EmergencyAccessCreateDto
{ "patientId": 2, "reason": "Other", "reasonText": "Covered the cardiology ward overnight" }

// EmergencyAccessGrantDto
{ "id": 1, "patientId": 2, "startsAt": "2026-12-22T08:00:00Z", "endsAt": "2026-12-23T08:00:00Z" }

// EmergencyAccessStatusDto — access: CareTeam, Emergency or None; grantId and endsAt only with Emergency
{ "access": "Emergency", "grantId": 1, "endsAt": "2026-12-23T08:00:00Z" }
```

## Admissions — `/api/Admission`

A patient's stay in a department (Q-177 … Q-188; flow F-22). It holds no clinical content. Until it
is cancelled, it puts the patient in the care team of its department and of its responsible doctor, also of the former
ones (see Medical records).

| Method | Path | Purpose | Roles | Input | Output |
|---|---|---|---|---|---|
| GET | `/api/Admission?patientId=` | Stays, latest admission first; staff see all of them, a patient their own without cancelled ones | Any (patients: own only) | – | `AdmissionDto[]` |
| GET | `/api/Admission/{id}` | Get one stay | Any (patients: own, not cancelled) | – | `AdmissionDto` |
| POST | `/api/Admission` | Admit a patient to the caller's own department | Doctor, Nurse (linked, own department) | `AdmissionCreateDto` | 201 + `AdmissionDto` |
| POST | `/api/Admission/{id}/transfer` | Move the patient to another department, under one of its doctors | Doctor (linked, the stay's department) | `AdmissionTransferDto` | `AdmissionDto` |
| POST | `/api/Admission/{id}/responsible-doctor` | Make another doctor of the same department responsible | Doctor (linked, the stay's department) | `AdmissionResponsibleDoctorDto` | `AdmissionDto` |
| POST | `/api/Admission/{id}/discharge` | End the stay | Doctor (linked, the stay's department) | `AdmissionDischargeDto` | `AdmissionDto` |
| POST | `/api/Admission/{id}/cancel` | Undo a mistaken admission | Doctor (linked, the stay's department); Nurse (own admission, own department) | – | `AdmissionDto` |
| POST | `/api/Admission/{id}/correct-discharge` | Reopen a discharge entered by mistake | Admin | `AdmissionDischargeCorrectionDto` | `AdmissionDto` |
| POST | `/api/Admission/{id}/correct-transfer` | Undo the last transfer, made to the wrong department | Admin | `AdmissionTransferCorrectionDto` | `AdmissionDto` |

- **Own department.** A doctor's department; a nurse's, and the department of her active temporary assignment. Admitting
  elsewhere is 403 "You can admit a patient only to your own department"; an unlinked account is 403 with the reason. The
  responsible doctor must work in the department (400), with or without an account.
- **Times** carry a time zone (400 otherwise). `admittedAt` is at most 24 hours back, `transferredAt` too and after the
  admission, the last transfer or change of doctor and the last record of the stay that is not deleted (Q-197),
  `dischargedAt` any past time after the admission and the last transfer; left out, each is now. On a discharged stay
  `transferredAt` has other limits (*Missed transfer*).
- **One stay at a time.** 409 "The patient already has an open admission", also when two admissions race (unique index
  `IX_Admissions_PatientId_Open`); a new stay starts at or after the end of the last one that was not cancelled (409).
- **Transfer** (Q-178, Q-187, Q-188). Only on an open stay (409), except a missed transfer. The new responsible doctor must work in the new department,
  or for a change of doctor in the current one (400); the same department or the same doctor is 400. After a transfer only
  the new department's doctors act on the stay. `transfers` lists the moves, the earliest first; a change of doctor is no move.
- **Missed transfer** (Q-209 … Q-212). With `transferredAt`, a doctor of the stay's department also enters a transfer on a
  discharged stay, which stays discharged with the same time. No limit on how late; the time is after the admission and
  the last transfer (400) and before the discharge (400 "The transfer must be before the discharge"); records and changes
  of doctor do not limit it. 409 "The patient is archived." until the patient is restored. The new department reads the
  patient's records from then on.
- **End.** Only an open stay is discharged or cancelled (409 "This admission is already discharged or cancelled"). A stay
  with a medical record, a deleted draft included, is not cancelled (409 "The admission has a medical record and cannot be
  cancelled").
- **Reopening** needs a reason of 10 to 500 characters, kept in the audit log only; do not enter clinical information.
  409 for a stay that is not discharged, that is not the patient's latest, whose department was deleted, whose patient is
  archived or already has an open stay.
- **Correcting a transfer** (Q-196, Q-198) undoes the last one and the changes of doctor made since: the stay returns to the
  former department and doctor, and the wrong department loses the access, except a doctor with a draft or signed record on the
  stay. `departmentId` names the wrong department: 409 "The patient is not in this department" otherwise, so sent twice it
  undoes one. The reason has the same limits and is kept in the audit log only; `transfers` no longer lists the move. 409
  for a stay without a transfer, a cancelled one, and an open one whose former department was deleted.
- **Refusals elsewhere.** An archived patient is not admitted (409 "The patient is archived.").
- **Audit.** `Admission.Created`, `Admission.Transferred`, `Admission.ResponsibleDoctorChanged`, `Admission.Discharged`,
  `Admission.Cancelled`, `Admission.DischargeCorrected` and `Admission.TransferCorrected` with ids, the departments and
  times; the two corrections also with the earlier discharge or transfer time and the reason.

```jsonc
// AdmissionCreateDto — type: Planned, Emergency or FromAnotherHospital; admittedAt is optional
{ "patientId": 1, "departmentId": 1, "responsibleDoctorId": 1, "type": "Emergency", "admittedAt": "2026-12-23T08:00:00Z" }

// AdmissionTransferDto — transferredAt is optional, required on a discharged stay
{ "departmentId": 2, "responsibleDoctorId": 3, "transferredAt": "2026-12-24T09:00:00Z" }

// AdmissionResponsibleDoctorDto
{ "responsibleDoctorId": 2 }

// AdmissionDischargeDto — {} discharges now
{ "dischargedAt": "2026-12-26T10:30:00Z" }

// AdmissionDischargeCorrectionDto
{ "reason": "Discharged the wrong patient" }

// AdmissionTransferCorrectionDto — departmentId: the wrong department, where the patient is now
{ "departmentId": 2, "reason": "Moved to the wrong department" }

// AdmissionDto — status: Admitted, Discharged or Cancelled; dischargedAt only when Discharged; admittedByMe: whether
// the caller, as a linked doctor or nurse, admitted the patient (Q-205)
{ "id": 1, "patientId": 1, "patientName": "Lucy Fletcher", "departmentId": 1, "responsibleDoctorId": 1,
  "responsibleDoctorName": "Oliver Bennett", "type": "Emergency", "status": "Admitted",
  "admittedAt": "2026-12-23T08:00:00Z", "dischargedAt": null, "admittedByMe": false,
  "transfers": [{ "fromDepartmentId": 2, "toDepartmentId": 1, "transferredAt": "2026-12-24T09:00:00Z" }] }
```

## Audit log — `/api/AuditLog`

| Method | Path | Purpose | Roles | Input | Output |
|---|---|---|---|---|---|
| GET | `/api/AuditLog` | Read the audit trail, newest first | Admin | Query: `action`, `userId` (Keycloak subject), `entityType`, `entityId`, `from`, `to`, `page` (default 1), `pageSize` (default 50, max 200) | `AuditLogDto[]` |

```jsonc
// AuditLogDto — details is a JSON string
{ "id": 12, "timestamp": "2026-11-12T12:45:45Z", "action": "MedicalRecord.Updated",
  "entityType": "MedicalRecord", "entityId": "1", "userId": "6f1c0a10-...", "userName": "oliver.bennett",
  "ipAddress": "172.18.0.1",
  "details": "{\"PatientId\":1,\"Revision\":2,\"ChangedFields\":[\"Treatment\"],\"EditedByDoctorId\":1}",
  "success": true }
```

Actions: `User.Login`, `User.Provisioned`, `User.Activated`, `User.Deactivated`, `User.Linked`, `User.AutoLinked`,
`Appointment.Created`, `Appointment.Updated`, `Appointment.StatusCorrected`, `Appointment.Deleted`,
`MedicalRecord.Created`, `MedicalRecord.Updated`, `MedicalRecord.Signed`, `MedicalRecord.DraftDeleted`,
`MedicalRecord.AddendumAdded`, `MedicalRecord.CorrectionRequested`, `MedicalRecord.CorrectionAccepted`,
`MedicalRecord.CorrectionRefused`, `MedicalRecord.CorrectionWithdrawn`, `EmergencyAccess.Granted`,
`EmergencyAccess.Read`, `EmergencyAccess.Ended`, `Admission.Created`, `Admission.Transferred`,
`Admission.ResponsibleDoctorChanged`, `Admission.Discharged`, `Admission.Cancelled`, `Admission.DischargeCorrected`,
`Admission.TransferCorrected`, `Patient.Created`, `Patient.Updated`, `Patient.Deleted`, `Patient.Archived`, `Patient.Restored`,
`Doctor.Created`, `Doctor.Updated`, `Doctor.Deleted`, `Service.Created`, `Service.Updated`, `Service.Deleted`,
`Department.Created`, `Department.Updated`, `Department.Deleted`, `Nurse.Created`, `Nurse.Updated`, `Nurse.Assigned`,
`Nurse.AssignmentEnded`.

## Role matrix

Who may call which endpoint, endpoint by endpoint, with the per-record rules (*Own*, *Linked*, *Team*) and the answer for
a token without a hospital role: [SECURITY_TESTING.md §2](testing/SECURITY_TESTING.md#2-role-by-endpoint-matrix).
It is kept there only, next to the test that checks it (`AuthorizationMatrix.cs`), so the two cannot drift apart.
What each sample user can do in the web frontend: [SAMPLE_DATA.md](SAMPLE_DATA.md#what-each-role-can-do).
