# Hospital Management System — Architecture

This document describes the backend platform: an ASP.NET Core API, PostgreSQL and Keycloak, runnable
with docker-compose or .NET Aspire. The endpoint-by-endpoint reference is in
[docs/API_ENDPOINTS.md](docs/API_ENDPOINTS.md).

## 1. System architecture

```mermaid
flowchart LR
    user([Browser / API client])
    subgraph platform [Platform]
        api[Hospital API<br/>ASP.NET Core 10]
        kc[Keycloak 26<br/>HospitalRealm]
        pg[(PostgreSQL 17<br/>hospitaldb + keycloak)]
    end
    ext[E-mail / SMS providers<br/>not connected yet]

    user -- "1. sign in (OIDC)" --> kc
    user -- "2. REST + Bearer token" --> api
    api -- "signing keys (JWKS)" --> kc
    api -- "EF Core / Npgsql" --> pg
    kc -- JDBC --> pg
    api -. "IEmailService / ISmsService" .-> ext
```

The API is a stateless **resource server**. It never sees passwords: users sign in at Keycloak and the API
only validates the tokens Keycloak issues.

### Solution layout (`backend/`)

| Project | Responsibility | Depends on |
|---|---|---|
| `Domain` | Entities, DTOs, role and audit-action constants. No framework dependencies. | – |
| `Data` | `ApplicationDbContext`, EF Core migrations, sample-data seed. | Domain |
| `Services` | Business rules, audit logging, external integration abstractions. | Domain, Data |
| `api` | HTTP: controllers, authentication, authorization policies, error handling, Swagger. | all of the above |
| `HospitalManagement.ServiceDefaults` | OpenTelemetry, health checks, service discovery, HTTP resilience. | – |
| `HospitalManagement.AppHost` | Aspire orchestration for development. Not deployed. Targets .NET 10. | api |
| `tests/HospitalManagement.UnitTests`, `tests/HospitalManagement.ApiTests` | Automated tests (§10) | Services; api |

The web front end (`frontend-web/`, React + TypeScript + Redux Toolkit) is a separate application that
signs in through Keycloak and calls the API with the access token (`frontend-web/src/auth/`).

Request path: `Controller → Service → DbContext`. Controllers decide *who may call* (role attributes and
ownership checks); services decide *whether the operation is valid* and write the audit trail.

**One service contract for every module** (decision D-16): a service takes and returns DTOs from
`Domain/Dtos` (never EF entities), returns `ServiceResult<T>` for operations that can fail
(`Ok`, `NotFound`, `Invalid`, `Conflict`, `Forbidden`, mapped to HTTP by `HospitalControllerBase.FromResult`),
accepts a `CancellationToken`, validates references instead of ignoring them, does not swallow exceptions,
and writes an audit entry for every change (ids and field names, never personal or clinical content).
Controllers return 201 with the created DTO and 204 for deletes.

### Cross-cutting behaviour

| Concern | Where | Notes |
|---|---|---|
| Authentication | `api/Auth/AuthenticationExtensions.cs` | JWT bearer against Keycloak |
| Authorization | `api/Auth/Policies.cs` + `[Authorize]` on controllers | Default and fallback policy: everything needs a token with a hospital role |
| User mirroring, login audit | `api/Auth/UserSyncMiddleware.cs` → `UserService` | Runs after authentication |
| Write transactions | `api/Infrastructure/TransactionalWriteFilter.cs` | One database transaction per POST/PUT/PATCH/DELETE: change, audit entry, record revision and outbox messages commit together (D-8) |
| Side effects | `Services/Outbox`, `api/Infrastructure/OutboxDispatcher.cs` | Recorded in the outbox with the change, delivered afterwards with retries (§7) |
| Errors | `api/Infrastructure/DbUpdateExceptionHandler.cs` | Constraint violations → 409 problem details |
| Health | `/health` (readiness: database; notification delivery as Degraded), `/alive` (liveness) | Anonymous |
| Telemetry | ServiceDefaults | OTLP export when `OTEL_EXPORTER_OTLP_ENDPOINT` is set |
| CORS | `Cors:AllowedOrigins` | Explicit origin list; default `http://localhost:3000` |

## 2. Authentication flow

Interactive clients (the web front end, Swagger UI) use **authorization code + PKCE** with the public
client `hospital-web`.

```mermaid
sequenceDiagram
    participant B as Browser (SPA / Swagger)
    participant K as Keycloak
    participant A as Hospital API
    participant D as PostgreSQL

    B->>K: /auth (client_id=hospital-web, PKCE challenge)
    K->>B: login page
    B->>K: credentials
    K->>B: redirect with authorization code
    B->>K: /token (code + PKCE verifier)
    K->>B: access token (JWT, aud=hospital-api) + refresh token
    B->>A: GET /api/... Authorization: Bearer <token>
    A->>K: fetch JWKS (first request, then cached)
    A->>A: validate signature, issuer, audience, lifetime
    A->>D: upsert Users row, write User.Login if new session
    A->>A: role policy + ownership check
    A->>B: response
```

What the API checks on every request:

| Check | Value |
|---|---|
| Signature | Realm signing keys, downloaded from `Keycloak:Authority` |
| Issuer (`iss`) | `Keycloak:Issuer`, or `Keycloak:Authority` when no separate issuer is set |
| Audience (`aud`) | `hospital-api` (added by an audience mapper on `hospital-web`) |
| Lifetime | Access tokens live 5 minutes (R-052); 30 seconds clock skew |

