# Start here

One page for anyone new. Read it once (about five minutes), do the first day below, and open the other documents only
when a task needs them.

## What the system does

Hospital Management is a web application for the daily work of a hospital. Staff register patients, book appointments,
admit patients to a department and write medical records; patients see their own data. All data is synthetic, and the
system runs locally only, but it is built and tested as if the patients were real.

| Role | In short |
|---|---|
| **Admin** | Manages doctors, nurses, patients, services and accounts, and corrects mistakes. Never sees medical records. |
| **Doctor** | Treats patients: appointments, admissions, writes and signs medical records. |
| **Nurse** | Registers and admits patients, books appointments, enters vital signs and notes. |
| **Patient** | Sees their own appointments, admissions and signed records, and books visits. |

Technically: a React frontend (`frontend-web/`) calls an ASP.NET Core API (`backend/`), which stores data in PostgreSQL.
Everyone signs in through Keycloak.

## Words you will meet

| Word | Meaning | More |
|---|---|---|
| **Care team** | The doctors and nurses who may read a patient's medical records, because of a visit or a stay in their department. Being a doctor is not enough. | [F-17](testing/BUSINESS_FLOWS.md#f-17-care-team-access-to-medical-records) |
| **Visit** | An appointment, seen from the medical side. | [F-07](testing/BUSINESS_FLOWS.md#f-07-the-visit) |
| **Stay** | The time from admission to a department until discharge, transfers included. | [F-22](testing/BUSINESS_FLOWS.md#f-22-admission-to-a-department) |
| **Draft, signed record** | A record starts as a draft, which the patient does not see. Once signed it never changes. | [F-16](testing/BUSINESS_FLOWS.md#f-16-signing-a-medical-record) |
| **Addendum** | Text added to a signed record, because the record itself cannot be edited. | [F-20](testing/BUSINESS_FLOWS.md#f-20-addenda-and-correction-requests) |
| **Emergency access** | Read-only access for 24 hours for a doctor or nurse outside the care team. A reason is required and every read is logged. | [F-21](testing/BUSINESS_FLOWS.md#f-21-emergency-access) |
| **Linked account** | A sign-in account connected to a doctor, nurse or patient record. Without the link the person cannot reach their data. | [F-01](testing/BUSINESS_FLOWS.md#f-01-staff-and-patient-account-onboarding) |
| **Archive** | What "delete" does to a patient: hidden, but the history stays. | [F-02](testing/BUSINESS_FLOWS.md#f-02-patient-registration) |

Codes such as `R-069` (a risk), `Q-017` (a question a person answers), `F-02.6` (expected behaviour) and `G4` (an automatic
check) are explained in [Identifiers](testing/README.md#identifiers). To find one, search the repository for the code.

## Your first day

1. **Run it.** Follow [Getting Started](../Readme.md#getting-started).
2. **Look around.** Sign in as `emily.carter` (nurse), then as `lucy.fletcher` (patient), and compare what each sees.
3. **Read one flow** from start to end: [Booking an appointment](testing/BUSINESS_FLOWS.md#f-03-booking-an-appointment).
   Then find one of its scenarios in a test by searching for `F-03.3`.
4. **Run the checks:** `scripts/verify.sh`, or `scripts/verify.ps1` on Windows. It says what it ran and what it did not.

## Your first change

1. **Agree on what should happen.** Expected behaviour and risks are decided by a person before any code is written. If
   something is not written down, ask; do not guess.
2. **Work on a branch,** never on `master`. Write the code and its test together.
3. **Run the checks,** open a pull request and answer every item of its template.
4. **A person reviews and merges it.**

The full version, with who does what, is [How the work flows](testing/README.md#how-the-work-flows). One rule has no
exceptions: a test is never weakened to make it pass.

## I need to…

| I need to… | Open |
|---|---|
| know what should happen in a situation | [BUSINESS_FLOWS](testing/BUSINESS_FLOWS.md) |
| understand how the system is built, or why | [ARCHITECTURE](../ARCHITECTURE.md), decisions in §11 |
| call or change an endpoint | [API_ENDPOINTS](API_ENDPOINTS.md) |
| know who may do what | [SECURITY_TESTING §2](testing/SECURITY_TESTING.md#2-role-by-endpoint-matrix) |
| write a test | [TEST_STRATEGY](testing/TEST_STRATEGY.md): §2 for the level, §4 for the rules |
| find out why my pull request is red | [QUALITY_GATES §1](testing/QUALITY_GATES.md#1-gates) |
| look up a risk or a decision | [RISK_REGISTER](testing/RISK_REGISTER.md); search for the code, do not read it through |
| change the web frontend or its tests | [UI_TEST_DESIGN](testing/UI_TEST_DESIGN.md) |

**Records, not reading material:** [RED_EVIDENCE](testing/RED_EVIDENCE.md) (proof that older tests can fail) and
[audits](audits/) (dated reports; they describe the day they were written).
