import { describe, expect, it, vi } from "vitest";
import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { delay, http, HttpResponse } from "msw";
import { API, server } from "../test/server";
import { renderWithStore } from "../test/render";
import { getHospitalRoles, type HospitalRole } from "../auth/keycloak";
import Doctor from "./Doctor/Doctor";
import Service from "./Service/Service";

// Departments are kept in the database and changed only through Swagger; the doctor and service pages show them in a
// column and let an Admin pick, change or clear one (RISK_REGISTER Q-116 … Q-125, BUSINESS_FLOWS F-15). The API's PUT
// replaces every field, so the stored department goes back unchanged unless it is changed (R-059). Texts are literals,
// not read from the code under test.
const NO_DEPARTMENT = "No department";
const UNKNOWN = "Unknown department";
const UNAVAILABLE = "Department unavailable";
const FAILED_MESSAGE = "Departments could not be loaded. The department is kept as it is.";

// DoctorDto and ServiceDto shapes from contracts/openapi.json; synthetic values (BUSINESS_FLOWS §4). Department 1 is
// listed, 7 is not (deleted after the record was saved), and null is no department.
const doctor = (id: number, departmentId: number | null) => ({
  id,
  firstName: "Test",
  lastName: `Doctor ${id}`,
  birthday: "1980-01-02T00:00:00Z",
  address: `${id} Test Street`,
  departmentId,
  serviceIds: [1],
  // HR data an administrator sees (Q-147); the Edit form reloads the doctor by id first.
  email: `doctor.${id}@hospital.test`,
  employeeNumber: `TEST-D${id}`,
  linkedUserName: null,
});
const service = (id: number, departmentId: number | null) => ({
  id,
  name: `Test Service ${id}`,
  description: "Synthetic",
  departmentId,
});

const doctorRow = (id: number) => screen.findByRole("row", { name: new RegExp(`${id} Test Street`) });
const serviceRow = (id: number) => screen.findByRole("row", { name: new RegExp(`Test Service ${id}`) });
const departmentCell = (row: HTMLElement) => {
  const cells = within(row).getAllByRole("cell");
  // The Department column comes just before the Action column.
  return cells[cells.length - 2].textContent;
};
const departmentsFail = () => server.use(http.get(`${API}/Department`, () => new HttpResponse(null, { status: 403 })));
const departmentsLoaded = () =>
  waitFor(() => expect(screen.getAllByRole("cell", { name: "Test Department A" })).not.toEqual([]));

/** Answers the doctor list, and records each PUT body while answering with it. */
function answerDoctors(...doctors: ReturnType<typeof doctor>[]) {
  const bodies: unknown[] = [];
  server.use(
    http.get(`${API}/doctor`, () => HttpResponse.json(doctors)),
    http.get(`${API}/doctor/:id`, ({ params }) => HttpResponse.json(doctors.find((d) => d.id === Number(params.id)))),
    http.put(`${API}/doctor/:id`, async ({ request, params }) => {
      const body = (await request.json()) as Record<string, unknown>;
      bodies.push(body);
      return HttpResponse.json({ ...body, id: Number(params.id) });
    }),
  );
  return bodies;
}
function answerServices(...services: ReturnType<typeof service>[]) {
  const bodies: unknown[] = [];
  server.use(
    http.get(`${API}/Service`, () => HttpResponse.json(services)),
    http.put(`${API}/service/:id`, async ({ request, params }) => {
      const body = (await request.json()) as Record<string, unknown>;
      bodies.push(body);
      return HttpResponse.json({ ...body, id: Number(params.id) });
    }),
  );
  return bodies;
}

// DoctorServiceImp.cs:76 and ServiceServiceImp.cs:76: a departmentId that no longer exists is refused with 400 (Q-120).
const departmentNotFound = () =>
  HttpResponse.json(
    {
      type: "https://tools.ietf.org/html/rfc9110",
      title: "Bad Request",
      status: 400,
      detail: "Department with ID 7 not found",
    },
    { status: 400, headers: { "Content-Type": "application/problem+json" } },
  );
// The clear icon of an antd Select has no accessible role or name, so it is found by its class.
const clearDepartment = (user: ReturnType<typeof userEvent.setup>) =>
  user.click(document.querySelector(".ant-drawer .ant-select-clear") as HTMLElement);

async function openEdit(row: HTMLElement) {
  const user = userEvent.setup();
  await user.click(within(row).getByRole("button", { name: "Edit" }));
  return user;
}

