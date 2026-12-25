import { describe, expect, it, onTestFinished, vi } from "vitest";
import { act, screen, waitFor, within } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { message } from "antd";
import { API, server } from "../test/server";
import { inBrowserTimeZone, renderWithStore } from "../test/render";
import { getHospitalRoles, type HospitalRole } from "../auth/keycloak";
import { store } from "../store/store";
import Patient from "./Patient/Patient";

// The patient archive in the web application (RISK_REGISTER Q-098). Expected values are literals (rule 2): the toasts
// from the accepted criteria, the API texts from PatientRules.NotArchived and PatientServiceImp (404), the 403 text
// from apiError.ts.
const RESTORED = "Patient restored";
const ARCHIVED_TOAST = "Patient archived";
const NOT_ARCHIVED = "The patient is not archived.";
const NOT_FOUND_41 = "Patient with ID 41 not found";
const NOT_ALLOWED = "You are not allowed to do this.";
const UNREACHABLE = "The server could not be reached. Check your connection and try again.";

// PatientDto shapes (contracts/openapi.json); synthetic values (BUSINESS_FLOWS §4).
const base = { firstName: "Test", dateOfBirth: "1985-05-20", serviceId: 1, serviceName: "Test Service A" };
const active = {
  ...base,
  id: 31,
  lastName: "Patient Active",
  phone: "+447700900131",
  email: "test.active@hospital.test",
  archivedAt: null as string | null,
};
const archivedA = {
  ...base,
  id: 41,
  lastName: "Patient Archived A",
  phone: "+447700900141",
  email: "test.archived.a@hospital.test",
  archivedAt: "2026-12-01T23:30:00Z" as string | null,
};
const archivedB = {
  ...base,
  id: 42,
  lastName: "Patient Archived B",
  phone: "+447700900142",
  email: "test.archived.b@hospital.test",
  archivedAt: "2026-11-30T08:00:00Z" as string | null,
};
const restoredA = { ...archivedA, archivedAt: null };
type Dto = typeof active;

const signedInAs = (roles: HospitalRole[]) => vi.mocked(getHospitalRoles).mockReturnValue(roles);
const viewSwitch = (name: "Active" | "Archived") => screen.queryByRole("radio", { name });
/** antd hides the radio input itself; a user clicks its label. */
const chooseView = (user: User, name: "Active" | "Archived") => user.click(viewSwitch(name)!.closest("label")!);
const rowActions = (row: HTMLElement) =>
  within(row)
    .queryAllByRole("button")
    .map((button) => button.getAttribute("aria-label"));
const headerActions = () =>
  screen.queryAllByRole("button", { name: /^Add a new / }).map((button) => button.textContent?.trim());
const headings = () => screen.queryAllByRole("heading", { level: 4 }).map((heading) => heading.textContent?.trim());
const isArchived = (request: Request) => new URL(request.url).searchParams.get("archived") === "true";
const problem = (status: number, title: string, detail: string) =>
  HttpResponse.json(
    { type: "https://tools.ietf.org/html/rfc9110", title, status, detail },
    { status, headers: { "Content-Type": "application/problem+json" } },
  );

/** Every request the page sends, "METHOD /path?query": the query is what tells the two lists apart. */
function recordRequests() {
  const requests: string[] = [];
  const record = ({ request }: { request: Request }) => {
    const url = new URL(request.url);
    requests.push(`${request.method} ${url.pathname}${url.search}`);
  };
  server.events.on("request:start", record);
  onTestFinished(() => {
    server.events.removeListener("request:start", record);
  });
  return requests;
}

/** Each list call gets the next answer of its kind; the last answer repeats. */
function answerLists(lists: { active: Dto[][]; archived: Dto[][] }) {
  const queues = { active: [...lists.active], archived: [...lists.archived] };
  server.use(
    http.get(`${API}/Patient`, ({ request }) => {
      const queue = isArchived(request) ? queues.archived : queues.active;
      return HttpResponse.json(queue.length > 1 ? queue.shift() : queue[0]);
    }),
  );
}

