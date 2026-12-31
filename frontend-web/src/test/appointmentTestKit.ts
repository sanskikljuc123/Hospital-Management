import { onTestFinished, vi } from "vitest";
import { act, fireEvent, screen } from "@testing-library/react";
import { message } from "antd";
import { http, HttpResponse } from "msw";
import { API, server, services } from "./server";
import { getHospitalRoles, type HospitalRole } from "../auth/keycloak";
import { store } from "../store/store";
import type { renderWithStore } from "./render";

export type User = ReturnType<typeof renderWithStore>["user"];

/**
 * The fixed clock of these tests (assertion rule 3), NOW unless a test passes another moment. Only Date is faked, so
 * user-event and MSW run normally.
 */
export const NOW = "2027-03-01T08:00:00Z";
export const fixClock = (at: string = NOW) => {
  vi.useFakeTimers({ toFake: ["Date"] });
  vi.setSystemTime(new Date(at));
  onTestFinished(() => {
    vi.useRealTimers();
  });
};

export const signedInAs = (roles: HospitalRole[]) => vi.mocked(getHospitalRoles).mockReturnValue(roles);

// DTO shapes from contracts/openapi.json; synthetic values (BUSINESS_FLOWS §4).
export const doctor = {
  id: 7,
  firstName: "Test",
  lastName: "Doctor",
  birthday: "1980-01-02T00:00:00Z",
  address: "7 Test Street",
  departmentId: 1,
  serviceIds: [1],
  acceptsAppointments: true,
};
export const patient = {
  id: 31,
  firstName: "Test",
  lastName: "Patient 31",
  dateOfBirth: "1985-05-20",
  phone: "+447700900131",
  email: "test.31@hospital.test",
  serviceId: 1,
  serviceName: services[0].name,
  archivedAt: null,
};
export const meDto = (patientId: number | null) => ({
  id: 5,
  keycloakId: "00000000-0000-0000-0000-000000000005",
  userName: "test.user",
  email: "test.user@hospital.test",
  firstName: "Test",
  lastName: "User",
  role: "Patient",
  isActive: true,
  createdAt: "2026-12-01T10:00:00Z",
  lastLoginAt: null,
  doctorId: null,
  patientId,
  departmentIds: [] as number[],
});

export type Dto = {
  id: number;
  patientId: number;
  patientName: string;
  doctorId: number;
  doctorName: string;
  serviceId: number | null;
  serviceName: string | null;
  scheduledAt: string;
  durationMinutes: number;
  status: "Scheduled" | "Confirmed" | "Completed" | "Cancelled" | "NoShow";
  reason: string | null;
  notes: string | null;
  createdAt: string;
  updatedAt: string | null;
  version: number;
};
export const appointment = (id: number, scheduledAt: string, status: Dto["status"], over: Partial<Dto> = {}): Dto => ({
  id,
  patientId: 31,
  patientName: `Test Patient ${id}`,
  doctorId: 7,
  doctorName: "Test Doctor",
  serviceId: 1,
  serviceName: services[0].name,
  scheduledAt,
  durationMinutes: 45,
  status,
  reason: "Synthetic check-up",
  notes: "Synthetic note",
  createdAt: "2026-12-01T10:00:00Z",
  updatedAt: null,
  version: 1,
  ...over,
});

export const problem = (status: number, title: string, detail: string) =>
  HttpResponse.json(
    { type: "https://tools.ietf.org/html/rfc9110", title, status, detail },
    { status, headers: { "Content-Type": "application/problem+json" } },
  );

type Listed = Dto[] | ((query: URLSearchParams) => Response | Promise<Response>);
const reply = (rows: Listed, query: URLSearchParams) =>
  typeof rows === "function" ? rows(query) : HttpResponse.json(rows);

/**
 * The lists the page loads; `unclosed` answers the requests with `open=true` (R-050), `reassign` those
 * that also have `doctorInactive=true` (R-055). `me` is answered only when a test passes it: staff never ask (the page asks only for a
 * patient without a staff role), so an unexpected call fails the test (setup.ts, onUnhandledRequest).
 */
export function answer({
  list,
  unclosed = [],
  reassign = [],
  me: patientId,
}: {
  list: Listed;
  unclosed?: Listed;
  reassign?: Listed;
  me?: number | null;
}) {
  server.use(
    http.get(`${API}/doctor`, () => HttpResponse.json([doctor])),
    http.get(`${API}/Patient`, () => HttpResponse.json([patient])),
    http.get(`${API}/Appointment`, ({ request }) => {
      const query = new URL(request.url).searchParams;
      if (query.get("doctorInactive") === "true") return reply(reassign, query);
      return reply(query.get("open") === "true" ? unclosed : list, query);
    }),
    ...(patientId === undefined ? [] : [http.get(`${API}/User/me`, () => HttpResponse.json(meDto(patientId)))]),
  );
}

