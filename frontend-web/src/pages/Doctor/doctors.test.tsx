import { describe, expect, it, vi } from "vitest";
import { act, screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { API, server } from "../../test/server";
import { renderWithStore } from "../../test/render";
import { getHospitalRoles, type HospitalRole } from "../../auth/keycloak";
import { heldAnswer } from "../../test/nurseTestKit";
import Doctor from "./Doctor";
import { updateService } from "../../features/service/serviceSlice";
import { store } from "../../store/store";

// The doctors' HR data (RISK_REGISTER Q-147): an administrator enters each doctor's official email and employee
// number, sees in the Account column whether the doctor has signed in and been linked yet, and edits from the doctor
// as stored now. Every other role sees the directory without that column. Texts are literals, not read from the code
// under test. DoctorDto from contracts/openapi.json; synthetic values (BUSINESS_FLOWS §4).
type Row = {
  id: number;
  firstName: string;
  lastName: string;
  birthday: string | null;
  address: string | null;
  departmentId: number | null;
  serviceIds: number[];
  email?: string | null;
  employeeNumber?: string | null;
  linkedUserName?: string | null;
};
const doctor = (id: number, over: Partial<Row> = {}): Row => ({
  id,
  firstName: "Test",
  lastName: `Doctor ${id}`,
  birthday: null,
  address: `${id} Test Street`,
  departmentId: 1,
  serviceIds: [],
  email: `doctor.${id}@hospital.test`,
  employeeNumber: `TEST-D${id}`,
  linkedUserName: null,
  ...over,
});
// What GET /api/Doctor leaves out for a role other than Admin: the HR data and the birthday and address (Q-147 1,
// Q-148, Q-151).
const publicView = ({ email: _e, employeeNumber: _n, linkedUserName: _l, birthday: _b, address: _a, ...rest }: Row) =>
  rest;

type Sent = { request: string; body?: unknown };

/** Answers the list, GET /api/Doctor/{id} only when `byId` is given, and the PUT; keeps every request in order. */
function answerDoctors({
  list,
  byId,
  save,
}: {
  list: Row[];
  byId?: (id: number) => Response;
  save?: () => Response | Promise<Response>;
}) {
  const requests: Sent[] = [];
  const keep = async (request: Request) => {
    const text = await request.clone().text();
    requests.push({
      request: `${request.method} ${new URL(request.url).pathname}`,
      ...(text ? { body: JSON.parse(text) } : {}),
    });
  };
  server.use(
    http.get(`${API}/doctor`, async ({ request }) => {
      await keep(request);
      return HttpResponse.json(list);
    }),
    ...(byId
      ? [
          http.get(`${API}/doctor/:id`, async ({ request, params }) => {
            await keep(request);
            return byId(Number(params.id));
          }),
        ]
      : []),
    ...(save
      ? [
          http.put(`${API}/doctor/:id`, async ({ request }) => {
            await keep(request);
            return save();
          }),
        ]
      : []),
  );
  return requests;
}

const findDoctorRow = (lastName: string) => screen.findByRole("row", { name: new RegExp(lastName) });
const problem = (status: number, detail: string) =>
  HttpResponse.json(
    { title: "Conflict", status, detail },
    { status, headers: { "Content-Type": "application/problem+json" } },
  );

describe("Doctors page, HR data @R-068 @R-130 @R-132 @R-133 @R-135 @R-136", () => {
  const headerRows: { role: HospitalRole; headers: string[] }[] = [
    {
      role: "Admin",
      headers: [
        "ID",
        "Doctor First Name",
        "Phone Last name",
        "Doctor birthday",
        "Doctor address",
        "Services",
        "Account",
        "Department",
        "Action",
      ],
    },
    ...(["Doctor", "Nurse", "Patient"] as const).map((role) => ({
      role,
      // No birthday, address or account column (Q-147 1, Q-148, Q-152).
      headers: ["ID", "Doctor First Name", "Phone Last name", "Services", "Department", "Action"],
    })),
  ];

  it.each(headerRows)("DoctorsPage_ColumnHeaders_FollowTheRole ($role)", async ({ role, headers }) => {
    vi.mocked(getHospitalRoles).mockReturnValue([role]);
    const row = doctor(1);
    answerDoctors({ list: [role === "Admin" ? row : publicView(row)] as Row[] });
    renderWithStore(<Doctor />);

    await findDoctorRow("Doctor 1");
    // Only an administrator sees the Account column; the Admin row is the positive control for the others.
    expect(screen.getAllByRole("columnheader").map((header) => header.textContent)).toEqual(headers);
  });

  const accountRows = [
    { what: "linked", linkedUserName: "oliver.bennett", shown: "Linked: oliver.bennett" },
    { what: "waiting", linkedUserName: null, shown: "Waiting for first sign-in" },
  ];

  it.each(accountRows)(
    "DoctorsPage_AccountColumn_ShowsTheLinkedUserNameOrWaiting_WithoutAskingTheUserApi ($what)",
    async ({ linkedUserName, shown }) => {
      const requests = answerDoctors({ list: [doctor(5, { lastName: "Adams", linkedUserName })] });
      renderWithStore(<Doctor />);

      const row = await findDoctorRow("Adams");
      // The Account column comes just before Department and Action.
      const cells = within(row).getAllByRole("cell");
      expect(cells[cells.length - 3]).toHaveTextContent(new RegExp(`^${shown}$`));
      // Positive control: the list was asked for; the account comes with it, not from /api/User.
      expect(requests.map((r) => r.request)).toEqual(["GET /api/doctor"]);
    },
  );

  it("EditDoctor_ReloadsTheDoctorFirst_SendsTheStoredValuesUnchanged", async () => {
    // The row is older than what is stored now: another admin changed the last name and the number since. The stored
    // birthday and address go back unchanged: hiding them from other roles must not erase them (R-059, Q-148).
    const stored = doctor(5, {
      lastName: "Adams Current",
      employeeNumber: "TEST-D0555",
      birthday: "1980-01-02T00:00:00Z",
    });
    const answer = heldAnswer(() => HttpResponse.json(stored));
    const requests = answerDoctors({
      list: [doctor(5, { lastName: "Adams" })],
      byId: () => HttpResponse.json(stored),
      save: answer.held,
    });
    const { user } = renderWithStore(<Doctor />);

    await user.click(within(await findDoctorRow("Adams")).getByRole("button", { name: "Edit" }));
    expect(await screen.findByText("Edit doctor")).toBeInTheDocument(); // the drawer's title
    const update = await screen.findByRole("button", { name: "Update Doctor" });
    await user.click(update);
    // Busy while the API saves; antd ignores clicks while it loads, so the save is not sent twice.
    await waitFor(() => expect(update).toHaveClass("ant-btn-loading"));
    await act(async () => answer.release());

    expect(await screen.findByText("Doctor saved")).toBeInTheDocument();
    expect(requests).toEqual([
      { request: "GET /api/doctor" },
      { request: "GET /api/doctor/5" },
      {
        request: "PUT /api/doctor/5",
        body: {
          firstName: "Test",
          lastName: "Adams Current",
          birthday: "1980-01-02",
          address: "5 Test Street",
          departmentId: 1,
          serviceIds: [],
          email: "doctor.5@hospital.test",
          employeeNumber: "TEST-D0555",
        },
      },
    ]);
  });

  it("EditDoctor_ReloadFails_ShowsTheReasonAndOpensNoForm", async () => {
    const requests = answerDoctors({
      list: [doctor(5, { lastName: "Adams" })],
      byId: () => problem(404, "Doctor with ID 5 not found"),
    });
    const { user } = renderWithStore(<Doctor />);

    await user.click(within(await findDoctorRow("Adams")).getByRole("button", { name: "Edit" }));

    expect(await screen.findByText("Doctor with ID 5 not found")).toBeInTheDocument();
    expect(screen.queryByLabelText("Doctor First Name")).toBeNull();
    // Positive control: the reload was sent (EditDoctor_ReloadsTheDoctorFirst_… opens the form on success).
    expect(requests.map((r) => r.request)).toEqual(["GET /api/doctor", "GET /api/doctor/5"]);
  });

  const emailLockRows = [
    { what: "linked with an email", linkedUserName: "oliver.bennett", email: "doctor.5@hospital.test", readOnly: true },
    { what: "not linked", linkedUserName: null, email: "doctor.5@hospital.test", readOnly: false },
    // Linked before the field existed: the administrator may give it the account's email (Q-147 2).
    { what: "linked without an email", linkedUserName: "oliver.bennett", email: null, readOnly: false },
  ];

  it.each(emailLockRows)(
    "EditDoctor_EmailIsReadOnlyOnlyWhileLinkedWithAnEmail ($what)",
    async ({ linkedUserName, email, readOnly }) => {
      answerDoctors({
        list: [doctor(5, { lastName: "Adams" })],
        byId: () => HttpResponse.json(doctor(5, { lastName: "Adams", linkedUserName, email })),
      });
      const { user } = renderWithStore(<Doctor />);

      await user.click(within(await findDoctorRow("Adams")).getByRole("button", { name: "Edit" }));

      const field = await screen.findByLabelText("Email");
      expect(field.hasAttribute("readonly")).toBe(readOnly);
      expect(field).toHaveValue(email ?? "");
    },
  );

  const conflictRows = [
    { what: "an email in use", field: "Email", detail: "An employee with this email already exists." },
    {
      what: "an employee number in use",
      field: "Employee number",
      detail: "An employee with this employee number already exists.",
    },
    {
      what: "a new email of a linked doctor",
      field: "Email",
      detail: "The email of a doctor who is linked to an account cannot be changed. Remove the link first.",
    },
  ];

  it.each(conflictRows)(
    "SaveDoctor_Api409_ShowsTheReasonAtTheField_AndKeepsTheFormOpen ($what)",
    async ({ field, detail }) => {
      const requests = answerDoctors({
        list: [doctor(5, { lastName: "Adams" })],
        byId: () => HttpResponse.json(doctor(5, { lastName: "Adams" })),
        save: () => problem(409, detail),
      });
      const { user } = renderWithStore(<Doctor />);

      await user.click(within(await findDoctorRow("Adams")).getByRole("button", { name: "Edit" }));
      await user.click(await screen.findByRole("button", { name: "Update Doctor" }));

      await waitFor(() => expect(screen.getByLabelText(field)).toHaveAccessibleDescription(detail));
      expect(screen.getByRole("button", { name: "Update Doctor" })).toBeVisible();
      expect(requests.filter((r) => r.request.startsWith("PUT"))).toHaveLength(1);
    },
  );
});

// A doctor's services by name (RISK_REGISTER Q-150, Q-153 … Q-156): every role, sorted names, the agreed texts for no,
// unknown and unavailable services, nothing while the list loads, the same text in the View panel, and an edit that
// keeps the stored services when the list fails (R-059). The ids are not in name order, so an unsorted list shows.
describe("Doctors page, services by name @R-065 @R-138 @R-064 @R-059", () => {
  const named = [
    { id: 1, name: "Test Service C", description: null, departmentId: 1 },
    { id: 2, name: "Test Service A", description: null, departmentId: 1 },
    { id: 3, name: "Test Service B", description: null, departmentId: 2 },
  ];
  const answerServices = (answer: () => Response | Promise<Response>) => server.use(http.get(`${API}/Service`, answer));
  /** The Services cell of each row, found by the column's header. */
  const servicesCells = () => {
    const index = screen.getAllByRole("columnheader").findIndex((header) => header.textContent === "Services");
    return screen
      .getAllByRole("row")
      .slice(1)
      .map((row) => within(row).getAllByRole("cell")[index].textContent);
  };

  it("DoctorsPage_ServicesColumn_ShowsNamesSortedNoServicesOrUnknown", async () => {
    answerServices(() => HttpResponse.json(named));
    answerDoctors({
      list: [doctor(1, { serviceIds: [1, 2, 3] }), doctor(2, { serviceIds: [] }), doctor(3, { serviceIds: [2, 7] })],
    });
    renderWithStore(<Doctor />);

    await findDoctorRow("Doctor 3");
    await waitFor(() =>
      expect(servicesCells()).toEqual([
        "Test Service A, Test Service B, Test Service C",
        "No services",
        "Test Service A, Unknown service",
      ]),
    );
  });

  it.each(["Admin", "Doctor", "Nurse", "Patient"] as HospitalRole[])(
    "DoctorsPage_EveryRole_SeesServiceNames (%s)",
    async (role) => {
      vi.mocked(getHospitalRoles).mockReturnValue([role]);
      const row = doctor(1, { serviceIds: [2, 1] });
      answerDoctors({ list: [role === "Admin" ? row : publicView(row)] as Row[] });
      renderWithStore(<Doctor />);

      await findDoctorRow("Doctor 1");
      await waitFor(() => expect(servicesCells()).toEqual(["Test Service A, Test Service B"]));
    },
  );

  it("DoctorsPage_ServiceListStillLoading_LeavesTheCellEmptyAndKeepsNoServices", async () => {
    const answer = heldAnswer(() => HttpResponse.json(named));
    answerServices(answer.held);
    answerDoctors({ list: [doctor(1, { serviceIds: [1] }), doctor(2, { serviceIds: [] })] });
    renderWithStore(<Doctor />);

    await findDoctorRow("Doctor 2");
    expect(servicesCells()).toEqual(["", "No services"]);
    await act(async () => answer.release());

    await waitFor(() => expect(servicesCells()).toEqual(["Test Service C", "No services"]));
  });

  it("DoctorsPage_ServiceListFails_SaysServicesUnavailableButKeepsNoServices", async () => {
    answerServices(() => new HttpResponse(null, { status: 500 }));
    answerDoctors({ list: [doctor(1, { serviceIds: [1] }), doctor(2, { serviceIds: [] })] });
    renderWithStore(<Doctor />);

    await findDoctorRow("Doctor 2");
    await waitFor(() => expect(servicesCells()).toEqual(["Services unavailable", "No services"]));
  });

  it("DoctorsPage_ServiceSaveRefusedElsewhere_KeepsTheNames", async () => {
    answerServices(() => HttpResponse.json(named));
    server.use(
      http.put(`${API}/service/1`, () =>
        HttpResponse.json(
          { title: "Not Found", status: 404, detail: "Service with ID 1 not found" },
          { status: 404, headers: { "Content-Type": "application/problem+json" } },
        ),
      ),
    );
    answerDoctors({ list: [doctor(1, { serviceIds: [1] })] });
    renderWithStore(<Doctor />);
    await screen.findByText("Test Service C");

    const save = await act(async () => store.dispatch(updateService({ ...named[0], name: "Test Service D" })));

    expect(save.payload).toBe("Service with ID 1 not found"); // precondition: the save failed (rule 18)
    expect(store.getState().service.status).toBe("failed");
    expect(servicesCells()).toEqual(["Test Service C"]);
  });

  it("DoctorView_ShowsTheSameServicesTextAsTheRow", async () => {
    answerServices(() => HttpResponse.json(named));
    answerDoctors({ list: [doctor(4, { serviceIds: [1, 3] })] });
    const { user } = renderWithStore(<Doctor />);
    await findDoctorRow("Doctor 4");
    await waitFor(() => expect(servicesCells()).toEqual(["Test Service B, Test Service C"]));

    await user.click(within(await findDoctorRow("Doctor 4")).getByRole("button", { name: "View" }));

    const shown = (await screen.findByText("Services:")).parentElement?.textContent;
    expect(shown).toBe("Services: Test Service B, Test Service C");
  });

  it("EditDoctor_ServiceListFails_SendsTheStoredServiceIdsUnchanged", async () => {
    answerServices(() => new HttpResponse(null, { status: 500 }));
    const stored = doctor(5, { lastName: "Adams", serviceIds: [2, 1] });
    const requests = answerDoctors({
      list: [stored],
      byId: () => HttpResponse.json(stored),
      save: () => HttpResponse.json(stored),
    });
    const { user } = renderWithStore(<Doctor />);
    await findDoctorRow("Adams");
    await waitFor(() => expect(servicesCells()).toEqual(["Services unavailable"])); // precondition: the list failed

    await user.click(within(await findDoctorRow("Adams")).getByRole("button", { name: "Edit" }));
    await user.click(await screen.findByRole("button", { name: "Update Doctor" }));

    expect(await screen.findByText("Doctor saved")).toBeInTheDocument();
    expect(requests[requests.length - 1]).toEqual({
      request: "PUT /api/doctor/5",
      body: {
        firstName: "Test",
        lastName: "Adams",
        birthday: null,
        address: "5 Test Street",
        departmentId: 1,
        serviceIds: [2, 1],
        email: "doctor.5@hospital.test",
        employeeNumber: "TEST-D5",
      },
    });
  });
});