**Login auditing.** The API does not handle the login itself, so it detects one: each interactive login
creates a new Keycloak session id (`sid` claim). When a token arrives with a `sid` different from the
user's last recorded one, the API writes a `User.Login` audit entry, once also when the first requests of
a sign-in arrive together (the user row is locked, R-164). Refreshing a token keeps the same
session and does not create a new entry. Failed logins never reach the API; Keycloak records those in its
own event log, which is enabled in the realm file.

**No password grant.** No client in the realm allows direct access grants (`grant_type=password`): a
password can only be entered on the Keycloak login page. Scripts and manual checks sign in through the
browser (front end or Swagger UI); the automated API tests use their own signing key and never need a
password (`docs/testing/TEST_STRATEGY.md` §5).

## 3. Authorization model

Roles are Keycloak **realm roles**: `Admin`, `Doctor`, `Nurse`, `Patient`. Keycloak ships them in the
nested claim `realm_access.roles`; the API flattens them into one `roles` claim each so standard
ASP.NET Core role checks work.

Four layers, from coarse to fine. Each kind of decision has exactly one home (decision D-9):

1. **Default and fallback policy.** Every endpoint with a bare `[Authorize]` or with no rule at all requires
   an authenticated user **with one of the hospital roles**. A token without a hospital role gets 403
   everywhere. A new controller is therefore protected by default; anonymous access must be opted into with
   `[AllowAnonymous]` (only `/health` and `/alive` do).
2. **Role policies** (`api/Auth/Policies.cs`).

   | Policy | Roles | Used for |
   |---|---|---|
   | `AdminOnly` | Admin | Master data writes, user management, audit log, hard deletes |
   | `Staff` | Admin, Doctor, Nurse | Reading patients, appointment updates |
   | `PatientRegistration` | Admin, Nurse | Registering and editing patients (BUSINESS_FLOWS F-02; a doctor may not, RISK_REGISTER Q-017) |
   | `ClinicalStaff` | Doctor, Nurse | Reading medical records and their history, writing and deleting drafts (each only in their care team, below; a nurse writes only vital signs and notes of visits and stays of her departments, Q-158, Q-159, Q-179); opening emergency access; admitting patients and cancelling an admission (each only in their own department, Q-177) |
   | `DoctorOnly` | Doctor | Signing medical records; discharging or transferring a patient of their own department and changing the responsible doctor, also entering a transfer missed until after the discharge (Q-177, Q-178, Q-187, Q-209) |

3. **Ownership: `IPatientAccessPolicy`** (`api/Auth/PatientAccessPolicy.cs`). The only place that decides
   *which patient's data* a caller may reach. For the patient registry, appointments and stays (`Staff` = Admin, Doctor,
   Nurse) staff reach every patient. For clinical content (`ClinicalStaff` = Doctor, Nurse) a doctor or nurse reaches
   only the patients of their care team (`ICareTeamService`, RISK_REGISTER Q-139, Q-140): the doctor of each
   counting appointment (`Scheduled`, `Confirmed`, `Completed`) and the doctors and nurses of the department stored on
   it, a nurse's department including an active temporary assignment. An open or discharged stay counts the same way, for its
   responsible doctor and its department, also the former ones, except of a corrected transfer (Q-177, Q-178, Q-186, Q-196); `CareTeamPatients` is the one query for both. Outside the team, and for an unknown id, they
   get 403 with an empty body. The one exception is emergency access (Q-132, Q-170 … Q-174): a doctor or nurse who
   holds an active grant to a patient outside the team reads that patient's records, by `CheckReadAsync`, for the
   three reads only; every write keeps `CheckAsync`, so the grant never opens a change (R-151). Anyone else reaches only the patient record linked to their account, and gets 403
   both for someone else's id and for an id that does not exist.

   | Controller asks | Policy answers | Controller returns |
   |---|---|---|
   | `ListScopeAsync(scope)` | all patients / the patients of care team *t* / only patient *n* / nobody | the list filtered accordingly (empty for nobody) |
   | `CheckAsync(patientIdOfResource or null, scope)` | `Allow` / `NotFound` / `Forbidden` | the resource / 404 / 403 (`HospitalControllerBase.Denied`) |
   | `CheckReadAsync(patientIdOfResource or null, scope)` | as `CheckAsync`, or `Allow` with the emergency grant to audit | the resource, after `EmergencyAccess.Read` is recorded / 404 / 403 |

   Controllers never resolve ownership themselves: an architecture test (`ArchitectureRulesTests`) fails the
   build if a controller calls `GetCurrentPatientIdAsync`, `IsInRole` or `IsStaff`. A doctor writes records
   as the doctor profile linked to their account; the author is never taken from the request.

4. **Business rules** in services. The appointment lifecycle (only a doctor marks `Completed`, final states
   cannot change) is enforced in `AppointmentService`, which also leaves the notes out of every answer to a patient (Q-214); see *Appointment lifecycle* in
   [docs/API_ENDPOINTS.md](docs/API_ENDPOINTS.md). Only an administrator changes a patient's email, and a patient
   linked to an account keeps it until the link is removed (`PatientServiceImp`, RISK_REGISTER Q-073, Q-074). A refusal
   by role from a service with no reason (`ServiceResult.Denied`) is an empty 403, like a role or ownership check.

Design decisions worth knowing:

