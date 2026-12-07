import { describe, expect, it, onTestFinished, vi } from "vitest";
import { screen, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { getHospitalRoles, type HospitalRole } from "../../auth/keycloak";
import { API, server, services } from "../../test/server";
import { renderWithStore } from "../../test/render";
import Patient from "./Patient";

// RISK_REGISTER Q-082: an administrator changed the email after the list was loaded; the edit form must load the
// current patient, so a nurse sends the stored email (and is not refused with 403). Q-087: when that load fails, the
// reason is shown and the form stays closed. Literals (assertion rule 2).
const listed = {
  id: 32,
  firstName: "Test",
  lastName: "Patient Old",
  dateOfBirth: "1985-05-20",
  phone: "+447700900100",
  email: "test.listed@hospital.test",
  serviceId: 1,
  serviceName: services[0].name,
};
const current = { ...listed, email: "test.current@hospital.test" };

function recordRequests() {
  const requests: string[] = [];
  const record = ({ request }: { request: Request }) => {
    requests.push(`${request.method} ${new URL(request.url).pathname}`);
  };
  server.events.on("request:start", record);
  onTestFinished(() => {
    server.events.removeListener("request:start", record);
  });
  return requests;
}

describe("editing a patient loads the stored patient first @R-067", () => {
  it.each<{ roles: HospitalRole[] }>([{ roles: ["Nurse"] }, { roles: ["Admin"] }])(
    "as $roles: the form shows and sends the current email, not the one in the list",
    async ({ roles }) => {
      vi.mocked(getHospitalRoles).mockReturnValue(roles);
      const requests = recordRequests();
      const bodies: unknown[] = [];
      server.use(
        http.get(`${API}/Patient`, () => HttpResponse.json([listed])),
        http.get(`${API}/Patient/32`, () => HttpResponse.json(current)),
        http.put(`${API}/Patient/32`, async ({ request }) => {
          bodies.push(await request.json());
          return HttpResponse.json({ ...current, lastName: "Patient Renamed" });
        }),
      );
      const { user } = renderWithStore(<Patient />);
      const row = await screen.findByRole("row", { name: /Patient Old/ });

      await user.click(within(row).getByRole("button", { name: "Edit" }));
      expect(await screen.findByLabelText("Patient email")).toHaveValue("test.current@hospital.test");
      expect(screen.getByText("Edit patient")).toBeInTheDocument(); // the drawer opened as an edit, not a create
      await user.clear(screen.getByLabelText("Last name"));
      await user.type(screen.getByLabelText("Last name"), "Patient Renamed");
      await user.click(screen.getByRole("button", { name: "Update Patient" }));

      expect(await screen.findByText("Patient saved")).toBeInTheDocument(); // the save has finished (rule 9)
      expect(bodies).toEqual([
        {
          firstName: "Test",
          lastName: "Patient Renamed",
          dateOfBirth: "1985-05-20",
          phone: "+447700900100",
          email: "test.current@hospital.test",
          serviceId: 1,
        },
      ]);
      expect(requests.filter((r) => r !== "GET /api/Service")).toEqual([
        "GET /api/Patient",
        "GET /api/Patient/32",
        "PUT /api/Patient/32",
      ]);
    },
  );

  it("shows why the patient cannot be loaded and does not open the form", async () => {
    vi.mocked(getHospitalRoles).mockReturnValue(["Nurse"]);
    const requests = recordRequests();
    server.use(
      http.get(`${API}/Patient`, () => HttpResponse.json([listed])),
      http.get(`${API}/Patient/32`, () =>
        HttpResponse.json(
          {
            type: "https://tools.ietf.org/html/rfc9110#section-15.5.5",
            title: "Not Found",
            status: 404,
            detail: "Patient with ID 32 not found",
          },
          { status: 404, headers: { "Content-Type": "application/problem+json" } },
        ),
      ),
    );
    const { user } = renderWithStore(<Patient />);
    const row = await screen.findByRole("row", { name: /Patient Old/ });

    await user.click(within(row).getByRole("button", { name: "Edit" }));

    expect(await screen.findByText("Patient with ID 32 not found")).toBeInTheDocument(); // Q-087: the API's reason
    // Positive control for this absence: the test above finds the form's email field after the same click (rule 4).
    expect(screen.queryByLabelText("Patient email")).not.toBeInTheDocument();
    expect(requests.filter((r) => r !== "GET /api/Service")).toEqual(["GET /api/Patient", "GET /api/Patient/32"]);
  });
});