/** Every request the page sends, "METHOD /path?query". */
export function recordRequests() {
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
export const writes = (requests: string[]) => requests.filter((request) => !request.startsWith("GET "));
/** The query of every appointment list request, as an object. */
const appointmentQueries = (requests: string[]) =>
  requests
    .filter((request) => request.startsWith("GET /api/Appointment?") || request === "GET /api/Appointment")
    .map((request) => Object.fromEntries(new URLSearchParams(request.split("?")[1] ?? "")));

/** The normal list's requests; those with `open` are in unclosedQueries or reassignQueries, so no request is out of sight. */
export const listQueries = (requests: string[]) => appointmentQueries(requests).filter((query) => !("open" in query));
export const unclosedQueries = (requests: string[]) =>
  appointmentQueries(requests).filter((query) => "open" in query && !("doctorInactive" in query));
export const reassignQueries = (requests: string[]) =>
  appointmentQueries(requests).filter((query) => "doctorInactive" in query);

/** Awaits every thunk the page dispatched, so an absence can be asserted (rule 9). */
export function trackDispatches() {
  const spy = vi.spyOn(store, "dispatch");
  onTestFinished(() => spy.mockRestore());
  return () =>
    act(async () => {
      await Promise.allSettled(spy.mock.results.map((result) => result.value));
    });
}

/** The row of an appointment, found by its patient's name. */
export const rowOf = (id: number) => screen.getByRole("row", { name: new RegExp(`Test Patient ${id}\\b`) });
export const findRow = (id: number) => screen.findByRole("row", { name: new RegExp(`Test Patient ${id}\\b`) });

/** antd hides the radio input itself; a user clicks its label. */
export const statusChoices = () =>
  screen
    .getAllByRole("radio")
    .map((radio) => radio.closest("label")!.textContent)
    .sort();
export const chooseRadio = (user: User, name: string) =>
  user.click(screen.getByRole("radio", { name }).closest("label")!);

/** Picks an option of an antd Select by its label. */
export async function choose(user: User, label: string, option: string) {
  await user.click(screen.getByLabelText(label));
  const options = await screen.findAllByTitle(option);
  await user.click(options[options.length - 1]);
}

/** Fills the booking form as staff (patient and duration fields) or as a patient (without them). */
export async function fillBooking(
  user: User,
  { date, time, staff = true }: { date: string; time: string; staff?: boolean },
) {
  await user.click(await screen.findByRole("button", { name: "Book an appointment" }));
  if (staff) await choose(user, "Patient", "Test Patient 31 (1985-05-20)");
  await choose(user, "Doctor", "Test Doctor");
  await choose(user, "Service", services[0].name);
  await user.type(screen.getByLabelText("Date"), date);
  await user.type(screen.getByLabelText("Time"), time);
  if (staff) {
    await user.clear(screen.getByLabelText("Duration (minutes)"));
    await user.type(screen.getByLabelText("Duration (minutes)"), "45");
  }
  await user.type(screen.getByLabelText("Reason"), "Synthetic check-up");
}

/** Waits for `signal`; fails with `failure` after 2 s instead of hanging until the test's timeout (rule 9). */
async function withDeadline(signal: Promise<void>, failure: string) {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const late = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new Error(failure)), 2_000);
  });
  try {
    await Promise.race([signal, late]);
  } finally {
    clearTimeout(timer);
  }
}

/**
 * Clicks a submit button twice with no render in between, as a fast double click on a busy machine (R-122). Inside one
 * act() React renders nothing, so the button cannot show "loading" before the second click: only the form's
 * synchronous guard can stop the second save. user.dblClick leaves one timer tick between the clicks, so whether a
 * render lands there depends on what ran before (issue #112). The second click waits until the first save reached the
 * API, because antd's form calls onFinish only for the newest of two overlapping validations (rc-field-form
 * useForm.js validateFields): two clicks closer together are one save even without a guard, and the test could not
 * fail.
 */
export async function clickTwiceBeforeARender(button: HTMLElement, firstSaveSent: Promise<void>, what: string) {
  await act(async () => {
    fireEvent.click(button);
    await withDeadline(firstSaveSent, `${what} never reached the API`);
    fireEvent.click(button);
    // Assertion rule 9 exception: a blocked submit has no visible effect to wait for. antd validates with promises
    // only, so one timer tick runs the second submit's validation and onFinish, which dispatches its save at once,
    // where trackDispatches sees it. As PatientForm.test.tsx.
    await new Promise((resolve) => setTimeout(resolve, 0));
  });
}

/**
 * When the second click of a double click comes (R-122): `sent`, the first POST is under way; `saved`, the page has
 * handled its 201 but React has not rendered yet, as while the form is still closing. One timer tick after the success
 * toast, so the form has also run what follows its save: a lock opened there is open when the second click comes.
 */
export function saveMoments() {
  let markSent!: () => void;
  let markSaved!: () => void;
  const sent = new Promise<void>((resolve) => (markSent = resolve));
  const saved = new Promise<void>((resolve) => (markSaved = resolve));
  const onRequest = ({ request }: { request: Request }) => {
    if (request.method === "POST") markSent();
  };
  server.events.on("request:start", onRequest);
  const success = message.success;
  const spy = vi.spyOn(message, "success").mockImplementation((...args) => {
    setTimeout(markSaved, 0);
    return success(...args);
  });
  onTestFinished(() => {
    server.events.removeListener("request:start", onRequest);
    spy.mockRestore();
  });
  return { sent, saved };
}

export const secondClicks = [
  { when: "the first request is under way", moment: "sent" },
  { when: "after the 201, before the form is gone", moment: "saved" },
] as const;