- **Admins cannot read medical records.** Administration and clinical access are separate duties.
- **Medical records keep every version.** A doctor of the patient's care team may edit a draft, a nurse its vital signs
  and notes; each change is stored as a new revision (`MedicalRecordRevisions`) with who made it, in the same
  transaction as the edit.
- **A signed record is never edited.** Corrections are addenda (`MedicalRecordAddenda`) shown beside the original;
  a patient's correction request (`CorrectionRequests`) is accepted by writing the addendum, in one transaction (Q-133).
- **The web frontend signs in through Keycloak** (`frontend-web/src/auth/`, keycloak-js, Authorization Code
  + PKCE). Tokens stay in memory, are refreshed before each API call, and logout ends the Keycloak session.
- **Doctors and nurses see the records of their care team only** (Q-140). Outside it, emergency access opens one
  patient for 24 hours, read only, with a reason, every read audited (Q-170 … Q-174).
- **Staff admit, transfer and discharge only in their own department** (Q-177, Q-178), decided in `AdmissionService` from the
  departments `ICareTeamService` gives. A stay holds no clinical content, so all staff read every stay. Until
  it is cancelled, the staff of the department and of the former ones, the responsible doctor, the former ones (none of them through a transfer an administrator corrected, Q-196) and every doctor with a draft or signed record on it that is not deleted (Q-194) are in the patient's
  care team, also after the discharge and after a doctor moves to another department (Q-186).
- **A record documents a visit or a stay, never both** (Q-179). On a stay every doctor of the patient's current department
  writes and signs their own record; a nurse's draft belongs to the doctor responsible when she starts it. The record keeps
  that doctor and the department, so a later change of the stay changes neither who signs nor which nurse writes.
- **Deactivation is local.** `PUT /api/User/{id}/status` blocks a user in this API within the same
  instance immediately. Other API instances honour it within 5 minutes (per-instance cache). The Keycloak
  account stays usable for other applications; disable it in Keycloak to block sign-in entirely.
  Only the deactivation here stops new appointments with a doctor (RISK_REGISTER Q-219); disabling the Keycloak account
  does not.

The full role matrix is at the end of [docs/API_ENDPOINTS.md](docs/API_ENDPOINTS.md).

## 4. Keycloak integration

Everything is declared in [keycloak/realms/HospitalRealm-realm.json](keycloak/realms/HospitalRealm-realm.json),
imported on first start by both docker-compose and Aspire. Keycloak requires the file name
`<realm>-realm.json`.

| Item | Value |
|---|---|
| Realm | `HospitalRealm` |
| Realm roles | `Admin`, `Doctor`, `Nurse`, `Patient` |
| Client `hospital-api` | Bearer-only. Represents the API as a token audience; cannot request tokens. |
| Client `hospital-web` | Public, authorization code + PKCE (S256). Adds `aud: hospital-api` to access tokens. |
| Redirect URIs | `http://localhost:3000/*` (front end), Swagger UI on ports 5117 and 7164 |
| Events | Login, logout and admin events are recorded by Keycloak (kept 30 days) |
| Brute-force protection | Enabled |
| Direct access grants | Off on every client |
| Password reset ("Forgot password") | Off until an SMTP server is configured |
| User profile | `email` visible to users, editable only by the Keycloak administrator; no self-registration (R-082, `scripts/check_config.py`) |

**A realm change on an existing stack.** `start-dev --import-realm` imports the realm only when it does not exist
yet, so a changed realm file does not reach a running docker-compose stack (RISK_REGISTER A-009); `docker compose down
-v` would import it again but also deletes the hospital database. Apply the change by hand in the admin console
instead. For the user profile (R-082, Q-076): sign in at `http://localhost:8080/admin` as the Keycloak administrator,
switch to **HospitalRealm**, open **Realm settings → User profile → email**, and under **Permissions → Who can edit**
leave only **Admin** (Who can view keeps **User** and **Admin**); save. For the access token's lifetime (R-052): **Realm settings → Tokens → Access Token Lifespan**, 5 minutes; save. Aspire has no Keycloak volume and imports the
file on every run.

**Checking A-008 (product owner, Q-077).** After the change above, open `http://localhost:8080/realms/HospitalRealm/account`
in a private window, sign in as `lucy.fletcher`, open **Personal info**: the Email field shows `lucy.fletcher@hospital.test`
and cannot be edited, while First name and Last name still can; saving the page leaves the email as it was (reload to
see). As a control, the same field of `lucy.fletcher` is editable for the administrator under **Users → lucy.fletcher →
Details** (do not save). Doing the check once before applying the change shows that it can fail: the field is then
editable. Record the date and result in A-008.

Sample users: eight named accounts, two per role, each with exactly one role and a fixed `id` (product owner,
2026-12-08, RISK_REGISTER Q-128; listed in [docs/SAMPLE_DATA.md](docs/SAMPLE_DATA.md)). The realm file holds no
password: it contains the placeholder `${DEV_USERS_PASSWORD}`, which Keycloak replaces with the
environment variable of that name when it first imports the realm. docker-compose takes the value from
`.env`; Aspire takes it from the `dev-users-password` parameter (user secrets). Where the seed runs, it creates the
local profiles of these accounts with the same ids (`Users.KeycloakId`) and links each sample doctor and patient to
their own account; it writes only into an empty database (`backend/Data/Seed.cs`).
These users exist for local use only; remove them from the realm file for any shared environment.

API configuration (`Keycloak` section, overridable with `Keycloak__*` environment variables):