describe("department column @R-059 @R-064 @R-065 @R-067", () => {
  it("DoctorsPage_DepartmentColumn_ShowsNameNoDepartmentOrUnknown", async () => {
    answerDoctors(doctor(1, 1), doctor(2, null), doctor(3, 7));
    renderWithStore(<Doctor />);
    await departmentsLoaded();

    expect(screen.getByRole("columnheader", { name: "Department" })).toBeInTheDocument();
    expect([
      departmentCell(await doctorRow(1)),
      departmentCell(await doctorRow(2)),
      departmentCell(await doctorRow(3)),
    ]).toEqual(["Test Department A", NO_DEPARTMENT, UNKNOWN]);
  });

  it("ServicesPage_DepartmentColumn_ShowsNameNoDepartmentOrUnknown", async () => {
    answerServices(service(1, 1), service(2, null), service(3, 7));
    renderWithStore(<Service />);
    await departmentsLoaded();

    expect(screen.getByRole("columnheader", { name: "Department" })).toBeInTheDocument();
    expect([
      departmentCell(await serviceRow(1)),
      departmentCell(await serviceRow(2)),
      departmentCell(await serviceRow(3)),
    ]).toEqual(["Test Department A", NO_DEPARTMENT, UNKNOWN]);
  });

  it("DoctorsPage_DepartmentListStillLoading_LeavesTheCellEmpty", async () => {
    server.use(http.get(`${API}/Department`, async () => (await delay("infinite"), HttpResponse.json([]))));
    answerDoctors(doctor(1, 1), doctor(2, null));
    renderWithStore(<Doctor />);

    expect([departmentCell(await doctorRow(1)), departmentCell(await doctorRow(2))]).toEqual(["", NO_DEPARTMENT]);
  });

  it("DoctorsPage_DepartmentListFails_SaysUnavailableButKeepsNoDepartment", async () => {
    departmentsFail();
    answerDoctors(doctor(1, 1), doctor(2, null));
    renderWithStore(<Doctor />);

    await waitFor(() => expect(screen.getAllByRole("cell", { name: UNAVAILABLE })).toHaveLength(1));
    expect([departmentCell(await doctorRow(1)), departmentCell(await doctorRow(2))]).toEqual([
      UNAVAILABLE,
      NO_DEPARTMENT,
    ]);
  });

  it("ServicesPage_DepartmentListFails_SaysUnavailableButKeepsNoDepartment", async () => {
    departmentsFail();
    answerServices(service(1, 1), service(2, null));
    renderWithStore(<Service />);

    await waitFor(() => expect(screen.getAllByRole("cell", { name: UNAVAILABLE })).toHaveLength(1));
    expect([departmentCell(await serviceRow(1)), departmentCell(await serviceRow(2))]).toEqual([
      UNAVAILABLE,
      NO_DEPARTMENT,
    ]);
  });

  const roles: HospitalRole[][] = [["Admin"], ["Doctor"], ["Nurse"], ["Patient"]];
  it.each(roles)("DoctorsPage_EveryRole_SeesTheDepartment (%s)", async (role) => {
    vi.mocked(getHospitalRoles).mockReturnValue([role]);
    answerDoctors(doctor(1, 2));
    renderWithStore(<Doctor />);

    await waitFor(() => expect(screen.getAllByRole("cell", { name: "Test Department B" })).toHaveLength(1));
    expect(screen.getByRole("columnheader", { name: "Department" })).toBeInTheDocument();
  });

  it.each(roles)("ServicesPage_EveryRole_SeesTheDepartment (%s)", async (role) => {
    vi.mocked(getHospitalRoles).mockReturnValue([role]);
    answerServices(service(1, 2));
    renderWithStore(<Service />);

    await waitFor(() => expect(screen.getAllByRole("cell", { name: "Test Department B" })).toHaveLength(1));
    expect(screen.getByRole("columnheader", { name: "Department" })).toBeInTheDocument();
  });
});

