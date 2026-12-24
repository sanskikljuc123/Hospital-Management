import { describe, expect, it } from "vitest";
import { screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { API, server, services } from "../test/server";
import { renderWithStore } from "../test/render";
import Doctor from "./Doctor/Doctor";
import Patient from "./Patient/Patient";
import Service from "./Service/Service";

// A failed save or delete used to look like nothing happened: errors were stored but never shown, and the drawer
// closed before the API answered (UI_TEST_DESIGN D-6, R-062). The mocked errors are checked against the API
// contract (R-061): a ProblemDetails body where the API sends one, an empty 403 where it sends none.
const problem = (status: number, title: string, detail: string) =>
  HttpResponse.json(
    { type: "https://tools.ietf.org/html/rfc9110", title, status, detail },
    {
      status,
      headers: { "Content-Type": "application/problem+json" },
    },
  );

// The API's fixed 409 when the database refuses a delete (DbUpdateExceptionHandler.cs), pinned at the API level for the
// doctor by DataExposureTests.DeleteDoctor_RefusedByTheDatabase_Returns409WithoutTheDatabaseError. Literals, not read
// from the code under test.
const REFERENCED = "The record is referenced by other data or violates a uniqueness rule.";
const CONFLICT_TITLE = "The change conflicts with existing data";
// RISK_REGISTER Q-094: the archive of a patient with a future appointment.
const FUTURE_APPOINTMENTS = "The patient has future appointments. Cancel them before archiving the patient.";
// DoctorDto and PatientDto shapes from contracts/openapi.json; synthetic values (BUSINESS_FLOWS §4).
const keptDoctor = {
  id: 11,
  firstName: "Test",
  lastName: "Doctor Kept",
  birthday: "1980-01-02T00:00:00Z",
  address: "11 Test Street",
  departmentId: 1,
  serviceIds: [1],
};
const keptPatient = {
  id: 41,
  firstName: "Test",
  lastName: "Patient Kept",
  dateOfBirth: "1985-05-20",
  phone: "+447700900100",
  email: "test.kept@hospital.test",
  serviceId: 1,
  serviceName: services[0].name,
};

describe("catalogue pages show the API's errors @R-061 @R-062", () => {
  it("shows why a service cannot be deleted and keeps its row (409)", async () => {
    server.use(
      http.delete(`${API}/service/1`, () =>
        problem(409, "Conflict", "The service is still used by patients or doctors"),
      ),
    );
    const { user } = renderWithStore(<Service />);

    const row = await screen.findByRole("row", { name: new RegExp(services[0].name) });
    await user.click(within(row).getByRole("button", { name: "Delete" }));
    await user.click(await screen.findByRole("button", { name: "OK" }));

    expect(await screen.findByText("The service is still used by patients or doctors")).toBeInTheDocument();
    expect(screen.getByRole("row", { name: new RegExp(services[0].name) })).toBeInTheDocument();
  });

  it("keeps the edit form open with the API's reason when a changed service is refused (400)", async () => {
    // ServiceServiceImp.cs: a departmentId that no longer exists (the department was deleted after the list loaded).
    server.use(http.put(`${API}/service/1`, () => problem(400, "Bad Request", "Department with ID 1 not found")));
    const { user } = renderWithStore(<Service />);
    const row = await screen.findByRole("row", { name: new RegExp(services[0].name) });
    await user.click(within(row).getByRole("button", { name: "Edit" }));
    await user.clear(screen.getByLabelText("Description"));
    await user.type(screen.getByLabelText("Description"), "Changed description");

    await user.click(screen.getByRole("button", { name: "Update Service" }));

    expect(await screen.findByText("Department with ID 1 not found")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Update Service" })).toBeVisible();
    expect(screen.getByLabelText("Description")).toHaveValue("Changed description");
    const unchanged = screen.getByRole("row", { name: new RegExp(services[0].name) });
    expect(within(unchanged).getByRole("cell", { name: "Synthetic" })).toBeInTheDocument();
  });

  it("keeps the new-service form open when the save is refused with an empty 403", async () => {
    // The AdminOnly policy refuses with an empty 403, which the contract therefore does not describe
    // (ServiceController.cs); apiError.ts gives the text.
    server.use(http.post(`${API}/service`, () => new HttpResponse(null, { status: 403 })));
    const { user } = renderWithStore(<Service />);
    await user.click(await screen.findByRole("button", { name: "Add a new service" }));
    await user.type(screen.getByLabelText("Name"), "Test Service New");
    await user.type(screen.getByLabelText("Description"), "Synthetic");

    await user.click(screen.getByRole("button", { name: "Create Service" }));

    expect(await screen.findByText("You are not allowed to do this.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Create Service" })).toBeVisible();
    expect(screen.getByLabelText("Name")).toHaveValue("Test Service New");
    expect(screen.getByRole("heading", { name: "Total Services number: 2" })).toBeInTheDocument();
  });

  it("shows why a doctor cannot be deleted and keeps the row (409)", async () => {
    server.use(
      http.get(`${API}/doctor`, () => HttpResponse.json([keptDoctor])),
      http.delete(`${API}/doctor/11`, () => problem(409, CONFLICT_TITLE, REFERENCED)),
    );
    const { user } = renderWithStore(<Doctor />);

    const row = await screen.findByRole("row", { name: /11 Test Street/ });
    await user.click(within(row).getByRole("button", { name: "Delete" }));
    await user.click(await screen.findByRole("button", { name: "OK" }));

    expect(await screen.findByText(REFERENCED)).toBeInTheDocument();
    expect(screen.getByRole("row", { name: /11 Test Street/ })).toBeInTheDocument();
  });

  // Deleting a patient archives them; a future appointment refuses it with this text (RISK_REGISTER Q-094), pinned at
  // the API level by CatalogTests.DeletePatient_WithFutureAppointment_Returns409_AndChangesNothing.
  it("shows why a patient cannot be archived and keeps the row (409) @R-044", async () => {
    server.use(
      http.get(`${API}/Patient`, () => HttpResponse.json([keptPatient])),
      http.delete(`${API}/Patient/41`, () => problem(409, "Conflict", FUTURE_APPOINTMENTS)),
    );
    const { user } = renderWithStore(<Patient />);

    const row = await screen.findByRole("row", { name: /Patient Kept/ });
    await user.click(within(row).getByRole("button", { name: "Delete" }));
    await user.click(await screen.findByRole("button", { name: "OK" }));

    expect(await screen.findByText(FUTURE_APPOINTMENTS)).toBeInTheDocument();
    expect(screen.getByRole("row", { name: /Patient Kept/ })).toBeInTheDocument();
  });

  it("keeps the form open with the API's reason when a new doctor is refused (400)", async () => {
    server.use(
      http.get(`${API}/doctor`, () => HttpResponse.json([])),
      http.post(`${API}/doctor`, () => problem(400, "Bad Request", "One or more service IDs do not exist")),
    );
    const { user } = renderWithStore(<Doctor />);

    await fillNewDoctor(user);
    await user.click(screen.getByRole("button", { name: "Create Doctor" }));

    expect(await screen.findByText("One or more service IDs do not exist")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Create Doctor" })).toBeVisible();
    expect(screen.getByLabelText("Doctor Last Name")).toHaveValue("Doctor");
  });

  it("keeps the new-doctor form open when the save is refused with an empty 403 @R-067", async () => {
    // A role without Add never sends this from the page (Q-015); the E2E forces it with the role's own token and gets
    // this empty 403 (UI_TEST_DESIGN UI-NEG-04, Q-m). apiError.ts gives the text.
    server.use(
      http.get(`${API}/doctor`, () => HttpResponse.json([keptDoctor])),
      http.post(`${API}/doctor`, () => new HttpResponse(null, { status: 403 })),
    );
    const { user } = renderWithStore(<Doctor />);

    await fillNewDoctor(user);
    await user.click(screen.getByRole("button", { name: "Create Doctor" }));

    expect(await screen.findByText("You are not allowed to do this.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Create Doctor" })).toBeVisible();
    expect(screen.getByLabelText("Doctor Last Name")).toHaveValue("Doctor");
    expect(screen.queryByText("Doctor created")).not.toBeInTheDocument();
    expect(screen.getAllByRole("row", { name: /Doctor Kept/ })).toHaveLength(1);
  });

  it("confirms a saved doctor and closes the form (201)", async () => {
    server.use(
      http.get(`${API}/doctor`, () => HttpResponse.json([])),
      http.post(`${API}/doctor`, async ({ request }) =>
        HttpResponse.json({ id: 21, departmentId: null, ...((await request.json()) as object) }, { status: 201 }),
      ),
    );
    const { user } = renderWithStore(<Doctor />);

    await fillNewDoctor(user);
    await user.click(screen.getByRole("button", { name: "Create Doctor" }));

    expect(await screen.findByText("Doctor created")).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole("button", { name: "Create Doctor" })).not.toBeInTheDocument());
  });

  it("says the user is not allowed when the list is refused with an empty 403 @R-064", async () => {
    server.use(http.get(`${API}/Patient`, () => new HttpResponse(null, { status: 403 })));

    renderWithStore(<Patient />);

    expect(await screen.findByText("You are not allowed to do this.")).toBeInTheDocument();
  });

  it("says the user is not allowed when the service list is refused with an empty 403 @R-064", async () => {
    server.use(http.get(`${API}/Service`, () => new HttpResponse(null, { status: 403 })));

    renderWithStore(<Service />);

    expect(await screen.findByText("You are not allowed to do this.")).toBeInTheDocument();
  });

  it("says the server cannot be reached when the request fails on the network @R-064", async () => {
    server.use(http.get(`${API}/doctor`, () => HttpResponse.error()));

    renderWithStore(<Doctor />);

    expect(
      await screen.findByText("The server could not be reached. Check your connection and try again."),
    ).toBeInTheDocument();
  });
});

async function fillNewDoctor(user: ReturnType<typeof renderWithStore>["user"]) {
  await user.click(await screen.findByRole("button", { name: "Add a new Doctor" }));
  await user.type(screen.getByLabelText("Doctor First Name"), "New");
  await user.type(screen.getByLabelText("Doctor Last Name"), "Doctor");
  await user.type(screen.getByLabelText("Doctor Address"), "2 Test Street");
  await user.type(screen.getByLabelText("Email"), "new.doctor@hospital.test");
  await user.type(screen.getByLabelText("Employee number"), "TEST-D0100");
  // No {Enter}: with every required field filled (RISK_REGISTER Q-137), Enter in the picker would submit the form.
  await user.type(screen.getByLabelText("Doctor Birthday"), "1980-01-02");
  await user.click(screen.getByLabelText("Select Service"));
  await user.click(await screen.findByTitle(services[0].name));
}
