## Hospital Management System

The Hospital Management System is a project developed for managing hospital operations efficiently. It consists of a backend API built with ASP.NET Core and Entity Framework Core on .NET 10, following the principles of Clean Architecture, and a web frontend developed using React TypeScript that signs in through Keycloak.

### Features

- Doctors, departments and services: add, edit and delete, with the services each doctor offers (many-to-many)
- Nurses: add and edit, and assign to another department for a limited time
- Patients: register, edit, archive and restore; each patient belongs to one service (one-to-many)
- Appointments: book, confirm, reschedule, cancel and close
- Admissions: admit a patient to a department, transfer and discharge
- Medical records: a draft that a doctor signs, with version history, addenda and correction requests; only the
  patient's care team reads them, or a doctor or nurse with emergency access
- Sign-in through Keycloak with four roles (Admin, Doctor, Nurse, Patient), and an audit log of every change

### Technologies Used

#### Backend (APIs)

- ASP.NET Core with Clean Architecture
- Entity Framework Core 10, PostgreSQL

#### Frontend (Web)

- React with TypeScript
- Axios for API requests
- Redux Toolkit for state management
- Ant Design (Antd) for UI components

## Getting Started

#### Setting up the Backend:

The backend is an ASP.NET Core API with PostgreSQL and Keycloak. See [ARCHITECTURE.md](ARCHITECTURE.md) for how it fits together and [docs/API_ENDPOINTS.md](docs/API_ENDPOINTS.md) for every endpoint.

**Option 1: Docker (everything in containers).** Requires Docker Desktop.

1. Copy `.env.example` to `.env` and set `POSTGRES_PASSWORD`, `KEYCLOAK_ADMIN_PASSWORD` and `DEV_USERS_PASSWORD`. No password is stored in the repository, and `.env` is git-ignored.
2. From the repository root run `docker compose up --build`. This also loads `docker-compose.override.yml`,
   which adds sample data and Swagger for local development. `docker compose -f docker-compose.yml up --build`
   runs without them.
3. Open Swagger at `http://localhost:5117/swagger` and click **Authorize** to sign in.
4. Keycloak admin console: `http://localhost:8080` (user and password from `.env`).

Sample sign-ins: eight named accounts, two per role (table below), all with the password you set in `DEV_USERS_PASSWORD`.

**Option 2: .NET Aspire (API and web frontend from source, with dashboard).** Requires Docker Desktop, the .NET 10 SDK and Node.js.

1. Set the sample users' password once: `dotnet user-secrets set "Parameters:dev-users-password" "<your password>" --project backend/HospitalManagement.AppHost`.
2. Run `dotnet run --project backend/HospitalManagement.AppHost`. This starts PostgreSQL, Keycloak, the API and the web
   frontend (Aspire runs `npm install` and `npm run dev` itself), so the frontend steps below are not needed.
3. Open the dashboard link printed in the console. The frontend is at `http://localhost:3000`, the API at `http://localhost:5117/swagger`.

Both options use port 8080 for Keycloak, so run one at a time. Migrations and sample data are applied automatically on startup.

The sample data goes only into an empty database. If yours already holds data (for example the older sample users
`admin.user`, `doctor.user` …), the API starts as it is and logs "Sample data was not seeded because the database is
not empty". Reset it to get the sample data: `docker compose down -v` (this deletes the local database and Keycloak's,
so Keycloak imports the new sample users too); for Aspire, delete the `hospitalmanagement-aspire-postgres` volume.

#### What each sample user can do

The eight sample users share the password set in step 1 (`DEV_USERS_PASSWORD` or `Parameters:dev-users-password`).
Each has exactly one role, and each sample doctor, nurse and patient is already linked to their own account:

| Role | Sign in as | Linked to |
|---|---|---|
| Admin | `amelia.hart` (Amelia Hart), `thomas.reed` (Thomas Reed) | – |
| Doctor | `oliver.bennett` (Dr Oliver Bennett, Cardiology), `grace.holloway` (Dr Grace Holloway, General Medicine) | their own doctor profile |
| Nurse | `emily.carter` (Emily Carter, Cardiology), `james.whitfield` (James Whitfield, General Medicine) | their own nurse profile (same email; employee numbers `TEST-N0001`, `TEST-N0002`) |
| Patient | `lucy.fletcher` (Lucy Fletcher), `henry.walsh` (Henry Walsh) | their own patient record (same email) |

The sample data also holds 3 services (Cardiology consultation, General check-up, Blood test; both doctors offer the
blood test), one appointment per patient in every status (past ones completed or missed, future ones scheduled,
confirmed or cancelled) and a signed medical record and a draft per patient: Lucy Fletcher's, written and later amended
by Dr Bennett, so the signed one has a history, and Henry Walsh's, written by Dr Holloway. Medical records are open only
to the patient's care team: Lucy's visits that count are with Dr Bennett in Cardiology, so `oliver.bennett` and
`emily.carter` see her records; Henry's are with Dr Holloway in General Medicine, so `grace.holloway` and
`james.whitfield` see his. `emily.carter` also holds an active emergency access to Henry's records (read only, 24
hours from 2 hours before the database was created), and `grace.holloway`'s earlier emergency access to Lucy's has
ended. Lucy has an open stay in Cardiology since the evening before, Henry a closed one in General Medicine; both give the access their visits already give. Dates are relative to the day the database was created.
Loading the sample data writes no audit entries; a sample account's first sign-in is audited as `User.Login`.

The API decides what each role may do; the full list per endpoint is the role matrix at the end of
[docs/API_ENDPOINTS.md](docs/API_ENDPOINTS.md).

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

#### Setting up the Frontend (Web):

Only needed with Option 1; Aspire (Option 2) starts the frontend for you.

Open the frontend-web directory. `cd frontend-web`
Optional: copy `.envExample` to `.env` to change the API or Keycloak address (`.env` is git-ignored; without
it the defaults match docker-compose: API on 5117, Keycloak on 8080). Then sign in at `http://localhost:3000`
with one of the sample users.
Install dependencies:
`npm install`
Run the development server:
`npm run dev`
Or using docker:
`docker compose up`

## Quality and testing

Every change is tested against the risks it could cause, and a person makes every decision. AI agents help to
find risks, design tests and review changes, but they only advise; the automated checks in CI never call an AI.

[![How a change is tested: ten steps from input to monitoring, with what each step is responsible for](docs/images/testing-flow-detailed.png)](docs/images/testing-flow-detailed.png)

*Select the picture to open it in full size.*

In short: a change starts as a requirement or a finding (1). It is analysed in plain language for behaviour and risks (2); the product
owner confirms the expected behaviour and the test owner rates the risks in the risk register, before any code
is written (3). Tests are designed at the lowest level that can prove each risk (4), written
together with the code (5) and reviewed (6). Every pull request must pass the automated gates (7) before the code
owner merges it (8); a risk counts as covered only once a passing test proves it (9). Nightly runs keep watching
(10), and any failure starts the loop again at step 2.

New to the team? Start with [Start here](docs/testing/README.md#start-here) in docs/testing/README.md: how to run
the tests, the ten steps, your first pull request and which document to open when.