describe("department picker @R-059 @R-064", () => {
  it("DoctorEdit_PicksAnotherDepartment_SendsItsId", async () => {
    const bodies = answerDoctors(doctor(1, 1));
    renderWithStore(<Doctor />);
    await departmentsLoaded();
    const user = await openEdit(await doctorRow(1));

    await user.click(screen.getByLabelText("Department"));
    await user.click(await screen.findByTitle("Test Department B"));
    await user.click(screen.getByRole("button", { name: "Update Doctor" }));

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies.map((body) => (body as { departmentId: unknown }).departmentId)).toEqual([2]);
  });

  it("DoctorEdit_ClearsTheDepartment_SendsNull", async () => {
    const bodies = answerDoctors(doctor(1, 1));
    renderWithStore(<Doctor />);
    await departmentsLoaded();
    const user = await openEdit(await doctorRow(1));

    await clearDepartment(user);
    await user.click(screen.getByRole("button", { name: "Update Doctor" }));

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies.map((body) => (body as { departmentId: unknown }).departmentId)).toEqual([null]);
  });

  it("ServiceEdit_PicksAnotherDepartment_SendsItsId", async () => {
    const bodies = answerServices(service(1, 1));
    renderWithStore(<Service />);
    await departmentsLoaded();
    const user = await openEdit(await serviceRow(1));

    await user.click(screen.getByLabelText("Department"));
    await user.click(await screen.findByTitle("Test Department B"));
    await user.click(screen.getByRole("button", { name: "Update Service" }));

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies.map((body) => (body as { departmentId: unknown }).departmentId)).toEqual([2]);
  });

  it("ServiceEdit_ClearsTheDepartment_SendsNull", async () => {
    const bodies = answerServices(service(1, 1));
    renderWithStore(<Service />);
    await departmentsLoaded();
    const user = await openEdit(await serviceRow(1));

    await clearDepartment(user);
    await user.click(screen.getByRole("button", { name: "Update Service" }));

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies.map((body) => (body as { departmentId: unknown }).departmentId)).toEqual([null]);
  });

  it("DoctorEdit_DepartmentListFailed_LocksThePickerAndSendsTheStoredId", async () => {
    departmentsFail();
    const bodies = answerDoctors(doctor(1, 1));
    renderWithStore(<Doctor />);
    await waitFor(() => expect(screen.getAllByRole("cell", { name: UNAVAILABLE })).toHaveLength(1));
    const user = await openEdit(await doctorRow(1));

    expect(screen.getByLabelText("Department")).toBeDisabled();
    expect(screen.getByText(FAILED_MESSAGE)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Update Doctor" }));

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies.map((body) => (body as { departmentId: unknown }).departmentId)).toEqual([1]);
  });

  it("ServiceEdit_DepartmentListFailed_LocksThePickerAndSendsTheStoredId", async () => {
    departmentsFail();
    const bodies = answerServices(service(1, 1));
    renderWithStore(<Service />);
    await waitFor(() => expect(screen.getAllByRole("cell", { name: UNAVAILABLE })).toHaveLength(1));
    const user = await openEdit(await serviceRow(1));

    expect(screen.getByLabelText("Department")).toBeDisabled();
    expect(screen.getByText(FAILED_MESSAGE)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Update Service" }));

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies.map((body) => (body as { departmentId: unknown }).departmentId)).toEqual([1]);
  });

  it("DoctorEdit_DepartmentListLoaded_PickerIsOpenWithoutTheMessage", async () => {
    answerDoctors(doctor(1, 1));
    renderWithStore(<Doctor />);
    await departmentsLoaded();
    await openEdit(await doctorRow(1));

    expect(screen.getByLabelText("Department")).toBeEnabled();
    expect(screen.queryByText(FAILED_MESSAGE)).toBeNull();
  });

  it("DoctorEdit_UnknownDepartmentRefused_SendsTheSameIdAndKeepsTheFormOpen", async () => {
    const bodies: unknown[] = [];
    server.use(
      http.get(`${API}/doctor`, () => HttpResponse.json([doctor(1, 7)])),
      http.get(`${API}/doctor/1`, () => HttpResponse.json(doctor(1, 7))),
      http.put(`${API}/doctor/1`, async ({ request }) => {
        bodies.push(await request.json());
        return departmentNotFound();
      }),
    );
    renderWithStore(<Doctor />);
    await waitFor(() => expect(screen.getAllByRole("cell", { name: UNKNOWN })).toHaveLength(1));
    const user = await openEdit(await doctorRow(1));

    expect(within(screen.getByRole("dialog")).getByText(UNKNOWN)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Update Doctor" }));

    expect(await screen.findByText("Department with ID 7 not found")).toBeInTheDocument();
    expect(bodies.map((body) => (body as { departmentId: unknown }).departmentId)).toEqual([7]);
    expect(screen.getByRole("button", { name: "Update Doctor" })).toBeVisible();
    expect(departmentCell(await doctorRow(1))).toBe(UNKNOWN);
  });

  it("ServiceEdit_UnknownDepartmentRefused_SendsTheSameIdAndKeepsTheFormOpen", async () => {
    const bodies: unknown[] = [];
    server.use(
      http.get(`${API}/Service`, () => HttpResponse.json([service(1, 7)])),
      http.put(`${API}/service/1`, async ({ request }) => {
        bodies.push(await request.json());
        return departmentNotFound();
      }),
    );
    renderWithStore(<Service />);
    await waitFor(() => expect(screen.getAllByRole("cell", { name: UNKNOWN })).toHaveLength(1));
    const user = await openEdit(await serviceRow(1));

    expect(within(screen.getByRole("dialog")).getByText(UNKNOWN)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Update Service" }));

    expect(await screen.findByText("Department with ID 7 not found")).toBeInTheDocument();
    expect(bodies.map((body) => (body as { departmentId: unknown }).departmentId)).toEqual([7]);
    expect(screen.getByRole("button", { name: "Update Service" })).toBeVisible();
    expect(departmentCell(await serviceRow(1))).toBe(UNKNOWN);
  });

  it("DoctorEdit_DepartmentListLoading_LocksThePickerAndSendsTheStoredId", async () => {
    server.use(http.get(`${API}/Department`, async () => (await delay("infinite"), HttpResponse.json([]))));
    const bodies = answerDoctors(doctor(1, 1));
    renderWithStore(<Doctor />);
    const user = await openEdit(await doctorRow(1));

    expect(screen.getByLabelText("Department")).toBeDisabled();
    await user.click(screen.getByRole("button", { name: "Update Doctor" }));

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies.map((body) => (body as { departmentId: unknown }).departmentId)).toEqual([1]);
  });

  it("DoctorEdit_AddressChanged_SendsTheWholeRecordWithTheStoredDepartment", async () => {
    const bodies = answerDoctors(doctor(1, 2));
    renderWithStore(<Doctor />);
    await waitFor(() => expect(screen.getAllByRole("cell", { name: "Test Department B" })).toHaveLength(1));
    const user = await openEdit(await doctorRow(1));

    await user.clear(screen.getByLabelText("Doctor Address"));
    await user.type(screen.getByLabelText("Doctor Address"), "9 Changed Street");
    await user.click(screen.getByRole("button", { name: "Update Doctor" }));

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies).toEqual([
      {
        firstName: "Test",
        lastName: "Doctor 1",
        birthday: "1980-01-02",
        address: "9 Changed Street",
        departmentId: 2,
        serviceIds: [1],
        email: "doctor.1@hospital.test",
        employeeNumber: "TEST-D1",
      },
    ]);
  });

  it("ServiceEdit_DescriptionChanged_SendsTheWholeRecordWithTheStoredDepartment", async () => {
    const bodies = answerServices(service(1, 2));
    renderWithStore(<Service />);
    await waitFor(() => expect(screen.getAllByRole("cell", { name: "Test Department B" })).toHaveLength(1));
    const user = await openEdit(await serviceRow(1));

    await user.clear(screen.getByLabelText("Description"));
    await user.type(screen.getByLabelText("Description"), "Changed");
    await user.click(screen.getByRole("button", { name: "Update Service" }));

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies).toEqual([{ id: 1, name: "Test Service 1", description: "Changed", departmentId: 2 }]);
  });
});