| Key | Purpose | docker-compose | Aspire / local run |
|---|---|---|---|
| `Authority` | Where the API downloads realm metadata and keys | `http://keycloak:8080/realms/HospitalRealm` | `http://localhost:8080/realms/HospitalRealm` |
| `Issuer` | Expected `iss`, when different from `Authority` | `http://localhost:8080/realms/HospitalRealm` | not set |
| `Audience` | Expected `aud` | `hospital-api` | `hospital-api` |
| `RequireHttpsMetadata` | Refuse plain-HTTP Keycloak | `false` | `false` |

**Why two URLs in Docker.** A browser reaches Keycloak at `localhost:8080`, but inside the Docker network
the API reaches it at `keycloak:8080`. Keycloak is started with `KC_HOSTNAME=http://localhost:8080` so every
token carries the browser-facing issuer, and `KC_HOSTNAME_BACKCHANNEL_DYNAMIC=true` so the API can still
fetch keys over the internal address.

**User lifecycle.** Keycloak owns identities, credentials and roles. The API keeps a `Users` row per
identity, created on the first authenticated request and refreshed from the token (name, e-mail, primary
role). The row is what doctors, patients and audit entries reference. Role changes are made in Keycloak and
take effect with the next token.

## 5. Aspire topology

`backend/HospitalManagement.AppHost/AppHost.cs` describes the development topology:

```mermaid
flowchart TD
    apphost[[Aspire AppHost]]
    dash[Aspire dashboard<br/>logs, traces, metrics]
    pg[(postgres<br/>container, data volume)]
    db[(hospitaldb)]
    kc[keycloak<br/>container, port 8080, realm import]
    api[hospital-api<br/>project]

    apphost --> pg --> db
    apphost --> kc
    apphost --> api
    api -- "WithReference + WaitFor" --> db
    api -- "WithReference + WaitFor" --> kc
    api -. OTLP .-> dash
```

| Resource | Type | Configuration injected into the API |
|---|---|---|
| `postgres` / `hospitaldb` | Container + database | `ConnectionStrings__hospitaldb` |
| `keycloak` | Container, fixed host port 8080 | `services__keycloak__http__0` (service discovery), `Keycloak__Authority` |
| `hospital-api` | .NET project | `Database__MigrateOnStartup=true`, `Database__SeedOnStartup=true`, OTLP endpoint |

- The API waits for the database and Keycloak to be healthy before it starts, and Aspire probes `/health`.
- `AddServiceDefaults()` in the API enables service discovery and the standard resilience handler for
  `HttpClient`. The API makes **no outbound HTTP call of its own today** (JWKS is fetched by the JWT
  handler), so these are unused until a real provider (e-mail, SMS) is connected.