/**
 * Awaits every thunk the page dispatched (the page dispatches to the store singleton, Patient.tsx). After it, every
 * request the page started has been answered and reduced, so an absence can be asserted (rule 9).
 */
function trackDispatches() {
  const spy = vi.spyOn(store, "dispatch");
  onTestFinished(() => spy.mockRestore());
  return () =>
    act(async () => {
      await Promise.allSettled(spy.mock.results.map((result) => result.value));
    });
}

type User = ReturnType<typeof renderWithStore>["user"];
async function openArchived(user: User) {
  await screen.findByRole("row", { name: /Patient Active/ });
  await chooseView(user, "Archived");
}
async function confirmRestore(user: User, name: RegExp) {
  const row = await screen.findByRole("row", { name });
  await user.click(within(row).getByRole("button", { name: "Restore" }));
  await user.click(await screen.findByRole("button", { name: "OK" }));
}

describe("the patient archive is offered to administrators only @R-067", () => {
  // Break exception: only a row with two roles was removed (every account has one role, Q-115); the rest is unchanged and its breaks still apply.
  it.each([{ roles: ["Admin"] as HospitalRole[] }])(
    "PatientsPage_Admin_ShowsTheSwitchWithActiveSelectedAndLoadsOnlyActive ($roles)",
    async ({ roles }) => {
      answerLists({ active: [[active]], archived: [[archivedA]] });
      signedInAs(roles);
      const requests = recordRequests();

      renderWithStore(<Patient />);

      await screen.findByRole("row", { name: /Patient Active/ });
      expect(viewSwitch("Active")).toBeChecked();
      expect(viewSwitch("Archived")).not.toBeChecked();
      expect(requests).toEqual(["GET /api/Patient"]);
    },
  );

  const otherStaff: { roles: HospitalRole[] }[] = [{ roles: ["Doctor"] }, { roles: ["Nurse"] }];
  it.each(otherStaff)("PatientsPage_OtherStaff_HasNoSwitchAndNeverAsksForArchived ($roles)", async ({ roles }) => {
    answerLists({ active: [[active]], archived: [[archivedA]] });
    signedInAs(roles);
    const requests = recordRequests();

    renderWithStore(<Patient />);

    await screen.findByRole("row", { name: /Patient Active/ });
    // Positive control for both absences: the Admin test above finds the same radios (rule 4).
    expect(viewSwitch("Active")).not.toBeInTheDocument();
    expect(viewSwitch("Archived")).not.toBeInTheDocument();
    expect(requests).toEqual(["GET /api/Patient"]);
  });

  it("PatientsPage_ArchivedView_ListsArchivedWithViewAndRestoreOnly", async () => {
    answerLists({ active: [[active]], archived: [[archivedA]] });
    const requests = recordRequests();
    const { user } = renderWithStore(<Patient />);
    await screen.findByRole("row", { name: /Patient Active/ });
    expect(headerActions()).toEqual(["Add a new Patient"]); // positive control for the empty header below (rule 4)

    await openArchived(user);

    const row = await screen.findByRole("row", { name: /Patient Archived A/ });
    expect(requests).toEqual(["GET /api/Patient", "GET /api/Patient?archived=true"]);
    expect(rowActions(row)).toEqual(["View", "Restore"]);
    expect(headerActions()).toEqual([]);
    expect(screen.getAllByRole("columnheader").map((header) => header.textContent)).toEqual([
      "ID",
      "Last name",
      "First name",
      "Date of birth",
      "Phone number",
      "Service",
      "Archived at",
      "Action",
    ]);
    // Positive control: openArchived found this row before the switch.
    expect(screen.queryByRole("row", { name: /Patient Active/ })).not.toBeInTheDocument();
  });
});

