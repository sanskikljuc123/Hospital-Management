# Sample users and sample data

Who the sample users are, what the sample data holds, what each role can do in the web frontend, and how to reset it.
How to start the system: [Getting started](../Readme.md#getting-started).

## Sample users

The eight sample users share the password you set when you start the system (`DEV_USERS_PASSWORD` or `Parameters:dev-users-password`).
Each has exactly one role, and each sample doctor, nurse and patient is already linked to their own account:

| Role | Sign in as | Linked to |
|---|---|---|
| Admin | `amelia.hart` (Amelia Hart), `thomas.reed` (Thomas Reed) | – |
| Doctor | `oliver.bennett` (Dr Oliver Bennett, Cardiology), `grace.holloway` (Dr Grace Holloway, General Medicine) | their own doctor profile |
| Nurse | `emily.carter` (Emily Carter, Cardiology), `james.whitfield` (James Whitfield, General Medicine) | their own nurse profile (same email; employee numbers `TEST-N0001`, `TEST-N0002`) |
| Patient | `lucy.fletcher` (Lucy Fletcher), `henry.walsh` (Henry Walsh) | their own patient record (same email) |

## What the sample data holds

Besides the users, the sample data holds 3 services (Cardiology consultation, General check-up, Blood test; both doctors offer the
blood test), one appointment per patient in every status (past ones completed or missed, future ones scheduled,
confirmed or cancelled) and a signed medical record and a draft per patient: Lucy Fletcher's, written and later amended
by Dr Bennett, so the signed one has a history, and Henry Walsh's, written by Dr Holloway. Medical records are open only
to the patient's care team: Lucy's visits that count are with Dr Bennett in Cardiology, so `oliver.bennett` and
`emily.carter` see her records; Henry's are with Dr Holloway in General Medicine, so `grace.holloway` and
`james.whitfield` see his. `emily.carter` also holds an active emergency access to Henry's records (read only, 24
hours from 2 hours before the database was created), and `grace.holloway`'s earlier emergency access to Lucy's has
ended. Lucy has an open stay in Cardiology since the evening before, Henry a closed one in General Medicine; both give the access their visits already give. Dates are relative to the day the database was created.
Loading the sample data writes no audit entries; a sample account's first sign-in is audited as `User.Login`.

## What each role can do

The API decides what each role may do; the full list per endpoint is the role matrix in
[SECURITY_TESTING §2](testing/SECURITY_TESTING.md#2-role-by-endpoint-matrix).

| Sign in as | Web frontend (Doctors, Patients, Services, Appointments, Admissions, Medical records, Nurses pages) | API only (Swagger) |
|---|---|---|
| Admin | Everything: list, add, edit and delete doctors (with their official email and employee number, and whether each is linked to an account), patients and services; the Nurses page: add and edit nurse profiles (name, official email, employee number, department), assign one to another department for at most 14 days and end it, and see whether each profile is linked to an account ("Linked: <user name>") or waits for the nurse's first sign-in ("Waiting for first sign-in"); appointments, with status corrections; read all admissions, reopen a discharge and correct a transfer. No medical records | Departments, users and account links, audit log, deleting appointments |
| Doctor | List doctors, patients and services. Appointments (also marking them `Completed`); medical records of their care team; admit, transfer and discharge patients of their own department (the sample doctors are linked; a new doctor account is linked at its first sign-in to the doctor profile with the same email) | – |
| Nurse | List doctors, patients and services; add and edit patients (the email of an existing patient only an admin changes); appointments; read medical records and write vital signs and notes on drafts; admit patients to her own department and cancel her own admission (a new nurse account is linked at its first sign-in to the nurse profile with the same email) | – |
| Patient | List doctors (name, department and services; a doctor's birthday and address only an admin sees, as for doctors and nurses) and services. The Patients page only explains that it is for staff. Own appointments, admissions and signed medical records, once the account is linked to a patient record (at sign-in, by email) | – |

Things to know when you try the frontend:

- **Each page shows only what your role may do.** Add, edit and delete are hidden from a role that may not use them, and
  the API refuses the request with 403 in any case. Use an admin account to manage doctors and services.
- **A new account is linked differently from the sample ones.** A new patient account with a verified email is linked
  at its first sign-in to the patient with the same email. A new doctor account with the Doctor role and a verified
  email is linked at its first sign-in to the doctor profile with the same email (an admin adds that profile on the
  Doctors page first); until then it cannot write medical records.
- Appointments, admissions and medical records have their own pages. Departments, users and the audit log have no pages
  yet; use Swagger.

## Loading and resetting

Migrations and sample data are applied automatically on startup, with Docker and with .NET Aspire. Both use port 8080 for
Keycloak, so run one at a time. `docker compose up --build` also loads `docker-compose.override.yml`, which adds the
sample data and Swagger for local development; `docker compose -f docker-compose.yml up --build` runs without them.

The sample data goes only into an empty database. If yours already holds data (for example the older sample users
`admin.user`, `doctor.user` …), the API starts as it is and logs "Sample data was not seeded because the database is
not empty". Reset it to get the sample data: `docker compose down -v` (this deletes the local database and Keycloak's,
so Keycloak imports the new sample users too); for Aspire, delete the `hospitalmanagement-aspire-postgres` volume.

## Settings of the web frontend

Optional: copy `.envExample` to `.env` to change the API or Keycloak address (`.env` is git-ignored; without
it the defaults match docker-compose: API on 5117, Keycloak on 8080). 
Instead of `npm run dev`, the frontend can run in a container: `docker compose up` in `frontend-web/`.
