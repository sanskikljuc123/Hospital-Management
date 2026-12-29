import { describe, expect, it } from "vitest";
import { Provider } from "react-redux";
import { act, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { message } from "antd";
import { http, HttpResponse } from "msw";
import { API, server, services } from "../test/server";
import { renderWithStore } from "../test/render";
import { store } from "../store/store";
import { fetchDoctors } from "../features/doctor/doctorSlice";
import { heldAnswer, tableIsLoading } from "../test/nurseTestKit";
import {
  clickTwiceBeforeARender,
  recordRequests,
  saveMoments,
  secondClicks,
  trackDispatches,
  writes,
  type User,
} from "../test/appointmentTestKit";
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

// The accepted R-064 behaviour (product owner, 2026-12-24; texts as on the Appointments page): a list that cannot be
// loaded says so in the page, with the reason and "Try again", until it loads. Literals, not read from the code: the
// apiError.ts texts and the page texts.
const UNREACHABLE = "The server could not be reached. Check your connection and try again.";
const NOT_ALLOWED = "You are not allowed to do this.";
const SYNTHETIC = "Synthetic failure";
const failures = [
  { name: "network failure", reply: () => HttpResponse.error(), shown: UNREACHABLE }, // UI-NEG-09
  { name: "empty 403", reply: () => new HttpResponse(null, { status: 403 }), shown: NOT_ALLOWED },
  { name: "500", reply: () => problem(500, "Internal Server Error", SYNTHETIC), shown: SYNTHETIC }, // UI-REL-01
];
const pages = [
  {
    page: "Doctors",
    ui: () => <Doctor />,
    url: `${API}/doctor`,
    title: "The doctors could not be loaded.",
    dto: keptDoctor,
    row: /Doctor Kept/,
    count: "Total Doctors number : 1",
  },
  {
    page: "Services",
    ui: () => <Service />,
    url: `${API}/Service`,
    title: "The services could not be loaded.",
    dto: services[0],
    row: /Test Service A/,
    count: "Total Services number: 1",
  },
  {
    page: "Patients",
    ui: () => <Patient />,
    url: `${API}/Patient`,
    title: "The patients could not be loaded.",
    dto: keptPatient,
    row: /Patient Kept/,
    count: "Total Patients number : 1",
  },
];
/** Every page with every failure. */
const listFailures = pages.flatMap((page) => failures.map((failure) => ({ ...page, ...failure })));
const headings = () => screen.queryAllByRole("heading", { level: 4 }).map((heading) => heading.textContent?.trim());

/** The page's list GET answers `replies` in order, the last one repeating; returns how many list requests were sent. */
function answerList(url: string, replies: (() => Response | Promise<Response>)[]) {
  const sent: string[] = [];
  server.use(
    http.get(url, () => {
      sent.push("GET");
      return replies[Math.min(sent.length - 1, replies.length - 1)]();
    }),
  );
  return sent;
}

// Flow scenarios F-15.14 (Doctors, Services) and F-02.18 (Patients).
describe("a catalogue list that fails to load says so until it loads @R-064", () => {
  it.each(listFailures)(
    "CataloguePage_ListFails_KeepsTheErrorAfterTheToastAndShowsNoTableOrCount ($page, $name)",
    async ({ page, ui, url, title, reply, shown }) => {
      const sent = answerList(url, [reply]);
      renderWithStore(ui());
      expect(await screen.findByRole("alert")).toBeInTheDocument();
      // The toast says it too (B-1431 … B-1433); the message in the page is what stays.
      await waitFor(() => expect(screen.getAllByText(shown)).toHaveLength(2));

      await act(async () => message.destroy());

      expect(screen.getByRole("alert").textContent).toBe(`${title}${shown}Try again`);
      // Allowlist: the plain title and no "Total … : 0". Positive control for the count and the table: the
      // TryAgain test below finds both with the same queries (rule 4).
      expect(headings()).toEqual([page]);
      expect(screen.queryByRole("table")).toBeNull();
      expect(sent).toEqual(["GET"]);
    },
  );

  it.each(pages)(
    "CataloguePage_TryAgainAfterAFailedList_ShowsTheTableLoadingThenTheRowsAndTheCount ($page)",
    async ({ ui, url, dto, row, count }) => {
      const second = heldAnswer(() => HttpResponse.json([dto]));
      const sent = answerList(url, [() => HttpResponse.error(), second.held]);
      const { user } = renderWithStore(ui());
      const alert = await screen.findByRole("alert");

      await user.click(within(alert).getByRole("button", { name: "Try again" }));

      await waitFor(() => expect(sent).toHaveLength(2)); // the held answer has started, so release() reaches it
      // The new request clears the old reason (positive control: the alert was found above, before the click).
      await waitFor(() => expect(screen.queryByRole("alert")).toBeNull());
      expect(tableIsLoading()).toBe(true);
      await act(async () => second.release());
      expect(await screen.findByRole("row", { name: row })).toBeInTheDocument();
      expect(headings()).toEqual([count]);
      expect(screen.queryByRole("alert")).toBeNull();
      expect(sent).toEqual(["GET", "GET"]);
    },
  );

  it("ServicesPage_ListFailedThenASaveIsRefused_KeepsTheListsReason", async () => {
    answerList(`${API}/Service`, [() => HttpResponse.error()]);
    server.use(http.post(`${API}/service`, () => new HttpResponse(null, { status: 403 })));
    const { user } = renderWithStore(<Service />);
    await screen.findByRole("alert");
    await act(async () => message.destroy()); // the list's toast goes, so the next toast is the save's
    await user.click(screen.getByRole("button", { name: "Add a new service" }));
    await user.type(screen.getByLabelText("Name"), "Test Service New");
    await user.type(screen.getByLabelText("Description"), "Synthetic");

    await user.click(screen.getByRole("button", { name: "Create Service" }));

    // Precondition (rule 18): the save was refused, in the toast, and the form stayed open.
    await waitFor(() => expect(document.querySelector(".ant-message")?.textContent).toBe(NOT_ALLOWED));
    expect(screen.getByRole("button", { name: "Create Service" })).toBeVisible();
    expect(screen.getByRole("alert").textContent).toBe(`The services could not be loaded.${UNREACHABLE}Try again`);
  });

  it("DoctorsPage_OlderFailureArrivesAfterANewerList_KeepsTheListWithoutAnError", async () => {
    // The Appointments page loads the doctors into the same store (Q-043): its newer list answers first.
    const first = heldAnswer(() => HttpResponse.error());
    const sent = answerList(`${API}/doctor`, [first.held, () => HttpResponse.json([keptDoctor])]);
    renderWithStore(<Doctor />);
    await waitFor(() => expect(sent).toHaveLength(1));
    await act(async () => {
      await store.dispatch(fetchDoctors());
    });
    expect(await screen.findByRole("row", { name: /Doctor Kept/ })).toBeInTheDocument();

    await act(async () => first.release());

    // Once, in the toast: the older request did fail (rule 18); the page does not say so.
    expect(await screen.findAllByText(UNREACHABLE)).toHaveLength(1);
    // Positive control: CataloguePage_ListFails_… (Doctors rows) finds the alert with this query (rule 4).
    expect(screen.queryByRole("alert")).toBeNull();
    expect(screen.getByRole("row", { name: /Doctor Kept/ })).toBeInTheDocument();
    expect(headings()).toEqual(["Total Doctors number : 1"]);
  });
});

// Flow scenario F-15.17 (RISK_REGISTER Q-209).
describe("Create Service saves once @R-122 @R-062", () => {
  const created = (id: number, name: string) =>
    HttpResponse.json({ id, name, description: null, departmentId: null }, { status: 201 });
  const openForm = async (user: User, name: string) => {
    await user.click(await screen.findByRole("button", { name: "Add a new service" }));
    await user.type(screen.getByLabelText("Name"), name);
    return screen.getByRole("button", { name: "Create Service" });
  };

  it.each(secondClicks)("CreateService_ClickedAgain_SendsOnePost ($when)", async ({ moment }) => {
    server.use(http.post(`${API}/service`, () => created(3, "Test Service New")));
    const requests = recordRequests();
    const settled = trackDispatches();
    const moments = saveMoments();
    const { user } = renderWithStore(<Service />);
    const button = await openForm(user, "Test Service New");

    await clickTwiceBeforeARender(button, moments[moment], "The first service POST");

    await settled(); // every save the page dispatched has finished (rule 9)
    expect(writes(requests), "one service request").toEqual(["POST /api/service"]);
    expect(await screen.findAllByText("Service created")).toHaveLength(1);
    await waitFor(() => expect(screen.queryByRole("button", { name: "Create Service" })).toBeNull());
  });

  it("CreateService_RefusedThenSentAgain_SendsOneNewRequestWithTheInput", async () => {
    const refusal = heldAnswer(() => problem(400, "Bad Request", "Department with ID 1 not found"));
    const replies = [refusal.held, () => created(3, "Test Service New")];
    const bodies: unknown[] = [];
    server.use(
      http.post(`${API}/service`, async ({ request }) => {
        bodies.push(await request.json());
        return replies[bodies.length - 1]();
      }),
    );
    const { user } = renderWithStore(<Service />);
    const button = await openForm(user, "Test Service New");
    await user.click(button);
    await waitFor(() => expect(bodies).toHaveLength(1));
    await waitFor(() => expect(button).toHaveClass("ant-btn-loading"));
    await act(async () => refusal.release());
    expect(await screen.findByText("Department with ID 1 not found")).toBeInTheDocument();
    await waitFor(() => expect(button).not.toHaveClass("ant-btn-loading"));
    expect(screen.getByLabelText("Name")).toHaveValue("Test Service New");

    await user.click(button);

    const input = { name: "Test Service New", description: null, departmentId: null };
    await waitFor(() => expect(bodies, "a new request after the refusal").toEqual([input, input]));
    expect(await screen.findByText("Service created")).toBeInTheDocument();
    expect(bodies).toHaveLength(2);
  });

  it("CreateService_ReopenedWhileClosing_StartsAnEmptyWorkingForm", async () => {
    const names: string[] = [];
    server.use(
      http.post(`${API}/service`, async ({ request }) => {
        names.push(((await request.json()) as { name: string }).name);
        return created(names.length + 2, names[names.length - 1]);
      }),
    );
    const user = userEvent.setup();
    // With antd's animation, unlike renderWithStore: the saved form stays while the drawer closes.
    render(
      <Provider store={store}>
        <Service />
      </Provider>,
    );
    const button = await openForm(user, "Test Service One");
    // A drawer keeps its content while it closes only once it has finished opening.
    await waitFor(() => expect(document.querySelector("[class*='panel-motion']")).toBeNull());
    await user.click(button);
    expect(await screen.findByText("Service created")).toBeInTheDocument();
    expect(document.querySelector(".ant-drawer form"), "the saved form is still closing").not.toBeNull(); // rule 18

    await user.click(screen.getByRole("button", { name: "Add a new service" }));

    expect(screen.getByLabelText<HTMLInputElement>("Name").value, "the reopened form is empty").toBe("");
    await user.type(screen.getByLabelText("Name"), "Test Service Two");
    await user.click(screen.getByRole("button", { name: "Create Service" }));
    await waitFor(() => expect(names).toEqual(["Test Service One", "Test Service Two"]));
  });

  it("EditService_OpenedWhileAnotherCloses_ShowsAndSendsItsOwnValues", async () => {
    const [first, second] = services;
    const sent: unknown[] = [];
    server.use(
      http.put(`${API}/service/:id`, async ({ request }) => {
        const body = (await request.json()) as object;
        sent.push(body);
        return HttpResponse.json(body);
      }),
    );
    const user = userEvent.setup();
    const openEdit = async (name: string) =>
      user.click(
        within(await screen.findByRole("row", { name: new RegExp(name) })).getByRole("button", { name: "Edit" }),
      );
    // With antd's animation, unlike renderWithStore: the saved form stays while the drawer closes.
    render(
      <Provider store={store}>
        <Service />
      </Provider>,
    );
    await openEdit(first.name);
    await waitFor(() => expect(document.querySelector("[class*='panel-motion']")).toBeNull());
    await user.click(screen.getByRole("button", { name: "Update Service" }));
    expect(await screen.findByText("Service saved")).toBeInTheDocument();
    expect(document.querySelector(".ant-drawer form"), "the saved form is still closing").not.toBeNull(); // rule 18

    await openEdit(second.name);

    expect(screen.getByLabelText<HTMLInputElement>("Name").value, "the second service is shown").toBe(second.name);
    await user.click(screen.getByRole("button", { name: "Update Service" }));
    await waitFor(() => expect(sent.map((body) => (body as { id: number }).id)).toEqual([first.id, second.id]));
  });
});