describe("the archive time is shown in the user's local time @R-065", () => {
  // 23:30 UTC on 1 December: already 2 December in Sarajevo (UTC+1), 18:30 in New York (UTC-5); UTC would show neither.
  const zones = [
    { timeZone: "Europe/Sarajevo", shown: "2026-12-02 00:30" },
    { timeZone: "America/New_York", shown: "2026-12-01 18:30" },
  ];
  it.each(zones)("PatientsPage_ArchivedAt_IsShownInTheUsersLocalTime ($timeZone)", async ({ timeZone, shown }) => {
    await inBrowserTimeZone(timeZone, async () => {
      answerLists({ active: [[active]], archived: [[archivedA]] });
      const { user } = renderWithStore(<Patient />);

      await openArchived(user);

      const row = await screen.findByRole("row", { name: /Patient Archived A/ });
      expect(
        within(row)
          .getAllByRole("cell")
          .slice(0, 7)
          .map((cell) => cell.textContent),
      ).toEqual(["41", "Patient Archived A", "Test", "1985-05-20", "+447700900141", "Test Service A", shown]);
    });
  });
});

describe("a restore is confirmed and never looks like success when refused @R-062", () => {
  it("RestorePatient_Cancelled_SendsNothingAndKeepsTheRow", async () => {
    answerLists({ active: [[active]], archived: [[archivedA]] });
    const requests = recordRequests();
    const settle = trackDispatches();
    const { user } = renderWithStore(<Patient />);
    await openArchived(user);
    const row = await screen.findByRole("row", { name: /Patient Archived A/ });

    await user.click(within(row).getByRole("button", { name: "Restore" }));
    await user.click(await screen.findByRole("button", { name: "Cancel" }));
    await settle();

    // Positive control for the missing POST: the confirmed-restore test sends it (rule 4).
    expect(requests).toEqual(["GET /api/Patient", "GET /api/Patient?archived=true"]);
    expect(screen.getByRole("row", { name: /Patient Archived A/ })).toBeInTheDocument();
  });

  const refusals = [
    { status: 409, title: "Conflict", detail: NOT_ARCHIVED },
    { status: 404, title: "Not Found", detail: NOT_FOUND_41 },
  ];
  it.each(refusals)(
    "RestorePatient_Refused_ShowsTheReasonAndReloadsTheArchivedList ($status)",
    async ({ status, title, detail }) => {
      // Q-098: after a 409 or 404 the archived list is loaded again; here the server no longer lists patient 41.
      answerLists({ active: [[active]], archived: [[archivedA, archivedB], [archivedB]] });
      server.use(http.post(`${API}/Patient/41/restore`, () => problem(status, title, detail)));
      const requests = recordRequests();
      const settle = trackDispatches();
      const { user } = renderWithStore(<Patient />);
      await openArchived(user);

      await confirmRestore(user, /Patient Archived A/);

      expect(await screen.findByText(detail)).toBeInTheDocument();
      await waitFor(() => expect(screen.queryByRole("row", { name: /Patient Archived A/ })).not.toBeInTheDocument());
      await settle();
      expect(requests).toEqual([
        "GET /api/Patient",
        "GET /api/Patient?archived=true",
        "POST /api/Patient/41/restore",
        "GET /api/Patient?archived=true",
      ]);
      expect(screen.getByRole("row", { name: /Patient Archived B/ })).toBeInTheDocument();
      // Precondition above: the refusal was shown. Positive control: the confirmed-restore test (rule 4, 18).
      expect(screen.queryByText(RESTORED)).not.toBeInTheDocument();
    },
  );

  it("RestorePatient_RefusedWith403_SaysNotAllowedAndKeepsTheRow", async () => {
    answerLists({ active: [[active]], archived: [[archivedA]] });
    server.use(http.post(`${API}/Patient/41/restore`, () => new HttpResponse(null, { status: 403 })));
    const requests = recordRequests();
    const settle = trackDispatches();
    const { user } = renderWithStore(<Patient />);
    await openArchived(user);

    await confirmRestore(user, /Patient Archived A/);

    expect(await screen.findByText(NOT_ALLOWED)).toBeInTheDocument();
    await settle();
    expect(requests).toEqual(["GET /api/Patient", "GET /api/Patient?archived=true", "POST /api/Patient/41/restore"]);
    expect(screen.getByRole("row", { name: /Patient Archived A/ })).toBeInTheDocument();
    // Positive control: RestorePatient_Confirmed_RemovesTheRowAndTheActiveListShowsThePatient finds RESTORED (rule 4).
    expect(screen.queryByText(RESTORED)).not.toBeInTheDocument();
  });
});

