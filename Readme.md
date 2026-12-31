# Hospital Management System

[![CI](https://github.com/sanskikljuc123/Hospital-Management/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/sanskikljuc123/Hospital-Management/actions/workflows/ci.yml)

A web application for the daily work of a hospital: staff register patients, book appointments, admit patients to a
department and write medical records, and patients see their own data. It runs locally and holds only synthetic data,
but it is built and tested as if the patients were real.

![A doctor's Admissions page: one open stay in Cardiology with its actions](docs/images/app-admissions.png)

[What it does](#what-it-does) · [Getting started](#getting-started) · [Sign in](#sign-in) · [Repository](#repository) ·
[Quality](#quality-and-testing) · [Documentation](#documentation)

## What it does

- **Patients:** register, edit, archive and restore; each patient belongs to one service.
- **Appointments:** book, confirm, reschedule, cancel and close.
- **Admissions:** admit a patient to a department, transfer and discharge.
- **Medical records:** a draft that a doctor signs, with version history, addenda and correction requests. Only the
  patient's care team reads them, or a doctor or nurse with emergency access.
- **Administration:** doctors and the services each offers, nurses and their temporary assignments to another
  department, departments, accounts, and an audit log of every change.

**Built with** ASP.NET Core and Entity Framework Core on .NET 10 (Clean Architecture), PostgreSQL, Keycloak for sign-in, and React with
TypeScript, Redux Toolkit and Ant Design.

## Getting started

You need [Docker Desktop](https://www.docker.com/products/docker-desktop/) and [Node.js](https://nodejs.org/) 24.

1. **Set the passwords.** Copy `.env.example` to `.env` and fill in the three empty ones. You choose them; `.env` is
   never committed.
2. **Start the backend** from the repository root, and leave it running:

   ```bash
   docker compose up --build
   ```

3. **Start the frontend** in a second terminal:

   ```bash
   cd frontend-web
   npm install
   npm run dev
   ```

4. **Open <http://localhost:3000>** and [sign in](#sign-in).

| Also running | Address |
|---|---|
| API with Swagger (click **Authorize** to sign in) | <http://localhost:5117/swagger> |
| Keycloak admin console (user and password from `.env`) | <http://localhost:8080> |

<details>
<summary><b>Alternative: start everything with one command (.NET Aspire)</b></summary>

Needs Docker Desktop, the .NET 10 SDK and Node.js. Stop the Docker option first: both use port 8080.

```bash
dotnet user-secrets set "Parameters:dev-users-password" "<your password>" --project backend/HospitalManagement.AppHost
dotnet run --project backend/HospitalManagement.AppHost
```

The first command is needed only once. The second also starts the frontend. The console prints a link to the dashboard; the addresses are the same as above.

</details>

<details>
<summary><b>Something does not work?</b></summary>

- **Port 5117 is in use:** set `API_PORT` in `.env`, and the same port in `VITE_API_URL` in `frontend-web/.env` (copy it
  from `.envExample`). Signing in to Swagger works only on 5117.
- **The sample users or data are missing:** sample data goes only into an empty database. Reset it with
  `docker compose down -v`. **This deletes the local database and Keycloak's.**
- **A button is missing:** each page shows only what your role may do. Sign in with another role.

More: [sample data and resetting it](docs/SAMPLE_DATA.md).

</details>

## Sign in

All eight sample users share the password you set in `DEV_USERS_PASSWORD` (with Aspire, in the first command).

| Sign in as | Role | Try this |
|---|---|---|
| `amelia.hart`, `thomas.reed` | Admin | Manage doctors, nurses and services. Medical records are not shown to administrators. |
| `oliver.bennett`, `grace.holloway` | Doctor | Open the medical record of a patient, or admit one to your department. |
| `emily.carter`, `james.whitfield` | Nurse | Register a patient and book an appointment. |
| `lucy.fletcher`, `henry.walsh` | Patient | See your own appointments and signed records, and book a visit. |

Who is linked to whom, and everything each role can do: [docs/SAMPLE_DATA.md](docs/SAMPLE_DATA.md).

## Repository

| Folder | What is in it |
|---|---|
| `backend/` | The API, its business rules, the database and their tests |
| `frontend-web/` | The web application and its tests |
| `e2e/` | Tests of whole journeys in a real browser |
| `keycloak/` | The sign-in configuration and the sample users |
| `contracts/` | The API description that both sides are checked against |
| `docs/`, `scripts/` | The documentation; the checks, also run by `scripts/verify.sh` |

## Quality and testing

Every change is tested against the risks it could cause, and a person makes every decision. AI agents help to find
risks, design tests and review changes, but they only advise; the automated checks in CI never call an AI.

[![How a change is tested: ten steps from input to monitoring](docs/images/testing-flow-detailed.png)](docs/images/testing-flow-detailed.png)

*Select the picture to open it in full size.* The steps in words:
[How the work flows](docs/testing/README.md#how-the-work-flows).

## Documentation

**New here? Read [Start here](docs/README.md) first:** the words you will meet, your first day and your first change.

| I want to… | Open |
|---|---|
| understand how it is built | [ARCHITECTURE.md](ARCHITECTURE.md) |
| call the API | [docs/API_ENDPOINTS.md](docs/API_ENDPOINTS.md) |
| know what should happen in a situation | [docs/testing/BUSINESS_FLOWS.md](docs/testing/BUSINESS_FLOWS.md) |
| test or review a change | [docs/testing/README.md](docs/testing/README.md) |
