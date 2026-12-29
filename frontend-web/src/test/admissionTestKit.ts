import { screen } from "@testing-library/react";
import { http, HttpResponse } from "msw";
import { API, server } from "./server";
import { doctor, patient } from "./appointmentTestKit";
import { me, type Links, type RecordDto } from "./medicalRecordTestKit";

// DTO shapes from contracts/openapi.json; synthetic values (BUSINESS_FLOWS §4). Every field is mandatory here, because
// the contract check does not notice one a mock leaves out.
export type StayDto = {
  id: number;
  patientId: number;
  patientName: string;
  departmentId: number;
  responsibleDoctorId: number;
  responsibleDoctorName: string;
  type: "Planned" | "Emergency" | "FromAnotherHospital";
  status: "Admitted" | "Discharged" | "Cancelled";
  admittedAt: string;
  dischargedAt: string | null;
  admittedByMe: boolean;
  transfers: { fromDepartmentId: number; toDepartmentId: number; transferredAt: string }[];
};

/** Three departments, each with one doctor besides Test Doctor (7) of Department A. */
export const stayDepartments = [
  { id: 1, name: "Test Department A", description: null },
  { id: 2, name: "Test Department B", description: null },
  { id: 3, name: "Test Department C", description: null },
  { id: 4, name: "Test Department Empty", description: null },
];
export const stayDoctors = [
  doctor,
  { ...doctor, id: 10, lastName: "Colleague" },
  { ...doctor, id: 8, lastName: "Doctor B", departmentId: 2 },
  { ...doctor, id: 9, lastName: "Doctor C", departmentId: 3 },
];
/** Patients 31 and 32 have the same name and differ only by the date of birth (R-166). */
export const namesakes = [patient, { ...patient, id: 32, dateOfBirth: "1990-01-02", email: "test.32@hospital.test" }];

/** An open stay of patient 31 in Department A under Test Doctor, from 2027-02-28 10:00 in Sarajevo. */
export const stay = (id: number, over: Partial<StayDto> = {}): StayDto => ({
  id,
  patientId: 31,
  patientName: "Test Patient 31",
  departmentId: 1,
  responsibleDoctorId: 7,
  responsibleDoctorName: "Test Doctor",
  type: "Planned",
  status: "Admitted",
  admittedAt: "2027-02-28T09:00:00Z",
  dischargedAt: null,
  admittedByMe: false,
  transfers: [],
  ...over,
});

/** The stay came from Department A to B half a day after the admission. */
export const moved = { fromDepartmentId: 1, toDepartmentId: 2, transferredAt: "2027-02-28T21:00:00Z" };

/** Each call gives the next answer; the last one repeats. */
export const inTurn = <T>(...answers: T[]) => {
  let call = 0;
  return () => answers[Math.min(call++, answers.length - 1)];
};

/** What the page loads; `me` only when given, as an unexpected request fails the test (setup.ts). */
export function answerAdmissions({
  list,
  me: links,
  records,
}: {
  /** Each entry answers one GET /api/Admission; the last one repeats. */
  list: (StayDto[] | (() => Response | Promise<Response>))[];
  me?: Links[];
  /** GET /api/MedicalRecord, which only the discharge dialog reads. */
  records?: RecordDto[] | (() => Response);
}) {
  const nextList = inTurn(...list);
  const nextMe = links && inTurn(...links);
  server.use(
    http.get(`${API}/Department`, () => HttpResponse.json(stayDepartments)),
    http.get(`${API}/doctor`, () => HttpResponse.json(stayDoctors)),
    http.get(`${API}/Patient`, () => HttpResponse.json(namesakes)),
    http.get(`${API}/Admission`, () => {
      const answer = nextList();
      return typeof answer === "function" ? answer() : HttpResponse.json(answer);
    }),
    ...(nextMe ? [http.get(`${API}/User/me`, () => HttpResponse.json(me(nextMe())))] : []),
    ...(records
      ? [
          http.get(`${API}/MedicalRecord`, () =>
            typeof records === "function" ? records() : HttpResponse.json(records),
          ),
        ]
      : []),
  );
}

/** Records every write to the stays, "path body", and answers each with the next answer (the last one repeats). */
export function answerWrites(...answers: (StayDto | (() => Response))[]) {
  const sent: { path: string; body: unknown }[] = [];
  const next = inTurn(...answers);
  const handle = async ({ request }: { request: Request }) => {
    sent.push({ path: new URL(request.url).pathname, body: await request.json() });
    const answer = next();
    return typeof answer === "function"
      ? answer()
      : HttpResponse.json(answer, { status: request.url.endsWith("/Admission") ? 201 : 200 });
  };
  server.use(http.post(`${API}/Admission`, handle), http.post(`${API}/Admission/:id/:action`, handle));
  return sent;
}

/** The text of every body row of the page's table, cell by cell, without the action column. */
export const tableRows = () =>
  screen
    .getAllByRole("row")
    .filter((row) => row.classList.contains("ant-table-row"))
    .map((row) =>
      Array.from(row.querySelectorAll("td"))
        .slice(0, 8)
        .map((cell) => cell.textContent),
    );

/** The names of the page's row actions, in order. */
export const rowActionNames = () =>
  screen
    .queryAllByRole("button")
    .map((button) => button.getAttribute("aria-label"))
    .filter((name): name is string => name !== null && name.includes(", admitted "));

/** The labels of the options in the open dropdown of an antd Select. */
export const openOptions = () =>
  Array.from(
    document.querySelectorAll(".ant-select-dropdown:not(.ant-select-dropdown-hidden) .ant-select-item-option"),
    (option) => option.getAttribute("title"),
  );