describe("a restore that cannot reach the server says so @R-062", () => {
  it("RestorePatient_NetworkDown_SaysTheServerCouldNotBeReachedAndKeepsTheRow", async () => {
    answerLists({ active: [[active]], archived: [[archivedA]] });
    server.use(http.post(`${API}/Patient/41/restore`, () => HttpResponse.error()));
    const requests = recordRequests();
    const settle = trackDispatches();
    const { user } = renderWithStore(<Patient />);
    await openArchived(user);

    await confirmRestore(user, /Patient Archived A/);

    expect(
      await screen.findByText("The server could not be reached. Check your connection and try again."),
    ).toBeInTheDocument();
    await settle();
    expect(requests).toEqual(["GET /api/Patient", "GET /api/Patient?archived=true", "POST /api/Patient/41/restore"]);
    expect(screen.getByRole("row", { name: /Patient Archived A/ })).toBeInTheDocument();
    // Positive control: RestorePatient_Confirmed_RemovesTheRowAndTheActiveListShowsThePatient finds RESTORED (rule 4).
    expect(screen.queryByText(RESTORED)).not.toBeInTheDocument();
  });
});

describe("archive and restore move the patient between the views @R-044", () => {
  it("RestorePatient_Confirmed_RemovesTheRowAndTheActiveListShowsThePatient", async () => {
    answerLists({ active: [[active], [active, restoredA]], archived: [[archivedA, archivedB]] });
    server.use(http.post(`${API}/Patient/41/restore`, () => HttpResponse.json(restoredA)));
    const requests = recordRequests();
    const { user } = renderWithStore(<Patient />);
    await openArchived(user);

    await confirmRestore(user, /Patient Archived A/);

    expect(await screen.findByText(RESTORED)).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole("row", { name: /Patient Archived A/ })).not.toBeInTheDocument());
    expect(screen.getByRole("row", { name: /Patient Archived B/ })).toBeInTheDocument();

    await chooseView(user, "Active");

    const back = await screen.findByRole("row", { name: /Patient Archived A/ });
    expect(rowActions(back)).toEqual(["View", "Edit", "Delete"]);
    expect(screen.getByRole("row", { name: /Patient Active/ })).toBeInTheDocument();
    expect(requests).toEqual([
      "GET /api/Patient",
      "GET /api/Patient?archived=true",
      "POST /api/Patient/41/restore",
      "GET /api/Patient",
    ]);
  });

  it("ArchivePatient_Confirmed_SaysPatientArchivedAndTheArchivedViewShowsThePatient", async () => {
    answerLists({ active: [[active, restoredA]], archived: [[archivedA]] });
    server.use(http.delete(`${API}/Patient/41`, () => new HttpResponse(null, { status: 204 })));
    const requests = recordRequests();
    const { user } = renderWithStore(<Patient />);
    const row = await screen.findByRole("row", { name: /Patient Archived A/ });

    await user.click(within(row).getByRole("button", { name: "Delete" }));
    await user.click(await screen.findByRole("button", { name: "OK" }));

    expect(await screen.findByText(ARCHIVED_TOAST)).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole("row", { name: /Patient Archived A/ })).not.toBeInTheDocument());
    expect(screen.getByRole("row", { name: /Patient Active/ })).toBeInTheDocument();
    await chooseView(user, "Archived");
    expect(rowActions(await screen.findByRole("row", { name: /Patient Archived A/ }))).toEqual(["View", "Restore"]);
    expect(requests).toEqual(["GET /api/Patient", "DELETE /api/Patient/41", "GET /api/Patient?archived=true"]);
  });
});

