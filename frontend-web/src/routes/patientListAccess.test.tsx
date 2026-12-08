import { describe, expect, it, onTestFinished, vi } from "vitest";
import { screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { http, HttpResponse } from "msw";
import { getHospitalRoles, type HospitalRole } from "../auth/keycloak";
import { store } from "../store/store";
import { API, server } from "../test/server";
import { renderWithStore } from "../test/render";
import PrivateRoutes from "./PrivateRoutes";

// Decided in RISK_REGISTER Q-018, Q-019, Q-020, Q-030, Q-102; literals, not read from the code under test (rule 2).
const EXPLANATION = "The patient list is only available to hospital staff.";
// Medical records are clinical content: every role but Admin may read them (RISK_REGISTER Q-106).
const STAFF_MENU = ["Home", "Doctors List", "Patients List", "Services List", "Appointments", "Medical Records"];
const ADMIN_MENU = ["Home", "Doctors List", "Patients List", "Services List", "Appointments"];
const PATIENT_MENU = ["Home", "Doctors List", "Services List", "Appointments", "Medical Records"];
// Without a recognised role no list may be opened, appointments included (Q-031, Q-102).
const NO_ROLE_MENU = ["Home", "Doctors List", "Services List"];
const listed = {
  id: 7,
  firstName: "Test",
  lastName: "Patient B",
  dateOfBirth: "1985-05-20",
  phone: "+447700900300",
  email: "test.b@hospital.test",
  serviceId: 1,
  serviceName: "Test Service A",
};

/** Opens /patient as a user with `roles`; returns every request the page sends ("METHOD /path?query"). */
function openPatientsPageAs(roles: HospitalRole[]) {
  vi.mocked(getHospitalRoles).mockReturnValue(roles);
  const requests: string[] = [];
  const record = ({ request }: { request: Request }) => {
    // With the query: an Admin's first load must not ask for archived patients (Q-098).
    const url = new URL(request.url);
    requests.push(`${request.method} ${url.pathname}${url.search}`);
  };
  server.events.on("request:start", record);
  onTestFinished(() => {
    server.events.removeListener("request:start", record);
  });
  // Handled on purpose: a list request must show up in `requests`, not depend on onUnhandledRequest.
  server.use(http.get(`${API}/Patient`, () => HttpResponse.json([listed])));
  renderWithStore(
    <MemoryRouter initialEntries={["/patient"]}>
      <PrivateRoutes />
    </MemoryRouter>,
  );
  return requests;
}

const menuItems = () =>
  within(screen.getByRole("menu"))
    .getAllByRole("menuitem")
    .map((item) => item.textContent);

describe("the Patients page follows the user's roles @R-067", () => {
  it("shows a patient only the explanation", () => {
    openPatientsPageAs(["Patient"]);

    // The whole main area is the sentence: no heading, search, Add or table (Q-019). Allowlist (rule 4).
    expect(screen.getByRole("main").textContent).toBe(EXPLANATION);
    expect(within(screen.getByRole("main")).queryAllByRole("button")).toEqual([]);
  });

  it("names the page in the title for a patient", () => {
    openPatientsPageAs(["Patient"]);

    expect(within(screen.getByRole("banner")).getByRole("heading", { level: 4 }).textContent).toBe(
      "Patients List Page",
    );
  });

  it("hides the Patients List menu item from a patient", () => {
    openPatientsPageAs(["Patient"]);

    expect(menuItems()).toEqual(PATIENT_MENU);
  });

  it("asks the API for nothing and shows no 'not allowed' message to a patient", () => {
    const requests = openPatientsPageAs(["Patient"]);

    // A list load marks the slice "loading" as it starts (patientSlice.ts:140-143), and render() has run the page's
    // effects, so "idle" proves no load was ever started (rule 9). Positive control: the staff tests below.
    // `requests` alone cannot catch a list request here: the API client awaits the token first, so a request would
    // start only after these synchronous checks. The "idle" check above carries the proof; keep it.
    expect(store.getState().patient.status).toBe("idle");
    expect(requests).toEqual([]);
    // Positive control for this text: catalogueErrors.test.tsx, the empty 403 on the Patients page.
    expect(screen.queryByText("You are not allowed to do this.")).not.toBeInTheDocument();
  });

  const staff: { roles: HospitalRole[]; menu: string[] }[] = [
    { roles: ["Nurse"], menu: STAFF_MENU },
    { roles: ["Doctor"], menu: STAFF_MENU },
    { roles: ["Admin"], menu: ADMIN_MENU },
    { roles: ["Admin", "Patient"], menu: STAFF_MENU }, // the union of roles: the admin view (Q-020) and own records
    { roles: ["Nurse", "Patient"], menu: STAFF_MENU }, // the union of roles: a staff role is enough to see the list (Q-020)
  ];
  it.each(staff)(
    "shows $roles the patient list and its menu item, loaded with one request",
    async ({ roles, menu }) => {
      const requests = openPatientsPageAs(roles);

      const row = await screen.findByRole("row", { name: /Patient B/ });
      expect(menuItems()).toEqual(menu);
      expect(requests).toEqual(["GET /api/Patient"]);
      // Positive control for the patient's "no button in the main area" check: every staff role gets View in the row
      // (Add is not one of them: a doctor may not register patients, Q-017; roleVisibility.test.tsx) (rule 4).
      expect(within(row).getByRole("button", { name: "View" })).toBeInTheDocument();
    },
  );

  it("fails closed without a recognised role: explanation, no menu item, no request", () => {
    const requests = openPatientsPageAs([]);

    expect(screen.getByRole("main").textContent).toBe(EXPLANATION);
    expect(menuItems()).toEqual(NO_ROLE_MENU);
    // "idle" proves no list load ever started (patientSlice.ts:140-143); `requests` alone cannot, see above (rule 9).
    expect(store.getState().patient.status).toBe("idle");
    expect(requests).toEqual([]);
  });
});
