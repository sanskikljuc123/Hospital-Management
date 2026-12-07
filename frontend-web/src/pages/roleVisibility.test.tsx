import { describe, expect, it, vi } from "vitest";
import { screen, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { API, server } from "../test/server";
import { renderWithStore } from "../test/render";
import { getHospitalRoles, type HospitalRole } from "../auth/keycloak";
import Doctor from "./Doctor/Doctor";
import Patient from "./Patient/Patient";
import Service from "./Service/Service";

// Actions the signed-in roles may not use are not in the page at all (RISK_REGISTER Q-015, Q-017 … Q-020); the
// explanation a patient gets instead of the Patients page is tested in routes/patientListAccess.test.tsx. Expected
// values follow SECURITY_TESTING §2, with POST and PUT /api/Patient refused to a doctor (Q-017). Several roles: the
// union of what each may do (Q-020).
// Every case answers with its own row (named after its roles), so a row left in the shared store by an earlier
// case cannot satisfy the assertions, and no case ends with its list request still running.
const EXPLANATION = "The patient list is only available to hospital staff.";

type Expected = { roles: HospitalRole[]; header: string[]; row: string[] };

const label = (roles: HospitalRole[]) => roles.join(" and ") || "no role";
const signedInAs = (roles: HospitalRole[]) => vi.mocked(getHospitalRoles).mockReturnValue(roles);
const headerActions = () =>
  screen.queryAllByRole("button", { name: /^Add a new / }).map((button) => button.textContent?.trim());
const rowActions = (row: HTMLElement) =>
  within(row)
    .queryAllByRole("button")
    .map((button) => button.getAttribute("aria-label"));

function answerDoctors(roles: HospitalRole[]) {
  const doctor = {
    id: 1,
    firstName: "Test",
    lastName: "Doctor",
    birthday: "1980-01-02T00:00:00Z",
    address: `${label(roles)} Street`,
    departmentId: 3,
    serviceIds: [1],
  };
  server.use(http.get(`${API}/doctor`, () => HttpResponse.json([doctor])));
  return () => screen.findByRole("row", { name: new RegExp(`${doctor.address}`) });
}
function answerServices(roles: HospitalRole[]) {
  const service = { id: 3, name: `${label(roles)} Service`, description: "Synthetic", departmentId: 2 };
  server.use(http.get(`${API}/Service`, () => HttpResponse.json([service])));
  return () => screen.findByRole("row", { name: new RegExp(service.name) });
}
function answerPatients(roles: HospitalRole[]) {
  const patient = {
    id: 2,
    userName: `${label(roles)} Patient`,
    phone: 12345678,
    email: "test.patient@hospital.test",
    serviceId: 1,
    serviceName: "Test Service A",
  };
  server.use(http.get(`${API}/Patient`, () => HttpResponse.json([patient])));
  return () => screen.findByRole("row", { name: new RegExp(patient.userName) });
}

const readOnly: Expected[] = [
  { roles: ["Doctor"], header: [], row: ["View"] },
  { roles: ["Nurse"], header: [], row: ["View"] },
  { roles: ["Patient"], header: [], row: ["View"] },
  { roles: ["Doctor", "Nurse"], header: [], row: ["View"] },
  // No hospital role (stopped at sign-in, AuthGate): the list is not the user's either, so not even View (Q-020, Q-031).
  { roles: [], header: [], row: [] },
];
const doctorsRows: Expected[] = [
  { roles: ["Admin"], header: ["Add a new Doctor"], row: ["View", "Edit", "Delete"] },
  { roles: ["Admin", "Patient"], header: ["Add a new Doctor"], row: ["View", "Edit", "Delete"] },
  ...readOnly,
];
const servicesRows: Expected[] = [
  { roles: ["Admin"], header: ["Add a new service"], row: ["View", "Edit", "Delete"] },
  { roles: ["Admin", "Patient"], header: ["Add a new service"], row: ["View", "Edit", "Delete"] },
  ...readOnly,
];
const patientsStaffRows: Expected[] = [
  { roles: ["Admin"], header: ["Add a new Patient"], row: ["View", "Edit", "Delete"] },
  { roles: ["Nurse"], header: ["Add a new Patient"], row: ["View", "Edit"] },
  { roles: ["Doctor"], header: [], row: ["View"] },
  { roles: ["Doctor", "Nurse"], header: ["Add a new Patient"], row: ["View", "Edit"] },
  { roles: ["Nurse", "Patient"], header: ["Add a new Patient"], row: ["View", "Edit"] },
  { roles: ["Admin", "Patient"], header: ["Add a new Patient"], row: ["View", "Edit", "Delete"] },
];

describe("catalogue actions follow the role matrix @R-067", () => {
  it.each(doctorsRows)("DoctorsPage_ShowsOnlyTheActionsTheMatrixAllows ($roles)", async ({ roles, header, row }) => {
    const findRow = answerDoctors(roles);
    signedInAs(roles);

    renderWithStore(<Doctor />);

    expect(rowActions(await findRow())).toEqual(row);
    expect(headerActions()).toEqual(header);
  });

  it.each(servicesRows)("ServicesPage_ShowsOnlyTheActionsTheMatrixAllows ($roles)", async ({ roles, header, row }) => {
    const findRow = answerServices(roles);
    signedInAs(roles);

    renderWithStore(<Service />);

    expect(rowActions(await findRow())).toEqual(row);
    expect(headerActions()).toEqual(header);
  });

  it.each(patientsStaffRows)(
    "PatientsPage_ShowsOnlyTheActionsTheMatrixAllows ($roles)",
    async ({ roles, header, row }) => {
      const findRow = answerPatients(roles);
      signedInAs(roles);

      renderWithStore(<Patient />);

      expect(rowActions(await findRow())).toEqual(row);
      expect(headerActions()).toEqual(header);
      expect(screen.queryByText(EXPLANATION)).not.toBeInTheDocument();
    },
  );

  it("PatientsPage_StaffListRefusedWith403_ShowsTheApiRefusalNotTheExplanation", async () => {
    server.use(http.get(`${API}/Patient`, () => new HttpResponse(null, { status: 403 })));
    signedInAs(["Nurse"]);

    renderWithStore(<Patient />);

    expect(await screen.findByText("You are not allowed to do this.")).toBeInTheDocument();
    expect(screen.queryByText(EXPLANATION)).not.toBeInTheDocument();
  });
});