describe("the rows always belong to the selected view @R-085", () => {
  type Kind = "active" | "archived";
  type Gate = { arrived: Promise<void>; open: () => void };
  /** The rows a held list answers, or a failure (R-064). */
  type Body = Dto[] | (() => Response);
  /**
   * Every list call waits for its own gate, taken in call order per kind, and answers that gate's list (by default
   * the view's usual patient); the test opens the gates in any order.
   */
  function holdLists() {
    const calls = {
      active: [] as { arrive: () => void; released: Promise<void>; body: Body }[],
      archived: [] as { arrive: () => void; released: Promise<void>; body: Body }[],
    };
    server.use(
      http.get(`${API}/Patient`, async ({ request }) => {
        const call = calls[isArchived(request) ? "archived" : "active"].shift()!;
        call.arrive();
        await call.released;
        return typeof call.body === "function" ? call.body() : HttpResponse.json(call.body);
      }),
    );
    return (kind: Kind, body: Body = kind === "archived" ? [archivedA] : [active]): Gate => {
      let open!: () => void;
      let arrive!: () => void;
      const released = new Promise<void>((resolve) => (open = resolve));
      const arrived = new Promise<void>((resolve) => (arrive = resolve));
      calls[kind].push({ arrive, released, body });
      return { arrived, open };
    };
  }
  /** antd marks a loading table with a busy spinner. */
  const tableIsLoading = () => document.querySelector(".ant-table-wrapper [aria-busy='true']") !== null;

  it("PatientsPage_ActiveAnswerArrivesAfterSwitchingToArchived_ShowsOnlyArchived", async () => {
    const gate = holdLists();
    const firstActive = gate("active");
    const archived = gate("archived");
    const settle = trackDispatches();
    const { user } = renderWithStore(<Patient />);
    await act(() => firstActive.arrived);

    await chooseView(user, "Archived");
    await act(() => archived.arrived);
    expect(tableIsLoading()).toBe(true); // the archived list is still on its way
    await act(async () => archived.open());
    await screen.findByRole("row", { name: /Patient Archived A/ });
    await act(async () => firstActive.open());
    await settle();

    expect(tableIsLoading()).toBe(false);
    expect(viewSwitch("Archived")).toBeChecked();
    expect(screen.getAllByRole("button", { name: "View" })).toHaveLength(1);
    expect(rowActions(screen.getByRole("row", { name: /Patient Archived A/ }))).toEqual(["View", "Restore"]);
    // Positive control: the next test finds the active row with the same query (rule 4).
    expect(screen.queryByRole("row", { name: /Patient Active/ })).not.toBeInTheDocument();
  });

  it("PatientsPage_ArchivedAnswerArrivesAfterSwitchingBack_ShowsOnlyActive", async () => {
    const gate = holdLists();
    const firstActive = gate("active");
    const archived = gate("archived");
    const secondActive = gate("active");
    const settle = trackDispatches();
    const { user } = renderWithStore(<Patient />);
    await act(async () => firstActive.open());
    await screen.findByRole("row", { name: /Patient Active/ });

    await chooseView(user, "Archived");
    await act(() => archived.arrived);
    await chooseView(user, "Active");
    await act(() => secondActive.arrived);
    await act(async () => secondActive.open());
    await screen.findByRole("row", { name: /Patient Active/ });
    // The archived list is still on its way, but the Active view is not the one loading.
    expect(tableIsLoading()).toBe(false);
    await act(async () => archived.open());
    await settle();

    expect(viewSwitch("Active")).toBeChecked();
    expect(screen.getAllByRole("button", { name: "View" })).toHaveLength(1);
    expect(rowActions(screen.getByRole("row", { name: /Patient Active/ }))).toEqual(["View", "Edit", "Delete"]);
    // Positive control for both: PatientsPage_ActiveAnswerArrivesAfterSwitchingToArchived_ShowsOnlyArchived finds the
    // archived row and its Restore button with the same queries (rule 4).
    expect(screen.queryByRole("row", { name: /Patient Archived A/ })).not.toBeInTheDocument();
    expect(screen.queryAllByRole("button", { name: "Restore" })).toEqual([]);
  });

  // Flow scenario F-02.18: a failed list of either view says so until it loads.
  it("PatientsPage_ArchivedListRefused_KeepsTheErrorAndShowsNoActivePatients @R-064", async () => {
    server.use(
      http.get(`${API}/Patient`, ({ request }) =>
        isArchived(request) ? new HttpResponse(null, { status: 403 }) : HttpResponse.json([active]),
      ),
    );
    const { user } = renderWithStore(<Patient />);
    await openArchived(user); // shows the active row first: the positive control for its absence below
    expect(await screen.findByRole("alert")).toBeInTheDocument();
    await waitFor(() => expect(screen.getAllByText(NOT_ALLOWED)).toHaveLength(2)); // the toast and the page

    await act(async () => message.destroy());

    expect(screen.getByRole("alert").textContent).toBe(
      `The archived patients could not be loaded.${NOT_ALLOWED}Try again`,
    );
    expect(headings()).toEqual(["Patients"]);
    expect(screen.queryByRole("row", { name: /Patient Active/ })).not.toBeInTheDocument();
    // Positive control: PatientsPage_ArchivedView_ListsArchivedWithViewAndRestoreOnly finds Restore (rule 4).
    expect(screen.queryAllByRole("button", { name: "Restore" })).toEqual([]);
    // Positive control: PatientsPage_TryAgainAfterAFailedArchivedList_LoadsTheArchivedList finds the table.
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("PatientsPage_TryAgainAfterAFailedArchivedList_LoadsTheArchivedList @R-064", async () => {
    const requests = recordRequests();
    let archivedCalls = 0;
    server.use(
      http.get(`${API}/Patient`, ({ request }) => {
        if (!isArchived(request)) return HttpResponse.json([active]);
        return archivedCalls++ === 0 ? HttpResponse.error() : HttpResponse.json([archivedA]);
      }),
    );
    const { user } = renderWithStore(<Patient />);
    await openArchived(user);
    const alert = await screen.findByRole("alert");

    await user.click(within(alert).getByRole("button", { name: "Try again" }));

    expect(await screen.findByRole("row", { name: /Patient Archived A/ })).toBeInTheDocument();
    expect(viewSwitch("Archived")).toBeChecked();
    expect(screen.queryByRole("alert")).toBeNull(); // positive control: found above
    expect(headings()).toEqual(["Total Patients number : 1"]);
    expect(requests).toEqual(["GET /api/Patient", "GET /api/Patient?archived=true", "GET /api/Patient?archived=true"]);
  });

  it("PatientsPage_OlderArchivedAnswerArrivesLast_ShowsTheNewerList", async () => {
    // Archived, Active, Archived again: the first archived answer is late and must not replace the second.
    const gate = holdLists();
    const firstActive = gate("active");
    const olderArchived = gate("archived", [archivedA]);
    const secondActive = gate("active");
    const newerArchived = gate("archived", [archivedB]);
    const settle = trackDispatches();
    const { user } = renderWithStore(<Patient />);
    await act(async () => firstActive.open());
    await screen.findByRole("row", { name: /Patient Active/ });

    await chooseView(user, "Archived");
    await act(() => olderArchived.arrived);
    await chooseView(user, "Active");
    await act(async () => secondActive.open());
    await chooseView(user, "Archived");
    await act(() => newerArchived.arrived);
    // The active list is loaded and the archived one is not: the table shows the Archived view's loading.
    expect(tableIsLoading()).toBe(true);
    await act(async () => newerArchived.open());
    await screen.findByRole("row", { name: /Patient Archived B/ });
    await act(async () => olderArchived.open());
    await settle();

    expect(screen.getByRole("row", { name: /Patient Archived B/ })).toBeInTheDocument();
    // Positive control: the Archived view test finds this row with the same query (rule 4).
    expect(screen.queryByRole("row", { name: /Patient Archived A/ })).not.toBeInTheDocument();
  });

  it("PatientsPage_OlderActiveAnswerArrivesLast_ShowsTheNewerList", async () => {
    // The first active list is late: the user switched to Archived and back, which loaded the active list again.
    const gate = holdLists();
    const olderActive = gate("active", [restoredA]);
    const archived = gate("archived");
    const newerActive = gate("active", [active]);
    const settle = trackDispatches();
    const { user } = renderWithStore(<Patient />);
    await act(() => olderActive.arrived);

    await chooseView(user, "Archived");
    await act(async () => archived.open());
    await screen.findByRole("row", { name: /Patient Archived A/ });
    await chooseView(user, "Active");
    await act(async () => newerActive.open());
    await screen.findByRole("row", { name: /Patient Active/ });
    await act(async () => olderActive.open());
    await settle();

    expect(screen.getByRole("row", { name: /Patient Active/ })).toBeInTheDocument();
    // restoredA carries the last name "Patient Archived A": the late, older list would show it.
    expect(screen.queryByRole("row", { name: /Patient Archived A/ })).not.toBeInTheDocument();
  });

  it("PatientsPage_OlderActiveFailureArrivesLast_KeepsTheNewerListWithoutAnError @R-064", async () => {
    const gate = holdLists();
    const failedActive = gate("active", () => HttpResponse.error());
    const archived = gate("archived");
    const newerActive = gate("active");
    const settle = trackDispatches();
    const { user } = renderWithStore(<Patient />);
    await act(() => failedActive.arrived);
    await chooseView(user, "Archived");
    await act(async () => archived.open());
    await screen.findByRole("row", { name: /Patient Archived A/ });
    await chooseView(user, "Active");
    await act(async () => newerActive.open());
    await screen.findByRole("row", { name: /Patient Active/ });

    await act(async () => failedActive.open());
    await settle();

    // Once, in the toast: the older request did fail (rule 18); the page does not say so.
    expect(await screen.findAllByText(UNREACHABLE)).toHaveLength(1);
    // Positive control: PatientsPage_ArchivedListRefused_KeepsTheErrorAndShowsNoActivePatients finds the alert.
    expect(screen.queryByRole("alert")).toBeNull();
    expect(screen.getByRole("row", { name: /Patient Active/ })).toBeInTheDocument();
    expect(headings()).toEqual(["Total Patients number : 1"]);
  });

  it("PatientsPage_OlderArchivedFailureArrivesLast_KeepsTheNewerArchivedList @R-064", async () => {
    // Archived, Active, Archived again: the first archived request fails late and must not cover the second.
    const gate = holdLists();
    const firstActive = gate("active");
    const olderArchived = gate("archived", () => HttpResponse.error());
    const secondActive = gate("active");
    const newerArchived = gate("archived", [archivedB]);
    const settle = trackDispatches();
    const { user } = renderWithStore(<Patient />);
    await act(async () => firstActive.open());
    await screen.findByRole("row", { name: /Patient Active/ });
    await chooseView(user, "Archived");
    await act(() => olderArchived.arrived);
    await chooseView(user, "Active");
    await act(async () => secondActive.open());
    await chooseView(user, "Archived");
    await act(() => newerArchived.arrived);
    await act(async () => newerArchived.open());
    await screen.findByRole("row", { name: /Patient Archived B/ });

    await act(async () => olderArchived.open());
    await settle();

    expect(await screen.findAllByText(UNREACHABLE)).toHaveLength(1);
    expect(screen.queryByRole("alert")).toBeNull();
    expect(screen.getByRole("row", { name: /Patient Archived B/ })).toBeInTheDocument();
  });
});