describe("department in the drawers @R-065", () => {
  it("DoctorView_ShowsTheDepartmentName", async () => {
    answerDoctors(doctor(1, 2));
    renderWithStore(<Doctor />);
    await waitFor(() => expect(screen.getAllByRole("cell", { name: "Test Department B" })).toHaveLength(1));

    await userEvent.setup().click(within(await doctorRow(1)).getByRole("button", { name: "View" }));

    const drawer = screen.getByRole("dialog");
    expect(within(drawer).getByText("Department:").parentElement?.textContent).toBe("Department: Test Department B");
  });

  it("ServiceView_ShowsTheDepartmentName", async () => {
    answerServices(service(1, 2));
    renderWithStore(<Service />);
    await waitFor(() => expect(screen.getAllByRole("cell", { name: "Test Department B" })).toHaveLength(1));

    await userEvent.setup().click(within(await serviceRow(1)).getByRole("button", { name: "View" }));

    const drawer = screen.getByRole("dialog");
    expect(within(drawer).getByText("Department:").parentElement?.textContent).toBe("Department: Test Department B");
  });

  it("ServiceView_NoDepartmentWhileTheListFailed_SaysNoDepartment", async () => {
    departmentsFail();
    answerServices(service(1, null), service(2, 1));
    renderWithStore(<Service />);
    // The list has failed: the other service's department is unavailable, this one still has none (Q-125).
    await waitFor(() => expect(screen.getAllByRole("cell", { name: UNAVAILABLE })).toHaveLength(1));

    await userEvent.setup().click(within(await serviceRow(1)).getByRole("button", { name: "View" }));

    const drawer = screen.getByRole("dialog");
    expect(within(drawer).getByText("Department:").parentElement?.textContent).toBe(`Department: ${NO_DEPARTMENT}`);
  });
});
