import { describe, expect, it } from "vitest";
import { screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import type { HospitalRole } from "../auth/keycloak";
import { renderWithStore } from "../test/render";
import { recordRequests, signedInAs, trackDispatches } from "../test/appointmentTestKit";
import { answerNurses, findNurseRow, nurse } from "../test/nurseTestKit";
import PrivateRoutes from "./PrivateRoutes";

const openNursesAs = (roles: HospitalRole[]) => {
  signedInAs(roles);
  renderWithStore(
    <MemoryRouter initialEntries={["/nurse"]}>
      <PrivateRoutes />
    </MemoryRouter>,
  );
};
const menuItem = () => screen.queryByRole("menuitem", { name: /Nurses/ });

// Nurse administration is Admin only (SECURITY_TESTING §2 rows /api/Nurse; BUSINESS_FLOWS F-17.15).
describe("the Nurses page is routed only for an administrator @R-067", () => {
  it("NursesRoute_Admin_ShowsTheMenuItemAndLoadsNursesAndDepartmentsOnce", async () => {
    const requests = recordRequests();
    answerNurses({ lists: [[nurse(5)]] });
    const settled = trackDispatches();
    openNursesAs(["Admin"]);

    expect(await within(screen.getByRole("main")).findByRole("heading", { name: "Nurses" })).toBeInTheDocument();
    await findNurseRow("Nurse 5");
    await settled();
    expect(menuItem()).not.toBeNull();
    expect(screen.getByRole("heading", { name: "Nurses Page" })).toBeInTheDocument();
    expect([...requests].sort()).toEqual(["GET /api/Department", "GET /api/Nurse"]);
  });

  it.each<{ name: string; roles: HospitalRole[] }>([
    { name: "Doctor", roles: ["Doctor"] },
    { name: "Nurse", roles: ["Nurse"] },
    { name: "Patient", roles: ["Patient"] },
    { name: "no role", roles: [] },
  ])("NursesRoute_OtherRole_ShowsNoMenuItemNoContentAndSendsNoNurseRequest ($name)", async ({ roles }) => {
    const requests = recordRequests();
    const settled = trackDispatches();
    openNursesAs(roles);
    await settled();

    // Precondition: the menu is rendered (rule 18). Positive control: the Admin test finds the item, the page and the
    // requests the same way (rule 4).
    expect(screen.getByRole("menuitem", { name: /Home/ })).toBeInTheDocument();
    expect(menuItem(), "the Nurses menu item is shown to a role the matrix refuses").toBeNull();
    expect(screen.getByRole("main").textContent, "the Nurses page is rendered for a role the matrix refuses").toBe("");
    expect(
      requests.filter((request) => request.includes("/api/Nurse")),
      "a refused role asked for nurses",
    ).toEqual([]);
  });
});
