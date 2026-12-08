import { describe, expect, it } from "vitest";
import { screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import type { HospitalRole } from "../auth/keycloak";
import { renderWithStore } from "../test/render";
import { answer, signedInAs } from "../test/appointmentTestKit";
import PrivateRoutes from "./PrivateRoutes";

const openAppointmentsAs = (roles: HospitalRole[]) => {
  signedInAs(roles);
  renderWithStore(
    <MemoryRouter initialEntries={["/appointment"]}>
      <PrivateRoutes />
    </MemoryRouter>,
  );
};

// Every hospital role may list appointments; without a recognised role the page is not routed (RISK_REGISTER Q-102).
describe("the Appointments page is routed only for a hospital role @R-067", () => {
  it("AppointmentsRoute_Nurse_OpensThePage", async () => {
    answer({ list: [] });
    openAppointmentsAs(["Nurse"]);

    expect(await within(screen.getByRole("main")).findByRole("heading", { name: "Appointments" })).toBeInTheDocument();
  });

  it("AppointmentsRoute_NoRole_RendersNothing", () => {
    openAppointmentsAs([]);

    // Positive control: the Nurse test above finds the page's heading in the same main area (rule 4).
    expect(screen.getByRole("main").textContent).toBe("");
  });
});
