import { describe, expect, it } from "vitest";
import { screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import type { HospitalRole } from "../auth/keycloak";
import { renderWithStore } from "../test/render";
import { signedInAs } from "../test/appointmentTestKit";
import { answerAdmissions } from "../test/admissionTestKit";
import type { Links } from "../test/medicalRecordTestKit";
import PrivateRoutes from "./PrivateRoutes";

const openAdmissionsAs = (roles: HospitalRole[]) => {
  signedInAs(roles);
  renderWithStore(
    <MemoryRouter initialEntries={["/admission"]}>
      <PrivateRoutes />
    </MemoryRouter>,
  );
};
const menuItem = () => screen.queryByRole("menuitem", { name: /Admissions/ });

// Every hospital role may read stays, a patient their own (SECURITY_TESTING §2, RISK_REGISTER Q-181).
describe("the Admissions page is routed for every hospital role @R-067", () => {
  it.each<{ role: HospitalRole; me?: Links[] }>([
    { role: "Admin" },
    { role: "Doctor", me: [{ doctorId: 7, departmentIds: [1] }] },
    { role: "Nurse", me: [{ nurseId: 12, departmentIds: [1] }] },
    { role: "Patient", me: [{ patientId: 31 }] },
  ])("AdmissionsRoute_OpensThePageAndListsIt ($role)", async ({ role, me }) => {
    answerAdmissions({ list: [[]], me });
    openAdmissionsAs([role]);

    expect(await within(screen.getByRole("main")).findByRole("heading", { name: "Admissions" })).toBeInTheDocument();
    expect(await screen.findByText("No stays")).toBeInTheDocument();
    expect(menuItem()).not.toBeNull();
  });

  it("AdmissionsRoute_NoRole_RendersNothingAndHidesTheMenuItem", () => {
    openAdmissionsAs([]);

    // Positive control: the rows above find the heading and the menu item the same way (rule 4).
    expect(screen.getByRole("main").textContent).toBe("");
    expect(menuItem()).toBeNull();
  });
});