- Keycloak runs over plain HTTP on port 8080 (Aspire's default would be HTTPS with the dev certificate), so
  the token issuer is the same as in docker-compose and one realm file serves both.

Differences from docker-compose:

| | docker-compose | Aspire |
|---|---|---|
| API | Container built from `api/Dockerfile`, `Production` environment | Runs from source, `Development` environment |
| Keycloak storage | PostgreSQL database `keycloak` | Keycloak's embedded dev database; realm re-imported on each start |
| Observability | Container logs | Dashboard with logs, traces and metrics |

Both use Keycloak on host port 8080, so run one at a time.

```bash
docker compose up --build                                   # full platform in containers
dotnet run --project backend/HospitalManagement.AppHost     # Aspire, needs the .NET 10 SDK and Docker
```

## 6. Database architecture

One PostgreSQL server, two databases: `hospitaldb` (owned by the API through EF Core migrations) and
`keycloak` (owned by Keycloak; the API never touches it).

```mermaid
erDiagram
    Departments ||--o{ Doctors : "employs"
    Departments ||--o{ Services : "offers"
    Doctors ||--o{ DoctorServices : ""
    Services ||--o{ DoctorServices : ""
    Services ||--o{ Patients : "admitted to"
    Users |o--o| Doctors : "login for"
    Users |o--o| Patients : "login for"
    Patients ||--o{ Appointments : ""
    Doctors ||--o{ Appointments : ""
    Services |o--o{ Appointments : ""
    Patients ||--o{ MedicalRecords : ""
    Doctors ||--o{ MedicalRecords : "author"
    Doctors |o--o{ MedicalRecords : "last edited by"
    Appointments |o--o{ MedicalRecords : ""
    Admissions |o--o{ MedicalRecords : "written on"
    MedicalRecords ||--|{ MedicalRecordRevisions : "versions"
    Doctors ||--o{ MedicalRecordRevisions : "edited by"
    MedicalRecords ||--o{ MedicalRecordAddenda : "addenda"
    MedicalRecords ||--o{ CorrectionRequests : "correction requests"
    Patients ||--o{ CorrectionRequests : "asked by"
    CorrectionRequests |o--o| MedicalRecordAddenda : "accepted with"
    Users ||--o{ EmergencyAccessGrants : "holds"
    Patients ||--o{ EmergencyAccessGrants : "opened to"
    Patients ||--o{ Admissions : "stays"
    Doctors ||--o{ Admissions : "responsible for"
    Admissions ||--o{ AdmissionChanges : "moves and doctor changes"
    Doctors ||--o{ AdmissionChanges : "was responsible"
    Doctors |o--o{ Admissions : "admitted by"
    Nurses |o--o{ Admissions : "admitted by"
```

`AuditLogs` stands alone on purpose: it has no foreign keys (see the table below).

| Table | Purpose | Notes |
|---|---|---|
| `Doctors`, `Patients`, `Services`, `DoctorServices` | Original model | Gained `DepartmentId`, `UserId`, `Email` |
| `Departments` | Organisational unit grouping doctors and services | Unique name |
| `Users` | Local mirror of a Keycloak identity | Unique `KeycloakId`; `IsActive`; last login and session |
| `Appointments` | Patient–doctor booking | Status stored as text; index on (`DoctorId`, `ScheduledAt`) |
| `MedicalRecords` | Current diagnosis, treatment, notes | Exactly one source for a new record: the appointment it came from (same patient and doctor, Q-131) or the stay it was written on, with the department at that moment (`StayDepartmentId`, no foreign key, Q-179). The database refuses two sources (`CK_MedicalRecords_OneSource`) and allows none, for the oldest records. At most one open draft per appointment, and per stay and doctor (partial unique indexes); `LastEditedByDoctorId` |
| `MedicalRecordRevisions` | Every version of a record: content, changed fields, editing doctor, time | Unique (`MedicalRecordId`, `Revision`); revision 1 is the record as created; never updated or deleted |
| `EmergencyAccessGrants` | A doctor's or nurse's read access to one patient outside their care team (Q-170) | Holder's user and exactly one of doctor or nurse (`CK_EmergencyAccessGrants_OneProfile`); reason as text, a description only with `Other` (`CK_EmergencyAccessGrants_TextOnlyWithOther`); active while `StartsAt <= now < EndsAt`; an early end sets `EndsAt`, `EndedEarlyAt` and `EndedBy`; one by an administrator blocks a new access of the same person to the same patient for 24 hours (Q-215); indexes on (`HolderUserId`, `EndsAt`) and (`PatientId`, `EndsAt`) |
| `Admissions` | A patient's stay in a department (Q-177) | Type and status stored as text; one open stay per patient (`IX_Admissions_PatientId_Open`); a discharge time exactly when discharged and after the admission, exactly one admitting doctor or nurse (check constraints); never deleted. `DepartmentId` has no foreign key, as for appointments (Q-140 3); while the stay is open the API refuses to delete the department |
| `AdmissionChanges` | Where a stay was and who was responsible before each transfer or change of doctor (Q-178, Q-187) | The same department on both sides is a change of doctor; never deleted, only marked by an administrator's correction (`CorrectedAt`, Q-196), after which it counts nowhere; department ids without a foreign key, as on `Admissions` |
| `MedicalRecordAddenda` | Additions to a signed record: field, text, author (doctor or nurse), time | Exactly one author (`CK_MedicalRecordAddenda_OneAuthor`); never updated or deleted |
| `CorrectionRequests` | A patient's request to correct an own signed record, and its decision | Status stored as text; at most one `Open` request per record (`IX_CorrectionRequests_MedicalRecordId_Open`); `Accepted` exactly when it links an addendum, `Refused` exactly with a reason, a deciding doctor exactly when decided (check constraints) |
| `AuditLogs` | Append-only audit trail | No foreign keys, so entries survive deletion of what they describe |

Rules enforced by the schema:

- A user can be linked to at most one doctor, one nurse and one patient (unique indexes on `UserId`).
- A nurse's email and employee number are unique (`IX_Nurses_Email`, `IX_Nurses_EmployeeNumber`); a duplicate is a 409
  with a fixed detail.
- A doctor or patient with appointments, medical records or stays, also a formerly responsible doctor, cannot be deleted (`RESTRICT`); the API returns 409.
- A service still used by patients cannot be deleted (`RESTRICT`, migration `PatientServiceRestrictDelete`;
  it used to cascade and delete the patients); the API also refuses while doctors offer it, with 409.
- A department is deleted only when no doctor, nurse, service or active temporary assignment is in it (Q-223). Deleting it or a user clears the remaining references, such as ended assignments, instead of deleting dependants (`SET NULL`); deleting a
  service clears it from appointments.
- All timestamps are `timestamp with time zone` in UTC; a model-wide converter normalises incoming values.
- A doctor cannot have two appointments whose times overlap, unless one is cancelled: exclusion constraint
  `EX_Appointments_DoctorNoOverlap` on `(DoctorId, [ScheduledAt, EndsAt))` (migration `AppointmentNoOverlap`,
  extension `btree_gist`). The service checks the slot first and returns its own 409; the constraint decides
  between requests that arrive at the same moment (R-048). `EndsAt` is kept equal to `ScheduledAt` plus
  `DurationMinutes` by the check constraint `CK_Appointments_EndsAt`. The API maps the constraint violation,
  and the deadlock PostgreSQL may report while two such requests check each other, to 409.
  If the migration fails on an existing database, overlapping appointments already exist. This query lists them:
  ```sql
  SELECT a."Id", b."Id", a."DoctorId", a."ScheduledAt", b."ScheduledAt"
  FROM "Appointments" a JOIN "Appointments" b
    ON a."DoctorId" = b."DoctorId" AND a."Id" < b."Id"
   AND a."Status" <> 'Cancelled' AND b."Status" <> 'Cancelled'
   AND a."ScheduledAt" < b."ScheduledAt" + make_interval(mins => b."DurationMinutes")
   AND b."ScheduledAt" < a."ScheduledAt" + make_interval(mins => a."DurationMinutes");
  ```

**Migrations.** `Data/Migrations` holds `InitialPostgres` (the earlier SQL Server migration was replaced)
and `MedicalRecordRevisions` (record history; gives existing records revision 1), followed by one migration per change, the latest `TransferCorrection` (marks a corrected transfer, Q-196). With `Database:MigrateOnStartup=true` the API applies pending migrations when it
starts, retrying while the database comes up. That is convenient for a single instance. With several
instances, run migrations as a separate deployment step instead.

```bash
# set ConnectionStrings__hospitaldb and Keycloak__Authority first; any valid-looking values work for "add"
dotnet ef migrations add <Name> --project backend/Data --startup-project backend/api
```

### Audit logging

Two trails exist, both written **in the same transaction as the change** (decision D-8):

| Trail | Written | Guarantee | Readers |
|---|---|---|---|
| `MedicalRecordRevisions` | By `MedicalRecordService`, same `DbContext` and transaction as the record change | A record change cannot exist without its revision | Doctors, nurses (`GET /api/MedicalRecord/{id}/history`) |
| `AuditLogs` | By `IAuditService` through the request's `DbContext`, inside the write transaction (`TransactionalWriteFilter`) | A change cannot exist without its audit entry. **Fail closed:** if the audit write fails, the change is rolled back and the request gets 500 | Admins (`GET /api/AuditLog`) |

The clinical content lives only in the revisions; the audit log records who did what, never the content.
A read under emergency access runs outside the write transaction: its `EmergencyAccess.Read` entry is saved before
the content is returned, and when it fails the request gets 500 with no content (Q-172).
Sign-in events (`User.Login`, `User.Provisioned`) are written by the user sync before any action runs, in
their own short transaction, together with the session or the new profile they record: if the entry cannot be saved, nothing
is, and the request is refused (Q-189). The link of a patient or nurse account at sign-in (`User.AutoLinked`, Q-105, Q-146) has its own
transaction too: the link and its audit entry commit together, or both are rolled back and the request goes on
unlinked.

| Event | Action | Recorded details |
|---|---|---|
| User login | `User.Login` | Role, Keycloak session id |
| First sign-in | `User.Provisioned` | User name, role |
| Patient account linked at sign-in by email (Q-105) | `User.AutoLinked` | Patient id (no email) |
| Nurse account linked at sign-in by email (Q-146) | `User.AutoLinked` | Nurse id (no email) |
| Appointment creation | `Appointment.Created` | Patient, doctor, time |
| Appointment update, cancel | `Appointment.Updated` | Doctor, time and status before and after |
| Admin status correction | `Appointment.StatusCorrected` | Old status, new status, reason |
| Appointment deletion | `Appointment.Deleted` | Patient, doctor, time |
| Medical record creation | `MedicalRecord.Created` | Patient, doctor |
| Medical record update | `MedicalRecord.Updated` | Patient, revision number, names of changed fields, editing doctor (never the content) |
| Addendum on a signed record | `MedicalRecord.AddendumAdded` | Patient, addendum id, field name, author doctor or nurse (never the text) |
| Correction request | `MedicalRecord.CorrectionRequested`, `MedicalRecord.CorrectionAccepted`, `MedicalRecord.CorrectionRefused`, `MedicalRecord.CorrectionWithdrawn` | Patient, request id, addendum id and deciding doctor where they apply (never the text or the reason) |
| Emergency access (Q-172) | `EmergencyAccess.Granted`, `EmergencyAccess.Read`, `EmergencyAccess.Ended` | On the patient: grant id; the reason and its end (granted); the read (`List`, `Record`, `History`) and record id; whether an administrator ended it (never record content) |
| Admissions (Q-178, Q-180, Q-181, Q-185, Q-187, Q-196) | `Admission.Created`, `Admission.Transferred`, `Admission.ResponsibleDoctorChanged`, `Admission.Discharged`, `Admission.Cancelled`, `Admission.DischargeCorrected`, `Admission.TransferCorrected` | Patient, department; responsible doctor and admission time (created); earlier department, responsible doctor and time (transferred); earlier and new responsible doctor (changed); discharge time (discharged); earlier discharge time and the reason (discharge corrected); both departments and doctors, the time of the transfer and the reason (transfer corrected) |
| User management | `User.Activated`, `User.Deactivated`, `User.Linked` | Target user, linked records |
| Patient registry | `Patient.Created`, `Patient.Updated`, `Patient.Deleted` | Service id; names of changed fields (no personal data) |
| Doctor directory | `Doctor.Created`, `Doctor.Updated`, `Doctor.Deleted` | Department, service ids |
| Service catalogue | `Service.Created`, `Service.Updated`, `Service.Deleted` | Name, department |
| Departments | `Department.Created`, `Department.Updated`, `Department.Deleted` | Name |

Every entry also stores the timestamp, the acting user's Keycloak subject and user name, and the client IP.
Behind a reverse proxy the IP is the proxy's until forwarded headers are configured.

## 7. External integration points

Abstractions live in `Services/Integrations` and are registered in
`Services/ServiceCollectionExtensions.cs` (`AddHospitalServices`).

| Interface | Role | Current implementation |
|---|---|---|
| `INotificationService` | Records that a patient must be told something | `NotificationService`: writes an `AppointmentNotification` to the outbox on appointment create and update |
| `IOutbox` | Records a side effect with the current change | `Outbox`: a row in `OutboxMessages`, same transaction |
| `IOutboxHandler` | Delivers one type of outbox message | `AppointmentNotificationHandler`: looks up the patient's contact details and sends e-mail and SMS |
| `IEmailService` | E-mail gateway | `LoggingEmailService`: logs recipient and subject, sends nothing |
| `ISmsService` | SMS gateway | `LoggingSmsService`: logs the number, sends nothing |
| `IAuditService` | Audit trail | `AuditService`: writes to PostgreSQL in the request transaction |

**Outbox.** A booking never waits for, or fails because of, an e-mail or SMS provider:

```
request transaction:  appointment row  +  audit entry  +  OutboxMessages row   → commit (or none of them)
background:           OutboxDispatcher → OutboxProcessor → handler → IEmailService / ISmsService
```

- The payload holds ids and status only; contact details are read at delivery time, so the outbox never
  stores personal data.
- `OutboxDispatcher` (a hosted service in the API) runs the processor every `Outbox:PollIntervalSeconds`.
  Each batch is claimed with `FOR UPDATE SKIP LOCKED`, so several API instances can run it safely. It delivers
  due messages as soon as it starts, drains a backlog in one pass (not one batch per tick), and survives an
  unreachable database: the error is logged and the next tick tries again. Its timer runs on the app's
  `TimeProvider`. Tested as a loop, not only through the processor: `OutboxDispatcherTests` (unit, fake clock,
  failing database) and `OutboxDispatcherHostTests` (API host on PostgreSQL, booking → e-mail delivered).
- A failed delivery is retried with exponential back-off (1, 2, 4, 8 minutes); after 5 attempts the message is
  marked `FailedAt` and kept for inspection. `LastError` holds the exception type and message only.
- Delivery is **at least once**: a crash after sending but before marking the message processed sends it
  again. Real providers should be given the message id as an idempotency key.
- **Visibility (R-046).** A failed or stuck notification is not only a log line:
  - `/health` includes the check `outbox` (`api/Infrastructure/OutboxHealthCheck.cs`, `Services/Outbox/OutboxMonitor.cs`).
    It is **Degraded** when a message failed for good in the last 24 hours, or a message has been due for more
    than 10 minutes without being delivered (delivery has stopped). Degraded still answers 200, so the instance
    stays in rotation; the API works, only notifications do not. The check reports counts only.
  - The meter `HospitalManagement.Outbox` (`OutboxMetrics`) counts `hospital.outbox.messages.delivered`,
    `.retried` and `.failed`, tagged with the message type; it is exported with the other OpenTelemetry metrics.
    Alert on `failed` > 0 and on `/health` = Degraded. Setting up that alert belongs to wave 5 (R-046).

To connect a real provider, implement `IEmailService` or `ISmsService` and change one registration line.

Other integration points: Keycloak (OIDC discovery and JWKS over HTTP) and an OpenTelemetry collector
(OTLP, optional).

## 8. Configuration reference

| Setting | Purpose | Default |
|---|---|---|
| `ConnectionStrings:hospitaldb` | PostgreSQL connection string | none (required) |
| `Keycloak:*` | See section 4 | `Authority` required |
| `Database:MigrateOnStartup` | Apply migrations at startup | `false` (`true` in Development, compose, Aspire) |
| `Database:SeedOnStartup` | Insert sample data when tables are empty | `false` (`true` in `docker-compose.override.yml` and Aspire) |
| `Cors:AllowedOrigins` | Browser origins allowed to call the API | `http://localhost:3000` |
| `Swagger:Enabled` | Serve Swagger outside Development | `false` (`true` in `docker-compose.override.yml`) |
| `Outbox:Enabled` | Run the background outbox dispatcher in this instance | `true` |
| `Outbox:PollIntervalSeconds` | How often the dispatcher looks for due messages | `5` |

**Compose files.** `docker-compose.yml` holds the safe defaults: no sample data, no Swagger.
`docker-compose.override.yml` turns both on for local development and is loaded automatically by
`docker compose up`; `docker compose -f docker-compose.yml up` runs without it.

docker-compose reads `POSTGRES_USER`, `POSTGRES_PASSWORD`, `KEYCLOAK_ADMIN`, `KEYCLOAK_ADMIN_PASSWORD`,
`DEV_USERS_PASSWORD` and `API_PORT` from `.env`; see [.env.example](.env.example). The three passwords
have no default: the repository contains no credentials and compose refuses to start without them.

The web front end reads `VITE_API_URL` and `VITE_KEYCLOAK_URL`, `VITE_KEYCLOAK_REALM`,
`VITE_KEYCLOAK_CLIENT_ID` from `frontend-web/.env` (git-ignored, template `frontend-web/.envExample`); without
it the defaults match docker-compose.

## 9. Known architecture gaps

The production-readiness gaps (TLS, Keycloak production mode, secrets, backups, telemetry, …) are tracked
with ratings and a fix order in [docs/testing/RISK_REGISTER.md](docs/testing/RISK_REGISTER.md) §2.1–2.2 and
[docs/testing/QUALITY_GATES.md](docs/testing/QUALITY_GATES.md) §7. The structural gaps in the code itself:

| Gap | Where | Direction |
|---|---|---|
| **Nobody is alerted when a notification fails for good.** `/health` and the outbox metrics show it (§7), but no alert is set up, and the message itself is only in the database (`OutboxMessages.FailedAt`) | Outbox | An alert (R-046) |
| **Every `DbUpdateException` becomes 409** | `DbUpdateExceptionHandler` | Map only unique and foreign-key violations to 409 |
| **No optimistic concurrency** outside appointments (`Version`, D-12) and medical records (`Revision`, R-056): the later save overwrites the earlier one | Patients, doctors, services, departments, nurses | A mechanism per table when decided (D-12) |
| **Instance-local state.** User-sync cache in memory; migrations and seed at startup | `UserService`, `DatabaseInitializer` | Decided: one instance (D-6); comes back with a second instance (R-038, R-039) |
| **Domain model.** `Patient` requires a `Service`; entities hold no behavior (the identity fields and the E.164 phone came with R-044, 2026-12-07) | `Domain/Entities` | Move state transitions into the entities |
| **No paging** on list endpoints | All `GET` lists | One paging convention |

## 10. Testing and CI

How the system is tested is described in [docs/testing/](docs/testing/README.md); this section only
records what the architecture provides for it.

| Test project | Uses from the architecture |
|---|---|
| `backend/tests/HospitalManagement.UnitTests` | Services depend on interfaces (`ICurrentUserContext`, `IAuditService`, `INotificationService`) and on `TimeProvider`, so business rules run with fakes and a fixed clock |
| `backend/tests/HospitalManagement.ApiTests` | `public partial class Program` lets `WebApplicationFactory<Program>` host the real pipeline; only the JWT signing key is replaced, so issuer, audience, lifetime and role mapping are the production code; PostgreSQL through Testcontainers |

Which checks run on a pull request, and which of them block the merge, is kept in one place:
[QUALITY_GATES.md §1](docs/testing/QUALITY_GATES.md#1-gates).

## 11. Decision log

Decisions already taken, so they are not reopened by accident, and decisions still open. Each open one
blocks the gap named next to it.

| ID | Decision | Status |
|---|---|---|
| D-1 | Modular monolith: one API, layered `Domain → Data → Services → api`; no microservices | Taken |
| D-2 | Keycloak owns identities, credentials and roles; the API is a resource server and mirrors users locally | Taken |
| D-3 | Every endpoint requires a hospital role unless it opts out with `[AllowAnonymous]` | Taken (`cd15a5e`) |
| D-4 | Medical records keep every version, saved in the same transaction as the edit | Taken (`871484e`) |
| D-5 | Synthetic data only, but everything built and tested as in production (`docs/testing/BUSINESS_FLOWS.md`) | Taken (Q-007) |
| D-6 | One API instance or several | Taken: **one instance**, because the system runs locally only (Q-008, 2026-11-20); revisited with D-7 |
| D-7 | Deployment target and reference topology (compose vs. Aspire publish vs. Kubernetes) | Taken: **local docker compose only**, tests in GitHub Actions (Q-006, 2026-11-20); the deployment risks are accepted for local use (RISK_REGISTER §5) |
| D-8 | Atomic with the change: the audit entry, the record revision and the outbox messages (one transaction per write request; audit fails closed). Delivered afterwards, at least once: notifications. Rules that span two requests on one appointment (a record vs. its status) are serialized by a row lock on the appointment (`AppointmentLocking`, A-006); a patient link and a change of that patient's email by a row lock on the patient (`PatientLocking`, Q-085); a stay's admission, transfer, its correction, change of doctor, end and reopening by row locks on the stay, its department and its patient (`AdmissionLocking`, R-160), and a new record against the stay's cancellation by the same lock on the stay (R-161); the first requests of one sign-in by a row lock on the user (`UserLocking`, R-164); overlapping bookings by a database constraint (R-048) | Taken (architecture review C-4) |
| D-9 | Where authorization decisions live: role attributes and policies for *which endpoints*, `IPatientAccessPolicy` for *which patient's data*, services for business invariants (§3); enforced by an architecture test | Taken (architecture review C-3) |
| D-10 | Error contract: ProblemDetails only | Taken: every error with a reason is ProblemDetails (`HospitalControllerBase`), an ownership or role 403 is empty; pinned by `ErrorContractTests` and described in `contracts/openapi.json` (R-061) |
| D-11 | API contracts: where DTOs live, versioning, how the front end gets its types | **Open** |
| D-12 | Concurrency control mechanism | **Decided** for appointments (repository owner, 2026-12-28): an integer `Version`, raised by every stored change and compared under the row lock, 409 on another version (R-088). Other tables keep their own mechanism until decided |
| D-13 | Time-zone contract of the API (offsets required?) | Taken: **an offset is required**; a time without one is refused with 400, `Z` and offsets are stored as the same instant in UTC (R-051, PR #14; `TimeZoneTests`) |
| D-14 | Data lifecycle: soft or hard delete of patients, retention of audit log and revisions | Patients: taken, **archive** (soft delete: `ArchivedAt`, restore by an Admin; RISK_REGISTER Q-094, Q-095). Retention of the audit log and revisions: **Open** |
| D-15 | Reference runtime: .NET 10 for the API, container, AppHost and tests | Taken |
| D-16 | One service contract for every module: DTOs in and out, `ServiceResult<T>`, cancellation, audit of every change (§1) | Taken (architecture review C-2) |
| D-17 | Property-based tests: FsCheck 3.x, in the API test project only, each property wrapped in an xUnit `[Fact]` / `[Theory]`; a fixed seed on pull requests and a new seed every night; no fast-check, because the web frontend has no care-team rule ([TEST_STRATEGY §4](docs/testing/TEST_STRATEGY.md#property-tests)) | Taken (RISK_REGISTER Q-141) |
