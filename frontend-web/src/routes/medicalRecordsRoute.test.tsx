import { describe, expect, it } from "vitest";
import { screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import type { HospitalRole } from "../auth/keycloak";
import { renderWithStore } from "../test/render";
import { signedInAs } from "../test/appointmentTestKit";
import { answerRecords } from "../test/medicalRecordTestKit";
import PrivateRoutes from "./PrivateRoutes";

const openMedicalRecordsAs = (roles: HospitalRole[]) => {
  signedInAs(roles);
  renderWithStore(
    <MemoryRouter initialEntries={["/medical-record"]}>
      <PrivateRoutes />
    </MemoryRouter>,
  );
};
const menuItem = () => screen.queryByRole("menuitem", { name: /Medical Records/ });

// Clinical content: Doctor, Nurse and Patient may read it; an Admin may not (SECURITY_TESTING §2, RISK_REGISTER Q-106).
describe("the Medical records page is routed only for roles that may read records @R-067", () => {
  it.each<{ role: HospitalRole; me?: { patientId?: number; doctorId?: number } }>([
    { role: "Doctor", me: { doctorId: 7 } },
    { role: "Nurse" },
    { role: "Patient", me: { patientId: 31 } },
  ])("MedicalRecordsRoute_OpensThePageAndListsIt ($role)", async ({ role, me }) => {
    answerRecords({ list: [], me });
    openMedicalRecordsAs([role]);

    expect(
      await within(screen.getByRole("main")).findByRole("heading", { name: "Medical records" }),
    ).toBeInTheDocument();
    expect(menuItem()).not.toBeNull();
  });

  it.each<{ name: string; roles: HospitalRole[] }>([
    { name: "Admin", roles: ["Admin"] },
    { name: "no role", roles: [] },
  ])("MedicalRecordsRoute_RendersNothingAndHidesTheMenuItem ($name)", ({ roles }) => {
    openMedicalRecordsAs(roles);

    // Positive control: the rows above find the page's heading and menu item the same way (rule 4).
    expect(screen.getByRole("main").textContent).toBe("");
    expect(menuItem()).toBeNull();
  });
});
